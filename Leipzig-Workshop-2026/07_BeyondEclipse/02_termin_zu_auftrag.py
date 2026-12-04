"""Demo 2 - Vom Termin zum Auftrag: FHIR-Termine lesen, Regel anwenden, Auftrag vorschlagen.

Nur lesend und als Trockenlauf: Es wird nichts angelegt, gestartet oder geschrieben.

    python 02_termin_zu_auftrag.py              # synthetische Termine (Vorfuehrung)
    python 02_termin_zu_auftrag.py --live       # heutige ARIA-Termine, nur Summen
    python 02_termin_zu_auftrag.py --live --tag 2026-12-02
"""
import argparse
import datetime as dt
from collections import Counter

# Regel = Aktivitaet (Teilstring) + Terminstatus -> vorgeschlagener Auftrag.
# Die Namen sind Beispiele; jede Klinik traegt ihre eigenen Aktivitaeten ein.
REGELN = [
    ("Simulation", "fulfilled", "ESAPI: Struktursatz pruefen und Hilfsstrukturen anlegen"),
    ("Erstbestrahlung", "booked", "ESAPI: Plan-Check-Report erzeugen -> Dokument nach ARIA"),
    ("Vorstellung vor Abschluss", "booked", "SQL/FHIR: Daten fuer Arztbrief zusammenstellen"),
]


def synthetische_termine(tag: dt.date) -> list[dict]:
    """Zwoelf erfundene Termine im Format der FHIR-Ressource Appointment (einer davon storniert)."""
    muster = [
        ("Simulation", "fulfilled"), ("Simulation", "fulfilled"), ("Simulation", "booked"),
        ("Erstbestrahlung", "booked"), ("Erstbestrahlung", "booked"), ("Bestrahlung", "fulfilled"),
        ("Bestrahlung", "fulfilled"), ("Bestrahlung", "booked"), ("Bestrahlung", "entered-in-error"),
        ("Vorstellung vor Abschluss", "booked"), ("Nachsorge", "booked"), ("Physik-Check", "fulfilled"),
    ]
    return [
        {
            "resourceType": "Appointment",
            "id": f"SYN-{i:03d}",
            "status": status,
            "start": dt.datetime.combine(tag, dt.time(7 + i)).isoformat() + "+01:00",
            "serviceType": [{"text": aktivitaet}],
            "participant": [{"actor": {"reference": f"Patient/SYN-{100 + i}"}}],
        }
        for i, (aktivitaet, status) in enumerate(muster, start=1)
    ]


def aktivitaet(termin: dict) -> str:
    for eintrag in termin.get("serviceType", []):
        name = eintrag.get("text") or next((c.get("display") for c in eintrag.get("coding", []) if c.get("display")), "")
        if name:
            return name
    return termin.get("description") or "(ohne Aktivitaet)"


def auftrag_fuer(termin: dict) -> str | None:
    for teil, status, auftrag in REGELN:
        if teil.lower() in aktivitaet(termin).lower() and termin.get("status") == status:
            return auftrag
    return None


parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
parser.add_argument("--live", action="store_true", help="heutige Termine aus ARIA lesen (nur Summen ausgeben)")
parser.add_argument("--tag", default=dt.date.today().isoformat(), help="Datum JJJJ-MM-TT")
parser.add_argument("--env-file")
args = parser.parse_args()
tag = dt.date.fromisoformat(args.tag)

if args.live:
    from ariafhir import FhirClient, load_config

    client = FhirClient(load_config(args.env_file), "system/Appointment.rs")
    suche = [("date", f"ge{tag}"), ("date", f"lt{tag + dt.timedelta(days=1)}"), ("_count", "100")]
    termine = list(client.search("Appointment", suche))
    quelle = "ARIA FHIR"
else:
    termine = synthetische_termine(tag)
    quelle = "synthetisch"

# FHIR-Status "entered-in-error" = fehlerhaft erfasst; diese Eintraege nicht mitzaehlen.
# Stornierte ("cancelled") und nicht wahrgenommene ("noshow") Termine bleiben in der Zaehlung sichtbar;
# die Regeln reagieren ohnehin nur auf "booked" (geplant) und "fulfilled" (erledigt).
ignoriert = sum(1 for t in termine if t.get("status") == "entered-in-error")
termine = [t for t in termine if t.get("status") != "entered-in-error"]
print(f"{len(termine)} Termine am {tag} ({quelle}), {ignoriert} 'entered-in-error' ignoriert\n")
if args.live:
    # Echte Termine: nur Summen je Status. Aktivitaetsnamen der Abteilung koennen Personennamen
    # enthalten und erscheinen deshalb nicht in der Ausgabe.
    print(f"{'Status':<18}Anzahl")
    for status, anzahl in sorted(Counter(t.get("status") for t in termine).items()):
        print(f"{status:<18}{anzahl}")
else:
    print(f"{'Aktivitaet':<42}{'Status':<18}Anzahl")
    for (name, status), anzahl in sorted(Counter((aktivitaet(t), t.get("status")) for t in termine).items()):
        print(f"{name[:40]:<42}{status:<18}{anzahl}")

auftraege = [(t, a) for t in termine if (a := auftrag_fuer(t))]
print(f"\n{len(auftraege)} vorgeschlagene Auftraege (Trockenlauf, nichts wird gestartet)")
if args.live:  # echte Termine: keine Kennungen ausgeben, nur zaehlen
    for auftrag, anzahl in Counter(a for _, a in auftraege).items():
        print(f"  {anzahl:>3} x {auftrag}")
else:
    for termin, auftrag in auftraege:
        patient = termin["participant"][0]["actor"]["reference"]
        print(f"  {termin['start'][11:16]}  {patient:<16}{aktivitaet(termin):<27}-> {auftrag}")
