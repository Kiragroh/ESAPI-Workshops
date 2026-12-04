---
name: esapi-workshop
description: Use when writing, reviewing or debugging Varian Eclipse Scripting API (ESAPI) C# code – single-file plug-in scripts (.cs via Tools > Scripts), binary plug-ins, or standalone ESAPI executables – especially scripts that read plans, DVHs and structures or that create structures, plans or fields (BeginModifications, IsWriteable). Also when a single-file script fails to compile in Eclipse, when a standalone tool crashes with threading or patient-lifetime errors, or when planning how to test an ESAPI script safely.
---

# ESAPI Workshop

ESAPI code touches treatment-planning data. Write it so a human can read it, test it without a click, and decide every save. These rules come from the Scripting Summit workshop demos; they apply to any clinic.

## Start from a workshop example

For a first read-only plan inspection, open the packaged `01_HelloPlan/README.md`. For Python-to-ESAPI file exchange, use `11_PythonEsapiTool/README.md`. For an additional read-only SQL lookup, use `12_SqlInEsapi/README.md`. These paths start at the extracted package root. If the skill was installed separately, ask for the example folder before assuming its contents.

State the input, the expected visible result, the runtime form and whether the operation reads or writes. Report the strongest check actually performed: synthetic test, compilation, native test on a test plan, or local clinical acceptance. A subsequent write needs its own target, authorization and verification.

## Review the handoff between two programs

Use the packaged Demo 11 as a worked example. A new request gets its own ID. Read metrics only after the returned ID matches, the tool reports completion, and its exit code agrees. For a mismatched or unreadable result, return the requesting ID, a diagnostic and empty data. Test both console text and JSON with the synthetic wrong-ID case.

For a script that can write to a copy or to the open structure set, name the default and say exactly where new objects go in **each** mode. When a demonstration reuses a course, show the existing-course lookup as well as the creation branch.

## Pick the runtime form first

| Form | Starts from | Compiler | Use for |
|---|---|---|---|
| Single-file plug-in (`.cs`) | `Script.Execute(ScriptContext)` | Eclipse's built-in compiler: **C# 5 only** | teaching, small tools, readable code |
| Binary plug-in (`.esapi.dll`) | same entry, compiled in Visual Studio | current C#, .NET 4.8, x64 | larger tools, many files |
| Standalone (`.exe`) | `Application.CreateApplication()` in `[STAThread] Main` | current C#, .NET 4.8, x64 | many patients, batch work |

Details: `references/forms-and-csharp5.md`, `references/standalone-and-threading.md`. Finding patients in a standalone tool (prefix search, dialog, open–work–close): `references/patient-search.md`.

## Non-negotiables

1. **Single-file means C# 5.** No `$"..."`, no `?.`, no `nameof`, no `=>` members, no `out var`, no tuples, no `using static`. Use `string.Format`/`+`, explicit null checks, full method bodies. Save as UTF-8 **with BOM** or umlauts break.
2. **Never hard-code structure, plan or course names in calculations.** Offer choices in the UI; detect candidates by DICOM type first (`PTV`, `EXTERNAL`, `ORGAN`), name prefix second; skip helper structures (`z…`, ring, opt, differences like `PTV56-PTV70`).
3. **No patient identifiers in code, logs, reports, file names or examples.** Logs and self-test reports contain plan/structure IDs and numbers only; if a person must be distinguishable, use a keyed pseudonym (hash of project key + ID) and say it is not anonymisation.
4. **`DoseValue` always with its unit.** Decide Gy/cGy/% and absolute cm³ vs relative % explicitly; build thresholds in the plan's unit (`plan.TotalDose.Unit`) instead of assuming Gy.
5. **Writing is a governance boundary.** `[assembly: ESAPIScript(IsWriteable = true)]` and `Patient.BeginModifications()` only when the user asked for changes. Then: preview first (computed without writing), create **only new objects** with a recognisable prefix (e.g. `z`), prefer a copy of the structure set, never touch existing structures/plans, never call save yourself – the human decides on close. Full pattern: `references/writing-safely.md`.
6. **Standalone: one STA thread, one patient.** All ESAPI calls on the thread that created `Application`; `ClosePatient()` in `finally` before the next patient; never keep ESAPI objects after closing – copy plain values out.
7. **Test on a test patient of your own clinic, on a test or research system.** Never "try it on a patient this afternoon": a clean compile or run proves neither anatomy nor dose. Say this plainly when asked to skip testing. See `references/testing.md`.

## Structure every script the same way

```text
Script.Execute     entry point: check context, read, show window
<Core class>       all ESAPI work; returns plain data (strings, numbers, traffic lights)
<...View>          builds the window from that data (WPF, no ESAPI)
SelfTest.Execute   same core logic without a window, writes a report without identifiers
```

The split is what makes headless tests possible. Example and report pattern: `references/demo-structure.md`.

## Common traps (and the fix)

| Symptom | Cause | Fix |
|---|---|---|
| Single-file script: "Unexpected character '$'" / "Invalid expression term '.'" | C# 6+ syntax | rewrite in C# 5 (rule 1) |
| `SegmentVolume` operation throws on Boolean/margin | structures with different resolution (one high-resolution) | do the math on high-resolution helper copies (`z…` temp), remove them in `finally`; never convert the original |
| Script works in one clinic, crashes in another | hard-coded IDs, missing body type `EXTERNAL`, `First()` without guard | detect by DICOM type, `FirstOrDefault` + user-visible finding |
| DVH numbers off by 100 | cGy vs Gy, relative vs absolute volume | rule 4 |
| Standalone: access violation / stale objects | ESAPI object used after `ClosePatient()` or from a worker thread | rule 6 |
| Structure ID rejected | longer than 16 characters or already exists | cut and number, check `CanAddStructure` |
| Fresh EXE blocked by antivirus | unsigned, no identity, unknown reputation | traceable build with version info and manifest (`references/build-and-docs.md`); never rename, pack or self-exclude – involve IT |

## Before you call it done

- Compiles with the same language level as the target (C# 5 for single-file).
- Self-test ran headless on the test patient; for writing scripts, a fresh read-only session confirms what was saved.
- README of the script says: what it shows, read or write, what a test case needs, what was verified and what was **not**.
- CHANGELOG entry and version bump. "Builds without errors" is not "tested"; "tested" is not "clinically validated".
