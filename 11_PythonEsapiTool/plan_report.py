"""11_PythonEsapiTool – Python nutzt ein ESAPI-Standalone als Werkzeug (nur Standardbibliothek, nur lesend).

Auftrag rein, Ergebnis raus – wie beim Runner:
  1. Python schreibt <id>.request.json (Patient, Kurs, Plan, gewünschte DVH-Kennzahlen),
  2. startet PlanReportTool.exe mit beiden Pfaden und wartet (mit Zeitlimit),
  3. liest <id>.result.json (Status, Exit-Code, Plan-Kennzahlen, DVH-Werte – ohne Patienten-ID).

Beispiel (auf einem Rechner mit Eclipse/ESAPI, eigener Testpatient):
  python plan_report.py --tool App\\PlanReportTool.exe --patient <ID> --course C1 --plan Plan1 \\
         --metric "PTV*:D95%" --metric "PTV*:D2%" --metric "Rectum:V60Gy"

Das Python-Skript braucht selbst kein ESAPI: ESAPI läuft nur in der EXE. So bleibt Python frei für Auswertung,
Statistik oder Berichte – und die EXE wird über einen nachvollziehbaren Build-Weg gebaut und freigegeben.
"""
import argparse
import json
import subprocess
import sys
import tempfile
import time
import uuid
from pathlib import Path

EXIT_TEXT = {0: "ok", 2: "Auftrag ungültig", 3: "nicht gefunden", 10: "Fehler im Werkzeug"}


def build_request(patient_id, course_id, plan_id, metrics):
    """Auftrag als Dictionary. metrics: Liste von 'Struktur:Kennzahl', z. B. 'PTV*:D95%'."""
    rows = []
    for item in metrics:
        structure, _, metric = item.partition(":")
        if not structure or not metric:
            raise ValueError("Kennzahl bitte als Struktur:Kennzahl angeben, z. B. PTV*:D95%%: %r" % item)
        rows.append({"Structure": structure.strip(), "Metric": metric.strip()})
    return {
        "RequestId": "py-" + time.strftime("%Y%m%d-%H%M%S") + "-" + uuid.uuid4().hex[:8],
        "PatientId": patient_id,
        "CourseId": course_id,
        "PlanId": plan_id,
        "Metrics": rows,
    }


def tool_command(tool):
    """Startbefehl für das Werkzeug. Eine .py-Datei (z. B. der Stellvertreter im Test) läuft mit diesem Python."""
    tool = str(tool)
    return [sys.executable, tool] if tool.lower().endswith(".py") else [tool]


def _failure(request_id, message, process_code=None, status="failed"):
    return {"RequestId": request_id, "Status": status, "ExitCode": None,
            "ProcessExitCode": process_code, "Message": message, "Plan": {}, "Metrics": []}


def read_tool_result(request_id, result_path, exit_code):
    """Ordnet die Ergebnisdatei dem gestarteten Auftrag und seinem Prozessende zu."""
    try:
        result = json.loads(result_path.read_text(encoding="utf-8-sig"))
    except FileNotFoundError:
        return _failure(request_id, "Keine Ergebnisdatei (" + EXIT_TEXT.get(exit_code, "Exit %s" % exit_code) + ")", exit_code)
    except (OSError, ValueError):
        return _failure(request_id, "Ergebnisdatei nicht lesbar.", exit_code)
    if not isinstance(result, dict) or result.get("RequestId") != request_id:
        return _failure(request_id, "Ergebnis gehört zu einem anderen Auftrag", exit_code)
    if result.get("ExitCode") != exit_code or (result.get("Status") == "completed" and exit_code != 0):
        return _failure(request_id, "Ergebnisstatus und Exit-Code widersprechen sich.", exit_code)
    result["ProcessExitCode"] = exit_code
    if result.get("Status") != "completed":
        result["Plan"] = {}
        result["Metrics"] = []
    return result


def run_tool(tool, request, work_dir=None, timeout_s=300):
    """Schreibt den Auftrag, startet das Werkzeug, wartet und gibt das Ergebnis als Dictionary zurück.

    Das Ergebnis enthält zusätzlich 'ProcessExitCode'. Fehlt die Ergebnisdatei, wird ein Ergebnis mit
    Status 'failed' gebaut, damit der Aufrufer immer dieselbe Form bekommt.
    """
    work = Path(work_dir) if work_dir else Path(tempfile.mkdtemp(prefix="plan-report-"))
    work.mkdir(parents=True, exist_ok=True)
    request_path = work / (request["RequestId"] + ".request.json")
    result_path = work / (request["RequestId"] + ".result.json")
    if result_path.exists():
        return _failure(request["RequestId"], "Für diese Auftragskennung liegt bereits ein Ergebnis vor.")
    try:
        with request_path.open("x", encoding="utf-8") as stream:
            json.dump(request, stream, indent=2, ensure_ascii=False)
    except FileExistsError:
        return _failure(request["RequestId"], "Auftragskennung bereits verwendet. Einen neuen Auftrag anlegen.")

    try:
        process = subprocess.run(tool_command(tool) + [str(request_path), str(result_path)],
                                 timeout=timeout_s, capture_output=True, text=True)
    except subprocess.TimeoutExpired:
        return _failure(request["RequestId"], "Zeitlimit %d s überschritten" % timeout_s, status="timeout")
    except OSError as error:
        return _failure(request["RequestId"], "Werkzeug konnte nicht gestartet werden: %s" % error.strerror)
    exit_code = process.returncode
    return read_tool_result(request["RequestId"], result_path, exit_code)


def format_result(result):
    """Kurze Textausgabe für die Konsole."""
    lines = ["Status: %s (Exit %s)%s" % (result.get("Status"), result.get("ExitCode"),
                                          " – " + result["Message"] if result.get("Message") else "")]
    plan = result.get("Plan") or {}
    if plan:
        lines.append("Plan %s / %s: %s Gy in %s Fraktionen, %s Felder, %s MU, Dmax %s Gy" % (
            plan.get("CourseId"), plan.get("PlanId"), plan.get("TotalDoseGy"), plan.get("Fractions"),
            plan.get("TreatmentFields"), plan.get("MonitorUnits"), plan.get("MaxDoseGy")))
    for row in result.get("Metrics") or []:
        value = "–" if row.get("Value") is None else "%.2f %s" % (row["Value"], row.get("Unit", ""))
        note = "  (" + row["Note"] + ")" if row.get("Note") else ""
        lines.append("  %-12s %-8s %s%s" % (row.get("StructureId") or row.get("Structure"), row.get("Metric"), value, note))
    return "\n".join(lines)


def main(argv=None):
    parser = argparse.ArgumentParser(description="ESAPI-Standalone als Werkzeug aus Python aufrufen (nur lesend).")
    parser.add_argument("--tool", required=True, help="Pfad zu PlanReportTool.exe")
    parser.add_argument("--patient", required=True, help="ID eures Testpatienten")
    parser.add_argument("--course", required=True)
    parser.add_argument("--plan", required=True)
    parser.add_argument("--metric", action="append", default=[], help="Struktur:Kennzahl, z. B. PTV*:D95%%, Rectum:V60Gy")
    parser.add_argument("--work-dir", help="Ordner für Auftrag und Ergebnis (Standard: neuer Temp-Ordner)")
    parser.add_argument("--timeout", type=int, default=300)
    parser.add_argument("--json", action="store_true", help="Ergebnis als JSON ausgeben")
    args = parser.parse_args(argv)

    request = build_request(args.patient, args.course, args.plan, args.metric)
    result = run_tool(args.tool, request, args.work_dir, args.timeout)
    print(json.dumps(result, indent=2, ensure_ascii=False) if args.json else format_result(result))
    return 0 if result.get("Status") == "completed" else 1


if __name__ == "__main__":
    sys.exit(main())
