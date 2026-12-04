# 03_StructureBuilder – Stage 3: Contour

**What the demo shows:** From a chosen target volume, the script creates helper and optimization structures (ring, target inside the skin, normal tissue, organ minus target). It shows a preview first, then creates them for real.

| | |
|---|---|
| Access | **write** (`[assembly: ESAPIScript(IsWriteable = true)]`, `BeginModifications`) |
| File | `StructureBuilder.cs` (single-file plug-in, C# 5, UI kit embedded) |
| Context | open structure set or plan |

## Safety in the demo

- Only **new** structures with the prefix `z` are created. Existing structures are never changed, and existing names are skipped.
- Default: the work happens in a **copy of the structure set** (`StructureSet.Copy()`). The original stays untouched.
- Nothing is saved until the person confirms it after closing the window.

## Three points to watch

1. **The preview only reads, creating writes.** The same list appears twice: "this would be created" and "this was created" (with volume).
2. **Geometry in one line:** `Margin`, `Sub` (subtract) and `And` (intersection) on `SegmentVolume`.
3. **Typical pitfalls show up as a status:** name already taken, missing body contour. **Mixed resolution** (high/normal) is not skipped. It is marked blue as „Auflösung wird angeglichen“ (resolution is being matched) and resolved during creation (see below). (The script shortens names that are too long to 16 characters and numbers duplicates. That is not an error message.)

## Core code

```csharp
patient.BeginModifications();   // from here on the script may change things; the person saves later
StructureSet work = options.WorkInCopy ? source.Copy() : source;

// Same resolution is required: if one input is high resolution, we compute everything in high resolution.
bool high = target.IsHighResolution || other.IsHighResolution;
Structure created = work.AddStructure("CONTROL", item.Id);
if (high && created.CanConvertToHighResolution()) created.ConvertToHighResolution();
created.SegmentVolume = Compute(item, work, target, body, options, s => Segment(work, s, high, temps));

// Compute: four recipes; seg(...) returns each segment in the matching resolution
SegmentVolume t = seg(target);
case Recipe.Ring:             return t.Margin(outer).Sub(t.Margin(options.RingGapMm)).And(seg(body));
case Recipe.TargetInsideBody: return t.And(seg(body).Margin(-options.CropMm));
case Recipe.NormalTissue:     return seg(body).Sub(t.Margin(outer));
default:                      return seg(organ).Sub(t.Margin(options.CropMm));
```

(The script itself uses `delegate(Structure s) { … }` instead of `s => …`, because single-file scripts support only C# 5.)

## Pitfall: mixed resolution – two solutions

Boolean operations (`Margin`, `Sub`, `And`) work only between segments of the **same resolution**. A high-resolution PTV and a normal-resolution organ cannot be combined directly.

**Option A – upsample a helper copy** (this demo does it this way, and so does `06_AutoPlan`): From the normal-resolution structure, the script creates a new helper copy `zTmp…` and converts it with `ConvertToHighResolution()`. It computes with this copy and removes it afterwards. The original structure stays unchanged.

```csharp
Structure temp = work.AddStructure("CONTROL", "zTmp0");
temp.SegmentVolume = organ.SegmentVolume;
temp.ConvertToHighResolution();          // only the copy, never the original
// … compute with temp.SegmentVolume, then work.RemoveStructure(temp)
```

Advantage: one line, fast. Disadvantage: the coarse voxel pattern is only scaled up, so edges can look stair-stepped.

**Option B – redraw the contour points:** An empty structure is made high resolution and filled slice by slice with the polygon points of the source.

```csharp
Structure temp = work.AddStructure("CONTROL", "zTmp0");
temp.ConvertToHighResolution();          // make the empty structure high resolution
for (int z = 0; z < work.Image.ZSize; z++)
    foreach (VVector[] contour in organ.GetContoursOnImagePlane(z))
        temp.AddContourOnImagePlane(contour, z);
```

Advantage: the edges follow the original contour points, not the coarse grid. Disadvantage: more code, a loop over all slices (slower), and structures with **holes** (for example rings) need their inner contours handled separately. Option B is **not** built into this demo. Check it on your own system before you use it.

## What an anonymized demo case must provide

- An image with a structure set that is **not locked**, and write permission for the case.
- A body contour (type `EXTERNAL` or name `BODY`/`External`/…).
- At least one contoured target volume: type `PTV`/`CTV`/`GTV`, or a name that starts that way. You choose which one to use in the window.
- Two or three organs (type `ORGAN`; if no type is maintained, the script offers all remaining structures).
- A plan is not required.
- Nice for the talk: a target volume and an organ in **different** resolutions. Then the "mixed resolution" pitfall shows up live.
