"""Stellvertreter für PlanReportTool.exe im Offline-Test: gleicher Datei-Vertrag, erfundene Werte, kein ESAPI.

Aufruf wie die EXE:  python fake_plan_report_tool.py <auftrag.request.json> <ergebnis.result.json>
Besondere Patienten-IDs steuern Fehlerfälle: FAKE-MISSING (Exit 3), FAKE-NORESULT (Exit 10 ohne Datei),
FAKE-SLOW (wartet 5 s, für das Zeitlimit), FAKE-OTHERID (Ergebnis mit fremder RequestId).
"""
import json
import sys
import time
from pathlib import Path

KNOWN = ("Dmean", "Dmax", "Dmin")


def main(argv):
    request_path, result_path = Path(argv[1]), Path(argv[2])
    request = json.loads(request_path.read_text(encoding="utf-8"))
    patient = request.get("PatientId", "")
    result = {"RequestId": request.get("RequestId", ""), "Status": "completed", "ExitCode": 0, "Message": "",
              "Plan": {}, "Metrics": [], "Tool": "fake"}
    if patient == "FAKE-NORESULT":
        return 10
    if patient == "FAKE-SLOW":
        time.sleep(5)
    if patient == "FAKE-OTHERID":
        result["RequestId"] = "someone-else"
    if patient == "FAKE-MISSING":
        result.update(Status="failed", ExitCode=3, Message="Plan nicht gefunden.")
    else:
        result["Plan"] = {"CourseId": request["CourseId"], "PlanId": request["PlanId"], "TotalDoseGy": 60.0,
                          "Fractions": 30, "TreatmentFields": 2, "MonitorUnits": 512.3, "MaxDoseGy": 63.1}
        for metric in request.get("Metrics", []):
            name = metric["Metric"]
            value = 57.2 if name.startswith("D") else 12.5
            result["Metrics"].append({"Structure": metric["Structure"], "StructureId": metric["Structure"].rstrip("*") + "_A",
                                      "Metric": name, "Value": value, "Unit": "%" if name.startswith("V") else "Gy", "Note": None})
    if patient == "FAKE-BADJSON":
        result_path.write_text("{", encoding="utf-8")
        return 0
    temp = result_path.with_suffix(".tmp")
    temp.write_text(json.dumps(result), encoding="utf-8")
    temp.replace(result_path)
    return 10 if patient == "FAKE-EXIT" else result["ExitCode"]


if __name__ == "__main__":
    sys.exit(main(sys.argv))
