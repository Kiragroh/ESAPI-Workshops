# AutoPlan – from structure set to evaluated VMAT plan

Demo from the Eclipse Scripting API workshop (1–2 December 2026). For licence information, see the README in the package root. This is demo code, **not cleared for clinical use**: the script has not been used clinically, and all limits and goals in the protocols are example values.

## Purpose

A single-file plug-in for Eclipse (ESAPI 18, C# 5) shows how to build and evaluate a plan automatically from an existing structure set:

- Case knowledge is not in the code. It is in a **protocol** (JSON in the `protocols` folder).
- A small **knowledge-based model without RapidPlan** (folder `kbp`) predicts DVHs of the organs at risk and can derive optimization objectives from them.
- The result is a **scorecard**: DVH metrics against the plan goals of the protocol, shown as traffic lights.

## Files

| File | Content |
|---|---|
| `AutoPlan.cs` | The plug-in. UI kit embedded, no dependencies other than ESAPI |
| `protocols\01_…json`, `protocols\02_…json` | Two example protocols (prostate SIB on Halcyon) |
| `kbp\model_prostata_sib_58_68.json` | Example model (see below) |
| `kbp\model_…_loo.csv`, `…_loo.png` | Deviations of the example model in the leave-one-out test |
| `kbp\train_kbp.py` | Trains your own model from cases you collect |
| `_test\UiHarness.cs`, `_test\Test-Ui.ps1` | UI test without Eclipse, using invented numbers; it creates only a DLL and PNGs |
| `_test\screenshots\*.png` | Images from this UI test (invented values) |

`protocols` and `kbp` must be located next to `AutoPlan.cs`.

## First steps

1. In both protocols, **enter your own machine ID instead of `MEIN_HALCYON`** under `"machine"` (`MEIN_HALCYON` means "MY_HALCYON"). Do the same for the energy, the MLC and the names of the calculation models (`"models"`), as they are named in your own Eclipse configuration.
2. Under `"roles"`, add the structure names used at your site. Matching ignores case and special characters. `*` is allowed as a wildcard.
3. Try it on a test patient first.

## Workflow in the window

The script picks the protocol whose roles it can match most completely in the structure set. Then you run the steps one by one, or together with "Alle Schritte" ("All steps"):

1. **Input check** – assign roles. If required roles are missing, the script stops with a clear message. Optional KBP prediction.
2. **Helper structures** – derive them from the rules under `"helpers"` in a *copy* of the structure set.
3. **Plan and fields** – new course and new plan, prescription, calculation models, arcs.
4. **Optimization objectives** – from `"objectives"`; on the knowledge-based path, also from the prediction.
5. **Optimize and calculate dose**, then normalize.
6. **Evaluation** against `"goals"`.

After that, you can repeat these as often as you like: **Planziele nachschärfen** ("Tighten plan goals": tighten missed goals and recalculate), **Dosislöcher und Hotspots** ("Dose holes and hot spots": create them as `zCold…`/`zHot…`, assign objectives, recalculate, then delete them again) and **Neuer Plan** ("New plan"). The "Optimierung …" ("Optimization …") window sets the start type, follow-up runs, NTO, calculation grid and model options.

## Protocol format (short version)

| Key | Meaning |
|---|---|
| `name`, `hinweis` | Display (`hinweis` = note) |
| `prescription` | `fractions`, `dosePerFractionGy` |
| `roles` | Role → list of possible structure names; `optional` lists roles that may be missing |
| `helpers` | `id` (must start with `z`), `from`, optional `marginMm`, `minus` + `minusMarginMm`, `within` |
| `machine`, `models`, `isocenter`, `arcs` | Machine, calculation models and calculation grid, isocenter (role), arcs with start, stop, direction, collimator |
| `objectives` | `role`, `type` (`lower`, `upper`, `mean`), `doseGy`, `volume` in %, `priority` |
| `nto`, `optimizer` | Normal tissue objective and settings for the "Optimierung …" window |
| `normalization` | Role, volume in %, dose |
| `goals` | `role`, `metric` (e.g. `D98%`, `V40Gy`), `min` or `max`, `warn` |
| `refine` | Factor and priority step for tightening |
| `spots` | Rules for holes and hot spots per dose level; `coldEdgeMm` (default 2): holes count only from this distance inside the region edge |
| `kbp` | Model file, target volumes, affected roles, `doseFactor`, dose limits; `"training": false` = use the model only, do not supply training cases |

## Write rules

AutoPlan is a **writing demo**. It creates only new items: the course `zSummit_AP`, a copy of the structure set with helper structures (prefix `z`) in it, and new plans `zAutoPlan1`, `zAutoPlan2` … It does not change existing plans, structures or courses. It has no automatic saving, no plan approval and no export. A person decides whether to save, when Eclipse asks on closing.

## The example model

`model_prostata_sib_58_68.json` is an **example**, learned from 22 earlier prostate SIB plans (58/68 Gy) from one site. It contains only summarized frequencies (dose per distance class to the PTV) and no patient data. It has **not been used clinically**. On other cases, other contouring habits or other dose concepts, it can be far off. Treat its predictions as a rough guide only.

**Your own model:** The entry point `KbpExtract` in `AutoPlan.cs` reads suitable plans (read-only) and writes one text file `summit-kbp-*.txt` per case (by default under `%LOCALAPPDATA%\ScriptingSummit\selftest`). These files contain no patient identifier, but they do contain structure names. Look at them before you pass them on. With

```
python train_kbp.py --cases <folder with summit-kbp-*.txt> --out model_eigenes.json
```

you get your own model and a leave-one-out table. Enter the file name in the protocol under `kbp.model`.

## Entry points

| Class | Purpose |
|---|---|
| `VMS.TPS.Script` | The window; this is how Eclipse starts the plug-in |
| `VMS.TPS.SelfTest` | Steps 1–6 without a window; discards everything (for your own test environments) |
| `VMS.TPS.SelfTestKbp` | Like `SelfTest`, on the knowledge-based path |
| `VMS.TPS.KbpExtract` | Read-only: collects training data for your own model |
