# 05_DataMiner – Stage 5: Evaluate

**What the demo shows:** The same file evaluates the open patient as a plug-in and a whole patient list as a standalone program. It outputs DVH metrics per plan and structure, as a table and as a CSV with a pseudonym.

| | |
|---|---|
| Access | read-only |
| File | `DataMiner.cs` (single-file plug-in, C# 5, UI kit embedded; also contains `SummitDataMiner.Program.Main` for the standalone route) |
| Context | plug-in: open patient · standalone: list of patient IDs |

## Build the standalone executable

The executable is built with the supplied build script, not ad hoc with `csc` in the shell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File 05_DataMiner\build.ps1 -EsapiFolder "<Ordner mit VMS.TPS.Common.Model.API.dll>"
```

The build runs locally in `%LOCALAPPDATA%\ScriptingSummit\Build\<Zeit>`. It gives the executable a real program identity (product, company and version from `versionInfo.json` – enter your institution there), x64/.NET 4.8, `app.config`, and places the result with `build-manifest.json` and SHA-256 in `App\`. The ESAPI DLLs are not shipped. They come from the Eclipse installation at run time.

- **Why so involved?** Some endpoint protection tools flag freshly compiled executables without an identity as suspicious. A traceable build with version information and a manifest helps, but it does not replace a signature. If your antivirus flags the executable, do not work around it (do not rename it, pack it or exclude it yourself). Clarify it with your IT department.
- The standalone executable needs a workstation with the Eclipse/ESAPI runtime and a release under your institution's own process.

## Three points to watch

1. **Plug-in and standalone in one file:** `Script.Execute` receives the patient from Eclipse. `Program.Main` calls `Application.CreateApplication()`, `OpenPatientById`, `ClosePatient`.
2. **Four standalone rules appear as comments where they apply:** one STA thread, one patient at a time, `ClosePatient()` in `finally`, only text leaves the method.
3. **Privacy as the default:** The output is a pseudonym built from a project key and the patient ID. This is not anonymization – the CSV still needs protection.

## Core code

```csharp
[STAThread]   // Rule 1: all ESAPI calls on exactly this one thread
private static void Main()
{
    using (var esapi = VMS.TPS.Common.Model.API.Application.CreateApplication())
    {
        var view = new DataMinerView(true,
            delegate(string patientId, MinerOptions options) { return MineById(esapi, patientId, options); });
        new System.Windows.Application().Run(view.Window);
    }
}

private static List<string[]> MineById(VMS.TPS.Common.Model.API.Application esapi, string patientId, MinerOptions options)
{
    Patient patient = null;
    try
    {
        patient = esapi.OpenPatientById(patientId);       // Rule 2: only one patient open at a time
        if (patient == null) throw new InvalidOperationException("Patient nicht gefunden.");   // "Patient not found."
        return DataMiner.MinePatient(patient, options);   // Rule 4: only text leaves this method
    }
    finally
    {
        if (patient != null) esapi.ClosePatient();        // Rule 3: close, even if something went wrong
    }
}
```

## What an anonymized demo case must provide

- At least one plan **with a calculated dose** and a structure set. The evaluation skips plans without a dose.
- The default „Nur Pläne, die bestrahlt wurden“ (only plans that were irradiated) suits real legacy cases. For anonymized cases without treatment history, **clear the tick**. Otherwise the table stays empty (the window then says why).
- Structures that match the pattern (default `PTV*;CTV*`, changeable in the window; empty = all).
- For the standalone route, two or three such cases and their IDs.
