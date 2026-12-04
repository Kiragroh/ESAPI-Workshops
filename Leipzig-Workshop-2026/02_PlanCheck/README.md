# 02_PlanCheck – Stage 2: Check

**What the demo shows:** Ten small rules and a DVH table rate the open plan as a traffic-light list. Each rule is its own short method.

| | |
|---|---|
| Access | read-only |
| File | `PlanCheck.cs` (single-file plug-in, C# 5, UI kit embedded) |
| Context | open plan; meaningful with a calculated dose |

The limits (`MinCoveragePercent = 95`, `MaxHotspotPercent = 107`, `MaxDoseGridMm = 2.5`, `MinFieldMu = 5`) are **demo values**, not clinical requirements.

## Three points to watch

1. **One check = one finding** (`Finding`: light, value, rule). A custom rule is a five-line method plus one line in `Run`.
2. **Explicit units:** DVH queries state the dose and volume presentation. `Gy(...)` converts cGy and rejects percent values.
3. **Missing prerequisites are a finding themselves:** no dose, no target, no prescription → a red or yellow row instead of a crash.

## Core code

```csharp
private static Finding TargetCoverage(PlanSetup plan, Structure target)
{
    // Dose that at least 95 % of the target volume receives – query it as absolute, then normalize yourself.
    DoseValue d95 = plan.GetDoseAtVolume(target, 95.0, VolumePresentation.Relative, DoseValuePresentation.Absolute);
    double percent = 100.0 * Gy(d95) / Gy(plan.TotalDose);
    Light light = percent >= MinCoveragePercent ? Light.Ok : percent >= MinCoveragePercent - 5.0 ? Light.Warn : Light.Fail;
    return new Finding(light, "Target-Abdeckung D95%", Ui.N(Gy(d95), 2) + " Gy = " + Ui.N(percent, 1) + " %",
        "≥ " + Ui.N(MinCoveragePercent, 0) + " % der Verschreibung");
}

private static double Gy(DoseValue dose)
{
    if (dose.Unit == DoseValue.DoseUnit.Gy) return dose.Dose;
    if (dose.Unit == DoseValue.DoseUnit.cGy) return dose.Dose / 100.0;
    throw new InvalidOperationException("Erwartet war eine absolute Dosis, bekommen: " + dose.UnitAsString);   // "Expected an absolute dose, got: ..."
}
```

(The window texts "Target-Abdeckung D95%" (target coverage D95%) and "≥ … % der Verschreibung" (≥ … % of the prescription) stay German in the script.)

## What an anonymized demo case must provide

- A plan **with a calculated dose** and a prescription (fractions × dose per fraction). Without a dose, the demo shows only the negative path.
- A structure set with a body contour (DICOM type `EXTERNAL` or name `BODY`/`External`/…) and one contoured target volume.
- Target: ideally set in the plan. If it is not set (common after import or anonymization), the script falls back to the most likely PTV. It excludes helper and optimization structures (ring, total, opt, rest, differences, `z…`) and puts the higher dose in the name first (PTV_68 before PTV_56). It marks this fallback yellow.
- For the DVH table, a few organs. Their type and name do not matter.

## Reused elsewhere

The classes `Finding` and `PlanCheck` sit between the comment markers `// <PlanRules>` and `// </PlanRules>`. `08a_PreApproval` embeds exactly this block at build time (`Sync-SummitUi.ps1`). A new rule added here applies there after the next build.
