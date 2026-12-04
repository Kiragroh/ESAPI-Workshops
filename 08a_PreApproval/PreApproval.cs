// ============================================================================================
// 08a_PreApproval – Tag 2, Freigabe als Auslöser (1/2): VOR der Planungsfreigabe prüfen und dokumentieren. Ändert nichts.
//
// Idee: Prüfung und Dokumentation sind ein Schritt. Dieselben Befunde, die vor der Freigabe auf dem Bildschirm stehen,
//   landen als Bericht (HTML) in der Doku – ohne Abschreiben, mit Regel und Ampel je Zeile.
//
// Lernziele
//   - Wiederverwenden statt kopieren: die Regeln aus Stufe 2 (PlanCheck) sind hier eingebettet, Quelle bleibt 02
//   - Freigabe-Vorbedingungen als eigene Regeln: Status, Verschreibung, Fraktionierung, Gerät, Lagerung, Normierung
//   - Bericht aus denselben Daten wie das Fenster: eine Liste Befunde → Fenster, JSON und HTML
//
// Zwei Einstiege, ein Kern:
//   - ApprovalExtension.PrePromote – der echte Einstieg in Eclipse/ESAPI 18: Der Freigabe-Assistent ruft ihn vor der
//     Freigabe auf; die Befunde kommen als PlanValidationResult mit festen Codes (PC001 …) zurück, ein ValidationError
//     blockiert die Freigabe. Dafür muss die Datei als signierte Binär-Erweiterung gebaut, in System Scripts\Extensions
//     abgelegt, freigegeben und in RT Administration registriert werden – das entscheiden Physik/IT, nicht diese Demo.
//   - Script.Execute – dasselbe als Plug-in-Fenster (Tools > Scripts oder Runner), zum Vorführen ohne Freigabe-Assistent.
// Das Skript gibt NICHT frei und ändert keinen Status. Freigeben bleibt Sache der Ärztin / des Arztes in Eclipse.
// Grenzwerte sind Demo-Werte. Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge: 1) ApprovalExtension.PrePromote  2) PreApproval.Gates (die Vorbedingungen)  3) PreApproval.ToValidation (Codes)
//   4) PreApproval.Html (der Bericht)
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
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
            if (context.PlanSetup == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Plan öffnen.", "Vor der Freigabe");
                return;
            }
            PreApprovalView.Build(new PreApprovalResult(context.PlanSetup)).ShowDialog();
        }
    }

    /// <summary>
    /// Approval Extension (Eclipse/ESAPI 18): Eclipse ruft PrePromote auf, bevor der Freigabe-Assistent öffnet, und
    /// PostPromote nach der erfolgreichen Freigabe. Hier nur PrePromote: Planparameter prüfen, Befunde mit Code melden,
    /// Prüfbericht lokal ablegen. Keine Fenster, keine Änderung am Plan. 08b zeigt PostPromote.
    /// </summary>
    public class ApprovalExtension
    {
        public ApprovalExtension() { }

        public ApprovalExtension(User user, IntPtr parentWindowHandle) { }

        public PlanValidationResult PrePromote(PlanSetupApprovalStatus newStatus, IEnumerable<PlanSetup> plans)
        {
            // Nur auf dem Weg zur Planungsfreigabe (und zum Review) prüfen; andere Übergänge bleiben unberührt.
            if (newStatus != PlanSetupApprovalStatus.PlanningApproved && newStatus != PlanSetupApprovalStatus.Reviewed) return null;
            var result = new PlanValidationResult();
            foreach (PlanSetup plan in plans ?? Enumerable.Empty<PlanSetup>())
            {
                try
                {
                    var r = new PreApprovalResult(plan);
                    foreach (PlanValidationResultDetail detail in PreApproval.ToValidation(plan.Id, r.Gates.Concat(r.Checks))) result.Add(detail);
                    string saved;
                    try { saved = "Prüfbericht gespeichert: " + Path.GetFileName(PreApproval.Save(r)); }
                    catch (Exception exception) { saved = "Prüfbericht nicht gespeichert: " + exception.Message; }
                    result.Add(new PlanValidationResultDetail(plan.Id, r.Summary + " " + saved, PlanValidationResultDetail.ResultClassification.ValidationInfo, "PC000"));
                }
                catch (Exception exception)
                {
                    // Ein Fehler im Prüfskript darf die Freigabe nicht blockieren – sichtbar machen, nicht werfen.
                    result.Add(new PlanValidationResultDetail(plan.Id, "Prüfskript 08a abgebrochen: " + exception.Message,
                        PlanValidationResultDetail.ResultClassification.ValidationWarning, "PC900"));
                }
            }
            return result;
        }

        public void PostPromote(PlanSetupApprovalStatus newStatus, IEnumerable<PlanSetup> plans, PlanValidationResult results) { }
    }

    /// <summary>Alles, was Fenster, JSON und Bericht brauchen – einmal gelesen.</summary>
    internal sealed class PreApprovalResult
    {
        public readonly string CourseId, PlanId, Status, CheckedAt;
        public readonly List<Finding> Gates, Checks;
        public readonly List<string[]> Fields, Dvh;
        public readonly Light Overall;
        public readonly string Summary;

        public PreApprovalResult(PlanSetup plan)
        {
            CourseId = plan.Course.Id;
            PlanId = plan.Id;
            Status = plan.ApprovalStatus.ToString();
            CheckedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            Gates = PreApproval.Gates(plan);
            Checks = PlanCheck.Run(plan);            // Regeln aus Stufe 2, eingebettet
            Fields = PreApproval.FieldTable(plan);
            Dvh = PlanCheck.DvhTable(plan, 12);
            List<Finding> all = Gates.Concat(Checks).ToList();
            int fails = all.Count(f => f.Light == Light.Fail), warnings = all.Count(f => f.Light == Light.Warn);
            Overall = fails > 0 ? Light.Fail : warnings > 0 ? Light.Warn : Light.Ok;
            Summary = Overall == Light.Ok ? "Alle " + all.Count + " Prüfungen erfüllt – aus Sicht dieser Regeln bereit zur Freigabe."
                : Overall == Light.Warn ? warnings + " von " + all.Count + " Prüfungen bitte ansehen, keine nicht erfüllt."
                : fails + " von " + all.Count + " Prüfungen nicht erfüllt – so nicht freigeben.";
        }
    }

    internal static class PreApproval
    {
        // ---- Demo-Werte, bitte durch das eigene Hausprotokoll ersetzen -------------------------
        public const double DoseToleranceGy = 0.01;       // Fraktionen × Einzeldosis = Gesamtdosis
        public const double MinNormalization = 95.0;      // Plan-Normierung in %
        public const double MaxNormalization = 105.0;

        /// <summary>Freigabe-Vorbedingungen: was vor einer Planungsfreigabe stimmen muss. Jede Regel ein Befund.</summary>
        public static List<Finding> Gates(PlanSetup plan)
        {
            var gates = new List<Finding>();
            gates.Add(NotYetApproved(plan));
            gates.Add(Fractionation(plan));
            gates.Add(PrescriptionLink(plan));
            gates.Add(OneMachine(plan));
            gates.Add(Orientation(plan));
            gates.Add(Normalization(plan));
            gates.Add(Algorithm(plan));
            gates.Add(EclipseValidation(plan));
            // Eigene Vorbedingung? Methode schreiben, die einen Finding liefert, hier anhängen und unten einen Code vergeben.
            return gates;
        }

        // ---- Codes für den Freigabe-Assistenten ------------------------------------------------
        // Feste Codes je Prüfung: im Assistenten, im Audit und in Tests wiedererkennbar. Neue Prüfung = neuer Code.
        private static readonly Dictionary<string, string> Codes = new Dictionary<string, string>
        {
            { "Freigabestatus", "PC001" }, { "Fraktionierung", "PC002" }, { "Verschreibung", "PC003" }, { "Gerät", "PC004" },
            { "Lagerung", "PC005" }, { "Plan-Normierung", "PC006" }, { "Rechenmodell", "PC007" }, { "Eclipse-Prüfung", "PC008" },
            // Regeln aus Stufe 2
            { "Dosis berechnet", "PC010" }, { "Target", "PC011" }, { "Body-Kontur", "PC012" }, { "Target-Abdeckung D95%", "PC013" },
            { "Dosismaximum", "PC014" }, { "Ort des Maximums", "PC015" }, { "Dosisraster", "PC016" }, { "Feld-MU", "PC017" },
            { "Isozentren", "PC018" }, { "Setup-Felder", "PC019" },
        };

        /// <summary>
        /// Nur diese Codes dürfen die Freigabe blockieren (rot → ValidationError). Alles andere Rote wird eine Warnung:
        /// Blockieren hält auch Notfall- und QA-Pläne auf und gehört nur zu im Haus vereinbarten Regeln (Demo-Auswahl).
        /// </summary>
        public static readonly HashSet<string> Blocking = new HashSet<string> { "PC002", "PC004", "PC010" };

        public static string CodeOf(string check)
        {
            string code;
            return Codes.TryGetValue(check, out code) ? code : "PC099";
        }

        /// <summary>Befunde → Einträge für den Freigabe-Assistenten. Grün erscheint nicht einzeln (steht im Bericht).</summary>
        public static List<PlanValidationResultDetail> ToValidation(string planId, IEnumerable<Finding> findings)
        {
            var details = new List<PlanValidationResultDetail>();
            foreach (Finding f in findings)
            {
                if (f.Light == Light.Ok || f.Light == Light.None) continue;
                string code = CodeOf(f.Check);
                PlanValidationResultDetail.ResultClassification kind =
                    f.Light == Light.Fail && Blocking.Contains(code) ? PlanValidationResultDetail.ResultClassification.ValidationError
                    : f.Light == Light.Info ? PlanValidationResultDetail.ResultClassification.ValidationInfo
                    : PlanValidationResultDetail.ResultClassification.ValidationWarning;
                details.Add(new PlanValidationResultDetail(planId, f.Check + ": " + f.Value + " (Regel: " + f.Rule + ")", kind, code));
            }
            return details;
        }

        /// <summary>Eclipses eigene Freigabeprüfung (ESAPI 18) als ein Befund – die Hausregeln ergänzen sie, statt sie zu wiederholen.</summary>
        private static Finding EclipseValidation(PlanSetup plan)
        {
            const string rule = "PlanSetup.IsValidForPlanApproval ohne Fehler";
            try
            {
                List<PlanValidationResultEsapiDetail> details;
                bool valid = plan.IsValidForPlanApproval(out details);
                int errors = details == null ? 0 : details.Count(d => d.IsError), notes = details == null ? 0 : details.Count(d => !d.IsError);
                string value = (valid ? "gültig" : "nicht gültig") + ", " + errors + " Fehler, " + notes + " Hinweise"
                    + (details != null && details.Count > 0 ? ": " + string.Join("; ", details.Take(3).Select(d => d.Code + " " + Short(d.MessageForUser))) : "");
                return new Finding(valid && errors == 0 ? Light.Ok : Light.Warn, "Eclipse-Prüfung", value, rule);
            }
            catch (Exception exception)
            {
                return new Finding(Light.Info, "Eclipse-Prüfung", "nicht verfügbar: " + exception.Message, rule);
            }
        }

        /// <summary>
        /// Eclipse-Meldungen können sehr lang sein (z. B. die ganze Strukturliste, nativ 19.11.2026). Für Fenster,
        /// Bericht und Assistent reicht die erste Zeile, gekürzt; den vollen Text zeigt Eclipse selbst.
        /// </summary>
        internal static string Short(string message)
        {
            string first = (message ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0) ?? string.Empty;
            return first.Length <= 100 ? first : first.Substring(0, 97).TrimEnd() + " …";
        }

        private static Finding NotYetApproved(PlanSetup plan)
        {
            const string rule = "Prüfen vor der Freigabe: Plan ist noch nicht freigegeben";
            PlanSetupApprovalStatus s = plan.ApprovalStatus;
            if (s == PlanSetupApprovalStatus.UnApproved || s == PlanSetupApprovalStatus.Reviewed)
                return new Finding(Light.Ok, "Freigabestatus", s.ToString(), rule);
            return new Finding(Light.Info, "Freigabestatus", s + " – Bericht dokumentiert einen schon freigegebenen Stand", rule);
        }

        private static Finding Fractionation(PlanSetup plan)
        {
            const string rule = "Fraktionen × Einzeldosis = Gesamtdosis";
            if (!plan.NumberOfFractions.HasValue || plan.NumberOfFractions.Value < 1 || Gy(plan.DosePerFraction) <= 0 || Gy(plan.TotalDose) <= 0)
                return new Finding(Light.Fail, "Fraktionierung", "keine vollständige Verschreibung im Plan", rule);
            int n = plan.NumberOfFractions.Value;
            double perFraction = Gy(plan.DosePerFraction), total = Gy(plan.TotalDose);
            string value = n + " × " + Ui.N(perFraction, 2) + " Gy = " + Ui.N(total, 2) + " Gy";
            return new Finding(Math.Abs(n * perFraction - total) <= DoseToleranceGy ? Light.Ok : Light.Fail, "Fraktionierung", value, rule);
        }

        /// <summary>Ist eine ärztliche Verschreibung (RT Prescription) verknüpft und passt die Fraktionszahl?</summary>
        private static Finding PrescriptionLink(PlanSetup plan)
        {
            const string rule = "Plan ist mit einer Verschreibung verknüpft, Fraktionen stimmen überein";
            RTPrescription rx = plan.RTPrescription;
            if (rx == null) return new Finding(Light.Warn, "Verschreibung", "keine Verschreibung verknüpft", rule);
            List<RTPrescriptionTarget> targets = rx.Targets.ToList();
            if (targets.Count == 0) return new Finding(Light.Warn, "Verschreibung", rx.Id + " ohne Zielvolumen", rule);
            bool fractionsMatch = plan.NumberOfFractions.HasValue && targets.Any(t => t.NumberOfFractions == plan.NumberOfFractions.Value);
            string value = rx.Id + " (" + rx.Status + "), " + string.Join(", ", targets.Select(t => t.TargetId + " " + t.NumberOfFractions + " × "
                + Ui.N(Gy(t.DosePerFraction), 2) + " Gy"));
            return new Finding(fractionsMatch ? Light.Ok : Light.Warn, "Verschreibung", value, rule);
        }

        private static Finding OneMachine(PlanSetup plan)
        {
            const string rule = "alle Behandlungsfelder auf einem Gerät";
            List<string> units = plan.Beams.Where(b => !b.IsSetupField).Select(b => b.TreatmentUnit.Id).Distinct().ToList();
            if (units.Count == 0) return new Finding(Light.Fail, "Gerät", "keine Behandlungsfelder", rule);
            return new Finding(units.Count == 1 ? Light.Ok : Light.Fail, "Gerät", string.Join(", ", units), rule);
        }

        private static Finding Orientation(PlanSetup plan)
        {
            const string rule = "Lagerung im Plan = Lagerung im Planungs-CT";
            if (plan.StructureSet == null || plan.StructureSet.Image == null)
                return new Finding(Light.Fail, "Lagerung", "kein Planungs-CT", rule);
            PatientOrientation planned = plan.TreatmentOrientation, imaged = plan.StructureSet.Image.ImagingOrientation;
            return new Finding(planned == imaged ? Light.Ok : Light.Warn, "Lagerung", planned == imaged ? planned.ToString() : planned + " / CT " + imaged, rule);
        }

        private static Finding Normalization(PlanSetup plan)
        {
            string rule = Ui.N(MinNormalization, 0) + " % ≤ Normierung ≤ " + Ui.N(MaxNormalization, 0) + " %";
            double value = plan.PlanNormalizationValue;
            if (double.IsNaN(value)) return new Finding(Light.Info, "Plan-Normierung", "keine", rule);
            bool ok = value >= MinNormalization && value <= MaxNormalization;
            return new Finding(ok ? Light.Ok : Light.Warn, "Plan-Normierung", Ui.N(value, 1) + " %", rule);
        }

        private static Finding Algorithm(PlanSetup plan)
        {
            // Zuerst über die Rechenart fragen; PhotonCalculationModel war nativ (19.11.2026) leer, obwohl die Dosis berechnet war.
            string model = null;
            try { model = plan.GetCalculationModel(CalculationType.PhotonVolumeDose); } catch (Exception) { }
            if (string.IsNullOrEmpty(model)) { try { model = plan.PhotonCalculationModel; } catch (Exception) { } }
            if (!string.IsNullOrEmpty(model)) return new Finding(Light.Info, "Rechenmodell", model, "für die Doku festhalten");
            // Leer trotz Dosis: Hat Eclipse überhaupt gerechnet? Rechenprotokolle an den Behandlungsfeldern zeigen es.
            int fields = 0, logged = 0;
            try
            {
                foreach (Beam b in plan.Beams.Where(x => !x.IsSetupField))
                {
                    fields++;
                    if (b.CalculationLogs != null && b.CalculationLogs.Any()) logged++;
                }
            }
            catch (Exception) { }
            string why = !plan.IsDoseValid ? "nicht gesetzt (keine gültige Dosis)"
                : logged == 0 ? "nicht gesetzt – keine Rechenprotokolle an den " + fields + " Feldern, Dosis vermutlich importiert"
                : "nicht gesetzt, obwohl " + logged + " von " + fields + " Feldern Rechenprotokolle haben";
            return new Finding(Light.Warn, "Rechenmodell", why, "für die Doku festhalten");
        }

        /// <summary>Felder für Fenster und Bericht: ID, Gerät, Energie, Technik, MLC-Art, Gantry, MU.</summary>
        public static List<string[]> FieldTable(PlanSetup plan)
        {
            return plan.Beams.OrderBy(b => b.IsSetupField).ThenBy(b => b.Id).Select(b => new[]
            {
                b.Id, b.TreatmentUnit == null ? "" : b.TreatmentUnit.Id, b.IsSetupField ? "Setup-Feld" : b.EnergyModeDisplayName,
                b.Technique == null ? "" : b.Technique.Id, b.IsSetupField ? "" : b.MLCPlanType.ToString(),
                Ui.N(b.ControlPoints.First().GantryAngle, 1) + (b.GantryDirection == GantryDirection.None ? "" : " → " + Ui.N(b.ControlPoints.Last().GantryAngle, 1)),
                b.IsSetupField || double.IsNaN(b.Meterset.Value) ? "" : Ui.N(b.Meterset.Value, 1)
            }).ToList();
        }

        /// <summary>
        /// Der Bericht: dieselben Befunde wie im Fenster, als eigenständige HTML-Datei (druckbar, im Browser als PDF speicherbar).
        /// Ohne Patientenname und -ID: Die Zuordnung zum Patienten übernimmt die Ablage (siehe 08b), nicht der Dateiinhalt.
        /// </summary>
        public static string Html(PreApprovalResult r)
        {
            var html = new StringBuilder();
            html.Append("<!DOCTYPE html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>Prüfbericht vor der Freigabe</title><style>")
                .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#1f2933}h1{font-size:20px}h2{font-size:15px;margin-top:22px}")
                .Append("table{border-collapse:collapse;width:100%;font-size:12px}th,td{border:1px solid #cbd2d9;padding:4px 6px;text-align:left}")
                .Append("th{background:#f0f4f8}.ok{color:#1b7a3a}.warn{color:#9a6700}.fail{color:#b42318}.info{color:#1f5fa8}")
                .Append(".note{font-size:11px;color:#52606d;margin-top:24px}</style></head><body>");
            html.Append("<h1>Prüfbericht vor der Planungsfreigabe</h1>");
            html.Append(Table(new[] { "Kurs", "Plan", "Status beim Prüfen", "Geprüft am" }, new List<string[]> { new[] { r.CourseId, r.PlanId, r.Status, r.CheckedAt } }, null));
            html.Append("<h2>Ergebnis</h2><p class=\"" + Css(r.Overall) + "\"><b>" + Esc(r.Summary) + "</b></p>");
            html.Append("<h2>Freigabe-Vorbedingungen</h2>").Append(FindingTable(r.Gates));
            html.Append("<h2>Plan-Prüfungen (Stufe 2)</h2>").Append(FindingTable(r.Checks));
            html.Append("<h2>Felder</h2>").Append(Table(PreApprovalView.FieldHeaders, r.Fields, null));
            if (r.Dvh.Count > 0) html.Append("<h2>DVH-Kennzahlen</h2>").Append(Table(PreApprovalView.DvhHeaders, r.Dvh, null));
            html.Append("<p class=\"note\">Automatisch erzeugt mit dem Demo-Skript 08a_PreApproval (Eclipse Scripting API Workshop). ")
                .Append("Grenzwerte sind Beispielwerte, keine klinische Bewertung. Das Skript gibt nicht frei und ändert nichts.</p></body></html>");
            return html.ToString();
        }

        private static string FindingTable(List<Finding> findings)
        {
            return Table(new[] { "", "Prüfung", "Wert", "Regel" }, findings.Select(f => new[] { Mark(f.Light), f.Check, f.Value, f.Rule }).ToList(),
                findings.Select(f => f.Light).ToList());
        }

        private static string Table(string[] headers, IList<string[]> rows, IList<Light> lights)
        {
            var sb = new StringBuilder("<table><tr>");
            foreach (string h in headers) sb.Append("<th>").Append(Esc(h)).Append("</th>");
            sb.Append("</tr>");
            for (int i = 0; i < rows.Count; i++)
            {
                sb.Append(lights == null ? "<tr>" : "<tr class=\"" + Css(lights[i]) + "\">");
                foreach (string cell in rows[i]) sb.Append("<td>").Append(Esc(cell)).Append("</td>");
                sb.Append("</tr>");
            }
            return sb.Append("</table>").ToString();
        }

        private static string Mark(Light light) { return light == Light.Ok ? "✔" : light == Light.Warn ? "!" : light == Light.Fail ? "✘" : "i"; }

        private static string Css(Light light) { return light.ToString().ToLowerInvariant(); }

        private static string Esc(string text) { return WebUtility.HtmlEncode(text ?? ""); }

        /// <summary>Berichtsordner: Dokumente\ScriptingSummit-Berichte (lokal, nicht auf dem Netz). Dateiname ohne Patientenbezug.</summary>
        public static string Save(PreApprovalResult r)
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ScriptingSummit-Berichte");
            Directory.CreateDirectory(folder);
            string safe = new string((r.CourseId + "_" + r.PlanId).Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
            string path = Path.Combine(folder, "Freigabe-Pruefbericht_" + safe + "_" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".html");
            File.WriteAllText(path, Html(r), new UTF8Encoding(true));
            return path;
        }

        private static double Gy(DoseValue dose)
        {
            if (dose.Unit == DoseValue.DoseUnit.Gy) return dose.Dose;
            if (dose.Unit == DoseValue.DoseUnit.cGy) return dose.Dose / 100.0;
            return double.NaN;
        }
    }

    internal static class PreApprovalView
    {
        public static readonly string[] CheckHeaders = { "Prüfung", "Wert", "Regel" };
        public static readonly string[] FieldHeaders = { "Feld", "Gerät", "Energie", "Technik", "MLC", "Gantry (°)", "MU" };
        public static readonly string[] DvhHeaders = { "Struktur", "Typ", "Volumen (cm³)", "Dmean (Gy)", "Dmax (Gy)" };
        public const string Status = "Tag 2 · 08a  ·  nur lesen, gibt nicht frei  ·  Demo-Grenzwerte, keine klinische Bewertung";

        public static SummitWindow Build(PreApprovalResult r)
        {
            var window = new SummitWindow("Vor der Freigabe", "Kurs " + r.CourseId + "  ·  Plan " + r.PlanId + "  ·  " + r.Status, 900, 780);
            window.AddCard("Ergebnis", Ui.Notice(r.Overall, r.Summary));
            window.AddCard("Freigabe-Vorbedingungen", Ui.Table(CheckHeaders, Rows(r.Gates), Lights(r.Gates)));
            window.AddCard("Plan-Prüfungen (Regeln aus Stufe 2)", Ui.Table(CheckHeaders, Rows(r.Checks), Lights(r.Checks)));
            window.AddCard("Felder", Ui.Table(FieldHeaders, r.Fields, null));
            window.AddCard("So meldet es PrePromote im Freigabe-Assistenten", Ui.Table(WizardHeaders, WizardRows(r), WizardLights(r)));
            window.SetStatus(Status);
            window.AddButton("Bericht speichern", true, delegate
            {
                try
                {
                    string path = PreApproval.Save(r);
                    window.AddCard("Bericht", Ui.Notice(Light.Ok, "Gespeichert: " + path + "\nIm Browser öffnen und bei Bedarf als PDF drucken."));
                }
                catch (Exception exception)
                {
                    window.AddCard("Bericht", Ui.Notice(Light.Fail, "Nicht gespeichert: " + exception.Message));
                }
            });
            window.AddButton("Schließen", false, window.Close);
            return window;
        }

        public static string ToJson(PreApprovalResult r)
        {
            return Json.View("08a_PreApproval", "Vor der Freigabe", "Kurs " + r.CourseId + "  ·  Plan " + r.PlanId + "  ·  " + r.Status, new[]
            {
                Json.NoticeCard("Ergebnis", r.Overall, r.Summary),
                Json.TableCard("Freigabe-Vorbedingungen", CheckHeaders, Rows(r.Gates), Lights(r.Gates), null),
                Json.TableCard("Plan-Prüfungen (Regeln aus Stufe 2)", CheckHeaders, Rows(r.Checks), Lights(r.Checks), null),
                Json.TableCard("Felder", FieldHeaders, r.Fields, null, null),
                Json.TableCard("So meldet es PrePromote im Freigabe-Assistenten", WizardHeaders, WizardRows(r), WizardLights(r), null)
            }, Status, "Bericht speichern", "Schließen");
        }

        public static readonly string[] WizardHeaders = { "Code", "Art", "Meldung" };

        /// <summary>Was PrePromote an den Assistenten gäbe – ohne Bericht-Zeile PC000, die erst beim echten Aufruf entsteht.</summary>
        public static List<PlanValidationResultDetail> Wizard(PreApprovalResult r)
        {
            return PreApproval.ToValidation(r.PlanId, r.Gates.Concat(r.Checks));
        }

        private static List<string[]> WizardRows(PreApprovalResult r)
        {
            List<string[]> rows = Wizard(r).Select(d => new[] { d.Code, Kind(d.Classification), d.MessageForUser }).ToList();
            if (rows.Count == 0) rows.Add(new[] { "–", "", "keine Meldung: alle Prüfungen grün" });
            return rows;
        }

        private static List<Light> WizardLights(PreApprovalResult r)
        {
            List<Light> lights = Wizard(r).Select(d => d.Classification == PlanValidationResultDetail.ResultClassification.ValidationError ? Light.Fail
                : d.Classification == PlanValidationResultDetail.ResultClassification.ValidationWarning ? Light.Warn : Light.Info).ToList();
            if (lights.Count == 0) lights.Add(Light.Ok);
            return lights;
        }

        public static string Kind(PlanValidationResultDetail.ResultClassification c)
        {
            return c == PlanValidationResultDetail.ResultClassification.ValidationError ? "Fehler – blockiert"
                : c == PlanValidationResultDetail.ResultClassification.ValidationWarning ? "Warnung" : "Info";
        }

        private static List<string[]> Rows(List<Finding> findings) { return findings.Select(f => new[] { f.Check, f.Value, f.Rule }).ToList(); }

        private static List<Light> Lights(List<Finding> findings) { return findings.Select(f => f.Light).ToList(); }
    }

    /// <summary>Einstieg ohne Fenster für automatische Tests. Legt den Bericht nur als Anhang zum Befund ab, nicht in Dokumente.</summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("08a_PreApproval");
            try
            {
                if (context.PlanSetup == null)
                {
                    report.Add(Light.Fail, "context", "kein Plan im Kontext");
                }
                else
                {
                    var r = new PreApprovalResult(context.PlanSetup);
                    foreach (Finding f in r.Gates) report.Add(f.Light, "gate " + f.Check, f.Value);
                    foreach (Finding f in r.Checks) report.Add(f.Light, "check " + f.Check, f.Value);
                    report.Add("fields", r.Fields.Count);
                    report.Add("dvh_rows", r.Dvh.Count);
                    report.Add("overall", r.Overall);
                    List<PlanValidationResultDetail> wizard = PreApprovalView.Wizard(r);
                    report.Add("prepromote_errors", wizard.Count(d => d.Classification == PlanValidationResultDetail.ResultClassification.ValidationError));
                    report.Add("prepromote_warnings", wizard.Count(d => d.Classification == PlanValidationResultDetail.ResultClassification.ValidationWarning));
                    report.Add("prepromote_infos", wizard.Count(d => d.Classification == PlanValidationResultDetail.ResultClassification.ValidationInfo));
                    report.Add(wizard.All(d => d.Code != "PC099") ? Light.Ok : Light.Warn, "prepromote_codes_known", string.Join(",", wizard.Select(d => d.Code)));
                    // PrePromote selbst nicht aufrufen: es legt einen Bericht in Dokumente ab. Der Selbsttest bleibt ohne Nebenwirkung.
                    string html = PreApproval.Html(r);
                    report.Add(html.Length > 1000 && html.EndsWith("</html>") ? Light.Ok : Light.Fail, "report_html_chars", html.Length);
                    SummitWindow window = PreApprovalView.Build(r);
                    report.Add(Light.Ok, "window_layout_height", Math.Round(window.ProbeLayout()));
                    window.Close();
                    report.SetView(PreApprovalView.ToJson(r));
                    report.Attach("report.html", html);
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
            }
            report.Save();
        }
    }

    // <PlanRules-Embed>  Pruefregeln aus Stufe 2 - nicht hier aendern (Quelle: 02_PlanCheck/PlanCheck.cs)
    /// <summary>Ein Befund: Ampel + was geprüft wurde + gefundener Wert + die Regel dazu.</summary>
    internal sealed class Finding
    {
        public Light Light;
        public string Check;
        public string Value;
        public string Rule;

        public Finding(Light light, string check, string value, string rule)
        {
            Light = light;
            Check = check;
            Value = value;
            Rule = rule;
        }
    }

    internal static class PlanCheck
    {
        // ---- Regelwerk (Demo-Werte, bitte durch das eigene Hausprotokoll ersetzen) -------------
        public const double MinCoveragePercent = 95.0;  // D95% des Targets in % der Verschreibung
        public const double MaxHotspotPercent = 107.0;  // globales Dosismaximum in % der Verschreibung
        public const double MaxDoseGridMm = 2.5;        // Auflösung des Dosisrasters
        public const double MinFieldMu = 5.0;           // kleinste sinnvolle MU je Feld

        public static List<Finding> Run(PlanSetup plan)
        {
            Structure target = FindTarget(plan);
            var findings = new List<Finding>();
            findings.Add(DoseIsCalculated(plan));
            findings.Add(TargetIsDefined(plan, target));
            findings.Add(BodyExists(plan));
            if (plan.Dose != null)
            {
                if (target != null) findings.Add(TargetCoverage(plan, target));
                findings.Add(Hotspot(plan));
                if (target != null) findings.Add(HotspotLocation(plan, target));
                findings.Add(DoseGrid(plan));
            }
            findings.Add(FieldMu(plan));
            findings.Add(SingleIsocenter(plan));
            findings.Add(SetupFields(plan));
            // Eigene Regel? Eine Methode schreiben, die einen Finding zurückgibt, und hier anhängen.
            return findings;
        }

        // ---- Die einzelnen Prüfungen -----------------------------------------------------------

        private static Finding DoseIsCalculated(PlanSetup plan)
        {
            return plan.Dose != null
                ? new Finding(Light.Ok, "Dosis berechnet", "ja", "Dosis muss vorliegen")
                : new Finding(Light.Fail, "Dosis berechnet", "nein", "Dosis muss vorliegen");
        }

        private static Finding TargetIsDefined(PlanSetup plan, Structure target)
        {
            const string rule = "Target-Volumen ist im Plan gewählt und konturiert";
            if (target == null)
                return new Finding(Light.Fail, "Target", string.IsNullOrEmpty(plan.TargetVolumeID)
                    ? "nicht gesetzt, auch keine PTV-Struktur gefunden" : plan.TargetVolumeID + " fehlt oder ist leer", rule);
            string size = target.Id + ", " + Ui.N(target.Volume, 1) + " cm³";
            return target.Id == plan.TargetVolumeID
                ? new Finding(Light.Ok, "Target", size, rule)
                : new Finding(Light.Warn, "Target", "im Plan nicht gesetzt – ersatzweise " + size, rule);
        }

        private static Finding BodyExists(PlanSetup plan)
        {
            bool found = plan.StructureSet != null && plan.StructureSet.Structures.Any(s => IsBody(s) && !s.IsEmpty);
            return new Finding(found ? Light.Ok : Light.Fail, "Body-Kontur", found ? "vorhanden" : "fehlt", "Struktur vom Typ EXTERNAL");
        }

        private static Finding TargetCoverage(PlanSetup plan, Structure target)
        {
            if (!HasPrescription(plan))
                return new Finding(Light.Warn, "Target-Abdeckung D95%", "keine Verschreibung im Plan", "≥ " + Ui.N(MinCoveragePercent, 0) + " % der Verschreibung");
            // Dosis, die 95 % des Target-Volumens mindestens erhalten – absolut abfragen, dann selbst normieren.
            DoseValue d95 = plan.GetDoseAtVolume(target, 95.0, VolumePresentation.Relative, DoseValuePresentation.Absolute);
            double percent = 100.0 * Gy(d95) / Gy(plan.TotalDose);
            Light light = percent >= MinCoveragePercent ? Light.Ok : percent >= MinCoveragePercent - 5.0 ? Light.Warn : Light.Fail;
            return new Finding(light, "Target-Abdeckung D95%", Ui.N(Gy(d95), 2) + " Gy = " + Ui.N(percent, 1) + " %",
                "≥ " + Ui.N(MinCoveragePercent, 0) + " % der Verschreibung");
        }

        private static Finding Hotspot(PlanSetup plan)
        {
            if (plan.Dose.DoseMax3D.Unit != DoseValue.DoseUnit.Percent && !HasPrescription(plan))
                return new Finding(Light.Warn, "Dosismaximum", "keine Verschreibung im Plan", "≤ " + Ui.N(MaxHotspotPercent, 0) + " % der Verschreibung");
            double percent = PercentOfPrescription(plan.Dose.DoseMax3D, plan);
            Light light = percent <= MaxHotspotPercent ? Light.Ok : percent <= MaxHotspotPercent + 3.0 ? Light.Warn : Light.Fail;
            return new Finding(light, "Dosismaximum", Ui.N(percent, 1) + " %", "≤ " + Ui.N(MaxHotspotPercent, 0) + " % der Verschreibung");
        }

        private static Finding HotspotLocation(PlanSetup plan, Structure target)
        {
            bool inside = target.IsPointInsideSegment(plan.Dose.DoseMax3DLocation);
            return new Finding(inside ? Light.Ok : Light.Warn, "Ort des Maximums", inside ? "im Target" : "außerhalb des Targets",
                "Maximum liegt im Target");
        }

        private static Finding DoseGrid(PlanSetup plan)
        {
            double mm = Math.Max(plan.Dose.XRes, plan.Dose.YRes);
            return new Finding(mm <= MaxDoseGridMm + 0.001 ? Light.Ok : Light.Warn, "Dosisraster", Ui.N(mm, 2) + " mm",
                "≤ " + Ui.N(MaxDoseGridMm, 1) + " mm");
        }

        private static Finding FieldMu(PlanSetup plan)
        {
            List<Beam> fields = plan.Beams.Where(b => !b.IsSetupField).ToList();
            if (fields.Count == 0) return new Finding(Light.Fail, "Feld-MU", "keine Behandlungsfelder", "mindestens ein Feld");
            List<string> small = fields.Where(b => double.IsNaN(b.Meterset.Value) || b.Meterset.Value < MinFieldMu)
                .Select(b => b.Id).ToList();
            return small.Count == 0
                ? new Finding(Light.Ok, "Feld-MU", fields.Count + " Felder, alle ≥ " + Ui.N(MinFieldMu, 0) + " MU", "jedes Feld ≥ " + Ui.N(MinFieldMu, 0) + " MU")
                : new Finding(Light.Warn, "Feld-MU", "zu klein oder leer: " + string.Join(", ", small), "jedes Feld ≥ " + Ui.N(MinFieldMu, 0) + " MU");
        }

        private static Finding SingleIsocenter(PlanSetup plan)
        {
            int count = plan.Beams.Where(b => !b.IsSetupField)
                .Select(b => Math.Round(b.IsocenterPosition.x, 1) + "/" + Math.Round(b.IsocenterPosition.y, 1) + "/" + Math.Round(b.IsocenterPosition.z, 1))
                .Distinct().Count();
            return new Finding(count == 1 ? Light.Ok : Light.Warn, "Isozentren", count.ToString(), "alle Behandlungsfelder teilen ein Isozentrum");
        }

        private static Finding SetupFields(PlanSetup plan)
        {
            int count = plan.Beams.Count(b => b.IsSetupField);
            return new Finding(count > 0 ? Light.Ok : Light.Info, "Setup-Felder", count.ToString(), "Hinweis, wenn keine vorhanden sind");
        }

        // ---- DVH-Tabelle -----------------------------------------------------------------------

        /// <summary>Volumen, mittlere und maximale Dosis je Struktur (Target zuerst, dann nach Name).</summary>
        public static List<string[]> DvhTable(PlanSetup plan, int maximumRows)
        {
            var rows = new List<string[]>();
            if (plan.Dose == null || plan.StructureSet == null) return rows;

            IEnumerable<Structure> structures = plan.StructureSet.Structures
                .Where(s => !s.IsEmpty && s.DicomType != "SUPPORT" && s.DicomType != "MARKER")
                .OrderBy(s => s.DicomType == "PTV" ? 0 : s.DicomType == "CTV" || s.DicomType == "GTV" ? 1 : 2).ThenBy(s => s.Id)
                .Take(maximumRows);

            foreach (Structure structure in structures)
            {
                DVHData dvh = plan.GetDVHCumulativeData(structure, DoseValuePresentation.Absolute, VolumePresentation.Relative, 0.1);
                if (dvh == null) continue;
                rows.Add(new[]
                {
                    structure.Id, structure.DicomType, Ui.N(structure.Volume, 1), Ui.N(Gy(dvh.MeanDose), 2), Ui.N(Gy(dvh.MaxDose), 2)
                });
            }
            return rows;
        }

        // ---- Hilfen ----------------------------------------------------------------------------

        /// <summary>
        /// Das Target des Plans. Ist im Plan keines gesetzt (häufig bei importierten oder anonymisierten Fällen),
        /// wählt PickFallbackTarget das wahrscheinlichste PTV (Hilfsstrukturen ausgeschlossen, höhere Dosis im Namen zuerst).
        /// </summary>
        private static Structure FindTarget(PlanSetup plan)
        {
            if (plan.StructureSet == null) return null;
            List<Structure> filled = plan.StructureSet.Structures.Where(s => !s.IsEmpty).ToList();
            if (!string.IsNullOrEmpty(plan.TargetVolumeID)) return filled.FirstOrDefault(s => s.Id == plan.TargetVolumeID);
            return PickFallbackTarget(filled);
        }

        /// <summary>
        /// Kein Target im Plan? Dann das wahrscheinlichste echte PTV wählen: Hilfs-/Optimierungsstrukturen
        /// (Ring, Total, opt, Rest, Differenzen, z-Präfix) ausschließen, höhere Dosis im Namen gewinnt
        /// (PTV_68 vor PTV_56), danach das größere Volumen. Dieselbe Regel nutzen 03 und 04.
        /// </summary>
        private static Structure PickFallbackTarget(IEnumerable<Structure> filled)
        {
            return filled
                .Where(s => (s.DicomType == "PTV" || s.Id.StartsWith("PTV", StringComparison.OrdinalIgnoreCase)) && !TargetPick.IsHelper(s.Id))
                .OrderByDescending(s => TargetPick.DoseInName(s.Id))
                .ThenByDescending(s => s.Volume)
                .FirstOrDefault();
        }

        /// <summary>Body: am DICOM-Typ erkennen, sonst an gängigen Namen.</summary>
        private static bool IsBody(Structure structure)
        {
            string[] names = { "BODY", "EXTERNAL", "AUSSENKONTUR", "AUßENKONTUR", "KÖRPER", "KOERPER", "HAUT" };
            return structure.DicomType == "EXTERNAL" || names.Contains(structure.Id.ToUpperInvariant());
        }

        private static bool HasPrescription(PlanSetup plan)
        {
            DoseValue total = plan.TotalDose;
            return (total.Unit == DoseValue.DoseUnit.Gy || total.Unit == DoseValue.DoseUnit.cGy) && total.Dose > 0;
        }

        /// <summary>Dosis in Gy – egal, ob das System in Gy oder cGy arbeitet.</summary>
        private static double Gy(DoseValue dose)
        {
            if (dose.Unit == DoseValue.DoseUnit.Gy) return dose.Dose;
            if (dose.Unit == DoseValue.DoseUnit.cGy) return dose.Dose / 100.0;
            throw new InvalidOperationException("Erwartet war eine absolute Dosis, bekommen: " + dose.UnitAsString);
        }

        /// <summary>Das Dosismaximum kommt je nach Plan-Anzeige relativ (%) oder absolut zurück.</summary>
        private static double PercentOfPrescription(DoseValue dose, PlanSetup plan)
        {
            return dose.Unit == DoseValue.DoseUnit.Percent ? dose.Dose : 100.0 * Gy(dose) / Gy(plan.TotalDose);
        }
    }
    // </PlanRules-Embed>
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
