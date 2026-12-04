// 11_PythonEsapiTool – ESAPI-Standalone als Werkzeug für andere Programme (z. B. Python), nur lesend.
//
//   PlanReportTool.exe <auftrag.request.json> [<ergebnis.result.json>]
//
// Auftrag rein, Ergebnis raus – wie beim Runner: Der Aufrufer schreibt eine Auftragsdatei (Patient, Kurs, Plan,
// gewünschte DVH-Kennzahlen), startet die EXE und liest danach die Ergebnisdatei. Ohne zweiten Pfad entsteht
// <name>.result.json neben dem Auftrag. Die Ergebnisdatei enthält Status, Exit-Code, Plan-Kennzahlen und DVH-Werte –
// keine Patienten-ID, keinen Namen.
//
// Exit-Codes: 0 ok · 2 Auftrag ungültig · 3 Patient/Kurs/Plan/Struktur nicht gefunden · 10 Fehler.
// C# 5, x64, .NET 4.8. Gebaut wird mit build.ps1 (nachvollziehbare Programmidentität); ESAPI kommt aus Eclipse.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;
using EsapiApplication = VMS.TPS.Common.Model.API.Application;

[assembly: ESAPIScript(IsWriteable = false)]

namespace PlanReportTool
{
    public static class Program
    {
        public const int ExitOk = 0, ExitBadRequest = 2, ExitNotFound = 3, ExitError = 10;

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length < 1) { Console.Error.WriteLine("Aufruf: PlanReportTool.exe <auftrag.request.json> [<ergebnis.result.json>]"); return ExitBadRequest; }
            string requestPath = Path.GetFullPath(args[0]);
            string resultPath = args.Length > 1 ? Path.GetFullPath(args[1]) : ReportFiles.ResultPathFor(requestPath);
            var result = new ReportResult();
            try
            {
                ReportRequest request = ReportRequest.Parse(File.ReadAllText(requestPath, Encoding.UTF8));
                result.RequestId = request.RequestId;
                result.ExitCode = PlanReader.Fill(request, result);
            }
            catch (RequestException exception)
            {
                result.RequestId = exception.RequestId ?? result.RequestId;
                result.Fail(ExitBadRequest, "Auftrag ungültig: " + exception.Message);
            }
            catch (NotFoundException exception) { result.Fail(ExitNotFound, exception.Message); }
            catch (Exception exception) { result.Fail(ExitError, exception.GetType().Name + ": " + FirstLine(exception.Message)); }
            ReportFiles.Write(resultPath, result);
            return result.ExitCode;
        }

        internal static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            int cut = text.IndexOfAny(new[] { '\r', '\n' });
            return cut >= 0 ? text.Substring(0, cut) : text;
        }
    }

    // ---- ESAPI: Plan öffnen und Kennzahlen lesen ------------------------------------------------------------------

    internal static class PlanReader
    {
        public static int Fill(ReportRequest request, ReportResult result)
        {
            using (EsapiApplication app = EsapiApplication.CreateApplication())
            {
                Patient patient = app.OpenPatientById(request.PatientId);
                if (patient == null) throw new NotFoundException("Patient nicht gefunden.");
                try
                {
                    Course course = patient.Courses.FirstOrDefault(c => c.Id == request.CourseId);
                    if (course == null) throw new NotFoundException("Kurs nicht gefunden.");
                    PlanSetup plan = course.PlanSetups.FirstOrDefault(p => p.Id == request.PlanId);
                    if (plan == null) throw new NotFoundException("Plan nicht gefunden.");
                    if (plan.Dose == null) throw new NotFoundException("Plan hat keine berechnete Dosis.");
                    // Absolute Dosis anzeigen lassen: sonst liefert DoseMax3D bei relativer Darstellung Prozent statt Gy.
                    plan.DoseValuePresentation = DoseValuePresentation.Absolute;

                    result.Plan["CourseId"] = course.Id;
                    result.Plan["PlanId"] = plan.Id;
                    result.Plan["TotalDoseGy"] = Num(Gy(plan.TotalDose));
                    result.Plan["Fractions"] = plan.NumberOfFractions.HasValue ? (object)plan.NumberOfFractions.Value : null;
                    result.Plan["TreatmentFields"] = plan.Beams.Count(b => !b.IsSetupField);
                    result.Plan["MonitorUnits"] = Math.Round(plan.Beams.Where(b => !b.IsSetupField && !double.IsNaN(b.Meterset.Value)).Sum(b => b.Meterset.Value), 1);
                    result.Plan["MaxDoseGy"] = Num(Gy(plan.Dose.DoseMax3D));

                    foreach (MetricRequest metric in request.Metrics)
                    {
                        Structure structure = DvhMetrics.FindStructure(plan.StructureSet, metric.Structure);
                        if (structure == null) { result.AddMetric(metric, null, null, "Struktur nicht gefunden oder leer"); continue; }
                        DVHData dvh = plan.GetDVHCumulativeData(structure, DoseValuePresentation.Absolute, VolumePresentation.Relative, 0.01);
                        if (dvh == null) { result.AddMetric(metric, structure.Id, null, "Kein DVH"); continue; }
                        var curve = dvh.CurveData.Select(p => new DvhPoint(Gy(p.DoseValue), p.Volume)).ToList();
                        double value = DvhMetrics.Evaluate(metric.Metric, curve, Gy(dvh.MeanDose), Gy(dvh.MaxDose), Gy(dvh.MinDose), structure.Volume);
                        result.AddMetric(metric, structure.Id, value, null);
                    }
                    result.Status = "completed";
                    return Program.ExitOk;
                }
                finally
                {
                    app.ClosePatient();
                }
            }
        }

        private static object Num(double value) { return double.IsNaN(value) ? null : (object)Math.Round(value, 3); }

        /// <summary>DoseValue in Gy, unabhängig davon, ob das System in cGy oder Gy rechnet.</summary>
        private static double Gy(DoseValue dose)
        {
            if (double.IsNaN(dose.Dose) || dose.Unit == DoseValue.DoseUnit.Percent) return double.NaN;   // Prozent ist keine Dosis in Gy
            return dose.Unit == DoseValue.DoseUnit.cGy ? dose.Dose / 100.0 : dose.Dose;
        }
    }

    // ---- Ohne ESAPI testbar: Auftrag, Kennzahlen, Ergebnisdatei -------------------------------------------------

    public sealed class RequestException : Exception
    {
        public string RequestId { get; private set; }

        public RequestException(string message, string requestId = null) : base(message)
        {
            RequestId = requestId;
        }
    }
    public sealed class NotFoundException : Exception { public NotFoundException(string message) : base(message) { } }

    public sealed class MetricRequest
    {
        public string Structure;   // Struktur-ID oder Anfang mit *, z. B. "PTV*"
        public string Metric;      // Dmean, Dmax, Dmin, D95%, D2cc, V20Gy
    }

    public sealed class ReportRequest
    {
        public string RequestId = string.Empty;
        public string PatientId = string.Empty;
        public string CourseId = string.Empty;
        public string PlanId = string.Empty;
        public readonly List<MetricRequest> Metrics = new List<MetricRequest>();

        public static ReportRequest Parse(string json)
        {
            Dictionary<string, object> data;
            try { data = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>; }
            catch (ArgumentException) { throw new RequestException("kein gültiges JSON"); }
            if (data == null) throw new RequestException("kein JSON-Objekt");
            var request = new ReportRequest
            {
                RequestId = Text(data, "RequestId"),
                PatientId = Text(data, "PatientId"),
                CourseId = Text(data, "CourseId"),
                PlanId = Text(data, "PlanId")
            };
            if (request.PatientId.Length == 0 || request.CourseId.Length == 0 || request.PlanId.Length == 0)
                throw new RequestException("PatientId, CourseId und PlanId sind Pflicht", request.RequestId);
            object metrics;
            if (data.TryGetValue("Metrics", out metrics) && metrics is object[])
            {
                foreach (object item in (object[])metrics)
                {
                    var entry = item as Dictionary<string, object>;
                    if (entry == null) continue;
                    var metric = new MetricRequest { Structure = Text(entry, "Structure"), Metric = Text(entry, "Metric") };
                    if (metric.Structure.Length == 0 || !DvhMetrics.IsKnown(metric.Metric))
                        throw new RequestException("Kennzahl unbekannt: " + metric.Structure + " " + metric.Metric, request.RequestId);
                    request.Metrics.Add(metric);
                }
            }
            return request;
        }

        private static string Text(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture).Trim() : string.Empty;
        }
    }

    public struct DvhPoint
    {
        public readonly double DoseGy;
        public readonly double VolumePercent;
        public DvhPoint(double doseGy, double volumePercent) { DoseGy = doseGy; VolumePercent = volumePercent; }
    }

    public static class DvhMetrics
    {
        public static bool IsKnown(string metric)
        {
            if (string.IsNullOrEmpty(metric)) return false;
            if (metric == "Dmean" || metric == "Dmax" || metric == "Dmin") return true;
            double x;
            return (metric.StartsWith("D") && metric.EndsWith("%") && TryNumber(metric.Substring(1, metric.Length - 2), out x)) ||
                   (metric.StartsWith("D") && metric.EndsWith("cc") && TryNumber(metric.Substring(1, metric.Length - 3), out x)) ||
                   (metric.StartsWith("V") && metric.EndsWith("Gy") && TryNumber(metric.Substring(1, metric.Length - 3), out x));
        }

        /// <summary>Wertet eine Kennzahl auf der kumulativen DVH-Kurve aus (Dosis in Gy, Volumen in % der Struktur).</summary>
        public static double Evaluate(string metric, IList<DvhPoint> curve, double meanGy, double maxGy, double minGy, double structureCc)
        {
            if (metric == "Dmean") return Round(meanGy);
            if (metric == "Dmax") return Round(maxGy);
            if (metric == "Dmin") return Round(minGy);
            double x;
            if (metric.EndsWith("%") && TryNumber(metric.Substring(1, metric.Length - 2), out x)) return Round(DoseAtVolume(curve, x));
            if (metric.EndsWith("cc") && TryNumber(metric.Substring(1, metric.Length - 3), out x))
                return structureCc > 0 ? Round(DoseAtVolume(curve, 100.0 * x / structureCc)) : double.NaN;
            if (metric.EndsWith("Gy") && TryNumber(metric.Substring(1, metric.Length - 3), out x)) return Round(VolumeAtDose(curve, x));
            throw new RequestException("Kennzahl unbekannt: " + metric);
        }

        /// <summary>Höchste Dosis, die noch mindestens volumePercent der Struktur erhält (lineare Interpolation).</summary>
        public static double DoseAtVolume(IList<DvhPoint> curve, double volumePercent)
        {
            for (int i = 1; i < curve.Count; i++)
            {
                if (curve[i].VolumePercent <= volumePercent && curve[i - 1].VolumePercent >= volumePercent)
                {
                    double span = curve[i - 1].VolumePercent - curve[i].VolumePercent;
                    double t = span <= 0 ? 0 : (curve[i - 1].VolumePercent - volumePercent) / span;
                    return curve[i - 1].DoseGy + t * (curve[i].DoseGy - curve[i - 1].DoseGy);
                }
            }
            return volumePercent >= (curve.Count > 0 ? curve[0].VolumePercent : 100) ? (curve.Count > 0 ? curve[0].DoseGy : double.NaN) : 0;
        }

        /// <summary>Volumen in %, das mindestens doseGy erhält (lineare Interpolation).</summary>
        public static double VolumeAtDose(IList<DvhPoint> curve, double doseGy)
        {
            if (curve.Count == 0) return double.NaN;
            if (doseGy <= curve[0].DoseGy) return curve[0].VolumePercent;
            for (int i = 1; i < curve.Count; i++)
            {
                if (curve[i].DoseGy >= doseGy)
                {
                    double span = curve[i].DoseGy - curve[i - 1].DoseGy;
                    double t = span <= 0 ? 0 : (doseGy - curve[i - 1].DoseGy) / span;
                    return curve[i - 1].VolumePercent + t * (curve[i].VolumePercent - curve[i - 1].VolumePercent);
                }
            }
            return 0;
        }

        /// <summary>Struktur nach ID; "PTV*" nimmt die erste nicht leere Struktur, deren ID so beginnt.</summary>
        public static Structure FindStructure(StructureSet set, string pattern)
        {
            if (set == null || string.IsNullOrEmpty(pattern)) return null;
            var candidates = set.Structures.Where(s => !s.IsEmpty);
            if (pattern.EndsWith("*"))
            {
                string prefix = pattern.Substring(0, pattern.Length - 1);
                return candidates.Where(s => s.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Id).FirstOrDefault();
            }
            return candidates.FirstOrDefault(s => string.Equals(s.Id, pattern, StringComparison.OrdinalIgnoreCase));
        }

        private static bool TryNumber(string text, out double value)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static double Round(double value) { return double.IsNaN(value) ? double.NaN : Math.Round(value, 3); }
    }

    public sealed class ReportResult
    {
        public string RequestId = string.Empty;
        public string Status = "failed";
        public int ExitCode = Program.ExitError;
        public string Message = string.Empty;
        public readonly Dictionary<string, object> Plan = new Dictionary<string, object>();
        public readonly List<Dictionary<string, object>> Metrics = new List<Dictionary<string, object>>();

        public void Fail(int exitCode, string message)
        {
            Plan.Clear();
            Metrics.Clear();
            Status = exitCode == Program.ExitBadRequest ? "refused" : "failed";
            ExitCode = exitCode;
            Message = message;
        }

        public void AddMetric(MetricRequest request, string structureId, double? value, string note)
        {
            var row = new Dictionary<string, object>();
            row["Structure"] = request.Structure;
            row["StructureId"] = structureId;
            row["Metric"] = request.Metric;
            row["Value"] = value.HasValue && !double.IsNaN(value.Value) ? (object)value.Value : null;
            row["Unit"] = request.Metric.StartsWith("V") ? "%" : "Gy";
            row["Note"] = note;
            Metrics.Add(row);
        }
    }

    public static class ReportFiles
    {
        /// <summary>x.request.json -> x.result.json; sonst x.json -> x.result.json.</summary>
        public static string ResultPathFor(string requestPath)
        {
            string name = Path.GetFileName(requestPath);
            string stem = name.EndsWith(".request.json", StringComparison.OrdinalIgnoreCase)
                ? name.Substring(0, name.Length - ".request.json".Length) : Path.GetFileNameWithoutExtension(name);
            return Path.Combine(Path.GetDirectoryName(requestPath), stem + ".result.json");
        }

        /// <summary>Schreibt atomar (erst .tmp, dann umbenennen), damit der Aufrufer nie eine halbe Datei liest.</summary>
        public static void Write(string path, ReportResult result)
        {
            var data = new Dictionary<string, object>();
            data["RequestId"] = result.RequestId;
            data["Status"] = result.Status;
            data["ExitCode"] = result.ExitCode;
            data["Message"] = result.Message;
            data["Plan"] = result.Plan;
            data["Metrics"] = result.Metrics;
            data["Tool"] = "PlanReportTool 1.0";
            data["FinishedUtc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string json = new JavaScriptSerializer().Serialize(data);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }
}
