# Legacy: older small ESAPI examples

These are small ESAPI scripts that used to live in their own repositories. They were written mostly for Eclipse 15.x and 16.x. The [Leipzig Workshop 2026](../Leipzig-Workshop-2026/README.md) package and the [Extra Helpers](../Extra-Helpers/README.md) show many of the same ideas in a cleaner way, so the old repositories are now archived and their source lives here.

| Folder | What it does | Type | Former repository |
|---|---|---|---|
| [ESAPI_Beam-Namer](ESAPI_Beam-Namer/README.md) | Renames beam/field IDs with a naming scheme of your choice | binary plug-in | [Kiragroh/ESAPI_Beam-Namer](https://github.com/Kiragroh/ESAPI_Beam-Namer) |
| [ESAPI_Contour-AsymmetricMargins](ESAPI_Contour-AsymmetricMargins/README.md) | Creates structures with asymmetric or symmetric margins | binary plug-in | [Kiragroh/ESAPI_Contour-AsymmetricMargins](https://github.com/Kiragroh/ESAPI_Contour-AsymmetricMargins) |
| [ESAPI_ContourDoseHoles](ESAPI_ContourDoseHoles/README.md) | Contours dose holes (cold spots) in plans and plan sums, with a simple GUI | binary plug-in | [Kiragroh/ESAPI_ContourDoseHoles](https://github.com/Kiragroh/ESAPI_ContourDoseHoles) |
| [ESAPI_CreateLowerHuThreshold-Structure](ESAPI_CreateLowerHuThreshold-Structure/README.md) | Structure from an HU threshold via `CreateAndSearchBody` on a copied structure set (original of [HuThresholdStructure](../Extra-Helpers/HuThresholdStructure.cs)) | binary plug-in | [Kiragroh/ESAPI_CreateLowerHuThreshold-Structure](https://github.com/Kiragroh/ESAPI_CreateLowerHuThreshold-Structure) |
| [ESAPI_DataMiner_PortalDosimetry](ESAPI_DataMiner_PortalDosimetry/README.md) | Mines analysed Portal Dosimetry fields for custom evaluations | standalone console app | [Kiragroh/ESAPI_DataMiner_PortalDosimetry](https://github.com/Kiragroh/ESAPI_DataMiner_PortalDosimetry) |
| [ESAPI_MoveStructures](ESAPI_MoveStructures/README.md) | Copies a structure and moves it in x, y and z, with a minimal input dialog | single-file plug-in | [Kiragroh/ESAPI_MoveStructures](https://github.com/Kiragroh/ESAPI_MoveStructures) |
| [ESAPI_SRS-MultiMets-localMetrics](ESAPI_SRS-MultiMets-localMetrics/README.md) | Local plan quality metrics (CI, GI, local V12) for SRS plans with multiple lesions | single-file plug-in | [Kiragroh/ESAPI_SRS-MultiMets-localMetrics](https://github.com/Kiragroh/ESAPI_SRS-MultiMets-localMetrics) |
| [ESAPI_SimpleGUI_ContourUnions](ESAPI_SimpleGUI_ContourUnions/README.md) | Creates unions of target structures with a simple WPF GUI (needs [ESAPI_ClassLibraryAddons](https://github.com/Kiragroh/ESAPI_ClassLibraryAddons)) | binary plug-in | [Kiragroh/ESAPI_SimpleGUI_ContourUnions](https://github.com/Kiragroh/ESAPI_SimpleGUI_ContourUnions) |
| [ESAPI_SingleFilePlugins](ESAPI_SingleFilePlugins/README.md) | A handful of single-file plug-ins: DVH export, DVH lookups, structure volumes, plan indices, jaw tracking | single-file plug-ins | [Kiragroh/ESAPI_SingleFilePlugins](https://github.com/Kiragroh/ESAPI_SingleFilePlugins) |

General build and safety notes for all of them: [ESAPI_GENERAL_NOTES.md](ESAPI_GENERAL_NOTES.md).

## What changed in the move

- Source only. Compiled files (`.dll`, `.pdb`), `obj`/`debug` folders and build caches were left out. Bring your own `VMS.TPS.Common.Model.API.dll` and `VMS.TPS.Common.Model.Types.dll` from your Eclipse installation.
- The shared `docs/ESAPI_GENERAL_NOTES.md`, which was identical in every repository, is now one file in this folder.
- Screenshots that were linked from the old repositories now load from the copied files. The Beam-Namer naming-scheme screenshot came from a third-party blog post; it is not copied, and the README links to the post instead.
- A personal output path in three commented-out lines was replaced with `C:\Temp\Script-Output`.
- The code is otherwise unchanged. It has not been rebuilt or retested for this collection.

The full history of each script stays in its archived repository.

## Licenses

The scripts by Maximilian Grohmann are covered by the [MIT license](../LICENSE) of this repository. Some files contain third-party code with its own permissive license, which still applies: `ESAPI_SingleFilePlugins/DvhLookups_*.cs` (based on a Varian example, MIT) and `ESAPI_SimpleGUI_ContourUnions/FlexibleMessageBox.cs` (Jörg Reichert). The GUI layout of ContourUnions is based on [mtparagon5/ESAPI-Projects](https://github.com/mtparagon5/ESAPI-Projects).

Demo code, not clinically released. Read the code before you run it, and test only on a non-clinical system.
