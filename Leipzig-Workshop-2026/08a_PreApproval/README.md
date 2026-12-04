# 08a_PreApproval – day 2, approval as a trigger (1/2): check and document before planning approval

**What the demo shows:** Eclipse/ESAPI 18 has a real entry point before approval: the **approval extension** with `PrePromote(newStatus, plans)`. The approval wizard calls it before it opens. It returns a `PlanValidationResult`. A `ValidationError` blocks the approval. The wizard only displays warnings and infos.

08a fills this entry point with plan parameter checks: the approval preconditions, Eclipse's own approval check and the rules from stage 2. Each finding has a fixed code (`PC001` …). The same findings go into the documentation as an HTML report: **check and document in one step.** The script never approves and never changes a status.

| | |
|---|---|
| Access | ESAPI **read-only**. The only thing written is the report, locally under `Dokumente\ScriptingSummit-Berichte` (`Dokumente` = Documents, `Berichte` = reports) |
| File | `PreApproval.cs` (single-file, C# 5; UI kit and the rules from 02 embedded) · `_test\Test-Offline.ps1` |
| Entry points | `ApprovalExtension.PrePromote` (approval wizard, Eclipse 18) · `Script.Execute` (plug-in window for demonstration) · `SelfTest` |

Context: day 2, block "Freigabe als Auslöser" ("Approval as a trigger"). 08a is the **before** (`PrePromote`). [08b](../08b_AfterApproval/README.md) is the **after** (`PostPromote`).

## What you learn

1. **The right entry point:** not a self-built monitor, but `PrePromote`. Eclipse passes the target status and **several** plans, for example for plan sums. 08a checks only on the way to `PlanningApproved` (and `Reviewed`) and otherwise returns `null`. Errors are handled like this:
   - An error in the check script becomes a warning `PC900` and never blocks.
   - Only rules agreed at your site may block. In the demo these are `PC002` fractionation, `PC004` machine and `PC010` dose calculated (`PreApproval.Blocking`). Everything else that is red becomes a warning, because blocking also stops emergency and QA plans.
2. **Fixed codes:** `PreApproval.Codes` assigns a code to each check. This makes a check recognizable in the wizard, in the audit and in the test. An unknown check gets `PC099`. Green findings do not appear individually in the wizard. They are in the report. The summary with the report file name appears as info `PC000`.
3. **Include Eclipse's own check:** `PlanSetup.IsValidForPlanApproval(out List<PlanValidationResultEsapiDetail>)` becomes the finding `PC008`. The house rules add to it instead of repeating it.
4. **Reuse instead of copy:** `Finding` and `PlanCheck` exist only in `02_PlanCheck\PlanCheck.cs`, between `// <PlanRules>` and `// </PlanRules>`. `Sync-SummitUi.ps1` embeds the block here.
5. **One result, four outputs:** `PreApprovalResult` is read once. From it come the messages for the wizard, the window, JSON (for the slides) and the HTML report.

## Codes

| Code | Check | Red means |
|---|---|---|
| PC000 | Summary, report saved | Info |
| PC001 | Approval status still open | – |
| PC002 | Fractions × dose per fraction = total dose | **Error, blocks** |
| PC003 | Prescription linked, fractions match | Warning |
| PC004 | All treatment fields on one machine | **Error, blocks** |
| PC005 | Plan setup = planning CT setup | Warning |
| PC006 | Plan normalization 95–105 % | Warning |
| PC007 | Calculation model (for documentation) | Info |
| PC008 | Eclipse check `IsValidForPlanApproval` | Warning |
| PC010–PC019 | Rules from stage 2 (dose, target, body, D95, maximum, location, grid, MU, isocenters, setup fields) | Warning; **PC010 dose calculated blocks** |
| PC099 | Check without a code | Warning |
| PC900 | Check script aborted | Warning |

## Core code

```csharp
public PlanValidationResult PrePromote(PlanSetupApprovalStatus newStatus, IEnumerable<PlanSetup> plans)
{
    if (newStatus != PlanSetupApprovalStatus.PlanningApproved && newStatus != PlanSetupApprovalStatus.Reviewed) return null;
    var result = new PlanValidationResult();
    foreach (PlanSetup plan in plans)
    {
        var r = new PreApprovalResult(plan);                       // preconditions + rules from 02
        foreach (var detail in PreApproval.ToValidation(plan.Id, r.Gates.Concat(r.Checks))) result.Add(detail);
        // + save report, summary as info PC000
    }
    return result;
}

// Finding → entry: (plan, message, classification, code)
new PlanValidationResultDetail(planId, f.Check + ": " + f.Value + " (Regel: " + f.Rule + ")",
    f.Light == Light.Fail && Blocking.Contains(code) ? ResultClassification.ValidationError : …, code);
```

The interface (`PlanValidationResult.Add`, `PlanValidationResultDetail(plan, messageForUser, classification, code)`, `ResultClassification` as an enumeration in `PlanValidationResultDetail`, `IsValidForPlanApproval`) is compiled against the ESAPI 18 assemblies. Sources: ESAPI 18.0 Reference Guide and the note `Skills\esapi-scripting\references\approval-extensions-v18.md`.

## From source code to extension (not part of this demo)

An approval extension does not run as a plug-in script. It runs as a **binary plug-in**. This requires the following:
- Build it as a library (Eclipse Script Wizard, type "Approval Extension"), with a strong-name key (`.snk`; not an Authenticode signature) and its own `AssemblyVersion` for each build.
- Place it under `System Scripts\Extensions\<Name><Version>\`.
- Approve it in script administration (or for evaluation).
- Register it in RT Administration under *Tools > Approval Extensions*.

**The demo does none of these steps:** no `.snk`, no placement, no registration, no test in the wizard. You decide this with your IT. Test in the approval wizard only after consulting them. Until then, the plug-in window shows the same messages in the card "So meldet es PrePromote im Freigabe-Assistenten" ("This is how PrePromote reports it in the approval wizard").

## The report

A self-contained HTML file with a header (course, plan, status at the time of checking, time), result, preconditions, plan checks, fields and DVH metrics. You can make a PDF from it through the browser. **Patient name and ID are not in it.** Filing assigns the report to the patient, that is, the step "Bericht in ARIA ablegen" ("File report in ARIA") in 08b.

## Limits

- Rules and limits are examples, and so is the choice of blocking codes. What may block at your site is a decision involving validation and commissioning, not a programming question.
- No signature, no approval, no status change, no dosimetric change.
- `PrePromote` stores the report locally. The self-test therefore does not call `PrePromote`. It checks the messages through the same core.
