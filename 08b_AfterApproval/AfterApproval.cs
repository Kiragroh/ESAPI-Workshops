// ============================================================================================
// 08b_AfterApproval – Tag 2, Freigabe als Auslöser (2/2): NACH der Planungsfreigabe die Folgeschritte planen. Trockenlauf.
//
// Idee: Die ärztliche Planungsfreigabe ist ein Ereignis. Daraus folgt eine Kaskade – Bericht, Ablage in ARIA,
//   Langzeitarchiv/ePA, DICOM-Export für die unabhängige Dosisnachrechnung, BCM, bei Bedarf ein Messtermin und
//   der Abschluss von CarePath-Aufgaben. Dieses Skript erkennt freigegebene Pläne und gibt die Kaskade als
//   Jobliste aus. Es führt KEINEN Schritt aus: kein Schreiben nach ARIA/FHIR, kein Versand, kein Export.
//
// Lernziele
//   - Freigabe lesend erkennen: PlanSetup.ApprovalHistory (Status, Zeitpunkt) statt nur ApprovalStatus
//   - Idempotent planen: Schlüssel aus Plan-UID + Freigabezeitpunkt. Wer zweimal läuft, erzeugt keine Doppelaufträge
//   - Jeder Schritt hinter einem Schalter (wie 05b): hier alle aus, und es gibt keinen Ausführungscode
//   - Bedingungen sichtbar machen: z. B. Messtermin nur bei IMRT/VMAT oder hoher Einzeldosis (Demo-Regel)
//
// Drei Wege zum Auslöser, ein Kern (Cascade + Plan):
//   - ApprovalExtension.PostPromote – der echte Einstieg in Eclipse/ESAPI 18: Eclipse ruft ihn nach erfolgreicher Freigabe
//     auf. Hier schreibt er nur ein Trockenlauf-Protokoll (lokale CSV) mit der Jobliste. Keine dosimetrische Änderung,
//     kein Schreibweg aktiv. Signierte Binär-Erweiterung, Ablage in System Scripts\Extensions, Freigabe und Registrierung
//     in RT Administration entscheiden Physik/IT, nicht diese Demo.
//   - Script.Execute – Plug-in-Fenster für einen Patienten: Freigaben aus PlanSetup.ApprovalHistory, sonst Vorführmodus.
//   - approved_plans.sql – Watcher ohne Eclipse (ARIA-Statusspalten, nur lesend): für Systeme ohne v18 oder für
//     Freigaben außerhalb des Assistenten.
// Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge: 1) ApprovalExtension.PostPromote  2) AfterApproval.Cascade (Schritte und Bedingungen)  3) Plan (Jobliste)
//   4) AfterApproval.Find (Auslöser im Plug-in)
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Summit;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

namespace VMS.TPS
{
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            if (context.Patient == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Patienten öffnen.", "Nach der Freigabe");
                return;
            }
            AfterApprovalView.Build(AfterApproval.Analyse(context.Patient, AfterApproval.OpenedPlan(context))).ShowDialog();
        }
    }

    /// <summary>
    /// Approval Extension (Eclipse/ESAPI 18): PostPromote läuft nach der erfolgreichen Freigabe, die Pläne sind schon
    /// gespeichert. Blockieren kann er nichts mehr (das gehört in PrePromote, siehe 08a). Hier nur: Ereignis bilden,
    /// Jobliste planen, als Trockenlauf protokollieren. Wirft nie – ein Fehler hier darf die Freigabe nicht stören.
    /// </summary>
    public class ApprovalExtension
    {
        public ApprovalExtension() { }

        public ApprovalExtension(User user, IntPtr parentWindowHandle) { }

        /// <summary>08b prüft nichts vor der Freigabe; null = keine Meldung im Assistenten.</summary>
        public PlanValidationResult PrePromote(PlanSetupApprovalStatus newStatus, IEnumerable<PlanSetup> plans) { return null; }

        public void PostPromote(PlanSetupApprovalStatus newStatus, IEnumerable<PlanSetup> plans, PlanValidationResult results)
        {
            if (newStatus != PlanSetupApprovalStatus.PlanningApproved) return;
            try
            {
                var result = new AfterApprovalResult();
                HashSet<string> journal = AfterApproval.ReadJournal();
                result.Journal = journal.Count;
                foreach (PlanSetup plan in plans ?? Enumerable.Empty<PlanSetup>())
                {
                    ApprovalEvent e = AfterApproval.FromPromote(plan);
                    result.Events.Add(e);
                    result.Jobs.AddRange(AfterApproval.Plan(e, journal));
                }
                result.Plans = result.Events.Count;
                AfterApproval.WriteProtocol(result, results);
            }
            catch (Exception)
            {
                // Bewusst geschluckt: Nach dem Commit ist die Freigabe gültig; das Protokoll ist Beiwerk.
            }
        }
    }

    /// <summary>Ein Freigabe-Ereignis: welcher Plan, wann, mit welchem Schlüssel. Simulated = Vorführmodus.</summary>
    internal sealed class ApprovalEvent
    {
        public PlanSetup Plan;
        public string CourseId, PlanId, Status;
        public DateTime When;
        public bool Simulated;
        public string Key;   // aus Plan-UID + Zeitpunkt; zeigt die UID selbst nicht
    }

    /// <summary>Ein Schritt der Kaskade. Enabled ist der Schalter; Condition liefert null (gilt) oder den Grund fürs Überspringen.</summary>
    internal sealed class CascadeStep
    {
        public string Code, Name, Target, Rule;
        public bool Enabled;
        public Func<ApprovalEvent, string> Condition;
    }

    internal sealed class Job
    {
        public ApprovalEvent Event;
        public CascadeStep Step;
        public string Key, State;
        public Light Light;
    }

    internal sealed class AfterApprovalResult
    {
        public int Plans;
        public List<ApprovalEvent> Events = new List<ApprovalEvent>();
        public List<Job> Jobs = new List<Job>();
        public bool Simulated;
        public int Journal;
    }

    internal static class AfterApproval
    {
        /// <summary>Hauptschalter der Kaskade. In dieser Fassung aus – und es gibt keinen Code, der etwas ausführt.</summary>
        public static readonly bool CascadeEnabled = false;

        // ---- Demo-Regel für den Messtermin (bitte durch das eigene Haus-QA-Konzept ersetzen) --------
        public const double HighDosePerFractionGy = 5.0;

        /// <summary>Die Kaskade in Reihenfolge. Jeder Schritt mit eigenem Schalter (alle aus).</summary>
        public static readonly CascadeStep[] Cascade =
        {
            new CascadeStep { Code = "report",   Name = "Prüfbericht erzeugen",          Target = "08a-Bericht (HTML/PDF)",              Rule = "immer",                         Enabled = false, Condition = e => null },
            new CascadeStep { Code = "aria-doc", Name = "Bericht in ARIA ablegen",       Target = "FHIR DocumentReference",              Rule = "nach „Prüfbericht“",             Enabled = false, Condition = e => null },
            new CascadeStep { Code = "archive",  Name = "Langzeitarchiv / ePA",          Target = "Archiv-Schnittstelle des Hauses",     Rule = "nach Ablage in ARIA",           Enabled = false, Condition = e => null },
            new CascadeStep { Code = "dicom",    Name = "DICOM-Export Secondary Dose",   Target = "CT, RTSTRUCT, RTPLAN, RTDOSE (wie 05b)", Rule = "immer",                      Enabled = false, Condition = e => null },
            new CascadeStep { Code = "bcm",      Name = "BCM-Abgleich",                  Target = "Ausfallkonzept (Stand je Plan)",      Rule = "immer",                         Enabled = false, Condition = e => null },
            new CascadeStep { Code = "qa",       Name = "Messtermin anlegen",            Target = "FHIR Appointment",                    Rule = "IMRT/VMAT oder ≥ " + HighDosePerFractionGy.ToString("0", CultureInfo.InvariantCulture) + " Gy/Fx", Enabled = false, Condition = NeedsMeasurement },
            new CascadeStep { Code = "carepath", Name = "CarePath-Aufgaben abschließen", Target = "FHIR Task",                           Rule = "immer, zuletzt",                Enabled = false, Condition = e => null },
        };

        /// <summary>Auslöser + Jobliste für einen Patienten. Liest nur.</summary>
        /// <summary>
        /// Der geöffnete Plan, falls es einen gibt. Im reinen Patienten-Kontext (z. B. über den Runner) wirft
        /// ScriptContext.PlanSetup eine NullReferenceException statt null zu liefern – nativ beobachtet am 19.11.2026.
        /// </summary>
        public static PlanSetup OpenedPlan(ScriptContext context)
        {
            try { return context.PlanSetup; }
            catch (Exception) { return null; }
        }

        public static AfterApprovalResult Analyse(Patient patient, PlanSetup opened)
        {
            var result = new AfterApprovalResult();
            List<PlanSetup> plans = patient.Courses.SelectMany(c => c.PlanSetups).ToList();
            result.Plans = plans.Count;
            result.Events = Find(plans);
            if (result.Events.Count == 0)
            {
                // Vorführmodus: Kein Plan ist freigegeben (typisch für einen Testpatienten). Dann tun wir so, als wäre
                // der geöffnete Plan eben freigegeben worden – deutlich als „simuliert“ markiert.
                PlanSetup demo = opened ?? plans.Where(p => p.IsDoseValid).OrderBy(p => p.Course.Id).ThenBy(p => p.Id).FirstOrDefault();
                if (demo != null)
                {
                    result.Events.Add(NewEvent(demo, "PlanningApproved (simuliert)", DateTime.Now, true));
                    result.Simulated = true;
                }
            }
            HashSet<string> journal = ReadJournal();
            result.Journal = journal.Count;
            foreach (ApprovalEvent e in result.Events) result.Jobs.AddRange(Plan(e, journal));
            return result;
        }

        /// <summary>
        /// Freigegebene Pläne finden: der jüngste Eintrag „PlanningApproved“ im Freigabeverlauf. Danach kann der Plan
        /// schon weiter sein (TreatmentApproved, behandelt) – Auslöser bleibt die Planungsfreigabe mit ihrem Zeitpunkt.
        /// </summary>
        public static List<ApprovalEvent> Find(IEnumerable<PlanSetup> plans)
        {
            var events = new List<ApprovalEvent>();
            foreach (PlanSetup plan in plans)
            {
                if (plan.ApprovalStatus == PlanSetupApprovalStatus.UnApproved || plan.ApprovalStatus == PlanSetupApprovalStatus.Rejected
                    || plan.ApprovalStatus == PlanSetupApprovalStatus.Retired) continue;
                ApprovalHistoryEntry[] approvals = plan.ApprovalHistory
                    .Where(h => h.ApprovalStatus == PlanSetupApprovalStatus.PlanningApproved).OrderBy(h => h.ApprovalDateTime).ToArray();
                if (approvals.Length == 0) continue;
                events.Add(NewEvent(plan, plan.ApprovalStatus.ToString(), approvals[approvals.Length - 1].ApprovalDateTime, false));
            }
            return events.OrderBy(e => e.When).ToList();
        }

        /// <summary>
        /// Ereignis aus PostPromote: Zeitpunkt aus dem Freigabeverlauf (jüngstes PlanningApproved), sonst jetzt.
        /// So ergibt PostPromote denselben Schlüssel wie später der Watcher oder das Plug-in – kein Doppelauftrag.
        /// </summary>
        public static ApprovalEvent FromPromote(PlanSetup plan)
        {
            DateTime when = DateTime.Now;
            try
            {
                ApprovalHistoryEntry[] approvals = plan.ApprovalHistory
                    .Where(h => h.ApprovalStatus == PlanSetupApprovalStatus.PlanningApproved).OrderBy(h => h.ApprovalDateTime).ToArray();
                if (approvals.Length > 0) when = approvals[approvals.Length - 1].ApprovalDateTime;
            }
            catch (Exception) { }
            return NewEvent(plan, "PlanningApproved (PostPromote)", when, false);
        }

        /// <summary>
        /// Trockenlauf-Protokoll von PostPromote: je Job eine Zeile in %LOCALAPPDATA%\ScriptingSummit\after-approval\
        /// protocol-JJJJMMTT.csv, dazu die Zahl der PrePromote-Meldungen. Lokal, ohne Patientenname und -ID.
        /// Das ist der einzige Schreibvorgang; er geht nicht nach ARIA/FHIR und startet keinen Schritt.
        /// </summary>
        public static string WriteProtocol(AfterApprovalResult r, PlanValidationResult validation)
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScriptingSummit", "after-approval");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "protocol-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".csv");
            string checks = validation == null ? "keine" : validation.ErrorCount + " Fehler/" + validation.WarningCount + " Warnungen/" + validation.InfoCount + " Infos";
            var sb = new StringBuilder();
            if (!File.Exists(path)) sb.Append("Protokolliert;Ereignis;Kurs;Plan;Freigabe;PrePromote;Schritt;Ziel;Zustand;Job-Schlüssel\r\n");
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            foreach (Job j in r.Jobs)
                sb.Append(string.Join(";", new[] { now, j.Event.Key, j.Event.CourseId, j.Event.PlanId, j.Event.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    checks, j.Step.Name, j.Step.Target, j.State, j.Key }.Select(c => (c ?? "").Replace(";", ","))) + "\r\n");
            File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
            return path;
        }

        private static ApprovalEvent NewEvent(PlanSetup plan, string status, DateTime when, bool simulated)
        {
            return new ApprovalEvent
            {
                Plan = plan, CourseId = plan.Course.Id, PlanId = plan.Id, Status = status, When = when, Simulated = simulated,
                Key = Hash(plan.UID + "|" + when.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture))
            };
        }

        /// <summary>Jobliste für ein Ereignis: je Schritt Schlüssel und Zustand. Schon im Journal = erledigt (idempotent).</summary>
        public static List<Job> Plan(ApprovalEvent e, HashSet<string> journal)
        {
            var jobs = new List<Job>();
            foreach (CascadeStep step in Cascade)
            {
                var job = new Job { Event = e, Step = step, Key = e.Key + "/" + step.Code };
                string skip = step.Condition(e);
                if (journal.Contains(job.Key)) { job.State = "schon erledigt (Journal)"; job.Light = Light.Ok; }
                else if (skip != null) { job.State = "entfällt: " + skip; job.Light = Light.None; }
                else if (!CascadeEnabled || !step.Enabled) { job.State = "würde ausgeführt – Schalter aus"; job.Light = Light.Info; }
                else { job.State = "bereit"; job.Light = Light.Warn; }   // nicht erreichbar, solange alles aus ist
                jobs.Add(job);
            }
            return jobs;
        }

        /// <summary>Demo-Regel: patientenbezogene Messung bei modulierten Feldern oder hoher Einzeldosis.</summary>
        private static string NeedsMeasurement(ApprovalEvent e)
        {
            List<Beam> fields = e.Plan.Beams.Where(b => !b.IsSetupField).ToList();
            bool modulated = fields.Any(b => b.MLCPlanType == MLCPlanType.DoseDynamic || b.MLCPlanType == MLCPlanType.VMAT);
            double perFraction = e.Plan.DosePerFraction.Unit == DoseValue.DoseUnit.cGy ? e.Plan.DosePerFraction.Dose / 100.0 : e.Plan.DosePerFraction.Dose;
            if (modulated || perFraction >= HighDosePerFractionGy) return null;
            return "keine modulierten Felder, Einzeldosis " + perFraction.ToString("0.00", CultureInfo.InvariantCulture) + " Gy";
        }

        /// <summary>
        /// Journal der erledigten Jobs (eine Zeile je Job-Schlüssel), nur gelesen. Ein echter Dienst schreibt hier nach
        /// jedem erfolgreichen Schritt – diese Fassung schreibt nie.
        /// </summary>
        public static string JournalPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScriptingSummit", "after-approval-journal.txt");
        }

        public static HashSet<string> ReadJournal()
        {
            try
            {
                string path = JournalPath();
                return File.Exists(path) ? new HashSet<string>(File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0)) : new HashSet<string>();
            }
            catch (Exception) { return new HashSet<string>(); }
        }

        /// <summary>Jobliste als CSV (Semikolon, UTF-8) – ohne Patientenname und -ID.</summary>
        public static string Csv(AfterApprovalResult r)
        {
            var sb = new StringBuilder("Ereignis;Simuliert;Kurs;Plan;Freigabe;Schritt;Ziel;Bedingung;Zustand;Job-Schlüssel\r\n");
            foreach (Job j in r.Jobs)
                sb.Append(string.Join(";", new[] { j.Event.Key, j.Event.Simulated ? "ja" : "nein", j.Event.CourseId, j.Event.PlanId,
                    j.Event.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), j.Step.Name, j.Step.Target, j.Step.Rule, j.State, j.Key }
                    .Select(c => (c ?? "").Replace(";", ","))) + "\r\n");
            return sb.ToString();
        }

        public static string SaveCsv(AfterApprovalResult r)
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ScriptingSummit-Export");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "Nach-der-Freigabe_Jobliste_" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
            File.WriteAllText(path, Csv(r), new UTF8Encoding(true));
            return path;
        }

        private static string Hash(string text)
        {
            using (SHA256 sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Take(8).Select(b => b.ToString("x2")));
        }
    }

    internal static class AfterApprovalView
    {
        public static readonly string[] EventHeaders = { "Kurs", "Plan", "Status", "Planungsfreigabe", "Schlüssel" };
        public static readonly string[] JobHeaders = { "Plan", "Schritt", "Ziel", "Bedingung", "Zustand" };
        public const string CascadeOff = "In dieser Vorführfassung deaktiviert: Es gibt keinen Code, der einen Schritt ausführt.";
        public const string Status = "Tag 2 · 08b  ·  nur lesen, Trockenlauf  ·  kein Schreiben nach ARIA/FHIR, kein Versand, kein Export";

        public static string Trigger(AfterApprovalResult r)
        {
            if (r.Events.Count == 0) return r.Plans + " Pläne gelesen, keine Planungsfreigabe gefunden und kein Plan für den Vorführmodus.";
            if (r.Simulated) return r.Plans + " Pläne gelesen, keine Planungsfreigabe gefunden. Vorführmodus: Plan " + r.Events[0].PlanId + " gilt als eben freigegeben (simuliert).";
            return r.Plans + " Pläne gelesen, " + r.Events.Count + " mit Planungsfreigabe. " + r.Jobs.Count(j => j.Light == Light.Info) + " Jobs würden ausgeführt.";
        }

        public static SummitWindow Build(AfterApprovalResult r)
        {
            var window = new SummitWindow("Nach der Freigabe", "Trockenlauf  ·  Journal: " + r.Journal + " erledigte Jobs", 960, 780);
            window.AddCard("Auslöser", Ui.Notice(r.Simulated ? Light.Warn : r.Events.Count > 0 ? Light.Ok : Light.Info, Trigger(r)));
            window.AddCard("Freigaben", Ui.Table(EventHeaders, EventRows(r), null));
            window.AddCard("Kaskade (Jobliste)", Ui.Table(JobHeaders, JobRows(r), r.Jobs.Select(j => j.Light).ToList()));
            var run = Ui.Check("Kaskade ausführen", false);
            run.IsEnabled = false;
            window.AddCard("Ausführen", Ui.Stack(run, Ui.Notice(Light.Info, CascadeOff)));
            window.SetStatus(Status);
            window.AddButton("Jobliste speichern", true, delegate
            {
                try { window.AddCard("Jobliste", Ui.Notice(Light.Ok, "Gespeichert: " + AfterApproval.SaveCsv(r))); }
                catch (Exception exception) { window.AddCard("Jobliste", Ui.Notice(Light.Fail, "Nicht gespeichert: " + exception.Message)); }
            });
            window.AddButton("Schließen", false, window.Close);
            return window;
        }

        public static string ToJson(AfterApprovalResult r)
        {
            return Json.View("08b_AfterApproval", "Nach der Freigabe", "Trockenlauf", new[]
            {
                Json.NoticeCard("Auslöser", r.Simulated ? Light.Warn : r.Events.Count > 0 ? Light.Ok : Light.Info, Trigger(r)),
                Json.TableCard("Freigaben", EventHeaders, EventRows(r), null, null),
                Json.TableCard("Kaskade (Jobliste)", JobHeaders, JobRows(r), r.Jobs.Select(j => j.Light).ToList(), null),
                Json.NoticeCard("Ausführen", Light.Info, "☐ Kaskade ausführen (ausgegraut) – " + CascadeOff)
            }, Status, "Jobliste speichern", "Schließen");
        }

        private static List<string[]> EventRows(AfterApprovalResult r)
        {
            return r.Events.Select(e => new[] { e.CourseId, e.PlanId, e.Status, e.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), e.Key }).ToList();
        }

        private static List<string[]> JobRows(AfterApprovalResult r)
        {
            return r.Jobs.Select(j => new[] { j.Event.PlanId, j.Step.Name, j.Step.Target, j.Step.Rule, j.State }).ToList();
        }
    }

    /// <summary>Einstieg ohne Fenster für automatische Tests. Speichert keine Jobliste, schreibt kein Journal.</summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("08b_AfterApproval");
            try
            {
                if (context.Patient == null)
                {
                    report.Add(Light.Fail, "context", "kein Patient im Kontext");
                }
                else
                {
                    AfterApprovalResult r = AfterApproval.Analyse(context.Patient, AfterApproval.OpenedPlan(context));
                    report.Add("plans", r.Plans);
                    report.Add(r.Simulated ? Light.Warn : Light.Ok, "approval_events", r.Events.Count(e => !e.Simulated));
                    report.Add("simulated", r.Simulated);
                    report.Add("jobs", r.Jobs.Count);
                    report.Add("jobs_would_run", r.Jobs.Count(j => j.Light == Light.Info));
                    report.Add("jobs_skipped_condition", r.Jobs.Count(j => j.State.StartsWith("entfällt")));
                    report.Add("jobs_in_journal", r.Jobs.Count(j => j.State.StartsWith("schon")));
                    report.Add(r.Jobs.All(j => j.State != "bereit") ? Light.Ok : Light.Fail, "cascade_enabled", AfterApproval.CascadeEnabled);
                    report.Add(r.Jobs.Select(j => j.Key).Distinct().Count() == r.Jobs.Count ? Light.Ok : Light.Fail, "job_keys_unique", r.Jobs.Count);
                    string csv = AfterApproval.Csv(r);
                    report.Add(csv.Contains(context.Patient.Id) ? Light.Fail : Light.Ok, "joblist_without_patient_id", true);
                    SummitWindow window = AfterApprovalView.Build(r);
                    report.Add(Light.Ok, "window_layout_height", Math.Round(window.ProbeLayout()));
                    window.Close();
                    report.SetView(AfterApprovalView.ToJson(r));
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
            }
            report.Save();
        }
    }
}

// <SummitUi-Embed>  Eingebettetes UI-Kit - musst du nicht lesen; nicht hier aendern (Quelle: _shared/SummitUi.cs)
namespace Summit
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Media;
    using System.Windows.Threading;

    /// <summary>Ampel: Ok = grün, Warn = gelb, Fail = rot, Info = blau (auch "läuft gerade"), None = neutral.</summary>
    internal enum Light { None, Ok, Warn, Fail, Info }

    /// <summary>Farben und Bausteine. Alles statisch: Ui.Card(...), Ui.Table(...), Ui.Notice(...).</summary>
    internal static class Ui
    {
        public const string KitVersion = "1.0";

        public static readonly Brush Blue = Hex("#008AC9");    // Fensterfläche
        public static readonly Brush Violet = Hex("#7B4C9D");  // Akzent, Hauptaktion
        public static readonly Brush Ink = Hex("#243357");     // Kartenkopf, Text
        public static readonly Brush Muted = Hex("#607181");   // Nebentext
        public static readonly Brush Line = Hex("#DBE3E9");    // Linien
        public static readonly Brush Panel = Hex("#EEF3F7");   // Kartenfläche
        public static readonly Brush Ok = Hex("#2E9E5B");
        public static readonly Brush Warn = Hex("#E6A100");
        public static readonly Brush Fail = Hex("#D0393E");

        public static readonly Brush Disabled = Hex("#E3E9EE");   // Fläche ausgegrauter Knöpfe

        /// <summary>
        /// Knopf mit eigener, schlichter Vorlage (Rahmen + Text). Farben setzt Paint – auch ausgegraut lesbar.
        /// Der Inhalt bleibt ein Text, damit vorhandener Code (button.Content = "…") weiter funktioniert.
        /// </summary>
        public static Button FlatButton(string text, bool primary)
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            var button = new Button
            {
                Content = text, MinWidth = 110, Padding = new Thickness(12, 5, 12, 5), BorderThickness = new Thickness(1),
                Template = new ControlTemplate(typeof(Button)) { VisualTree = border },
                Cursor = System.Windows.Input.Cursors.Hand
            };
            Paint(button, primary);
            button.IsEnabledChanged += delegate { Paint(button, primary); };
            button.MouseEnter += delegate { if (button.IsEnabled) button.Opacity = 0.85; };
            button.MouseLeave += delegate { button.Opacity = 1.0; };
            return button;
        }

        private static void Paint(Button button, bool primary)
        {
            button.FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal;
            if (!button.IsEnabled)
            {
                button.Background = Disabled;
                button.Foreground = Muted;
                button.BorderBrush = Line;
                button.Opacity = 1.0;
                return;
            }
            button.Background = primary ? Violet : Brushes.White;
            button.Foreground = primary ? Brushes.White : Ink;
            button.BorderBrush = primary ? Violet : Line;
        }

        public static Brush Hex(string value)
        {
            var brush = (Brush)new BrushConverter().ConvertFromString(value);
            brush.Freeze();
            return brush;
        }

        public static Brush Color(Light light)
        {
            switch (light)
            {
                case Light.Ok: return Ok;
                case Light.Warn: return Warn;
                case Light.Fail: return Fail;
                case Light.Info: return Blue;
                default: return Muted;
            }
        }

        /// <summary>Zahl für die Anzeige (Kultur des Rechners). Für Dateien immer Invariant verwenden.</summary>
        public static string N(double value, int digits)
        {
            return double.IsNaN(value) ? "–" : value.ToString("F" + digits, CultureInfo.CurrentCulture);
        }

        public static TextBlock Text(string text, double size, FontWeight weight, Brush color)
        {
            return new TextBlock
            {
                Text = text ?? string.Empty, FontSize = size, FontWeight = weight, Foreground = color,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static TextBlock Text(string text) { return Text(text, 13, FontWeights.Normal, Ink); }

        public static TextBlock Hint(string text) { return Text(text, 12, FontWeights.Normal, Muted); }

        public static StackPanel Stack(params UIElement[] children)
        {
            var panel = new StackPanel();
            foreach (var child in children)
            {
                Detach(child);
                panel.Children.Add(child);
            }
            return panel;
        }

        /// <summary>
        /// Löst ein Element aus seinem bisherigen Eltern-Element. Wird ein Inhalt neu gebaut und ein Element
        /// (z. B. ein Knopf aus einem Feld) wiederverwendet, wirft WPF sonst „already the logical child of another element“.
        /// </summary>
        public static void Detach(UIElement element)
        {
            var framework = element as FrameworkElement;
            if (framework == null || framework.Parent == null) return;
            var panel = framework.Parent as System.Windows.Controls.Panel;
            if (panel != null) { panel.Children.Remove(element); return; }
            var decorator = framework.Parent as Decorator;
            if (decorator != null) { decorator.Child = null; return; }
            var content = framework.Parent as ContentControl;
            if (content != null) content.Content = null;
        }

        /// <summary>Karte: dunkles Kopfband mit Titel, darunter helle Fläche mit dem Inhalt.</summary>
        public static Border Card(string header, UIElement content)
        {
            var head = new Border
            {
                Background = Ink, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(4, 4, 0, 0),
                Child = Text(header, 13, FontWeights.SemiBold, Brushes.White)
            };
            Detach(content);
            var body = new Border
            {
                Background = Panel, Padding = new Thickness(10), CornerRadius = new CornerRadius(0, 0, 4, 4), Child = content
            };
            return new Border { Margin = new Thickness(0, 0, 0, 10), Child = Stack(head, body) };
        }

        /// <summary>Weißer Kasten, z. B. um eine Option oder eine Tabelle.</summary>
        public static Border Box(UIElement content)
        {
            return new Border
            {
                Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), Child = content
            };
        }

        /// <summary>Hinweiszeile mit farbigem Balken links.</summary>
        public static Border Notice(Light light, string text)
        {
            return new Border
            {
                Background = Brushes.White, BorderBrush = Color(light), BorderThickness = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6), Child = Text(text)
            };
        }

        public static FrameworkElement Dot(Light light)
        {
            return new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Color(light),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            };
        }

        /// <summary>Zweispaltige Liste "Bezeichnung – Wert".</summary>
        public static Grid KeyValues(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var pair in pairs)
            {
                int row = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var key = Text(pair.Key, 13, FontWeights.Normal, Muted);
                key.Margin = new Thickness(0, 2, 18, 2);
                var value = Text(pair.Value, 13, FontWeights.SemiBold, Ink);
                value.Margin = new Thickness(0, 2, 0, 2);
                Place(grid, key, row, 0);
                Place(grid, value, row, 1);
            }
            return grid;
        }

        /// <summary>Tabelle. lights (optional) setzt je Zeile einen Ampelpunkt vor die erste Spalte.</summary>
        /// <summary>Höchstbreite einer Zelle in den vorderen Tabellenspalten; längerer Text bricht dort um.</summary>
        public const double TableCellMaxWidth = 360;

        public static Border Table(string[] headers, IList<string[]> rows, IList<Light> lights)
        {
            var grid = new Grid();
            for (int c = 0; c < headers.Length; c++)
            {
                bool last = c == headers.Length - 1;
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = last ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
                });
            }
            AddRow(grid, headers, Light.None, false, Line, FontWeights.SemiBold);
            for (int r = 0; r < rows.Count; r++)
            {
                bool hasLight = lights != null && r < lights.Count;
                AddRow(grid, rows[r], hasLight ? lights[r] : Light.None, hasLight,
                    r % 2 == 0 ? Brushes.White : Hex("#F6F9FB"), FontWeights.Normal);
            }
            return new Border { BorderBrush = Line, BorderThickness = new Thickness(1), Child = grid };
        }

        private static void AddRow(Grid grid, string[] cells, Light light, bool showLight, Brush background, FontWeight weight)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var stripe = new Border { Background = background };
            Grid.SetColumnSpan(stripe, grid.ColumnDefinitions.Count);
            Place(grid, stripe, row, 0);
            for (int c = 0; c < grid.ColumnDefinitions.Count; c++)
            {
                var text = Text(c < cells.Length ? cells[c] : string.Empty, 12.5, weight, Ink);
                // Vordere Spalten sind „Auto“ breit. Ohne Obergrenze macht ein sehr langer Wert die Spalte so breit, dass die
                // letzte Spalte fast keine Breite behält und Zeichen für Zeichen umbricht (08a, Eclipse-Meldung, 19.11.2026).
                if (c < grid.ColumnDefinitions.Count - 1) text.MaxWidth = TableCellMaxWidth;
                var margin = new Thickness(8, 4, 12, 4);
                if (c == 0 && showLight)
                {
                    var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = margin };
                    cell.Children.Add(Dot(light));
                    cell.Children.Add(text);
                    Place(grid, cell, row, c);
                }
                else
                {
                    text.Margin = margin;   // direkt ins Raster: so kann langer Text in der letzten Spalte umbrechen
                    Place(grid, text, row, c);
                }
            }
        }

        private static void Place(Grid grid, UIElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        /// <summary>Formularzeile: Beschriftung links, Eingabe rechts.</summary>
        public static FrameworkElement Field(string label, FrameworkElement input)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var caption = Text(label);
            caption.Width = 210;
            DockPanel.SetDock(caption, Dock.Left);
            row.Children.Add(caption);
            Detach(input);
            row.Children.Add(input);
            return row;
        }

        public static ComboBox Combo(IEnumerable<string> items, string selected)
        {
            var combo = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var item in items) combo.Items.Add(item);
            combo.SelectedItem = selected;
            if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
            return combo;
        }

        public static TextBox Input(string text, double width)
        {
            return new TextBox
            {
                Text = text, Width = width, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(3, 2, 3, 2)
            };
        }

        public static CheckBox Check(string text, bool isChecked)
        {
            return new CheckBox { Content = Text(text), IsChecked = isChecked, Margin = new Thickness(0, 3, 0, 3) };
        }

        /// <summary>Auswahlkarte (RadioButton) mit Titel und Erklärung – für "welcher Weg?"-Entscheidungen.</summary>
        public static RadioButton Option(string group, string title, string description, bool isChecked)
        {
            return new RadioButton
            {
                GroupName = group, IsChecked = isChecked, Margin = new Thickness(0, 2, 0, 2),
                Content = Stack(Text(title, 14, FontWeights.SemiBold, Ink), Hint(description))
            };
        }

        public static ProgressBar Progress()
        {
            return new ProgressBar { Height = 14, Minimum = 0, Maximum = 100, Foreground = Violet, Margin = new Thickness(0, 2, 0, 6) };
        }

        /// <summary>Lesbarer Zahlenwert aus einem Eingabefeld (Komma oder Punkt), sonst der Ersatzwert.</summary>
        public static double Number(TextBox box, double fallback)
        {
            double value;
            string text = (box.Text ?? string.Empty).Trim().Replace(',', '.');
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }
    }

    /// <summary>
    /// Target-Auswahl, wenn im Plan kein Zielvolumen gesetzt ist. Nur Namenslogik, kein ESAPI –
    /// so bleibt das UI-Kit unabhängig. Keine fest verdrahteten Strukturnamen; die Demos 02/03/04
    /// nutzen dieselben beiden Regeln.
    /// </summary>
    internal static class TargetPick
    {
        // Wörter, die eine Hilfs- oder Optimierungsstruktur kennzeichnen: die ist nie das Ziel.
        private static readonly string[] HelperWords = { "ring", "total", "opt", "rest", "sum", "minus" };

        /// <summary>
        /// Hilfs-/Optimierungsstruktur? Erkennt das Präfix „z", eine Differenz zweier Zielvolumen
        /// („PTV56 - PTV68", „PTV63-PTV70", „CTV4680-CTV5200") und Wörter wie Ring, Total, opt, Rest, sum –
        /// unabhängig von Groß-/Kleinschreibung.
        /// </summary>
        public static bool IsHelper(string id)
        {
            string s = (id == null ? string.Empty : id).Trim().ToLowerInvariant();
            if (s.Length == 0) return true;
            if (s[0] == 'z') return true;
            if (s.Contains(" - ") || s.Contains(" – ")) return true;
            // Differenz auch ohne Leerzeichen: nach dem Strich folgt ein zweites Zielvolumen.
            foreach (string kind in new[] { "-ptv", "-ctv", "-gtv", "–ptv", "–ctv", "–gtv" }) if (s.Contains(kind)) return true;
            foreach (string word in HelperWords) if (s.Contains(word)) return true;
            return false;
        }

        /// <summary>Höchste Zahl im Namen, z. B. „PTV_68" → 68 (für „höhere Dosis gewinnt"); 0, wenn keine.</summary>
        public static int DoseInName(string id)
        {
            int best = 0, current = 0;
            bool inNumber = false;
            foreach (char c in (id == null ? string.Empty : id))
            {
                if (c >= '0' && c <= '9') { current = current * 10 + (c - '0'); inNumber = true; }
                else { if (inNumber && current > best) best = current; current = 0; inNumber = false; }
            }
            if (inNumber && current > best) best = current;
            return best;
        }
    }

    /// <summary>Schrittliste: ○ offen, ► läuft, ✓ fertig, ! Hinweis, ✗ Fehler.</summary>
    internal sealed class StepList : StackPanel
    {
        private readonly List<string> names = new List<string>();

        public StepList(params string[] steps)
        {
            foreach (var step in steps)
            {
                names.Add(step);
                Children.Add(Ui.Text(string.Empty));
                Set(names.Count - 1, Light.None, null);
            }
        }

        public void Set(int index, Light state, string detail)
        {
            var line = (TextBlock)Children[index];
            string mark = state == Light.Ok ? "✓" : state == Light.Info ? "►" : state == Light.Fail ? "✗"
                : state == Light.Warn ? "!" : "○";
            line.Text = mark + "  " + (index + 1) + ". " + names[index] + (string.IsNullOrEmpty(detail) ? string.Empty : "  –  " + detail);
            line.Foreground = state == Light.None ? Ui.Muted : state == Light.Info ? Ui.Ink : Ui.Color(state);
            line.FontWeight = state == Light.Info ? FontWeights.SemiBold : FontWeights.Normal;
            line.Margin = new Thickness(0, 2, 0, 2);
        }
    }

    /// <summary>Das Fenster: Titel oben, Karten in der Mitte (scrollbar), Statuszeile und Schaltflächen unten.</summary>
    internal sealed class SummitWindow : Window
    {
        private readonly StackPanel body = new StackPanel();
        private readonly StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly TextBlock status = Ui.Text(string.Empty, 12, FontWeights.Normal, Brushes.White);

        public SummitWindow(string title, string subtitle, double width, double height)
        {
            Title = title;
            Width = Math.Min(width, SystemParameters.WorkArea.Width - 20);     // passt auch auf kleine Bildschirme
            Height = Math.Min(height, SystemParameters.WorkArea.Height - 20);  // (Rest ist scrollbar)
            MinWidth = 520;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Blue;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            UseLayoutRounding = true;

            var caption = Ui.Text((title ?? string.Empty).ToUpper(), 22, FontWeights.Bold, Brushes.White);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            var context = Ui.Text(subtitle, 12, FontWeights.Normal, Brushes.White);
            context.HorizontalAlignment = HorizontalAlignment.Center;
            context.Opacity = 0.9;
            var accent = new Border
            {
                Height = 3, Width = 72, Background = Ui.Violet, CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 8, 0, 10), HorizontalAlignment = HorizontalAlignment.Center
            };
            var head = Ui.Stack(caption, context, accent);

            var foot = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            foot.Children.Add(status);

            var root = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(head);
            root.Children.Add(foot);
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });
            Content = new Border { Background = Ui.Blue, Child = root };
        }

        /// <summary>
        /// Rechnet das Layout einmal durch, ohne das Fenster zu zeigen, und gibt die Höhe zurück, die alle
        /// Karten zusammen brauchen. Für Tests ohne Bildschirm: Fehler im Fensteraufbau fallen so auf.
        /// </summary>
        public double ProbeLayout()
        {
            var content = (FrameworkElement)Content;
            var size = new Size(Width, Height);
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            return body.DesiredSize.Height;
        }

        /// <summary>Fügt eine Karte an und gibt sie zurück (z. B. um sie später auszublenden).</summary>
        public Border AddCard(string header, UIElement content)
        {
            var card = Ui.Card(header, content);
            body.Children.Add(card);
            return card;
        }

        public void ClearCards() { body.Children.Clear(); }

        /// <summary>
        /// Schaltfläche unten rechts. primary = violette Hauptaktion; sonst weiß. Ausgegraut immer dunkelgraue Schrift
        /// auf hellgrau – die Windows-Standardvorlage zeigte sonst weiße Schrift auf hellgrau (nicht lesbar).
        /// </summary>
        public Button AddButton(string text, bool primary, Action onClick)
        {
            var button = Ui.FlatButton(text, primary);
            button.Margin = new Thickness(8, 0, 0, 0);
            button.Click += delegate { onClick(); };
            buttons.Children.Add(button);
            return button;
        }

        public void SetStatus(string text)
        {
            status.Text = text ?? string.Empty;
            Pump();
        }

        /// <summary>
        /// Lässt WPF neu zeichnen, während das Skript weiterrechnet. ESAPI-Aufrufe müssen auf dem
        /// Fenster-Thread bleiben – deshalb kein Hintergrund-Thread, sondern zwischendurch "pumpen".
        /// </summary>
        public void Pump()
        {
            Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
        }
    }

    /// <summary>
    /// Kleiner JSON-Baukasten ohne Fremdbibliothek (C# 5, auch im Single-file-Compiler verfügbar). Reicht für Werte und Tabellen
    /// der Demo-Fenster. Alle Werte bleiben Texte – genau so, wie sie im Fenster stehen.
    /// </summary>
    internal static class Json
    {
        /// <summary>Text als JSON-Zeichenkette (Anführungszeichen, Backslash und Steuerzeichen maskiert).</summary>
        public static string Str(string value)
        {
            if (value == null) return "null";
            var text = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '"') text.Append("\\\"");
                else if (c == '\\') text.Append("\\\\");
                else if (c == '\n') text.Append("\\n");
                else if (c == '\r') text.Append("\\r");
                else if (c == '\t') text.Append("\\t");
                else if (c < ' ') text.Append("\\u" + ((int)c).ToString("x4"));
                else text.Append(c);
            }
            return text.Append('"').ToString();
        }

        /// <summary>JSON-Liste aus Teilen, die schon JSON sind.</summary>
        public static string Arr(IEnumerable<string> jsonItems) { return "[" + string.Join(",", jsonItems) + "]"; }

        /// <summary>Eine Tabellenzeile: Liste von Texten.</summary>
        public static string Row(IEnumerable<string> cells) { return Arr(cells.Select(cell => Str(cell))); }

        /// <summary>JSON-Objekt aus abwechselnd Schlüssel und fertigem JSON-Wert: Obj("titel", Str("x"), "n", "3").</summary>
        public static string Obj(params string[] keyAndJson)
        {
            var parts = new List<string>();
            for (int i = 0; i + 1 < keyAndJson.Length; i += 2) parts.Add(Str(keyAndJson[i]) + ":" + keyAndJson[i + 1]);
            return "{" + string.Join(",", parts) + "}";
        }

        /// <summary>Ampel als Wort: "ok", "warn", "fail", "info" oder "none".</summary>
        public static string LightName(Light light) { return Str(light.ToString().ToLowerInvariant()); }

        /// <summary>Hinweiszeile wie Ui.Notice: { light, text }.</summary>
        public static string Notice(Light light, string text) { return Obj("light", LightName(light), "text", Str(text)); }

        // ---- Karten, so wie die Präsentation sie liest: title, kind und je Art die passenden Felder ----

        /// <summary>Karte mit Werteliste „Bezeichnung – Wert" (wie Ui.KeyValues).</summary>
        public static string ValuesCard(string title, IEnumerable<KeyValuePair<string, string>> pairs)
        {
            return Obj("title", Str(title), "kind", Str("values"),
                "values", Arr(pairs.Select(pair => Obj("label", Str(pair.Key), "value", Str(pair.Value)))));
        }

        /// <summary>Karte mit Tabelle wie Ui.Table. lights und notice (ein Hinweis über der Tabelle) dürfen null sein.</summary>
        public static string TableCard(string title, string[] columns, IList<string[]> rows, IList<Light> lights, string noticeJson)
        {
            var items = new List<string>();
            for (int i = 0; i < rows.Count; i++)
                items.Add(Obj("light", LightName(lights != null && i < lights.Count ? lights[i] : Light.None), "cells", Row(rows[i])));
            return Obj("title", Str(title), "kind", Str("table"), "notice", noticeJson ?? "null",
                "columns", Row(columns), "rows", Arr(items));
        }

        /// <summary>Karte mit einer Hinweiszeile.</summary>
        public static string NoticeCard(string title, Light light, string text)
        {
            return Obj("title", Str(title), "kind", Str("notice"), "light", LightName(light), "text", Str(text));
        }

        /// <summary>Karte mit Schrittliste (wie StepList): je Schritt Ampel und Text.</summary>
        public static string StepsCard(string title, IEnumerable<KeyValuePair<Light, string>> steps)
        {
            return Obj("title", Str(title), "kind", Str("steps"),
                "steps", Arr(steps.Select(step => Obj("light", LightName(step.Key), "text", Str(step.Value)))));
        }

        /// <summary>Das ganze Fenster: Titel, Kontextzeile (ohne Patientenkennung), Karten, Statuszeile, Knopftexte.</summary>
        public static string View(string demo, string title, string context, IEnumerable<string> cards, string status, params string[] actions)
        {
            return Obj("demo", Str(demo), "title", Str(title), "context", Str(context),
                "cards", Arr(cards), "status", Str(status), "actions", Row(actions));
        }
    }

    /// <summary>
    /// Befund ohne Fenster – für automatische Tests. Schreibt eine kleine Textdatei mit Schlüssel/Wert-Zeilen.
    /// Keine Patientennamen oder -nummern hineinschreiben.
    /// </summary>
    internal sealed class Report
    {
        private readonly string demo;
        private readonly StringBuilder lines = new StringBuilder();
        private Light worst = Light.Ok;
        private string view;   // optional: Fensterinhalt als JSON für die Präsentation, siehe SetView

        public Report(string demo)
        {
            this.demo = demo;
            Add("demo", demo);
            Add("kit", Ui.KitVersion);
            Add("started", DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
        }

        public void Add(string key, object value)
        {
            lines.AppendLine(key + " = " + Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        public void Add(Light light, string key, object value)
        {
            if (light == Light.Fail || (light == Light.Warn && worst != Light.Fail)) worst = light;
            Add("[" + light.ToString().ToUpperInvariant() + "] " + key, value);
        }

        public void Fail(Exception exception)
        {
            Add(Light.Fail, "exception", exception.GetType().Name + ": " + exception.Message);
            // Wo es passiert ist: nur Klassen- und Methodennamen der obersten Ebenen, keine Werte.
            try
            {
                var frames = new System.Diagnostics.StackTrace(exception, false).GetFrames();
                if (frames != null && frames.Length > 0)
                    Add(Light.Info, "exception_at", string.Join(" ← ", frames.Take(4).Select(f => f.GetMethod())
                        .Where(m => m != null).Select(m => (m.DeclaringType == null ? "?" : m.DeclaringType.Name) + "." + m.Name)));
            }
            catch (Exception) { }
        }

        /// <summary>
        /// Hängt den Fensterinhalt als JSON an (Karten, Tabellen, Ampeln, Statuszeile). Save schreibt ihn als
        /// zweite Datei mit gleichem Namen und Endung .json – daraus baut die Präsentation editierbare Objekte.
        /// </summary>
        public void SetView(string json) { view = json; }

        private readonly Dictionary<string, string> attachments = new Dictionary<string, string>();

        /// <summary>
        /// Weitere Datei neben dem Befund, z. B. Attach("mesh.json", …) → summit-&lt;demo&gt;-&lt;Zeit&gt;.mesh.json.
        /// Nur für Inhalte ohne Patientenkennung.
        /// </summary>
        public void Attach(string suffix, string content) { attachments[suffix] = content; }

        /// <summary>Schreibt die Datei und gibt ihren Pfad zurück. Fehler beim Schreiben werden nicht weitergereicht.</summary>
        public string Save()
        {
            Add("result", worst.ToString().ToUpperInvariant());
            try
            {
                string folder = Folder();
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder,
                    "summit-" + demo + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
                File.WriteAllText(path, lines.ToString(), Encoding.UTF8);
                if (view != null) File.WriteAllText(Path.ChangeExtension(path, ".json"), view, new UTF8Encoding(false));
                foreach (KeyValuePair<string, string> attachment in attachments)
                    File.WriteAllText(Path.ChangeExtension(path, "." + attachment.Key), attachment.Value, new UTF8Encoding(false));
                return path;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Zielordner: startet ein eigenes Host-Programm (z. B. ein Test-Runner) das Skript und liegt neben dessen EXE eine settings.ini, dann deren
        /// "LogDirectory" + diagnostics\summit. Sonst %LOCALAPPDATA%\ScriptingSummit\selftest.
        /// </summary>
        private static string Folder()
        {
            try
            {
                string settings = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
                if (File.Exists(settings))
                {
                    string entry = File.ReadAllLines(settings).FirstOrDefault(line =>
                        line.TrimStart().StartsWith("LogDirectory=", StringComparison.OrdinalIgnoreCase));
                    if (entry != null)
                    {
                        string folder = Environment.ExpandEnvironmentVariables(entry.Substring(entry.IndexOf('=') + 1).Trim());
                        if (folder.Length > 0) return Path.Combine(folder, "diagnostics", "summit");
                    }
                }
            }
            catch (Exception)
            {
                // Ohne Runner-Einstellungen gilt der lokale Ordner unten.
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScriptingSummit", "selftest");
        }
    }
}
// </SummitUi-Embed>
