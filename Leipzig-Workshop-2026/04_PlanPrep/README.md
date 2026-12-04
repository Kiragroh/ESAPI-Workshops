# 04_PlanPrep – Stage 4: Prepare

**What the demo shows:** The script creates a plan skeleton – its own course, new plan, prescription, isocenter at the target center, beams – and takes machine, energy and dose rate from the open reference plan.

| | |
|---|---|
| Access | **write** (`[assembly: ESAPIScript(IsWriteable = true)]`, `BeginModifications`) |
| File | `PlanPrep.cs` (single-file plug-in, C# 5, UI kit embedded) |
| Context | open external photon plan as reference (read only) |

Deliberately **not** included: optimization objectives, optimization, dose calculation. That is stage 6 (`06_AutoPlan`).

## Safety in the demo

- The reference plan is only read. Everything new goes into the course `zSummit` as plan `zPrep_n`.
- A pre-check runs before creation. If it shows red, the button stays locked.
- Nothing is saved until the person confirms it after closing the window.

## Three points to watch

1. **Nothing site-specific in the code:** `ExternalBeamMachineParameters` is built from the reference beam (machine, energy, fluence mode, dose rate).
2. **A step list makes the flow visible:** course → plan → prescription → isocenter → beams → read back. If a step fails, the reason appears there.
3. **Read back instead of trusting:** The result table comes from `plan.Beams` after creation, not from the inputs.

## Core code

```csharp
patient.BeginModifications();
Course course = patient.Courses.FirstOrDefault(c => c.Id == CourseId);
if (course == null) { course = patient.AddCourse(); course.Id = CourseId; }

ExternalPlanSetup plan = course.AddExternalPlanSetup(reference.StructureSet);
plan.Id = FreePlanId(course);
plan.SetPrescription(reference.NumberOfFractions.Value, reference.DosePerFraction, 1.0);
VVector isocenter = target.CenterPoint;   // DICOM coordinates in mm

// Machine, energy and dose rate from the reference beam – "6X-FFF" -> energy "6X", fluence mode "FFF"
string[] parts = reference.EnergyModeDisplayName.Split('-');
var machine = new ExternalBeamMachineParameters(reference.TreatmentUnit.Id, parts[0], reference.DoseRate, "STATIC",
    parts.Length > 1 ? parts[1] : null);

Beam beam = plan.AddStaticBeam(machine, new VRect<double>(-50, -50, 50, 50), 0.0, gantry, 0.0, isocenter);
beam.FitCollimatorToStructure(new FitToStructureMargins(JawMarginMm), target, true, true, false);
```

## What an anonymized demo case must provide

- An **external photon plan** as reference with at least one treatment beam on a machine that is configured in the demo system. Otherwise step 5 "create beams" fails with the Eclipse message.
- A **prescription** in the reference plan (fractions × dose per fraction). Without it, the button stays locked.
- A structure set with a body contour and a contoured target volume. Ideally the target is set in the plan. Otherwise the script takes the most likely PTV (helper structures such as ring/total excluded, higher dose in the name first) and marks this yellow.
- Write permission for the case. A dose is not required.

## Known limits

- Halcyon/Ethos and other machines with fixed jaws or a special beam setup are not covered.
- Arcs get square jaw openings from the target extent, not an MLC shape.
- If a step fails, the objects created so far stay in memory. Close without saving in that case.
