# Writing scripts safely

## The flow

1. **Read and plan (no writes).** Compute what would be created: IDs, recipes, expected volumes. Show it as a preview table with traffic lights and reasons ("exists already – skipped", "ID too long – shortened", "different resolution – aligned").
2. **Human clicks once** ("Create …"). Disable the button while working; one write round per click.
3. `patient.BeginModifications();`
4. **Only new objects**, recognisable prefix (`z…`), preferably in a copy of the structure set (`StructureSet.Copy()` – note it copies the image too, so find the copy later by frame of reference, not by image ID).
5. Use `Can…` checks (`CanAddStructure`, `CanConvertToHighResolution`, `CanRemoveStructure`) before acting.
6. On any exception: remove the half-made object, report the reason, continue or stop – never leave partial objects silently.
7. Re-read what was created (volumes, counts) and show it as the result.
8. **Do not save.** In a plug-in, Eclipse asks after the script ends; in a standalone tool, saving is an explicit, separate step. The human decides.

## Structures: the recipes

```csharp
// ring 3–13 mm around the target, inside the body
ring.SegmentVolume = t.Margin(13).Sub(t.Margin(3)).And(body);
// target cropped 3 mm from the skin
opt.SegmentVolume = t.And(body.Margin(-3));
// organ minus target + 3 mm
crop.SegmentVolume = organ.Sub(t.Margin(3));
```

`SegmentVolume` operations do not change the patient – you can compute them in the preview without writing. Only assigning to a new structure writes.

## Mixed resolution

Boolean and margin operations need both segments at the same resolution. If one input is high-resolution:

- create a temporary helper structure (`zTmp0`), assign the normal-resolution segment, call `ConvertToHighResolution()` on the **helper**, compute with it;
- convert the new result structure to high resolution before assigning;
- never convert an original structure; remove helpers in `finally`;
- avoid converting very large structures (body) – they can be slow or fail. Reformulate instead (e.g. "isodose minus target" instead of "(body minus target) ∩ isodose").

## Dose → structure

```csharp
Structure iso = set.AddStructure("CONTROL", "zIso0");
plan.DoseValuePresentation = DoseValuePresentation.Relative;
iso.ConvertDoseLevelToStructure(plan.Dose, new DoseValue(98.5, DoseValue.DoseUnit.Percent));  // % of prescription
plan.DoseValuePresentation = DoseValuePresentation.Absolute;
cold.SegmentVolume = target.Margin(-2).Sub(iso.SegmentVolume);   // hole, 2 mm away from the target edge
// remove iso afterwards – it was only a helper
```

## IDs

- At most 16 characters; cut and number when two would collide.
- Check existing IDs first; skip with a visible reason instead of overwriting.
- For an explicit undo, track the objects and objectives actually created in this run. Show them before undoing. A shared name prefix cannot establish ownership. If ownership or dependencies are unclear, leave the objects in place.

## Optimization objectives

Adding objectives changes an existing plan. Make it an explicit opt-in checkbox, off by default, labelled "changes the open plan".
