# Extra Helpers: couch, marker cross, HU threshold structure

Three short, heavily commented single-file plug-ins for Eclipse. They come from tools that have run in Leipzig for years: the couch and the marker cross from the *DosimetryHelper*, the HU structure from *AcurosStructure* (the original is in [Legacy/ESAPI_CreateLowerHuThreshold-Structure](../Legacy/ESAPI_CreateLowerHuThreshold-Structure/README.md)). After the Leipzig Workshop 2026 they were rewritten so that you can read each one in a few minutes.

| File | What it creates | Main ESAPI calls |
|---|---|---|
| [InsertCouch.cs](InsertCouch.cs) | The couch model as couch structures (type SUPPORT). Then it measures the distance between the bottom of the model and the bottom of the couch in the CT. If you enter an expected distance, it shifts the couch to that distance. | `CanAddCouchStructures`, `AddCouchStructures`, `GetVoxels`, `VoxelToDisplayValue`, `GetContoursOnImagePlane`, `AddContourOnImagePlane` |
| [MarkerCross.cs](MarkerCross.cs) | `zMarker3D`: the four skin spots where the laser cross through a marker meets the skin (left, right, front, back) | `AddContourOnImagePlane`, `Margin`, `Or`, `And`, `Sub`, `GetNumberOfSeparateParts` |
| [HuThresholdStructure.cs](HuThresholdStructure.cs) | `zAcuros`: all voxels inside the body from an HU threshold upwards (default 1600 HU), e.g. metal for material assignment in Acuros | `GetDefaultSearchBodyParameters`, `CreateAndSearchBody`, `SetAssignedHU`, `RemoveStructure` |

The pictures are schematic. They use a drawn phantom, not patient images.

Also in this folder, but not an ESAPI script: [AURA-LiveTreatmentLists](AURA-LiveTreatmentLists/README.md) explains how to get the German DIN treatment list right after the last treatment of the day, and how to fetch several report PDFs in parallel with PowerShell.

### InsertCouch

![InsertCouch: couch model above the CT couch, gap measured in one voxel column](images/insert-couch.png)

### MarkerCross

![MarkerCross: laser lines through the marker, four spots on a thin ring outside the body](images/marker-cross.png)

### HuThresholdStructure

![HuThresholdStructure: dense voxels inside the body become zAcuros; the four write steps](images/hu-threshold-structure.png)

## Common layout

All three scripts follow the same steps, so you can read them side by side.

1. **Settings** sit at the top in the class `Settings`: couch model, marker ID, threshold, structure names.
2. **Preview, read only.** The script shows what it found and what it would do. If something is in the way, it stops here.
3. **Question.** Only after *Yes* do `BeginModifications` and the change follow.
4. **Result.** The script names what it created and checks it: the marker cross should have four parts, the HU structure must contain voxels, the couch gap is measured.
5. **Only you save.** No script calls `SaveModifications`.

New structures carry the prefix `z`. Only the couch structures keep the names that Eclipse gives them. If the script shifts the couch, the copies are called `…M`, for example `CouchSurfaceM`.

Each file also has a class `SelfTest`. It runs only the preview, without a window and without writing, and saves the result as a small text file. This lets you check the scripts unattended, for example with the [ESAPI-Runner-Hub](https://github.com/Kiragroh/ESAPI-Runner-Hub).

## How to run

1. Open a patient with a structure set in Eclipse. For the marker cross the structure set needs a marker, i.e. a point of type MARKER or ISOCENTER.
2. Choose the `.cs` file under *Tools > Scripts*.
3. Read the preview, confirm with *Yes*, and check the result in the image.

The scripts write. Eclipse therefore needs the approval for write-enabled scripts that your clinic uses. Each file declares it in its header as `[assembly: ESAPIScript(IsWriteable = true)]`.

## Good to know

- **Couch:** Which couch models exist depends on your Eclipse configuration. The names in the file are examples. If the image is too small for the couch, Eclipse enlarges the image and the script reports it. Measure the expected distance `ExpectedGapMm` once on a case where the couch sits well. It depends on the CT couch and the couch model. With the default 0 the script only measures.
- **Marker cross:** The script only handles images that are not rotated. If the result does not have four parts, it warns you. Common causes are a marker outside the body or an open body contour.
- **HU structure:** ESAPI has no threshold function of its own. The script therefore uses the body search with a high threshold. To do so it removes the body contour briefly and restores it afterwards with the same contour, ID and HU assignment. Technically that is a new structure. Check the body contour before saving, especially its colour and its links in the plan. Your physics team decides which threshold and which material are right for Acuros.
- **HU structure, compared with the original:** The original *AcurosStructure* ran the body search on a *copy* of the structure set. That leaves the body untouched, but it also leaves an extra image behind, because ESAPI cannot delete images (the original renames it "IgnoreOrDelete"). It also always assigned 1600 HU. This version works in the open structure set instead, and assigns an HU value only if you set `AssignHU`.

## Status

As of 4 December 2026:

- The files were compiled with C# 5 against ESAPI 18.0, without errors or warnings.
- The read-only preview (`SelfTest`, run from a copy without the write flag) ran through the ESAPI-Runner-Hub under Eclipse 18 on the Varian test patient, on one head-and-neck case and one prostate case. All six runs ended with exit code 0. The German workshop versions gave the same results.

| Script | Result of the preview |
|---|---|
| InsertCouch | Both cases already have a Halcyon couch. The preview detects it and stops. The message from Eclipse is shown. |
| HuThresholdStructure | Head and neck: highest value 8172 HU, 1737 voxels from 1600 HU (about 7.0 cm³). Prostate: highest value 1655 HU, 54 voxels (about 0.19 cm³). The preview takes a few seconds. Because the copy has no write flag, it correctly reports that Eclipse would not allow the change. |
| MarkerCross | Neither case has a marker. The preview reports this correctly. The path with a marker has not been run natively. |

**Not tested:** the writing itself, i.e. inserting and shifting the couch, creating the cross, and the body search with restore. That needs a person at the screen.

Demo code, not clinically released. © 2026 Maximilian Grohmann, MIT license.
