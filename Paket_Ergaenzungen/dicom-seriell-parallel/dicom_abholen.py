"""DICOM-Serien per C-MOVE abholen – seriell oder parallel – und die Zeit bis zur Ablage messen.

Ablauf: Das Skript startet einen eigenen DICOM-Empfänger (C-STORE-SCP) und bittet den
DICOM-Daemon per C-MOVE, die Serien aus der Liste an genau diesen Empfänger zu schicken
("C-MOVE an sich selbst"). Gemessen wird vom ersten Auftrag bis zur letzten Datei, die im
Zielordner gespeichert ist – nicht nur bis zur Antwort des Daemons.

  python dicom_abholen.py --selbsttest                         # ohne Klinik: lokaler Test-Daemon, synthetische Serien
  python dicom_abholen.py --config daemon.json --liste uids.csv --modus vergleich --worker 4 --ziel <geschützter_Ordner>

Voraussetzung: Python 3.9+, pip install pynetdicom (bringt pydicom mit).
Die UID-Liste kommt typischerweise aus ESAPI (Plan -> CT-Serie, Struktursatz, Dosis) oder per SQL.
Demo-Code, keine klinische Freigabe. Parallel nur nach Absprache mit der DICOM-Administration testen.
"""
import argparse
import csv
import json
import ipaddress
import math
import re
import queue
import tempfile
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
import sys
import threading
import time
from pathlib import Path

from pydicom.dataset import Dataset, FileMetaDataset
from pydicom.uid import ExplicitVRLittleEndian, generate_uid
from pynetdicom import AE, AllStoragePresentationContexts, evt
from pynetdicom.sop_class import CTImageStorage, StudyRootQueryRetrieveInformationModelMove, Verification

try:
    sys.stdout.reconfigure(encoding='utf-8')
    sys.stderr.reconfigure(encoding='utf-8')
except Exception:
    pass


# ---------------------------------------------------------------- Empfänger (Endort)
def gueltige_uid(wert):
    text = str(wert)
    return len(text) <= 64 and re.fullmatch(r'(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*))+', text) is not None


class Empfaenger:
    """Empfängt nur die angeforderten Serien vom eingerichteten Storage-Sender."""

    def __init__(self, cfg, ziel, serien):
        self.ziel = ziel.resolve()
        self.studien = {s['SeriesInstanceUID']: s['StudyInstanceUID'] for s in serien}
        self.anzahlen = Counter()
        self.letzte = None
        self.lock = threading.Lock()
        self.sender_ip = cfg['daemon']['ip']
        client = cfg['client']
        ae = AE(ae_title=client['ae'])
        ae.require_called_aet = True
        ae.require_calling_aet = [cfg['daemon']['ae']]
        ae.supported_contexts = AllStoragePresentationContexts
        ae.add_supported_context(Verification)
        ae.maximum_associations = 32
        self.server = ae.start_server((client['ip'], int(client['port'])), block=False,
                                      evt_handlers=[(evt.EVT_C_STORE, self._speichern)])

    def _speichern(self, event):
        if event.assoc.requestor.address != self.sender_ip:
            return 0xC000
        ds = event.dataset
        serie = str(ds.get('SeriesInstanceUID', ''))
        instanz = str(ds.get('SOPInstanceUID', ''))
        if not gueltige_uid(serie) or not gueltige_uid(instanz):
            return 0xC000
        if self.studien.get(serie) != str(ds.get('StudyInstanceUID', '')):
            return 0xC000
        if instanz != str(event.request.AffectedSOPInstanceUID):
            return 0xC000
        datei = (self.ziel / serie / (instanz + '.dcm')).resolve()
        if self.ziel not in datei.parents:
            return 0xC000
        ds.file_meta = event.file_meta
        try:
            datei.parent.mkdir(parents=True, exist_ok=True)
            with datei.open('xb') as ausgabe:
                ds.save_as(ausgabe, write_like_original=False)
        except (OSError, ValueError):
            return 0xA700
        with self.lock:
            self.anzahlen[serie] += 1
            self.letzte = time.perf_counter()
        return 0x0000

    def stopp(self):
        self.server.shutdown()


# ---------------------------------------------------------------- Auftraggeber (C-MOVE)
def move_auftrag(serie):
    ds = Dataset()
    ds.QueryRetrieveLevel = 'SERIES'
    ds.StudyInstanceUID = serie['StudyInstanceUID']
    ds.SeriesInstanceUID = serie['SeriesInstanceUID']
    return ds


def arbeiter(cfg, auftraege):
    """Eine Association pro Worker, eine abschließende Antwort pro angeforderter Serie."""
    ae = AE(ae_title=cfg['client']['ae'])
    ae.add_requested_context(StudyRootQueryRetrieveInformationModelMove)
    d = cfg['daemon']
    assoc = ae.associate(d['ip'], int(d['port']), ae_title=d['ae'])
    if not assoc.is_established:
        return {}, 1
    ergebnisse = {}
    try:
        while assoc.is_established:
            try:
                serie = auftraege.get_nowait()
            except queue.Empty:
                break
            uid = serie['SeriesInstanceUID']
            ergebnisse[uid] = 0  # Fehlende Abschlussantwort zählt als Fehler.
            for status, _ in assoc.send_c_move(move_auftrag(serie), cfg['client']['ae'],
                                               StudyRootQueryRetrieveInformationModelMove):
                if status is None or not hasattr(status, 'Status'):
                    break
                if status.Status in (0xFF00, 0xFF01):
                    continue
                if (status.Status == 0 and not status.get('NumberOfFailedSuboperations', 0)
                        and not status.get('NumberOfWarningSuboperations', 0)
                        and not status.get('NumberOfRemainingSuboperations', 0)):
                    ergebnisse[uid] = int(status.get('NumberOfCompletedSuboperations', 0))
                break
    finally:
        if assoc.is_established:
            assoc.release()
    return ergebnisse, 0


def abholen(cfg, serien, worker, ziel, soll_bilder):
    ziel.mkdir()
    emp = Empfaenger(cfg, ziel, serien)
    auftraege = queue.Queue()
    for serie in serien:
        auftraege.put(serie)
    ergebnisse = {}
    verbindungsfehler = 0
    t0 = time.perf_counter()
    try:
        with ThreadPoolExecutor(max_workers=worker) as pool:
            jobs = [pool.submit(arbeiter, cfg, auftraege) for _ in range(worker)]
            for job in jobs:
                try:
                    zahlen, abgelehnt = job.result()
                except Exception as exc:
                    print('Worker abgebrochen (' + type(exc).__name__ + ').', file=sys.stderr)
                    verbindungsfehler += 1
                    continue
                ergebnisse.update(zahlen)
                verbindungsfehler += abgelehnt
    finally:
        emp.stopp()
    fehler = 0
    for serie in serien:
        uid = serie['SeriesInstanceUID']
        bestaetigt = ergebnisse.get(uid, 0)
        if bestaetigt <= 0 or emp.anzahlen[uid] != bestaetigt or (soll_bilder and bestaetigt != soll_bilder):
            fehler += 1
    dauer = (emp.letzte or time.perf_counter()) - t0
    return {'worker': worker, 'serien': len(serien), 'objekte': sum(emp.anzahlen.values()),
            'fehlerhafte_serien': fehler, 'verbindungsfehler': verbindungsfehler, 'sekunden': round(dauer, 3),
            'vollstaendig': fehler == 0 and verbindungsfehler == 0}


def lauf(cfg, serien, modus, worker, ziel, soll_bilder=None):
    ziel = Path(ziel)
    ziel.mkdir(parents=True, exist_ok=True)
    prefix = 'selbsttest_' if soll_bilder else 'abruf_'
    laufordner = Path(tempfile.mkdtemp(prefix=prefix, dir=ziel))
    print(f'Laufordner: {laufordner}')
    laeufe = {'seriell': [('seriell', 1)], 'parallel': [('parallel', worker)],
              'vergleich': [('seriell', 1), ('parallel', worker)]}[modus]
    res = {}
    for name, w in laeufe:
        r = abholen(cfg, serien, w, laufordner / name, soll_bilder)
        res[name] = r
        print(f"{name}: {r['objekte']} Objekte, {r['fehlerhafte_serien']} fehlerhafte Serien, "
              f"{r['verbindungsfehler']} Verbindungs-/Workerfehler, {r['sekunden']:.3f} s")
        if name == 'parallel' and 'seriell' in res and r['vollstaendig']:
            def instanzen(modus):
                ordner = laufordner / modus
                return {datei.relative_to(ordner) for datei in ordner.glob('*/*.dcm')}
            if instanzen('seriell') != instanzen('parallel'):
                r['vollstaendig'] = False
                print('Die beiden Läufe enthalten unterschiedliche Instanzen.', file=sys.stderr)
        if not r['vollstaendig']:
            print('Unvollständiger Lauf. Dateien nur zur Fehlersuche verwenden.', file=sys.stderr)
            break
    with (laufordner / 'messung.csv').open('x', newline='', encoding='utf-8') as f:
        tabelle = csv.DictWriter(f, delimiter=';', fieldnames=['modus', *r.keys()])
        tabelle.writeheader()
        for name, daten in res.items():
            tabelle.writerow({'modus': name, **daten})
    if len(res) == 2 and all(r['vollstaendig'] for r in res.values()) and res['parallel']['sekunden'] > 0:
        print(f"Faktor seriell/parallel: {res['seriell']['sekunden'] / res['parallel']['sekunden']:.1f}")
    return 0 if all(r['vollstaendig'] for r in res.values()) else 1


def lies_liste(pfad):
    with open(pfad, newline='', encoding='utf-8-sig') as f:
        probe = f.read(2048)
        f.seek(0)
        serien = list(csv.DictReader(f, delimiter=';' if probe.count(';') > probe.count(',') else ','))
    if not serien or not all(gueltige_uid(s.get(k, '')) for s in serien for k in ('StudyInstanceUID', 'SeriesInstanceUID')):
        raise ValueError('Jede CSV-Zeile braucht eine gültige StudyInstanceUID und SeriesInstanceUID.')
    if len({s['SeriesInstanceUID'] for s in serien}) != len(serien):
        raise ValueError('Die CSV enthält doppelte Serien.')
    return serien


# ---------------------------------------------------------------- Selbsttest: lokaler Test-Daemon, synthetische Serien
def test_daemon(port, ziele, serien_anzahl, bilder, latenz):
    """Kleiner C-MOVE-SCP mit synthetischen CT-Serien (64 × 64 Pixel, keine Patientendaten).
    'latenz' simuliert je Objekt die Zeit, die ein echter Daemon für Datenbank und Datei braucht."""
    lager = {}
    for s in range(serien_anzahl):
        study, series = generate_uid(), generate_uid()
        objs = []
        for i in range(bilder):
            ds = Dataset()
            ds.file_meta = FileMetaDataset()
            ds.file_meta.TransferSyntaxUID = ExplicitVRLittleEndian
            ds.SOPClassUID, ds.SOPInstanceUID = CTImageStorage, generate_uid()
            ds.PatientID, ds.PatientName = f'SYNTH{s // 4 + 1:03d}', 'SYNTHETISCH^TEST'
            ds.StudyInstanceUID, ds.SeriesInstanceUID, ds.Modality = study, series, 'CT'
            ds.InstanceNumber, ds.Rows, ds.Columns = i + 1, 64, 64
            ds.BitsAllocated, ds.BitsStored, ds.HighBit, ds.PixelRepresentation = 16, 16, 15, 0
            ds.SamplesPerPixel, ds.PhotometricInterpretation = 1, 'MONOCHROME2'
            ds.PixelData = bytes(64 * 64 * 2)
            objs.append(ds)
        lager[series] = (study, objs)

    def on_move(event):
        ident = event.identifier
        dest = event.move_destination
        dest = (dest.decode() if isinstance(dest, bytes) else dest).strip()
        if dest not in ziele:                    # wie beim echten Daemon: nur bekannte Ziele (Trusted AE)
            yield None, None
            return
        yield ziele[dest]
        study, objs = lager.get(ident.SeriesInstanceUID, (None, []))
        if study != ident.get('StudyInstanceUID'):
            objs = []
        yield len(objs)
        for ds in objs:
            if event.is_cancelled:
                yield 0xFE00, None
                return
            time.sleep(latenz)
            yield 0xFF00, ds

    ae = AE(ae_title='TEST_DB')
    ae.require_called_aet = True
    ae.require_calling_aet = ['SKRIPT_PC']
    ae.add_supported_context(StudyRootQueryRetrieveInformationModelMove)
    ae.add_supported_context(Verification)
    ae.add_requested_context(CTImageStorage, ExplicitVRLittleEndian)
    ae.maximum_associations = 32
    server = ae.start_server(('127.0.0.1', port), block=False, evt_handlers=[(evt.EVT_C_MOVE, on_move)])
    return server, [{'StudyInstanceUID': st, 'SeriesInstanceUID': se} for se, (st, _) in lager.items()]


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('--config', help='JSON mit daemon und client (jeweils ae, ip, port)')
    p.add_argument('--liste', help='CSV mit StudyInstanceUID und SeriesInstanceUID')
    p.add_argument('--modus', choices=['seriell', 'parallel', 'vergleich'], default='vergleich')
    p.add_argument('--worker', type=int, default=4, help='gleichzeitige Verbindungen im Modus parallel (Start: 2–4)')
    p.add_argument('--ziel', help='Zielordner (Endort)')
    p.add_argument('--selbsttest', action='store_true', help='lokaler Test-Daemon mit synthetischen Serien')
    p.add_argument('--serien', type=int, default=12, help='Selbsttest: Anzahl Serien')
    p.add_argument('--bilder', type=int, default=40, help='Selbsttest: Objekte je Serie')
    p.add_argument('--latenz', type=float, default=0.02, help='Selbsttest: simulierte Sekunden je Objekt im Daemon')
    a = p.parse_args()

    if min(a.worker, a.serien, a.bilder) < 1 or a.worker > 32 or not math.isfinite(a.latenz) or a.latenz < 0:
        p.error('Worker: 1–32. Serien und Bilder müssen positiv sein, Latenz endlich und mindestens null.')
    if a.selbsttest:
        if a.config or a.liste:
            p.error('--selbsttest und Live-Konfiguration sind getrennte Aufrufe.')
        cfg = {'daemon': {'ae': 'TEST_DB', 'ip': '127.0.0.1', 'port': 11112}, 'client': {'ae': 'SKRIPT_PC', 'ip': '127.0.0.1', 'port': 11113}}
        server, serien = test_daemon(11112, {'SKRIPT_PC': ('127.0.0.1', 11113)}, a.serien, a.bilder, a.latenz)
        print(f'Selbsttest: {a.serien} synthetische Serien × {a.bilder} Objekte, simulierte Daemon-Latenz {a.latenz} s je Objekt')
        try:
            return lauf(cfg, serien, a.modus, a.worker, a.ziel or 'Export', a.bilder)
        finally:
            server.shutdown()
    if not (a.config and a.liste and a.ziel):
        p.error('Live-Abruf braucht --config, --liste und --ziel (geschützter lokaler Ablageort).')
    cfg = json.loads(Path(a.config).read_text(encoding='utf-8-sig'))
    for rolle in ('daemon', 'client'):
        ip = ipaddress.IPv4Address(cfg[rolle]['ip'])
        if ip.is_unspecified or ip.is_multicast or str(ip) == '255.255.255.255':
            p.error('Für Sender und Empfänger ist jeweils eine einzelne IPv4-Adresse erforderlich.')
        cfg[rolle]['ip'] = str(ip)
        if not 1 <= int(cfg[rolle]['port']) <= 65535:
            p.error('Port außerhalb des zulässigen Bereichs.')
    return lauf(cfg, lies_liste(a.liste), a.modus, a.worker, a.ziel)


if __name__ == '__main__':
    try:
        sys.exit(main())
    except KeyError:
        sys.exit('Erforderliches Konfigurationsfeld fehlt.')
    except (OSError, ValueError) as exc:
        sys.exit('Abbruch: ' + str(exc))
