# 03b_HotColdSpots – Intermediate stage: cold spots and hot spots as structures

**What the demo shows:** From the calculated dose, a few lines turn small dose holes in the target (cold spots) and hot spots (inside the target and next to it) into structures. Optionally, each one gets an optimization objective, and with little effort you can run one more round of optimization. Stage 6 (AutoPlan) does exactly this automatically over several rounds.

| | |
|---|---|
| Access | **write** – only new structures with the prefix `z` in the plan's structure set; objectives only if the box is ticked |
| File | `HotColdSpots.cs` (single-file plug-in, C# 5, UI kit embedded) |
| Context | plan with calculated dose |
| Stage | deepening of stage 3, no number of its own; the status line reads „Stufe 3b von 7“ (Stage 3b of 7) |

## The idea in four lines

```csharp
Structure iso = set.AddStructure("CONTROL", "zIso0");
iso.ConvertDoseLevelToStructure(plan.Dose, Dose(plan, level * 0.985));   // everything ≥ 98.5 % of the level
cold.SegmentVolume = target.SegmentVolume.Margin(-2).Sub(iso.SegmentVolume); // cold spot = (target − 2 mm) − isodose
hot.SegmentVolume  = target.SegmentVolume.And(hotIso.SegmentVolume);      // hot spot = target ∩ isodose
plan.OptimizationSetup.AddPointObjective(cold, OptimizationObjectiveOperator.Lower, Dose(plan, level), 100, 150);
```

After that, these are the same set operations as in stage 3. The dose is just another "structure".

## Flow in the window

1. **Input:** target (PTV before CTV before GTV, without helper structures), dose level (from the name, for example `PTV_68` → 68 Gy, otherwise the prescription), thresholds in % of the level, minimum size, and the box „Optimierungsziele im geöffneten Plan ergänzen“ (add optimization objectives to the open plan). The box is off by default because it changes the plan.
2. **Preview – from the DVH, writes nothing:** `GetVolumeAtDose` returns the volumes beforehand. Cold spot = target volume − volume above the threshold. Hot spot = volume above the threshold. Outside = body − target.
3. **Create:** `zCold_<Target>`, `zHot_<Target>`, `zHotOut_<Target>`. The isodose helpers `zIso…` and the high-resolution copies `zTmp…` are deleted again immediately. Tiny parts below the minimum size are not created. Mixed resolution is matched as in stage 3.
4. **3D view (right of the input, window in landscape), display only:** The target is translucent light blue, cold spots bright green, hot spots bright magenta, with a legend showing volumes. Dragging with the left mouse button rotates, the mouse wheel zooms, and „Ansicht zurücksetzen“ (reset view) restores the start view. The source is `Structure.MeshGeometry`, as a frozen copy in a WPF `Viewport3D`, without refinement. Because the preview writes nothing, it shows only the target. Cold and hot spots have a mesh only after „anlegen“ (create).
5. **Try other thresholds:** Start with your own fictitious test case whose earlier changes are saved. For a new attempt, close the training case without saving and open it again. The preview reports output IDs that are already taken, and creation skips them.
6. **Continue in Eclipse:** Check the newly created structures and any added objectives before another optimization round.

**Edge distance (as in stage 6):** Cold spots are first searched 2 mm inside the target edge, because the dose may fall off right at the edge. You can set the distance in the window; 0 switches it off. It does not affect hot spots. The preview cannot subtract the edge without writing, because the DVH applies to the whole target. It therefore shows "at most ≈ … cm³". The exact value appears after „anlegen“ (create).

Example values: cold spot below 98.5 % from 2 mm edge distance, hot spot inside the target above 105 %, outside above 102 %, minimum size 0.1 cm³. The objectives: cold spot Lower 100 % ≥ level, hot spot Upper 0 % ≤ threshold × 0.985, priority 150. **Example values, not a clinical recommendation.**

## What the demo case must provide

A plan with calculated dose, a body contour, one target volume (type or name PTV/CTV/GTV), and a structure set that is not locked. For the objectives, a plan with an optimization setup (IMRT/VMAT).
