# Building and Running – for Beginners

This page explains from scratch how ESAPI code runs and how to start the Summit demos. You need no prior knowledge of build systems. Everything here is demo material for the Eclipse Scripting API workshop – not a clinical release.

## The Three Forms in Which ESAPI Code Runs

ESAPI is a C#/.NET interface to the planning data in Eclipse. The same code can run in three forms. You only need to know which one fits when:

| Form | What it is | When to use it |
|---|---|---|
| **1. Single-file plug-in** (`.cs`) | A single `.cs` file that Eclipse compiles itself at start | For showing, learning, quick trials. All five Summit demos are built this way. |
| **2. Binary plug-in** (`.esapi.dll`) | A precompiled DLL from a project with several files | Larger tools, several source files, own dependencies, write approval. |
| **3. Standalone executable** (`.exe`) | A self-contained program – no patient open in Eclipse, but it uses the ESAPI runtime of the Eclipse installation | When no patient is open in Eclipse, when many patients are evaluated one after another, or when the program runs outside the Eclipse interface. |

The trick of this collection: the demos are **single-file** (form 1) and carry the shared UI kit inside them as an embedded block of text. The same file can also be built as an executable (form 3) – see `05_DataMiner`.

## Form 1 – Single-File Plug-in Directly in Eclipse

This is how you start each of the five demos:

1. Open a suitable case in Eclipse (which one is stated in the README of the stage, for example "plan with calculated dose").
2. Menu **Tools → Scripts…**.
3. Choose the `.cs` file of the stage (for example `01_HelloPlan\HelloPlan.cs`).
4. Eclipse compiles the file in the background and opens the window.

Nothing more is needed – no project, no build step. Eclipse brings the compiler with it.

**Two things that often go wrong with single-file scripts:**

- **C# 5 limit.** Eclipse uses an older compiler. Modern C# shortcuts do **not** work here: no `$"..."` (string interpolation), no `?.`, no `nameof`, no `=>` members, no `out var`. Write it out in full. You notice immediately, because compilation fails.
- **Umlauts.** The file must be saved as UTF-8 **with BOM**, otherwise ä/ö/ü are corrupted. In this collection, a helper script does this automatically (see below).

## Form 2 – Binary Plug-in (`.esapi.dll`)

A larger tool is built as a project (Visual Studio / MSBuild) and exists as an `.esapi.dll`. Eclipse loads the DLL through *Tools → Scripts* like a script. Writing DLLs carry the write flag `[assembly: ESAPIScript(IsWriteable = true)]` and need the script release process usual in your clinic. The Summit demos are deliberately **not** DLLs – they stay readable as `.cs`.

## Form 3 – Standalone Executable (Example: `05_DataMiner`)

An executable runs without Eclipse. It opens the patients itself (`Application.CreateApplication()`, `OpenPatientById`, `ClosePatient`) and needs an ESAPI-capable environment at run time.

**Important – always build through the build script, never ad hoc:**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File 05_DataMiner\build.ps1
```

The script does the following steps in order, so you can follow them:

1. **Local build folder.** It does not build across the network drive. It builds in a fresh folder on the local disk (with a timestamp) and writes a build log there.
2. **Program identity.** The executable gets a real name and a version (product name, company, version number from `versionInfo.json`), like any normal program. This matters (see "Lesson" below).
3. **Compile.** x64, .NET Framework 4.8, with the required references (WPF for the window, the two ESAPI assemblies).
4. **Release folder.** The result is placed in `05_DataMiner\App\`. A previous version is moved to `release-backups\` first.
5. **Manifest.** A `build-manifest.json` records when, with what, which reference versions, every file with size and SHA-256 checksum, and that no credentials are baked in. The SHA-256 of the executable is printed.

The ESAPI DLLs are **not** copied along. They come from the Eclipse installation at run time.

## Typical Errors (All Forms)

- **Wrong platform.** ESAPI is x64. A 32-bit build does not load the ESAPI assemblies.
- **Wrong framework.** .NET Framework 4.8. Not .NET 5/6/8.
- **C# 5 limit** for single-file scripts (see above).
- **Threading.** In standalone programs, **all** ESAPI access must run on **one** STA thread. No ESAPI objects in `Task`, background workers or PLINQ.
- **Closing the patient.** In standalone programs, keep only **one** patient open at a time and call `ClosePatient()` in `finally`. After closing, do not touch any ESAPI object. This is why the evaluations return only finished text and numbers.
- **Units.** `DoseValue` carries a value *and* a unit. Never compare the bare number; set Gy or cGy first.
- **Mixed resolution.** Boolean structure operations fail when the target and source structures have different resolutions. Match them first. Two ways: (A) scale up a helper copy of the normal-resolution structure with `ConvertToHighResolution()` – simple, but stair-step edges are possible; (B) redraw the contour points slice by slice into a high-resolution structure (`GetContoursOnImagePlane` → `AddContourOnImagePlane`) – more exact edges, more code, mind the holes. In both cases, change only a new helper structure, never the original. Example and code: `03_StructureBuilder\README.md`.

## Write Access and Release

Change data only when it is really necessary. A writing script carries `[assembly: ESAPIScript(IsWriteable = true)]` and calls `Patient.BeginModifications()`. In this collection, writing demos create **only new** objects with the prefix `z`, work in a copy by default, and show a preview before the change. **Nothing is ever saved automatically** – the person decides that in Eclipse. A successful build is not a clinical release; that is a separate, documented step.

## Lesson: How You Build Matters

An executable that was compiled quickly and informally from the command line – without a program name, without a version, without a manifest – was classified by the endpoint protection as a generic, unknown file and blocked. **The same code**, built through the traceable build path (with a real product name, version and manifest), was **not** flagged.

The lesson for beginners:

- Build programs from the start through a checked-in build script, not through a one-liner in the shell.
- Give the program a real identity (name, version). This is not a trick, but normal craft.
- If the protection system still flags a file: **stop**, do not start it, do not rename or repack it, and clarify the next step with IT (signature or exception). Do not keep trying in a loop.

## The Helper Scripts (for Orientation Only)

- `_shared\Sync-SummitUi.ps1` copies the shared UI kit into each demo (between the `<SummitUi-Embed>` markers) and saves as UTF-8 with BOM. You never have to touch the embedded block by hand.
- `_shared\Build-Summit.ps1` embeds the kit and compiles all demos once **for checking only** (as a library), so you see typos immediately. The check DLLs land in a **local** folder (`%LOCALAPPDATA%\ScriptingSummit\Build`), not on the network drive. It builds no executable.
- `05_DataMiner\build.ps1` is the standalone build described above.

## For the Presentation

**Key messages (3–4 sentences):**

1. A useful ESAPI script is small – the first demo reads a whole plan in about two lines of core logic.
2. The same structure carries from "read only" to "write": read (ESAPI) → simple data → display (WPF), plus a headless self-test.
3. Safety is part of the code, not an afterthought: preview before writing, only new `z` objects, the person decides on saving, pseudonym in the evaluation.
4. Building is part of it too: a traceable build with identity instead of an informal one-liner.

**Which ~10–15 lines to show:**

- `01_HelloPlan` → `Script.Execute` (the two core lines for reading and showing) and the `foreach` loop over `plan.Beams`.
- `02_PlanCheck` → a single rule method (for example `TargetCoverage`) as the pattern "traffic light, value, rule".
- `03_StructureBuilder` → `Compute` (the four geometry recipes, one line each) and the `BeginModifications` line in `Apply`.
- `05_DataMiner` → `MineById` (the four standalone rules: STA, one patient, `ClosePatient` in `finally`, text only).

The three "look here first" places are also in the header comment of each demo.
