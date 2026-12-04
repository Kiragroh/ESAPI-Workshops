# Runtime forms and the C# 5 limit

## Single-file plug-in

- One `.cs` file, started in Eclipse via *Tools > Scripts*. Eclipse compiles it on the fly with an old compiler: **C# 5**.
- Entry point: `namespace VMS.TPS { public class Script { public void Execute(ScriptContext context) { … } } }`.
- Other public classes can serve as alternative entry points if your launcher supports choosing a class (e.g. `VMS.TPS.SelfTest` for headless tests).
- Writing scripts carry `[assembly: ESAPIScript(IsWriteable = true)]` at file level.
- Save as **UTF-8 with BOM**; without BOM, non-ASCII characters in strings break.
- Shared UI or helper code cannot be referenced from another file – embed it (e.g. between marker comments, filled by a sync script) so each file stays self-contained.

## C# 5: write it the long way

| Not available | Write instead |
|---|---|
| `$"Plan {plan.Id}"` | `"Plan " + plan.Id` or `string.Format("Plan {0}", plan.Id)` |
| `plan?.Dose` | `plan != null ? plan.Dose : null` |
| `nameof(x)` | `"x"` |
| `int Count => items.Count;` | `int Count { get { return items.Count; } }` |
| `if (int.TryParse(s, out var n))` | `int n; if (int.TryParse(s, out n))` |
| `(double, string)` tuples | small class or `KeyValuePair<,>` |
| `using static System.Math;` | `Math.Max(…)` |
| expression-bodied lambdas | fine – lambdas exist in C# 5 |
| LINQ | fine |

A local check: compile the file as a library with `csc.exe` from .NET Framework 4.x (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`) – that compiler is C# 5 as well – against `VMS.TPS.Common.Model.API.dll`, `VMS.TPS.Common.Model.Types.dll` and the WPF assemblies. Build libraries for checking only, not EXEs (see `build-and-docs.md`).

## Binary plug-in

- Class library (`.esapi.dll`) built in Visual Studio, .NET Framework 4.8, x64. Modern C# is allowed.
- Bump `AssemblyVersion`/`AssemblyFileVersion` for every build that goes into script approval – a changed DLL is a new approval identity.

## Standalone executable

- Console or WPF application, .NET Framework 4.8, x64, `[STAThread]` entry, `Application.CreateApplication()` once, disposed with `using`.
- Can open patients from the database one at a time. See `standalone-and-threading.md`.
- A single-file plug-in can contain a `Main` as well, so the same core logic runs in both forms (plug-in for one patient, standalone for a list).
