"""Offline-Test der Python-Seite gegen den Stellvertreter (kein ESAPI, keine Patientendaten).

  python -m unittest discover -s 11_PythonEsapiTool\\_test -v
"""
import io
import json
import sys
from contextlib import redirect_stdout
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import plan_report  # noqa: E402

FAKE = HERE / "fake_plan_report_tool.py"


class PlanReportTests(unittest.TestCase):
    def setUp(self):
        self.work = Path(tempfile.mkdtemp(prefix="plan-report-test-"))

    def run_fake(self, patient, metrics=("PTV*:D95%", "Rectum:V60Gy"), timeout_s=30):
        request = plan_report.build_request(patient, "C1", "Plan1", list(metrics))
        return plan_report.run_tool(FAKE, request, self.work, timeout_s)

    def test_request_contains_context_and_metrics(self):
        request = plan_report.build_request("TEST-1", "C1", "Plan1", ["PTV*:D95%", "Rectum:V60Gy"])
        self.assertEqual(request["Metrics"][0], {"Structure": "PTV*", "Metric": "D95%"})
        self.assertTrue(request["RequestId"].startswith("py-"))

    def test_bad_metric_is_rejected_before_starting(self):
        with self.assertRaises(ValueError):
            plan_report.build_request("TEST-1", "C1", "Plan1", ["D95%"])

    def test_completed_run_returns_plan_and_metrics(self):
        result = self.run_fake("TEST-1")
        self.assertEqual(result["Status"], "completed")
        self.assertEqual(result["ProcessExitCode"], 0)
        self.assertEqual(result["Plan"]["Fractions"], 30)
        self.assertEqual([m["Metric"] for m in result["Metrics"]], ["D95%", "V60Gy"])
        self.assertIn("Plan C1 / Plan1", plan_report.format_result(result))

    def test_files_follow_request_result_convention(self):
        result = self.run_fake("TEST-1")
        self.assertTrue((self.work / (result["RequestId"] + ".request.json")).exists())
        self.assertTrue((self.work / (result["RequestId"] + ".result.json")).exists())
        self.assertFalse(list(self.work.glob("*.tmp")))

    def test_not_found_keeps_exit_code(self):
        result = self.run_fake("FAKE-MISSING")
        self.assertEqual((result["Status"], result["ExitCode"], result["ProcessExitCode"]), ("failed", 3, 3))

    def test_missing_result_file_still_gives_same_shape(self):
        result = self.run_fake("FAKE-NORESULT")
        self.assertEqual(result["Status"], "failed")
        self.assertEqual(result["ProcessExitCode"], 10)
        self.assertEqual(result["Metrics"], [])

    def test_timeout_is_reported(self):
        result = self.run_fake("FAKE-SLOW", timeout_s=1)
        self.assertEqual(result["Status"], "timeout")

    def test_foreign_values_are_absent_from_cli_and_json(self):
        for mode in ([], ["--json"]):
            with self.subTest(mode=mode), redirect_stdout(io.StringIO()) as output:
                code = plan_report.main(["--tool", str(FAKE), "--patient", "FAKE-OTHERID",
                                         "--course", "C1", "--plan", "Plan1",
                                         "--metric", "PTV*:D95%", "--work-dir", str(self.work)] + mode)
                self.assertEqual(code, 1)
                text = output.getvalue()
                self.assertNotIn("someone-else", text)
                self.assertNotIn("PTV_A", text)
                self.assertNotIn("Plan1", text)
                if mode:
                    result = json.loads(text)
                    self.assertTrue(result["RequestId"].startswith("py-"))
                    self.assertIsNone(result["ExitCode"])
                    self.assertEqual((result["Plan"], result["Metrics"]), ({}, []))

    def test_repeated_request_does_not_reuse_result(self):
        request = plan_report.build_request("TEST-1", "C1", "Plan1", ["PTV*:D95%"])
        self.assertEqual(plan_report.run_tool(FAKE, request, self.work)["Status"], "completed")
        path = self.work / (request["RequestId"] + ".result.json")
        first = path.read_bytes()
        repeated = plan_report.run_tool(FAKE, request, self.work)
        self.assertEqual((repeated["Status"], repeated["Metrics"]), ("failed", []))
        self.assertEqual(first, path.read_bytes())

    def test_unreadable_or_inconsistent_result_is_rejected(self):
        for patient, code in (("FAKE-BADJSON", 0), ("FAKE-EXIT", 10)):
            with self.subTest(patient=patient):
                result = self.run_fake(patient)
                self.assertEqual(result["ProcessExitCode"], code)
                self.assertEqual((result["Status"], result["Plan"], result["Metrics"]), ("failed", {}, []))

    def test_result_of_other_request_is_not_trusted(self):
        result = self.run_fake("FAKE-OTHERID")
        self.assertEqual(result["Status"], "failed")

    def test_result_contains_no_patient_id(self):
        result = self.run_fake("TEST-PATIENT-123")
        result_text = (self.work / (result["RequestId"] + ".result.json")).read_text(encoding="utf-8")
        self.assertNotIn("TEST-PATIENT-123", result_text)


if __name__ == "__main__":
    unittest.main()
