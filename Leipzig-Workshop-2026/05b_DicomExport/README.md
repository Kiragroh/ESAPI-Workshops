# 05b_DicomExport – Intermediate stage 5b: DICOM RT export for a patient list (demo version without transfer)

**What the demo shows:** ESAPI supplies the DICOM UIDs. The transfer happens outside ESAPI. For each patient, the script collects the UIDs of planning CT, RTSTRUCT, RTPLAN and RTDOSE, optionally also of registered images (MR, PET, further CT) with their REG file. From these it plans the C-MOVE jobs to the ARIA DICOM DB Daemon (dry run). You can save the job list as a file. **The transfer itself is deliberately not built into this version.** The window has a greyed-out checkbox „DICOM-Transfer ausführen“ (run DICOM transfer) for it, and the code has `DicomExport.TransferEnabled = false`.

| | |
|---|---|
| Access | ESAPI **read-only** (no `BeginModifications`); the only thing written is the job list, if you save it |
| Files | `DicomExport.cs` (single-file plug-in, C# 5; UI kit and patient search embedded) · `dicom-export.example.ini` (template, placeholders only) |
| Context | plug-in: the open patient · standalone: list from Excel/CSV or via patient search |

Placement: stage 5b of 7, after "Evaluate" (05). Suggestion for the talk: chapter 3 "Data Mining", directly after the DataMiner. 05 shows the step from a single case to a cohort, and 05b shows the way the data leave ARIA.

## What you learn

1. **UIDs via ESAPI, data via DICOM.** ESAPI supplies `Image.Series.UID`, `StructureSet.UID`, `PlanSetup.UID`, `Dose.UID` and `Registration.UID`. A C-MOVE to the DICOM DB Daemon fetches the files themselves: your own AE title sends the request, the daemon sends the objects to the receiver (move destination), and the receiver stores them in the import folder.
2. **The order used by the productive exporters:** First, all UIDs are collected serially via ESAPI and the patient is closed. Only then come the dry run, the confirmation prompt and the transfer. ESAPI never runs in parallel.
3. **Registered images:** A registration links two frames of reference. If one side is the planning CT, the series of the other side belong to it. The REG file **always** comes along, otherwise the images do not line up at the receiver.
4. **A switch that really switches off:** The transfer part (C-MOVE with EvilDICOM, matching by the UID in the file, copying from the import folder) sits in `#if SUMMIT_TRANSFER`. Without that symbol it is not in the program, not even in the plug-in. A plain `if (false)` would leave the network code in the binary.
5. **One file, two routes** (as in 05): As a plug-in, it works with the open patient. As an executable (`SummitDicomExport.Program.Main`), it works through a list, using `PatientSession.Use` for opening, working and closing.

## Flow in the window

1. **Patients:** In the plug-in, it is exactly the open patient. Standalone, there are „Liste laden (Excel/CSV)“ (load list; first sheet, column A, header row is detected) and „Patient suchen“ (search patient; `_shared\PatientSearch.cs`).
2. **What to export?** Planning CT, RTSTRUCT, RTPLAN and RTDOSE can each be deselected. „Nur bestrahlte Pläne“ (irradiated plans only). „Registrierte Bilder“ (registered images) with MR, PET and further CT. The REG files come along automatically.
3. **Target and DICOM connection:** target folder (fresh for each run) and, if available, the settings from `dicom-export.ini`. Without the file, the jobs contain placeholders.
4. **Dry run:** one table per patient (plans, CT, RS, RP, RD, registered images, REG, C-MOVE jobs), the number of jobs and UIDs, and the first jobs as a line without UID, for example `C-MOVE SERIES 0020,000E=<SeriesInstanceUID> → <AEM> (<AET> an <AEC> @ <HOST>:<PORT>)`. ("an" is German for "to"; the line stays German in the script.)
5. **„Auftragsliste speichern …“ (save job list):** a CSV file (semicolon, UTF-8) with pseudonym, kind, level, key, UID, target folder and description for each job. **Patient ID and name do not appear.** The target folder starts with "Patient 1" instead of the ID. The UIDs are included because a transfer needs exactly them, so treat the file like export data.
6. **Transfer:** The checkbox „DICOM-Transfer ausführen“ is greyed out, with the note „In dieser Vorführfassung deaktiviert“ (disabled in this demo version).

## Configuration

Copy `dicom-export.example.ini` to `%LOCALAPPDATA%\ScriptingSummit\dicom-export.ini` and fill it with the values of your own daemon setup. The lookup also uses the environment variable `SUMMIT_DICOM_INI` and the folder next to the program or script. The file contains AET, AEC, AEM, `DICOM_HOST`, `DICOM_PORT`, `IMPORT_ROOT` and `MAX_PARALLEL`. C-MOVE has no passwords. Values never belong in the code. In the demo version, the file only fills the job lines.

## Transfer (not in this version)

The code for it sits in the same file behind `#if SUMMIT_TRANSFER` and is tested offline: a dummy replaces the daemon. The test correctly counted one CT in two plan folders, one object without delivery, one error and one foreign file in the import, and it deleted nothing. You would build it with `/define:SUMMIT_TRANSFER` and a reference to EvilDICOM 2.0.5.5 (Red Ion LLC; MIT license according to the project, check against the project page before passing it on).

Build a version with transfer only after clarifying it with your own IT department. Antivirus tools sometimes flag self-built programs with network access, and a traceable build identity is not always enough. IT decides about signing and release.

## Relation to stage 7c

7c (`07_BeyondEclipse\03_dicom_kette.py`) sends **invented** objects locally by C-STORE to its own receiver and checks the reference chain. 7c explicitly excludes queries to the DICOM DB Daemon (C-FIND/C-MOVE). 05b is exactly that part: real UIDs via ESAPI and planned C-MOVE jobs. There is no shared code and no overlap in the slides. A cross-reference is worthwhile: the reference chain that 7c checks (RTDOSE → RTPLAN → RTSTRUCT → CT, shared FoR) is exactly what 05b would export.

## Limits

- No RTIMAGE, no special CBCT route, no plan subselection in the window (all plans or only irradiated plans).
- "Further CT" also includes CBCT if they are registered to the planning CT. There can be many, so the option is off by default.
- The UID reader is deliberately small (meta header and elements up to 0020,000E). It does not replace a DICOM parser.
