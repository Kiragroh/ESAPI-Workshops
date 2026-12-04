# Standalone ESAPI: thread and patient lifetime

## Rules

- x64, .NET Framework 4.8, `[STAThread]` on `Main`.
- `Application.CreateApplication()` once, inside `using`.
- **All** ESAPI access on that one STA thread. No `Task`, thread pool, `BackgroundWorker`, async continuation or PLINQ touching ESAPI objects.
- Heavy non-ESAPI work: copy plain values (strings, numbers, arrays) out on the ESAPI thread, then process them elsewhere.
- **One patient at a time.** `ClosePatient()` before opening the next one, always in `finally`.
- After `ClosePatient()`, every `Patient`, `Course`, `PlanSetup`, `StructureSet`, `Structure`, `Dose` and `Beam` reference from that patient is dead. Do not store them in result lists.
- Writing standalone: `BeginModifications()` only after explicit intent; `SaveModifications()` only at the explicit persistence point after checks pass; to discard, close without saving – and say so in the UI/log.

## Pattern (C# 5, works in a single-file plug-in too)

```csharp
[STAThread]   // rule 1: every ESAPI call on exactly this thread
private static void Main()
{
    using (var esapi = VMS.TPS.Common.Model.API.Application.CreateApplication())
    {
        foreach (string id in ReadIdsFromUserSelectedFile())
        {
            List<string[]> rows = MineById(esapi, id);   // only plain text leaves the method
            Append(rows);
        }
    }
}

private static List<string[]> MineById(VMS.TPS.Common.Model.API.Application esapi, string patientId)
{
    Patient patient = null;
    try
    {
        patient = esapi.OpenPatientById(patientId);   // rule 2: one patient open
        if (patient == null) throw new InvalidOperationException("Patient not found.");
        return Core.MinePatient(patient);              // returns strings, not ESAPI objects
    }
    finally
    {
        if (patient != null) esapi.ClosePatient();     // rule 3: close even on failure
    }
}
```

## Output from many patients

- Pseudonym instead of patient ID (keyed hash, project key chosen by the user). It is not anonymisation; the CSV stays protected data.
- File names: timestamp, not patient IDs.
