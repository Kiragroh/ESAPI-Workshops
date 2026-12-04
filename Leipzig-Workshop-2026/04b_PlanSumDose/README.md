# 04b_PlanSumDose – Intermediate stage 4b: plan sum dose as an evaluation plan

**What the demo shows:** The script takes the dose of a plan sum and stores it as its own evaluation plan: a new plan `zSum_…` in the course of the plan sum, a technical prescription "1 fraction = sum of the component prescriptions", and plan normalization 100 %. The dose is not calculated. It is transferred voxel by voxel from the plan sum, using the **position in space**, not voxel indices.

| | |
|---|---|
| Access | **write** (`[assembly: ESAPIScript(IsWriteable = true)]`, `BeginModifications` only after selection and confirmation) |
| Files | `PlanSumDose.cs` (single-file plug-in, C# 5, UI kit and DICOM jobs from 05b embedded) · `SetupPlanSum.cs` (helper script: creates the practice plan sum, see below) · `_test\Test-Offline.ps1` |
| Context | open patient with at least one plan sum (plan sum and components are only read) |

Placement: stage 4b of 7, between "Prepare" (04) and "Evaluate" (05). It fits the case story "The saved state is checked, not the session".

## What you learn

1. **Reading plan sums:** `PlanSum.PlanSetups`, `GetPlanWeight`, `GetPlanSumOperation`, the prescription of each component, `PlanSum.Dose`.
2. **Filling a plan with a foreign dose:** `CopyEvaluationDose` creates a grid with the size and resolution of the plan sum, and `SetVoxels` fills it plane by plane.
3. **Physical coordinates instead of indices (the key lesson):** When copying, Eclipse takes over size and resolution but stores the grid **centered on the CT**, with a different origin. If you simply copy the voxels, the session shows the correct maximum dose. After saving, the dose sits shifted in the patient. The script predicts the origin after saving and interpolates each target voxel trilinearly at its position in space from the plan sum (`PlanSumDose.Resample`).
4. **Checking what is saved:** In the session, only `DoseMax3D` is meaningful, because its value does not depend on position. The self-test compares the PTV metrics (mean, maximum, D95) only **after saving, in a fresh session**. It also shows whether the origin prediction was correct.

## Flow in the window

1. **Choose the plan sum** – table of the components: course, plan, fractions, Gy/fraction, total, operator and weight, dose valid.
2. **Preview** – new plan, technical prescription, grid, origin of the plan sum, predicted origin after saving, offset.
3. **Pre-check** – dose readable, structure set with image, all components have a prescription, weights, machine for the setup beam, all PTVs inside the saved grid, earlier evaluation plans. If it shows red, „Auswerteplan anlegen“ (create evaluation plan) stays locked.
4. **Confirmation** – a prompt with the plan sum, new plan and prescription. Only after that does `BeginModifications` run.
5. **Run** – step list: create plan → prescription → copy grid → refill voxels → setup beam → compare `DoseMax3D`. If a step fails, the half-finished plan is removed again. Then close without saving.
6. **Check the saved state** – after saving and reopening: PTV comparison against the plan sum. „Angelegte entfernen (n)“ (remove created plans (n)) cleans up unapproved `zSum_` plans from this script (for practice).
7. **Export (dry run)** – for the most recently **saved** `zSum_` plan, the C-MOVE jobs to the ARIA DICOM DB Daemon: planning CT (series), RTSTRUCT, RTPLAN with setup beam, RTDOSE with the sum dose. Yellow until the PTV comparison in this session was ok, then green. The checkbox „DICOM-Transfer ausführen“ (run DICOM transfer) is greyed out: **The transfer is not built in.** Stage 5b shows the C-MOVE pattern. The AE titles come from `dicom-export.ini` (as in 05b, template `05b_DicomExport\dicom-export.example.ini`). Otherwise placeholders appear. The window does not show UIDs.

Why only after saving: The daemon delivers only what is in ARIA. It does not know the plan from the running session. And only a checked state gets exported.

The person decides about saving after closing the window. Eclipse then asks.

## Core code

```csharp
plan.SetPrescription(1, new DoseValue(totalGy, DoseValue.DoseUnit.Gy), 1.0);   // technical prescription
plan.PlanNormalizationValue = 100.0;
plan.DoseValuePresentation = DoseValuePresentation.Absolute;   // so that DoseValueToVoxel assumes Gy

EvaluationDose target = plan.CopyEvaluationDose(sum.Dose);     // size and resolution of the plan sum
VVector savedOrigin = SavedOrigin(set.Image, sum.Dose);        // CT center minus half the grid extent

// Target voxel (i, j, k) sits at savedOrigin + i·XRes·XDirection + …
// the same point has the fractional index (point − sum.Dose.Origin)·direction / resolution in the plan sum grid
Resample(sum.Dose, target, savedOrigin, progress);             // trilinear, SetVoxels plane by plane

plan.DoseValuePresentation = DoseValuePresentation.Absolute;
bool same = Matches(Gy(sum.Dose.DoseMax3D), Gy(plan.Dose.DoseMax3D));   // max(0.15 Gy; 2 %)
```

## What an anonymized demo case must provide

- A **plan sum** with calculated dose, where each component has a **prescription**.
- A structure set with image and at least one **PTV** (DICOM type PTV or name starts with "PTV") that lies completely inside the saved grid.
- At least one treatment beam in a component on a machine that is configured in the demo system (for the setup beam).
- Write permission for the case.

## Create a practice plan sum (`SetupPlanSum.cs`)

If the test patient has no plan sum, this small helper script creates **exactly one**: ID `zSummitSum`, in the course of the open plan, each component with "+" and weight 1. It changes nothing else. It aborts if the plans are not in the same course and on the same planning CT, if a dose is invalid, or if `zSummitSum` already exists in the course. It asks for confirmation before creating. Afterwards it uses the UID to check that the sum contains exactly the chosen plans. Nothing is saved until the person confirms.

**Same plan ID twice in a course:** This happens, for example after an import. Selecting by ID is then ambiguous. For each chosen plan, the script looks for all plans with the same course ID and plan ID and tells them apart by the plan UID. In this case there must be exactly two plans, with different UIDs and different creation dates. Otherwise it aborts. The prompt lists both with their creation date.

Side finding (19 November 2026, native): For the same course, ESAPI returns a separate `Course` object per plan. A comparison with `==` or `ReferenceEquals` then says "different courses". The script therefore compares the course ID, looks up the course on the patient (exactly one), and checks the plan UIDs there.

## Limits

- The prescription is a **technical representation** (1 fraction, sum of the component prescriptions). It does not reflect the clinical fractionation. Weights and subtractions in the plan sum affect only the dose.
- **No dose calculation**, no DICOM transfer (export only as a dry run), no approval. The evaluation plan is meant for viewing and evaluating.
- The position of the saved grid is an **observation in Eclipse 18** (centered on the CT), not a documented guarantee. The self-test after saving shows whether it holds. If the PTV comparison deviates, do not use the plan. Remove it again with „Angelegte entfernen“.
- Tolerances (max(0.15 Gy; 2 %)) and the minimum PTV size (10 dose voxels) are example values.
- Grids with different orientation are not converted. The script aborts in that case.
