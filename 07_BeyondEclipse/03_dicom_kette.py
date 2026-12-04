"""Demo 3 - DICOM ohne Klinik: senden, empfangen, Verknuepfung pruefen.

Alles laeuft auf diesem Rechner (127.0.0.1) mit erfundenen Objekten:
  1. Synthetischen Satz erzeugen: 3 CT-Schichten, RTSTRUCT, RTPLAN, RTDOSE
  2. Eigenen Empfaenger starten (Storage SCP) und Verbindung pruefen (C-ECHO)
  3. Objekte senden (C-STORE)
  4. Im Empfangsordner pruefen: Gehoeren die Objekte zusammen?

    python 03_dicom_kette.py
    python 03_dicom_kette.py --fehler     # RTSTRUCT zeigt auf eine fremde CT-Serie
"""
import argparse
import tempfile
from pathlib import Path

import numpy as np
from pydicom import dcmread
from pydicom.dataset import Dataset, FileMetaDataset
from pydicom.uid import ExplicitVRLittleEndian, generate_uid
from pynetdicom import AE, evt
from pynetdicom.sop_class import (CTImageStorage, RTDoseStorage, RTPlanStorage,
                                  RTStructureSetStorage, Verification)

AET_SENDER, AET_EMPFAENGER, PORT = "SUMMIT_SCU", "SUMMIT_SCP", 11112


def neu(sop_class, modality, study, series, frame) -> Dataset:
    ds = Dataset()
    ds.file_meta = FileMetaDataset()
    ds.file_meta.TransferSyntaxUID = ExplicitVRLittleEndian
    ds.file_meta.MediaStorageSOPClassUID = ds.SOPClassUID = sop_class
    ds.file_meta.MediaStorageSOPInstanceUID = ds.SOPInstanceUID = generate_uid()
    ds.PatientName, ds.PatientID = "SYNTHETISCH^Summit", "SYN-0001"
    ds.Modality, ds.StudyInstanceUID, ds.SeriesInstanceUID, ds.FrameOfReferenceUID = modality, study, series, frame
    return ds


def referenz(sop_class, sop_instance) -> Dataset:
    ref = Dataset()
    ref.ReferencedSOPClassUID, ref.ReferencedSOPInstanceUID = sop_class, sop_instance
    return ref


def synthetischer_satz(fehler: bool) -> list[Dataset]:
    study, frame, ct_serie = generate_uid(), generate_uid(), generate_uid()
    cts = []
    for z in range(3):
        ct = neu(CTImageStorage, "CT", study, ct_serie, frame)
        ct.Rows = ct.Columns = 8
        ct.BitsAllocated, ct.BitsStored, ct.HighBit, ct.PixelRepresentation = 16, 16, 15, 0
        ct.SamplesPerPixel, ct.PhotometricInterpretation = 1, "MONOCHROME2"
        ct.ImagePositionPatient = [0, 0, 2.5 * z]
        ct.PixelData = np.full((8, 8), 1000 + z, dtype=np.uint16).tobytes()
        cts.append(ct)

    rs = neu(RTStructureSetStorage, "RTSTRUCT", study, generate_uid(), frame)
    del rs.FrameOfReferenceUID  # wie im echten Export: RTSTRUCT nennt die FoR nur in der Verweissequenz
    rs.StructureSetLabel = "SUMMIT"
    serie = Dataset()  # RTSTRUCT -> CT-Serie
    serie.SeriesInstanceUID = generate_uid() if fehler else ct_serie
    studie = Dataset()
    studie.ReferencedSOPClassUID, studie.ReferencedSOPInstanceUID = "1.2.840.10008.3.1.2.3.1", study
    studie.RTReferencedSeriesSequence = [serie]
    bezug = Dataset()
    bezug.FrameOfReferenceUID, bezug.RTReferencedStudySequence = frame, [studie]
    rs.ReferencedFrameOfReferenceSequence = [bezug]

    rp = neu(RTPlanStorage, "RTPLAN", study, generate_uid(), frame)
    rp.RTPlanLabel = "SUMMIT"
    rp.ReferencedStructureSetSequence = [referenz(RTStructureSetStorage, rs.SOPInstanceUID)]  # RTPLAN -> RTSTRUCT

    rd = neu(RTDoseStorage, "RTDOSE", study, generate_uid(), frame)
    rd.DoseSummationType = "PLAN"
    rd.ReferencedRTPlanSequence = [referenz(RTPlanStorage, rp.SOPInstanceUID)]  # RTDOSE -> RTPLAN
    return cts + [rs, rp, rd]


def kette_pruefen(ordner: Path) -> bool:
    objekte = [dcmread(f) for f in ordner.glob("*.dcm")]
    nach_typ = lambda m: [o for o in objekte if o.Modality == m]
    ct_serien = {o.SeriesInstanceUID for o in nach_typ("CT")}
    rs, rp, rd = nach_typ("RTSTRUCT")[0], nach_typ("RTPLAN")[0], nach_typ("RTDOSE")[0]
    rs_serie = (rs.ReferencedFrameOfReferenceSequence[0].RTReferencedStudySequence[0]
                .RTReferencedSeriesSequence[0].SeriesInstanceUID)
    # Frame of Reference: CT und RTDOSE tragen sie direkt, das RTSTRUCT in seiner Verweissequenz,
    # das RTPLAN nur optional - fehlende Angaben werden nicht mitverglichen.
    fors = {rs.ReferencedFrameOfReferenceSequence[0].FrameOfReferenceUID}
    fors |= {o.FrameOfReferenceUID for o in objekte if o.Modality != "RTSTRUCT" and "FrameOfReferenceUID" in o}
    pruefungen = [
        ("RTDOSE   -> RTPLAN   (SOP Instance UID)", rd.ReferencedRTPlanSequence[0].ReferencedSOPInstanceUID == rp.SOPInstanceUID),
        ("RTPLAN   -> RTSTRUCT (SOP Instance UID)", rp.ReferencedStructureSetSequence[0].ReferencedSOPInstanceUID == rs.SOPInstanceUID),
        ("RTSTRUCT -> CT       (Series Instance UID)", rs_serie in ct_serien),
        ("dieselbe Frame of Reference UID", len(fors) == 1),
    ]
    for text, ok in pruefungen:
        print(f"  {'OK   ' if ok else 'FEHLT'}  {text}")
    return all(ok for _, ok in pruefungen)


parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
parser.add_argument("--fehler", action="store_true", help="eine Referenz absichtlich brechen")
args = parser.parse_args()
satz = synthetischer_satz(args.fehler)
klassen = sorted({ds.SOPClassUID for ds in satz})

with tempfile.TemporaryDirectory(prefix="summit_dicom_") as tmp:
    eingang = Path(tmp)

    def empfangen(event):  # wird fuer jedes ankommende Objekt aufgerufen
        ds = event.dataset
        ds.file_meta = event.file_meta
        ds.save_as(eingang / (ds.SOPInstanceUID + ".dcm"), write_like_original=False)
        return 0x0000  # Erfolg

    scp = AE(ae_title=AET_EMPFAENGER)
    scp.add_supported_context(Verification)
    for klasse in klassen:
        scp.add_supported_context(klasse, ExplicitVRLittleEndian)
    server = scp.start_server(("127.0.0.1", PORT), block=False, evt_handlers=[(evt.EVT_C_STORE, empfangen)])
    print(f"Empfaenger {AET_EMPFAENGER} lauscht auf 127.0.0.1:{PORT}")

    scu = AE(ae_title=AET_SENDER)
    scu.add_requested_context(Verification)
    for klasse in klassen:
        scu.add_requested_context(klasse, ExplicitVRLittleEndian)
    verbindung = scu.associate("127.0.0.1", PORT, ae_title=AET_EMPFAENGER)
    if not verbindung.is_established:
        raise SystemExit("Keine Association - AE-Title, Port oder Presentation Context pruefen.")
    print(f"C-ECHO  Status 0x{verbindung.send_c_echo().Status:04X}")
    for ds in satz:
        status = verbindung.send_c_store(ds).Status
        print(f"C-STORE {ds.Modality:<9}Status 0x{status:04X}")
    verbindung.release()
    server.shutdown()

    angekommen = len(list(eingang.glob("*.dcm")))
    print(f"\n{angekommen} von {len(satz)} Objekten empfangen - Verknuepfung pruefen:")
    ok = angekommen == len(satz) and kette_pruefen(eingang)
    print("\nErgebnis:", "Satz ist vollstaendig verknuepft." if ok else "Satz NICHT verwenden - Referenz gebrochen.")
raise SystemExit(0 if ok else 1)  # Exit-Code 1 = Satz unvollstaendig oder Verweis gebrochen
