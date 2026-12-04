# Changelog – Scripting Summit Demo Package

## 1.5.0 – ESAPI-Workshops collection (4 December 2026)

- The repository is renamed to ESAPI-Workshops.
- The package moved to `Leipzig-Workshop-2026/`.
- All documentation is translated to English. Code comments and window texts of the workshop demos stay German.
- The three helper scripts moved to `Extra-Helpers/` as English versions.
- The old small ESAPI repositories are gathered under `Legacy/`.
- `beitraege` is renamed `community-contributions`.
- The supplement folders got English names.

## 1.4.0 – Public repository (4 December 2026)

- The package is now public on GitHub, with a license file (MIT), templates for questions, bugs and contributions, and the folder `community-contributions` (then named `beitraege`) for scripts from the community.
- The README of the package is now called `DEMOS.md`. `README.md` is the start page of the repository.
- New: `Supplements/kleine-helfer` (now `Extra-Helpers/`) with three commented scripts: `TischEinfuegen.cs`, `MarkerKreuz.cs`, `AcurosHuStruktur.cs` (now `InsertCouch.cs`, `MarkerCross.cs`, `HuThresholdStructure.cs`). They are based on DosimetryHelper and AcurosStructure by Maximilian Grohmann.
- `SHA256SUMS` and `SHARE-MANIFEST.json` are dropped, because Git proves the state.

## Shipping revision 22 November 2026

- The included FHIR example uses HTTPS and checks the origin of follow-up pages. The error output names only the error status.

- Demo 03b skips structure IDs that are already in use. The bulk deletion was removed.

## 1.3.3 – License notice

- The license file is no longer in the package. The README names the rights holder, the MIT license and the source of the license text.
- The additional examples from the talks are now in the package as the folder `Supplements` (then `Paket_Ergaenzungen`), instead of next to it.
- Source code unchanged from 1.3.2.

## 1.3.2 – File handover and repetition

- Demo 11 assigns outputs to the current request. With a foreign ID, a contradictory exit code or an unreadable result, the data fields stay empty.
- The C# source version 1.0.2 returns the request ID it read when a metric is unknown. The offline test follows this rejection through to the Python reader.
- On a repeated start with the same ID in the same working folder, the existing result is kept.
- Twelve synthetic Python tests check, among other things, the console and JSON output. The workshop skill picks up these examples as well as the write target of the copy option.

## 1.3.1 – Participant materials

- Two entry points with expected output, with Eclipse or with Python.
- Workshop skill with example selection, check levels and a clear proof for rolling back your own objects.
- The check build uses the embedded patient search in the participant package.

## 1.3.0 – Coupling examples (December 2026)

- **11 PythonEsapiTool:** Python calls an ESAPI standalone executable as a tool. File contract as with the runner: `<id>.request.json` with patient, course, plan and DVH metrics (`Dmean`, `D95%`, `D2cc`, `V20Gy` …), `<id>.result.json` with status, exit code and values, without patient ID. Python uses the standard library only; the executable is built with `build.ps1`. Offline test with a stand-in tool.
- **12 SqlInEsapi:** A single-file plug-in also reads from the ARIA database with `SELECT` (status and approval history through the plan UID), in addition to the ESAPI context, and compares with ESAPI. Windows sign-in only, `ApplicationIntent=ReadOnly`, configuration without credentials. Missing rights or connection are reported in plain text.

## 1.1.0 – Intermediate stages and approval demos (December 2026)

- **04b PlanSumDose:** Dose of a plan sum as an evaluation plan, resampled through physical coordinates. Check of the saved state in a fresh session (DVH and point doses). Export of the objects as a dry run. Helper script `SetupPlanSum.cs` for a practice plan sum.
- **05b DicomExport:** UIDs via ESAPI, C-MOVE requests as a dry run, request list without patient identifier. The transfer is not compiled in. Template `dicom-export.example.ini`.
- **08a PreApproval / 08b AfterApproval:** Approval extension `PrePromote` (checks with fixed codes, check report) and `PostPromote` (cascade as a dry run). 08b with `approved_plans.sql` as a watcher alternative.
- **UI kit:** reused elements are detached from their old parent element on rebuild (`Ui.Detach`). Leading table columns wrap from 360 px. The self-test findings name the method names on errors.

## 1.0.0 – Workshop version (December 2026)

First shared version. Demo code, not a clinical release.

- **UI kit** `_shared/SummitUi.cs` (kit version 1.0): window, cards, tables with traffic light, step list, self-test findings, JSON export of the window content. Buttons stay readable even when greyed out.
- **01 HelloPlan:** Read plan and beams, `DoseValue` always with unit.
- **02 PlanCheck:** ten small checks as a traffic-light list, DVH metrics. If no target is set in the plan, a name-based logic picks one instead (without helper structures, higher dose in the name first) and shows this in yellow.
- **03 StructureBuilder:** Ring, optimization and subtraction structures in a copy of the structure set. Preview before writing. Structures with different resolution are matched through high-resolution helper copies instead of being skipped.
- **03b HotColdSpots:** Isodose → structure. Cold spots (holes, with edge distance) and hot spots inside and outside the target. Optional optimization objectives. Preview from the DVH. 3D view. Cancel, reset and „Angelegte entfernen“ (Remove created).
- **04 PlanPrep:** Course, plan, prescription, static beams or two arcs. Machine and energy from the reference plan.
- **05 DataMiner:** The same file as a plug-in (one patient) and as a standalone program (list), CSV with pseudonym. Traceable executable build through `build.ps1`.
- **06 AutoPlan** (if included): from structure set to evaluated VMAT plan through a JSON protocol. Example model (aggregated, not clinically tested) and training script.
- **07 BeyondEclipse** (if included): ARIA FHIR read-only and a DICOM chain on `127.0.0.1`, with invented data as the default.
- **Skill** `skill/esapi-workshop/` for AI assistants.
