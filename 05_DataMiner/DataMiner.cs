// ============================================================================================
// 05_DataMiner – Stufe 5: viele Pläne auswerten und als CSV speichern. Ändert nichts.
//
// Dieselbe Datei läuft auf zwei Arten:
//   - als Plug-in in Eclipse (Klasse VMS.TPS.Script): wertet den geöffneten Patienten aus
//   - als Standalone-EXE (Klasse SummitDataMiner.Program): arbeitet eine Liste von Patienten ab
//
// Lernziele
//   - Unterschied Plug-in / Standalone: Application.CreateApplication(), OpenPatientById, ClosePatient
//   - Standalone-Regeln: ein STA-Thread für alles, nur ein Patient gleichzeitig offen, ClosePatient()
//     im finally, nach dem Schließen keine ESAPI-Objekte mehr anfassen (deshalb: nur Texte zurückgeben)
//   - Fenster bleibt bedienbar ohne Hintergrund-Thread: nach jedem Patienten kurz "pumpen"
//   - Datenschutz von Anfang an: Pseudonym statt Patienten-ID in der Ausgabe
//
// Standalone bauen: über das eingecheckte 05_DataMiner\build.ps1 (x64, .NET 4.8, mit Programmidentität und
// Manifest). Nicht ad hoc per csc in der Shell – das meldet der Endpoint-Schutz als PUA. Details: BUILD.md.
// Demo-Code für den Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge – zuerst diese drei Stellen anschauen:
//   1) DataMiner.MinePatient              – die Auswertung; gibt NUR Texte zurück (bleibt nach ClosePatient gültig)
//   2) SummitDataMiner.Program.Main / MineById – der Standalone-Weg: CreateApplication, OpenPatientById, ClosePatient
//   3) DataMiner.PatientKey               – das Pseudonym (und warum das KEINE Anonymisierung ist)
// Den eingebetteten UI-Kit-Block ganz unten (zwischen den <SummitUi-Embed>-Markern) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Summit;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

namespace VMS.TPS
{
    /// <summary>Einstieg als Plug-in: Eclipse hat den Patienten schon geöffnet.</summary>
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            if (context.Patient == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Patienten öffnen.", "Data Miner");
                return;
            }

            var view = new DataMinerView(false,
                delegate(string ignoredId, MinerOptions options) { return DataMiner.MinePatient(context.Patient, options); });
            view.Window.ShowDialog();
        }
    }

    internal sealed class MinerOptions
    {
        public bool OnlyTreatedPlans = true;
        public string StructureFilter = "PTV*;CTV*";   // Muster mit *, mehrere durch ; getrennt; leer = alle
        public bool Pseudonymize = true;
        public string ProjectKey = "summit";            // geht in das Pseudonym ein
    }

    /// <summary>Die Auswertung. Gibt nur Texte zurück – die bleiben gültig, wenn der Patient geschlossen ist.</summary>
    internal static class DataMiner
    {
        public static readonly string[] Columns =
        {
            "Patient", "Course", "Plan", "Status", "Fraktionen", "Gesamtdosis_Gy", "MU_gesamt",
            "Struktur", "Volumen_cm3", "Dmean_Gy", "Dmax_Gy"
        };

        public static List<string[]> MinePatient(Patient patient, MinerOptions options)
        {
            var rows = new List<string[]>();
            string patientKey = PatientKey(patient.Id, options);

            foreach (Course course in patient.Courses)
            {
                foreach (PlanSetup plan in course.PlanSetups)
                {
                    if (options.OnlyTreatedPlans && !plan.IsTreated) continue;
                    if (plan.Dose == null || plan.StructureSet == null) continue;   // ohne Dosis keine DVH-Werte

                    double totalMu = plan.Beams.Where(b => !b.IsSetupField && !double.IsNaN(b.Meterset.Value)).Sum(b => b.Meterset.Value);
                    foreach (Structure structure in plan.StructureSet.Structures)
                    {
                        if (structure.IsEmpty || !Matches(structure.Id, options.StructureFilter)) continue;
                        DVHData dvh = plan.GetDVHCumulativeData(structure, DoseValuePresentation.Absolute, VolumePresentation.Relative, 0.1);
                        if (dvh == null) continue;

                        rows.Add(new[]
                        {
                            patientKey, course.Id, plan.Id, plan.ApprovalStatus.ToString(),
                            plan.NumberOfFractions.HasValue ? plan.NumberOfFractions.Value.ToString(CultureInfo.InvariantCulture) : string.Empty,
                            F(Gy(plan.TotalDose)), F(totalMu), structure.Id, F(structure.Volume), F(Gy(dvh.MeanDose)), F(Gy(dvh.MaxDose))
                        });
                    }
                }
            }
            return rows;
        }

        /// <summary>
        /// Pseudonym aus Projektschlüssel und Patienten-ID. Wichtig: Das ist KEINE Anonymisierung –
        /// wer Schlüssel und ID-Bereich kennt, kann zurückrechnen. Die Ausgabe bleibt schutzbedürftig.
        /// </summary>
        public static string PatientKey(string patientId, MinerOptions options)
        {
            if (!options.Pseudonymize) return patientId;
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(options.ProjectKey + "|" + patientId));
                return "P-" + BitConverter.ToString(hash, 0, 5).Replace("-", string.Empty);
            }
        }

        public static bool Matches(string id, string filter)
        {
            string[] patterns = (filter ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (patterns.Length == 0) return true;
            return patterns.Any(pattern => Regex.IsMatch(id, "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase));
        }

        /// <summary>CSV mit Semikolon, Dezimalpunkt und UTF-8 – unabhängig von der Sprache des Rechners.</summary>
        public static void WriteCsv(string path, List<string[]> rows)
        {
            var text = new StringBuilder();
            text.AppendLine(string.Join(";", Columns));
            foreach (string[] row in rows) text.AppendLine(string.Join(";", row.Select(Quote)));
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        }

        private static string Quote(string value)
        {
            return value.IndexOfAny(new[] { ';', '"', '\n' }) < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private static string F(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

        private static double Gy(DoseValue dose)
        {
            if (dose.Unit == DoseValue.DoseUnit.Gy) return dose.Dose;
            if (dose.Unit == DoseValue.DoseUnit.cGy) return dose.Dose / 100.0;
            return double.NaN;
        }
    }

    /// <summary>Fenster: Patienten -> Auswahl -> Fortschritt -> Vorschau, dann CSV speichern.</summary>
    internal sealed class DataMinerView
    {
        public readonly SummitWindow Window;
        public readonly List<string[]> Rows = new List<string[]>();
        public int Errors;

        private readonly bool standalone;
        private readonly Func<string, MinerOptions, List<string[]>> minePatient;
        private readonly System.Windows.Controls.TextBox ids = new System.Windows.Controls.TextBox
        {
            AcceptsReturn = true, Height = 84, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
        };
        private readonly System.Windows.Controls.CheckBox treated = Ui.Check("Nur Pläne, die bestrahlt wurden", true);
        private readonly System.Windows.Controls.TextBox filter = Ui.Input("PTV*;CTV*", 260);
        private readonly System.Windows.Controls.CheckBox pseudonym = Ui.Check("Pseudonym statt Patienten-ID ausgeben", true);
        private readonly System.Windows.Controls.TextBox projectKey = Ui.Input("summit", 160);
        private readonly System.Windows.Controls.ProgressBar progress = Ui.Progress();
        private readonly System.Windows.Controls.TextBlock progressText = Ui.Text("Noch nicht gestartet.");
        private readonly System.Windows.Controls.Border previewHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Button startButton;
        private readonly System.Windows.Controls.Button saveButton;
        private bool running;
        private bool cancelRequested;

        public DataMinerView(bool standalone, Func<string, MinerOptions, List<string[]>> minePatient)
        {
            this.standalone = standalone;
            this.minePatient = minePatient;
            Window = new SummitWindow("Data Miner", standalone ? "Standalone  ·  Patientenliste" : "Plug-in  ·  geöffneter Patient", 960, 780);

            Window.AddCard("1 · Patienten", standalone
                ? (System.Windows.UIElement)Ui.Stack(Ui.Hint("Eine Patienten-ID je Zeile:"), ids)
                : Ui.Notice(Light.Info, PluginNote));
            Window.AddCard("2 · Auswahl", Ui.Stack(treated, Ui.Field("Strukturen (Muster mit *, durch ; getrennt)", filter),
                pseudonym, Ui.Field("Projektschlüssel für das Pseudonym", projectKey)));
            Window.AddCard("3 · Fortschritt", Ui.Stack(progress, progressText));
            Window.AddCard("4 · Vorschau", previewHolder);
            previewHolder.Child = Ui.Notice(Light.Info, "Noch keine Daten.");

            startButton = Window.AddButton("Start", true, StartOrCancel);
            saveButton = Window.AddButton("CSV speichern …", false, SaveCsv);
            saveButton.IsEnabled = false;
            Window.AddButton("Schließen", false, Window.Close);
            Window.SetStatus(Status);
        }

        public static readonly string[] PreviewHeaders = { "Patient", "Plan", "Fx", "Dosis (Gy)", "Struktur", "Volumen (cm³)", "Dmean (Gy)", "Dmax (Gy)" };
        public const string PluginNote = "Plug-in-Modus: ausgewertet wird der geöffnete Patient. Als Standalone-EXE arbeitet dieselbe Datei eine ganze Liste ab.";
        public const string Status = "Stufe 5 von 7  ·  nur lesen  ·  Ausgabe bleibt schutzbedürftig";

        /// <summary>Text der Karte „3 · Fortschritt" nach einem Lauf.</summary>
        public static string ProgressText(List<string[]> rows, int errors, bool cancelled)
        {
            return (cancelled ? "Abgebrochen. " : "Fertig. ") + rows.Count + " Zeilen aus "
                + rows.Select(row => row[0] + "/" + row[1] + "/" + row[2]).Distinct().Count() + " Plänen, " + errors + " Patienten mit Fehler.";
        }

        /// <summary>Die ersten zwölf Zeilen in der Spaltenauswahl der Vorschau.</summary>
        public static List<string[]> PreviewRows(List<string[]> rows)
        {
            return rows.Take(12).Select(row => new[] { row[0], row[2], row[4], row[5], row[7], row[8], row[9], row[10] }).ToList();
        }

        /// <summary>Hinweis, wenn keine Zeile passt – sagt, woran es liegt.</summary>
        public static string EmptyText(MinerOptions options)
        {
            return "Keine Zeilen. Ausgewertet werden nur Pläne mit berechneter Dosis"
                + (options.OnlyTreatedPlans ? ", die bestrahlt wurden," : string.Empty) + " und Strukturen, die zum Muster „" + options.StructureFilter + "“ passen.";
        }

        /// <summary>Fensterinhalt nach einem Lauf (Plug-in-Modus) als JSON – daraus baut die Präsentation editierbare Objekte.</summary>
        public static string ToJson(List<string[]> rows, MinerOptions options, int errors)
        {
            var selection = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Nur Pläne, die bestrahlt wurden", options.OnlyTreatedPlans ? "ja" : "nein"),
                new KeyValuePair<string, string>("Strukturen (Muster)", options.StructureFilter),
                new KeyValuePair<string, string>("Pseudonym statt Patienten-ID", options.Pseudonymize ? "ja" : "nein"),
                new KeyValuePair<string, string>("Projektschlüssel", options.ProjectKey)
            };
            return Json.View("05_DataMiner", "Data Miner", "Plug-in  ·  geöffneter Patient", new[]
                {
                    Json.NoticeCard("1 · Patienten", Light.Info, PluginNote),
                    Json.ValuesCard("2 · Auswahl", selection),
                    Json.NoticeCard("3 · Fortschritt", Light.None, ProgressText(rows, errors, false)),
                    rows.Count == 0
                        ? Json.NoticeCard("4 · Vorschau", Light.Warn, EmptyText(options))
                        : Json.TableCard("4 · Vorschau", PreviewHeaders, PreviewRows(rows), null, null)
                }, Status, "Start", "CSV speichern …", "Schließen");
        }

        public void SetPatientIds(string text) { ids.Text = text; }

        private void StartOrCancel()
        {
            if (running) cancelRequested = true;   // zweiter Klick während des Laufs = abbrechen
            else Run();
        }

        public void Run()
        {
            var options = new MinerOptions();
            options.OnlyTreatedPlans = treated.IsChecked == true;
            options.StructureFilter = filter.Text;
            options.Pseudonymize = pseudonym.IsChecked == true;
            options.ProjectKey = projectKey.Text;

            List<string> patientIds = standalone
                ? ids.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(id => id.Trim()).Where(id => id.Length > 0).Distinct().ToList()
                : new List<string> { string.Empty };

            Rows.Clear();
            Errors = 0;
            running = true;
            cancelRequested = false;
            startButton.Content = "Abbrechen";
            saveButton.IsEnabled = false;

            for (int i = 0; i < patientIds.Count && !cancelRequested; i++)
            {
                progressText.Text = "Patient " + (i + 1) + " von " + patientIds.Count + " …";
                Window.Pump();   // zeichnen und Klicks verarbeiten – ESAPI bleibt auf diesem Thread
                try
                {
                    Rows.AddRange(minePatient(patientIds[i], options));
                }
                catch (Exception)
                {
                    Errors++;   // ein nicht lesbarer Patient hält die Serie nicht auf
                }
                progress.Value = 100.0 * (i + 1) / patientIds.Count;
            }

            running = false;
            startButton.Content = "Start";
            saveButton.IsEnabled = Rows.Count > 0;
            progressText.Text = ProgressText(Rows, Errors, cancelRequested);
            previewHolder.Child = Rows.Count == 0
                ? (System.Windows.UIElement)Ui.Notice(Light.Warn, EmptyText(options))
                : Ui.Table(PreviewHeaders, PreviewRows(Rows), null);
            Window.Pump();
        }

        private void SaveCsv()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv", FileName = "datamining_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv"
            };
            if (dialog.ShowDialog(Window) != true) return;
            DataMiner.WriteCsv(dialog.FileName, Rows);
            Window.SetStatus("Gespeichert: " + Rows.Count + " Zeilen.");
        }
    }

    /// <summary>Einstieg ohne Fenster für automatische Tests (Plug-in-Weg, ein Patient).</summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("05_DataMiner");
            try
            {
                if (context.Patient == null)
                {
                    report.Add(Light.Fail, "context", "kein Patient im Kontext");
                }
                else
                {
                    var all = new MinerOptions();
                    all.OnlyTreatedPlans = false;
                    all.StructureFilter = string.Empty;
                    List<string[]> everything = DataMiner.MinePatient(context.Patient, all);
                    List<string[]> standard = DataMiner.MinePatient(context.Patient, new MinerOptions());

                    report.Add(everything.Count > 0 ? Light.Ok : Light.Warn, "rows_all_plans_all_structures", everything.Count);
                    report.Add("plans_with_dose", everything.Select(row => row[1] + "/" + row[2]).Distinct().Count());
                    report.Add(standard.Count > 0 ? Light.Ok : Light.Warn, "rows_default_filter", standard.Count);
                    report.Add(everything.All(row => row.Length == DataMiner.Columns.Length) ? Light.Ok : Light.Fail, "column_count", DataMiner.Columns.Length);
                    report.Add(everything.All(row => row[0].StartsWith("P-")) ? Light.Ok : Light.Fail, "pseudonym_used", true);
                    foreach (Course course in context.Patient.Courses)   // Inventar: welche Pläne gibt es überhaupt?
                    {
                        foreach (PlanSetup plan in course.PlanSetups)
                        {
                            report.Add("plan " + course.Id + " / " + plan.Id, "status=" + plan.ApprovalStatus + "; treated=" + plan.IsTreated
                                + "; dose=" + (plan.Dose != null) + "; structureSet=" + (plan.StructureSet != null ? plan.StructureSet.Id : "-")
                                + "; target=" + plan.TargetVolumeID + "; fields=" + plan.Beams.Count());
                        }
                    }

                    var view = new DataMinerView(false, delegate(string id, MinerOptions o) { return standard; });
                    view.Run();
                    report.Add(Light.Ok, "window_layout_height", Math.Round(view.Window.ProbeLayout()));
                    view.Window.Close();

                    // Für die Präsentation: so, wie es im Vortrag gezeigt wird (Haken „nur bestrahlte" aus, Standardmuster).
                    var shown = new MinerOptions();
                    shown.OnlyTreatedPlans = false;
                    List<string[]> shownRows = DataMiner.MinePatient(context.Patient, shown);
                    report.Add("rows_as_shown", shownRows.Count);
                    report.SetView(DataMinerView.ToJson(shownRows, shown, 0));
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

namespace SummitDataMiner
{
    using System.Windows;
    using VMS.TPS;

    /// <summary>Einstieg als Standalone-EXE: das Programm öffnet und schließt die Patienten selbst.</summary>
    internal static class Program
    {
        [STAThread]   // Regel 1: alle ESAPI-Aufrufe auf genau diesem einen Thread
        private static void Main()
        {
            try
            {
                using (VMS.TPS.Common.Model.API.Application esapi = VMS.TPS.Common.Model.API.Application.CreateApplication())
                {
                    var view = new DataMinerView(true,
                        delegate(string patientId, MinerOptions options) { return MineById(esapi, patientId, options); });
                    new System.Windows.Application().Run(view.Window);
                }
            }
            catch (Exception exception)
            {
                MessageBox.Show("Data Miner konnte nicht starten: " + exception.Message, "Data Miner");
            }
        }

        private static List<string[]> MineById(VMS.TPS.Common.Model.API.Application esapi, string patientId, MinerOptions options)
        {
            Patient patient = null;
            try
            {
                patient = esapi.OpenPatientById(patientId);   // Regel 2: immer nur ein Patient offen
                if (patient == null) throw new InvalidOperationException("Patient nicht gefunden.");
                return DataMiner.MinePatient(patient, options);   // Regel 4: nur Texte verlassen diese Methode
            }
            finally
            {
                if (patient != null) esapi.ClosePatient();   // Regel 3: schließen, auch wenn etwas schiefging
            }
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
