# 11 – Python uses an ESAPI standalone as a tool

A Python script needs plan metrics from Eclipse, for example for an evaluation, a statistic or a report. But ESAPI exists only in .NET. The solution here: A small **ESAPI standalone EXE** becomes a tool with a fixed file contract. **Python writes a request, starts the EXE and reads the result.** This is the same principle as the Runner: request file in, result file out, with status and exit code.

> Demo code, not cleared for clinical use. Read-only. Use it only in a test or research system, with a test patient from your site.

## Workflow

```text
plan_report.py ──writes──► py-<time>-<id>.request.json  (patient, course, plan, metrics)
       │
       └──starts──► PlanReportTool.exe <request> <result>   (own ESAPI session, read-only)
                          │
plan_report.py ◄──reads── py-<time>-<id>.result.json   (status, ExitCode, plan metrics, DVH values – without patient ID)
```

| File | Content |
|---|---|
| `PlanReportTool.cs` | Standalone (C# 5): read request, open plan, calculate DVH metrics, write result atomically |
| `plan_report.py` | Caller in Python, **standard library only**: build request, start EXE with a time limit, read result |
| `beispiel.request.json` | Example request for viewing and for your own tests (replace the placeholders) |
| `build.ps1`, `versionInfo.json`, `app.config` | Traceable build of the EXE (program identity, local build folder, manifest) |
| `_test\Test-Offline.ps1` | Offline test without Eclipse. Python tests run against a stand-in (`_test\fake_plan_report_tool.py`) |

## Metrics

`structure:metric`, with the structure as an ID or as a prefix with `*` (e.g. `PTV*` = first non-empty structure that starts this way):

| Metric | Meaning |
|---|---|
| `Dmean`, `Dmax`, `Dmin` | Mean, maximum, minimum dose in Gy |
| `D95%`, `D2%` | Dose that at least 95 % or 2 % of the volume receives (Gy) |
| `D2cc` | Dose to the hottest 2 cm³ (Gy) |
| `V20Gy` | Volume fraction receiving at least 20 Gy (%) |

The values come from the cumulative DVH curve (`GetDVHCumulativeData`, absolute dose, relative volume) and are linearly interpolated. Dose is output in Gy, regardless of the system setting (cGy or Gy).

## Core piece

```python
request = build_request("<test patient>", "C1", "Plan1", ["PTV*:D95%", "Rectum:V60Gy"])
result = run_tool(r"App\PlanReportTool.exe", request, timeout_s=300)
if result["Status"] == "completed":
    for row in result["Metrics"]:
        print(row["StructureId"], row["Metric"], row["Value"], row["Unit"])
else:
    print("Fehler:", result["ExitCode"], result["Message"])  # "Fehler" = error
```

`run_tool` always returns the same shape, even on a timeout or a missing result file. The result file must belong to the current request. If the ID is foreign or the exit code contradicts the result, Python reports an error and outputs neither plan nor measured values. A second call with the same ID in the same work folder leaves the first result untouched.

## Getting started with Python 3 only

Open a console in the unpacked workshop folder, next to START_HERE.html. Change to the source folder and start the tests:

```text
cd ScriptingSummit_1.3.2
python -B -m unittest discover -s 11_PythonEsapiTool/_test -v
```

If you already opened the README of the source package in the package root, start with the second line. Expect twelve tests and the output OK. A stand-in program takes the role of ESAPI. The PowerShell test run named further below also includes checks with the ESAPI libraries.

### Look at a response yourself

In the source folder, this call starts the supplied stand-in program. All IDs and values are invented.

```text
python 11_PythonEsapiTool/plan_report.py --tool 11_PythonEsapiTool/_test/fake_plan_report_tool.py --patient TEST-1 --course C1 --plan Plan1 --metric PTV*:D95% --json
```

On success, the output shows `Status: completed` and the synthetic metric. Now replace only `TEST-1` with `FAKE-OTHERID`: the output then shows `Status: failed`, a message and empty data fields. This failure case lets you check the assignment to the specific request.

## Try it

1. **Build** (a computer with .NET 4.8 and the ESAPI libraries of your Eclipse installation):

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File 11_PythonEsapiTool\build.ps1 -EsapiFolder "C:\Program Files (x86)\Varian\RTM\18.0\esapi\API"
   ```

   Result: `11_PythonEsapiTool\App\PlanReportTool.exe` with `build-manifest.json`. Before that, set the company in `versionInfo.json` to your site. If the antivirus software flags the EXE, do not work around it. Clarify it with IT.
2. **Approval:** Whether Eclipse must approve standalone programs you built yourself is something you clarify with your Eclipse administrator.
3. **Call** on a computer with Eclipse/ESAPI:

   ```powershell
   python 11_PythonEsapiTool\plan_report.py --tool 11_PythonEsapiTool\App\PlanReportTool.exe --patient <test patient> --course <course> --plan <plan> --metric "PTV*:D95%" --metric "PTV*:D2%"
   ```

   `--json` prints the complete result. `--work-dir` puts request and result in a fixed folder.
4. **Check without Eclipse:** `powershell -NoProfile -File 11_PythonEsapiTool\_test\Test-Offline.ps1` (expected: 12 check steps pass, including 12 Python tests).

For an invalid metric, C# source version 1.0.2 returns the request ID it read, with the status `refused`. The offline test checks this transition with the check library and the Python reader.

## Exit codes

| Code | Status | Meaning |
|---|---|---|
| 0 | `completed` | Metrics read |
| 2 | `refused` | Request invalid (required field missing, metric unknown) |
| 3 | `failed` | Patient, course, plan or dose not found |
| 10 | `failed` | Other error (type and first line of the message in the result) |

Structures that are missing or empty do not abort the run. The metric then appears with `Value: null` and a note in the result.

## Limits

- One request = one plan. For many plans, Python calls the tool several times. Each EXE opens its own ESAPI session.
- The request file contains the patient ID. Put it only in a protected folder and delete it after use. The result file does not contain it.
- Writing is deliberately not provided for here (`IsWriteable = false`).
