# Leipzig Workshop 2026 – ESAPI example package

Example scripts from the Eclipse Scripting API workshop *Automation and Innovation in Radiotherapy* („Automatisierung und Innovation in der Strahlentherapie“), held in Leipzig on 1 and 2 December 2026. The package leads in small steps from reading a plan to coupling ESAPI with Python and SQL. All demos share one structure and one window style, so you can read them side by side and reuse the parts.

> **Demo code, not clinically released.** Limits are example values. Try write-enabled scripts only on a test or research system with a test patient of your own clinic, and treat them under your clinic's release process.

## What is in the package

### The demo ladder

Read first, then check, then write, then couple with other systems.

| Stage | Folder | Access | What it shows |
|---|---|---|---|
| 1 | [01_HelloPlan](01_HelloPlan/README.md) | read-only | `ScriptContext`, plan, beams, `DoseValue` with unit |
| 2 | [02_PlanCheck](02_PlanCheck/README.md) | read-only | DVH queries, one rule per method, traffic-light list |
| 3 | [03_StructureBuilder](03_StructureBuilder/README.md) | writes | Rings, optimization and subtraction structures, preview before the change |
| 3b | [03b_HotColdSpots](03b_HotColdSpots/README.md) | writes | Isodose to structure, cold and hot spots, optional optimization objectives, 3D view |
| 4 | [04_PlanPrep](04_PlanPrep/README.md) | writes | Course, plan, prescription and beams from a reference plan |
| 4b | [04b_PlanSumDose](04b_PlanSumDose/README.md) | writes | Dose of a plan sum as an evaluation plan |
| 5 | [05_DataMiner](05_DataMiner/README.md) | read-only | One file as plug-in and as standalone executable, CSV with pseudonyms |
| 5b | [05b_DicomExport](05b_DicomExport/README.md) | read-only | DICOM UIDs via ESAPI, C-MOVE requests as a dry run |
| 6 | [06_AutoPlan](06_AutoPlan/README.md) | writes | From structure set to an evaluated VMAT plan, driven by a JSON protocol |
| 7 | [07_BeyondEclipse](07_BeyondEclipse/README.md) | read-only | ARIA FHIR and a local DICOM chain with Python, invented data by default |
| 8a | [08a_PreApproval](08a_PreApproval/README.md) | read-only | Approval extension `PrePromote`: checks before approval |
| 8b | [08b_AfterApproval](08b_AfterApproval/README.md) | read-only | Approval extension `PostPromote`: follow-up steps after approval, as a dry run |
| 11 | [11_PythonEsapiTool](11_PythonEsapiTool/README.md) | read-only | Python calls an ESAPI standalone executable through request and result files |
| 12 | [12_SqlInEsapi](12_SqlInEsapi/README.md) | read-only | A plug-in that also reads the ARIA database with `SELECT` |

Stages 9 (Runner Light) and 10 (Portal Dosimetry) were shown on slides only. Their source is not part of the package; see the related repositories below.

### Supplements and helpers

| Folder | Content |
|---|---|
| [Supplements](Supplements/README.md) | Extra examples from the talks: parameter view of a test patient, DICOM retrieval serial vs. parallel, ESAPI online help as Markdown, Portal Dosimetry together with ESAPI, RapidArc QA with pylinac |
| [Extra-Helpers](../Extra-Helpers/README.md) | Added after the workshop: insert a couch, laser marks of a marker as a structure, HU-threshold structure for Acuros |
| [_shared](_shared/UI_CONTRACT.md) | The shared UI kit (`SummitUi.cs`) and build scripts |
| [skill/esapi-workshop](skill/esapi-workshop/SKILL.md) | Instructions for AI coding assistants that work with these examples |

### Reference documents

- [DEMOS.md](DEMOS.md): first steps, requirements, the structure of each demo, build and self-test.
- [BUILD.md](BUILD.md): how ESAPI code runs (single-file plug-in, binary plug-in, standalone executable) and how to build it, for beginners.
- [CHANGELOG.md](CHANGELOG.md): versions of the package.

## Quick start

- **With Eclipse:** open a test plan with beams, go to *Tools > Scripts* and choose `01_HelloPlan/HelloPlan.cs`.
- **With Python only:** in this folder run `python -B -m unittest discover -s 11_PythonEsapiTool/_test -v`. Twelve synthetic tests should end with `OK`.

You need Eclipse with ESAPI 18.0 (other versions: check the references). For the check build you also need .NET Framework 4.8 and the two ESAPI DLLs from your own Eclipse installation; they are not part of this repository.

## Language of the scripts

The documentation is in English. The window texts, console messages and code comments of the workshop demos are in German, as they were shown in Leipzig. The READMEs give an English translation where they quote a window text. The [Extra Helpers](../Extra-Helpers/README.md) are fully in English.

## How the demos were checked

The C# demos are built as a check with C# 5 against ESAPI 18.0, the language level of the Eclipse single-file compiler (`_shared/Build-Summit.ps1`, see [DEMOS.md](DEMOS.md)). The plug-in demos have a read-only `SelfTest` class for runs without a window. A build or a self-test is not a check of the window by eye, and not a clinical test.

## Related repositories

- [ESAPI-Runner-Hub](https://github.com/Kiragroh/ESAPI-Runner-Hub): start and test scripts outside Eclipse.
- [ESAPI_ThreeViews](https://github.com/Kiragroh/ESAPI_ThreeViews): three slice views with isodoses as an image.

## License

© 2026 Maximilian Grohmann, MIT license, see [LICENSE](../LICENSE). Eclipse, ARIA and Portal Dosimetry are products of Varian, a Siemens Healthineers company. This package was created privately and is not a Varian product.
