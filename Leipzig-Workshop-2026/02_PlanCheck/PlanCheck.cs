// ============================================================================================
// 02_PlanCheck – Stufe 2: einfache Regeln und DVH-Kennzahlen als Ampelliste. Ändert nichts.
//
// Lernziele
//   - DVH abfragen: GetDoseAtVolume, GetDVHCumulativeData – immer mit Dosis- und Volumeneinheit
//   - Regeln als kleine, einzeln lesbare Methoden: eine Prüfung = ein Befund (Ampel, Wert, Regel)
//   - Fehlende Voraussetzungen (keine Dosis, kein Target) sind selbst ein Befund, kein Absturz
//
// Die Grenzwerte unten sind Demo-Werte für den Workshop – KEINE klinischen Vorgaben.
// Start: in Eclipse einen Plan öffnen, Tools > Scripts > PlanCheck.cs
// Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge – zuerst diese drei Stellen anschauen:
//   1) PlanCheck.Run          – die Liste aller Prüfungen; so hängt man eine eigene Regel an
//   2) eine einzelne Regel, z. B. TargetCoverage – das Muster „Ampel, Wert, Regel" (ein Finding)
//   3) Gy(...)                – warum Einheiten zählen: cGy wird umgerechnet, Prozent abgelehnt
// Den eingebetteten UI-Kit-Block ganz unten (zwischen den <SummitUi-Embed>-Markern) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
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
                System.Windows.MessageBox.Show("Bitte zuerst einen Plan öffnen.", "Plan Check");
                return;
            }

            PlanSetup plan = context.PlanSetup;
            List<Finding> findings = PlanCheck.Run(plan);
            List<string[]> dvh = PlanCheck.DvhTable(plan, 12);
            PlanCheckView.Build("Plan " + plan.Id, findings, dvh).ShowDialog();
        }
    }

    // <PlanRules>  (Finding und PlanCheck – 08a_PreApproval bettet diesen Block über Sync-SummitUi ein)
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
    // </PlanRules>

    internal static class PlanCheckView
    {
        public static readonly string[] CheckHeaders = { "Prüfung", "Wert", "Regel" };
        public static readonly string[] DvhHeaders = { "Struktur", "Typ", "Volumen (cm³)", "Dmean (Gy)", "Dmax (Gy)" };
        public const string NoDvh = "Keine Dosis oder keine konturierten Strukturen.";
        public const string Status = "Stufe 2 von 7  ·  nur lesen  ·  Demo-Grenzwerte, keine klinische Bewertung";

        /// <summary>Satz und Gesamtampel für die Karte „Ergebnis".</summary>
        public static string Summary(List<Finding> findings, out Light overall)
        {
            int fails = findings.Count(f => f.Light == Light.Fail);
            int warnings = findings.Count(f => f.Light == Light.Warn);
            overall = fails > 0 ? Light.Fail : warnings > 0 ? Light.Warn : Light.Ok;
            return findings.Count + " Prüfungen: " + findings.Count(f => f.Light == Light.Ok) + " erfüllt, "
                + warnings + " prüfen, " + fails + " nicht erfüllt.";
        }

        public static SummitWindow Build(string title, List<Finding> findings, List<string[]> dvh)
        {
            Light overall;
            string summary = Summary(findings, out overall);
            var window = new SummitWindow("Plan Check", title, 860, 720);
            window.AddCard("Ergebnis", Ui.Notice(overall, summary));
            window.AddCard("Prüfungen", Ui.Table(CheckHeaders, Rows(findings), Lights(findings)));
            window.AddCard("DVH-Kennzahlen", dvh.Count > 0
                ? (System.Windows.UIElement)Ui.Table(DvhHeaders, dvh, null)
                : Ui.Notice(Light.Info, NoDvh));
            window.SetStatus(Status);
            window.AddButton("Schließen", true, window.Close);
            return window;
        }

        /// <summary>Derselbe Fensterinhalt als JSON – daraus baut die Präsentation editierbare Objekte.</summary>
        public static string ToJson(string title, List<Finding> findings, List<string[]> dvh)
        {
            Light overall;
            string summary = Summary(findings, out overall);
            return Json.View("02_PlanCheck", "Plan Check", title, new[]
                {
                    Json.NoticeCard("Ergebnis", overall, summary),
                    Json.TableCard("Prüfungen", CheckHeaders, Rows(findings), Lights(findings), null),
                    dvh.Count > 0
                        ? Json.TableCard("DVH-Kennzahlen", DvhHeaders, dvh, null, null)
                        : Json.NoticeCard("DVH-Kennzahlen", Light.Info, NoDvh)
                }, Status, "Schließen");
        }

        private static List<string[]> Rows(List<Finding> findings) { return findings.Select(f => new[] { f.Check, f.Value, f.Rule }).ToList(); }

        private static List<Light> Lights(List<Finding> findings) { return findings.Select(f => f.Light).ToList(); }
    }

    /// <summary>Einstieg ohne Fenster für automatische Tests.</summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("02_PlanCheck");
            try
            {
                if (context.PlanSetup == null)
                {
                    report.Add(Light.Fail, "context", "kein Plan im Kontext");
                }
                else
                {
                    List<Finding> findings = PlanCheck.Run(context.PlanSetup);
                    List<string[]> dvh = PlanCheck.DvhTable(context.PlanSetup, 12);
                    foreach (Finding finding in findings) report.Add(finding.Light, finding.Check, finding.Value);
                    report.Add(dvh.Count > 0 ? Light.Ok : Light.Warn, "dvh_rows", dvh.Count);
                    SummitWindow window = PlanCheckView.Build("Selbsttest", findings, dvh);
                    report.Add(Light.Ok, "window_layout_height", Math.Round(window.ProbeLayout()));
                    window.Close();
                    report.SetView(PlanCheckView.ToJson("Plan " + context.PlanSetup.Id, findings, dvh));   // Fensterinhalt als JSON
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
