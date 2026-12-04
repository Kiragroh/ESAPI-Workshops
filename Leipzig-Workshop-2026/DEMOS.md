# Scripting Summit – ESAPI Demos to Take Home

Demo scripts from the Eclipse Scripting API workshop "Automation and Innovation in Radiotherapy" („Automatisierung und Innovation in der Strahlentherapie“, December 2026). They range from very simple to demanding, all look the same, and are meant for reading, trying out and building on.

> **Demo code, not a clinical release.** Limits are example values. A run without errors proves neither the anatomy nor the dose quality. Try writing scripts only on a test or research system with a test patient from your own clinic, and handle them under your own release process.

## The First Try

**With Eclipse:** Open a released test plan that has beams. Under *Tools → Scripts*, choose the file `01_HelloPlan/HelloPlan.cs`. Compare the plan and beam list in the window with the open plan. [Guide to HelloPlan](01_HelloPlan/README.md).

**With Python 3 only:** Clone or download the repository, open a console in the folder `Leipzig-Workshop-2026` and run the synthetic tests. They check the exchange of request and result with a stand-in program.

```text
python -B -m unittest discover -s 11_PythonEsapiTool/_test -v
```

The output ends with `OK` after twelve tests. One of them deliberately returns a foreign request ID. The console and JSON output then contain an error message and no plan values. For the later run with ESAPI, the prerequisites in the [Python coupling](11_PythonEsapiTool/README.md) apply. For the read-only SQL supplement, continue with [Demo 12](12_SqlInEsapi/README.md). Runner Light (09) and Portal Dosimetry (10) are covered in the workshop slides and are not part of the source package.

## What You Need

- Eclipse with ESAPI **18.0** (other versions: check the references and individual calls).
- For the single-file scripts, nothing else: start the `.cs` file in Eclipse via *Tools → Scripts*.
- For the check build: Windows with .NET Framework 4.8 (`csc.exe` is included) and the two ESAPI libraries `VMS.TPS.Common.Model.API.dll` and `VMS.TPS.Common.Model.Types.dll` from your Eclipse installation.
- For writing scripts (03, 03b, 04, 04b): the script release process usual in your clinic.
- For 11: Python 3 (standard library only), and the `build.ps1` build for the standalone executable. For 12: read rights of your Windows account on the ARIA database (a decision for your IT department).
- 08a/08b run as plug-in windows for demonstration. As a real approval extension in the approval wizard, they need signing, deployment and registration under your own process (see the 08a README).

## Order

Read first, then check, then write:

| Stage | Folder | Access | What it covers |
|---|---|---|---|
| 1 Read | `01_HelloPlan` | read-only | `ScriptContext`, plan, beams, `DoseValue` with unit |
| 2 Check | `02_PlanCheck` | read-only | DVH queries, one rule = one small method, traffic light |
| 3 Contour | `03_StructureBuilder` | **writing** | `BeginModifications`, `SegmentVolume` (Margin/Sub/And), preview before the change, mixed resolution |
| 3b Cold spots and hot spots | `03b_HotColdSpots` | **writing** | Isodose → structure, cold spots (holes) and hot spots as structures, optional optimization objectives, 3D view |
| 4 Prepare | `04_PlanPrep` | **writing** | Course, plan, prescription, beams; take over the machine from a reference plan |
| 4b Plan sum dose | `04b_PlanSumDose` | **writing** | Dose of a plan sum as an evaluation plan: `CopyEvaluationDose` + `SetVoxels`, transfer through physical coordinates, check after saving, export as a dry run |
| 5 Evaluate | `05_DataMiner` | read-only | Plug-in versus standalone in one file, many patients, CSV with pseudonym |
| 5b Export | `05b_DicomExport` | read-only | UIDs via ESAPI, C-MOVE requests to the DICOM DB Daemon as a dry run; transfer not built in |
| 8a Before approval | `08a_PreApproval` | read-only | Approval extension `PrePromote`: plan parameter checks with fixed codes plus a check report |
| 8b After approval | `08b_AfterApproval` | read-only | Approval extension `PostPromote`: cascade after approval as a dry run with idempotent keys |
| 11 Coupling: Python | `11_PythonEsapiTool` | read-only | Python uses an ESAPI standalone executable as a tool: request file in, result file out (status, exit code, DVH metrics); Python uses the standard library only, you build the executable yourself |
| 12 Coupling: SQL | `12_SqlInEsapi` | read-only | The plug-in also queries the ARIA database with `SELECT` through the plan UID (status, approval history); Windows sign-in only, configuration with placeholders |

Each stage has its own README with learning goals, core code, and what a test case must provide.

## Structure of Each Demo

```text
Script.Execute      Entry point that Eclipse calls: check context, read, show window
<core class>        everything with ESAPI – returns simple data (text, numbers, traffic lights)
<…View>             builds the window from this data (WPF through the UI kit, no ESAPI)
SelfTest.Execute    the same core logic without a window, findings as a text file
// <SummitUi-Embed> embedded UI kit (do not edit, source _shared\SummitUi.cs)
```

The separation is itself a lesson: the logic can be tested without a click, and the window can be replaced.

## Starting

- **In Eclipse:** Open a test case, go to *Tools → Scripts*, and choose the `.cs` file of the stage. This start path applies to the single-file plug-ins. For Python or a standalone program, follow the README of the respective folder.
- **Without a window (self-test):** The plug-in demos designed for this have a class `VMS.TPS.SelfTest`. If you can start scripts automatically with a different entry class, you get a findings text file under `%LOCALAPPDATA%\ScriptingSummit\selftest`, without a patient identifier. For writing demos, the self-test needs a copy without the write flag; `_shared\Sync-SummitUi.ps1` creates it under `_build\readonly`.

## Build and Check

```powershell
powershell -NoProfile -File _shared\Build-Summit.ps1 -EsapiFolder "<folder with VMS.TPS.Common.Model.API.dll>"
```

This embeds the UI kit and, by default, compiles 01, 02, 03/03b, 04/04b, 05/05b, 08a/08b as well as helper and read-only test sources **for checking only**, as libraries, using C# 5 like the single-file compiler in Eclipse. Without `-EsapiFolder`, the script searches in `..\_Assets` and in the usual Eclipse 18 installation. The standalone executable of 05 is built separately with `05_DataMiner\build.ps1`, with program identity and manifest. More in [BUILD.md](BUILD.md).

## UI Language

All windows look the same: blue surface, cards with a dark header band, traffic lights always with text, exactly one violet main action. Building blocks and colors: [_shared/UI_CONTRACT.md](_shared/UI_CONTRACT.md).

## Stage 6: AutoPlan (writing)

`06_AutoPlan` leads from a structure set to an evaluated VMAT plan: assign roles, helper structures, plan and beams, optimization objectives, optimization and dose, evaluation against planning goals. It is controlled through a protocol as a JSON file. Before the first run, enter your machine ID in the protocols instead of `MEIN_HALCYON` and enter the names of your calculation models. The included knowledge-based example model comes from plans of one clinic, contains only aggregated frequencies and is not clinically tested; with `kbp\train_kbp.py` you train your own. Details in `06_AutoPlan/README.md`.

## Stage 7: Beyond Eclipse (Python, read-only)

`07_BeyondEclipse` shows ways outside ESAPI: ARIA FHIR queries (read-only) and a DICOM chain over `127.0.0.1` with invented objects. The default is invented data. For real queries you need your own ARIA API client from your clinic. Credentials belong in a protected `.env` outside the package; template `config.example.env`. Details in `07_BeyondEclipse/README.md`.

## For AI Assistants

Under `skill/esapi-workshop/` there is a skill for Claude, Codex and other assistants: ESAPI 18 basics, the three build forms, safe writing, structure as in these demos, testing. Copy it into the skill folder of your assistant (for example `~/.claude/skills/` or `~/.agents/skills/`).

## Supplements

The folder `Supplements` holds the additional examples from the talks: `00_ParameterView`, `dicom-serial-parallel`, `esapi-online-help`, `pd-and-esapi` and `rapidarc-qa`. Each folder has its own README. After the workshop, three small helper scripts were added: insert a couch, laser marks of a marker, and an HU-threshold structure for Acuros. They now live in [Extra-Helpers](../Extra-Helpers/README.md) at the repository root, as `InsertCouch.cs`, `MarkerCross.cs` and `HuThresholdStructure.cs`.

## License

The example scripts are under the MIT license (© 2026 Maximilian Grohmann), see [LICENSE](../LICENSE).
