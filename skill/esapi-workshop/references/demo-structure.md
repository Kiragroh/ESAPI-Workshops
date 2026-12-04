# Script structure: entry → core → view → self-test

## Why

- The core returns plain data, so it can be tested without a window and reused by a standalone tool.
- The view never calls ESAPI, so it can be rendered offline with invented data (UI test without Eclipse).
- The self-test runs the same core headless and writes a short report – the fastest honest check on a test patient.

## Skeleton (C# 5)

```csharp
public class Script                       // entry point Eclipse calls
{
    public void Execute(ScriptContext context)
    {
        PlanSetup plan = context.PlanSetup;
        if (plan == null) { System.Windows.MessageBox.Show("Please open a plan first."); return; }
        var view = new CheckView(PlanCheck.Run(plan));   // core → plain findings → view
        view.Window.ShowDialog();
    }
}

internal sealed class Finding { public Light Light; public string Name, Value, Rule; }

internal static class PlanCheck           // all ESAPI work lives here
{
    public static List<Finding> Run(PlanSetup plan) { /* one small method per rule */ }
}

public class SelfTest                     // same core, no window, report without identifiers
{
    public void Execute(ScriptContext context)
    {
        var report = new Report("02_PlanCheck");
        try
        {
            foreach (Finding f in PlanCheck.Run(context.PlanSetup)) report.Add(f.Light, f.Name, f.Value);
        }
        catch (Exception e) { report.Fail(e); }
        report.Save();   // %LOCALAPPDATA%\<project>\selftest\<demo>-<time>.txt
    }
}
```

## Rules

- A missing prerequisite (no dose, no target, empty structure) is a **finding**, not a crash.
- One rule = one small method returning one finding (light, value, rule text). Adding a rule = one method + one line.
- Thresholds in code are examples; label them so ("demo threshold, not a clinical evaluation").
- Reports: keys and values, worst light at the end, no patient name/ID/birth date. Optionally the window content as JSON for slides or dashboards.
- Writing scripts get a read-only copy for the self-test (same file with the `IsWriteable` attribute removed), because a headless test must not be able to change data.
