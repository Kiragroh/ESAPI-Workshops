# 01_HelloPlan – Stage 1: Read

**What the demo shows:** The smallest useful ESAPI script reads the open plan (prescription, beams, MU, dose) and shows it in a window.

| | |
|---|---|
| Access | read-only |
| File | `HelloPlan.cs` (single-file plug-in, C# 5, UI kit embedded) |
| Context | open plan |

## Three points to watch

1. **`ScriptContext` is the entry point** – and much of it can be `null` (no plan open → a friendly message instead of a crash).
2. **`DoseValue` carries value and unit.** Depending on the system, dose appears in Gy, cGy or %, so the unit is always printed too.
3. **Three parts that recur in every stage:** read (`HelloPlan.Read`) → data (`PlanFacts`) → display (`HelloPlanView.Build`).

## Core code

```csharp
public void Execute(ScriptContext context)
{
    if (context.PlanSetup == null)
    {
        System.Windows.MessageBox.Show("Bitte zuerst einen Plan öffnen.", "Hello Plan");   // "Please open a plan first."
        return;
    }
    PlanFacts facts = HelloPlan.Read(context.PlanSetup);   // 1. read  (ESAPI)
    HelloPlanView.Build(facts).ShowDialog();               // 2. show  (WPF)
}

foreach (Beam beam in plan.Beams)
{
    ControlPoint first = beam.ControlPoints.First();
    double mu = beam.IsSetupField || double.IsNaN(beam.Meterset.Value) ? 0.0 : beam.Meterset.Value;
    facts.TotalMu += mu;
    // beam, technique, machine, energy, gantry, collimator, couch, MU -> one table row
}
```

## What an anonymized demo case must provide

- A plan with at least one treatment beam. A setup beam and a calculated dose are nice to have but not required. The window shows a missing dose and a missing prescription as such.
- No particular names: plan, beam and structure names are only displayed.
