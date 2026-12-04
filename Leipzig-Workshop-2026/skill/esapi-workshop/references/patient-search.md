# Patient search for standalone ESAPI programs

Use when a standalone tool (EXE with `Application.CreateApplication()`) must let the user find and pick patients – instead of typing exact IDs. In a plug-in there is nothing to search: the context already holds exactly one patient.

## The building block

The workshop package embeds the search block in `05_DataMiner/DataMiner.cs` between the PatientSearch-Embed markers (C# 5, .NET 4.8, x64, ESAPI and WPF). Read the implementation there. It has three parts:

| Part | What it does |
|---|---|
| `PatientSearch.Find(app.PatientSummaries, text, limit)` | Searches the patient summaries **without opening a patient**. Every word must be a **prefix** of ID, last name or first name; case-insensitive. Ranked: exact ID, ID prefix, last name, first name. At most `limit` hits. |
| `PatientSearchDialog.Pick(app.PatientSummaries, owner)` | Small WPF window: type, Enter, double-click or "Übernehmen"; multi-select. Returns hits (ID plus summary). |
| `PatientSession.Use(app, id, p => …)` | Opens by ID, runs your work, **always** closes in `finally`, checks the STA thread. Returns only what your work returns. |

```csharp
[STAThread]
private static void Main()
{
    using (var app = VMS.TPS.Common.Model.API.Application.CreateApplication())
    {
        List<PatientHit> hits = PatientSearchDialog.Pick(app.PatientSummaries, null);
        foreach (PatientHit hit in hits)
        {
            int plans = PatientSession.Use(app, hit.Id, p => p.Courses.Sum(c => c.PlanSetups.Count()));
            Console.WriteLine("Patient " + (hits.IndexOf(hit) + 1) + ": " + plans + " plans");   // no ID, no name
        }
    }
}
```

## Rules

- **Prefix, not substring.** "mus eri" finds "Mustermann, Erika"; "arian" finds nothing. Prefix search is predictable, fast enough over `PatientSummaries` and avoids surprise matches inside names.
- **Minimum length and a hit limit** (2 characters, 20 hits by default). Show "more than 20 hits – be more specific" instead of a long list.
- **Search is read-only and opens nothing.** `PatientSummaries` is enough for the list; open a patient only for the chosen ones, one at a time.
- **Return values, not objects.** The lambda in `PatientSession.Use` must return strings or numbers. Anything holding `Patient`, `Course`, `PlanSetup` … is invalid after `ClosePatient()`.
- **Names stay on screen.** Do not write IDs, names, birth dates or the search text into logs, reports, file names of logs, or screenshots. Report counts and pseudonyms ("Patient 1"). The search text is patient data too.
- **One STA thread.** The dialog runs on the same thread as ESAPI; no background search. If enumerating summaries is slow at your site, raise the minimum length rather than adding threads.
- **Lists from files** (Excel/CSV of IDs) and the search can feed the same list. Deduplicate case-insensitively. Read `.xlsx` with `System.IO.Packaging` (it is a ZIP of XML) – no third-party library needed for "first column of the first sheet".

## Test

- Without ESAPI: `PatientSearch.Rank(id, last, first, words)` and `Words(text)` take plain strings – test ranking, prefix-only and minimum length with invented names.
- With ESAPI: only on a test patient of your own clinic. Check: hit found by ID prefix and by name, `ClosePatient` happens after an exception inside the work, nothing patient-related in the log.
