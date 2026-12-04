// ============================================================================================
// 12_SqlInEsapi – ESAPI plus SQL: zum geöffneten Plan zusätzlich lesend in die ARIA-Datenbank schauen.
//
// Lernziele
//   - ESAPI und SQL ergänzen sich: ESAPI kennt den Plan, die Datenbank kennt den Verlauf (z. B. Freigaben)
//   - Verbindung über die DICOM-UID des Plans (dbo.RTPlan.PlanUID) – nicht über Namen oder IDs raten
//   - Nur SELECT, nur mit Parametern, nur Windows-Anmeldung (Integrated Security); keine Zugangsdaten im Code
//   - Fehler sauber melden: kein Leserecht, Server nicht erreichbar, nicht eingerichtet – das Skript läuft trotzdem
//
// Start: in Eclipse einen Plan öffnen, Tools > Scripts > PlanAriaStatus.cs
// Einrichtung: aria-sql.example.ini nach aria-sql.ini kopieren, Server und Datenbank eintragen (siehe README).
// Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe. Die ARIA-Datenbank ist nicht
// dokumentiert: Tabellen und Spalten in eurem Haus und eurer Version vorher selbst prüfen.
//
// Lesereihenfolge:
//   1) Script.Execute          – Einstieg: Plan aus ESAPI, ARIA-Teil, Fenster
//   2) AriaQueries             – die beiden SQL-Abfragen (nur SELECT, mit @Parametern)
//   3) PlanAriaStatus.Build    – fügt beides zusammen und vergleicht den Freigabestatus
// Den eingebetteten UI-Kit-Block ganz unten (zwischen den <SummitUi-Embed>-Markern) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using Summit;
using VMS.TPS.Common.Model.API;

[assembly: ESAPIScript(IsWriteable = false)]

namespace VMS.TPS
{
    /// <summary>Einstieg, den Eclipse aufruft.</summary>
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            if (context.PlanSetup == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Plan öffnen.", "Plan in ARIA");
                return;
            }
            PlanInfo plan = PlanInfo.From(context.PlanSetup);                                  // 1. ESAPI
            AriaFacts facts = PlanAriaStatus.Build(plan, AriaSqlConfig.Find(), AriaQueries.Read); // 2. SQL
            PlanAriaView.Build(facts).ShowDialog();                                           // 3. zeigen
        }
    }

    /// <summary>Was ESAPI über den Plan sagt – einfache Daten, keine ESAPI-Objekte.</summary>
    internal sealed class PlanInfo
    {
        public string PlanId = string.Empty;
        public string CourseId = string.Empty;
        public string PlanUid = string.Empty;
        public string ApprovalStatus = string.Empty;

        public static PlanInfo From(PlanSetup plan)
        {
            return new PlanInfo
            {
                PlanId = plan.Id,
                CourseId = plan.Course != null ? plan.Course.Id : string.Empty,
                PlanUid = plan.UID,
                ApprovalStatus = plan.ApprovalStatus.ToString()
            };
        }
    }

    /// <summary>Was die ARIA-Datenbank zum Plan liefert.</summary>
    internal sealed class AriaPlanRows
    {
        public string CourseId = string.Empty;
        public string PlanSetupId = string.Empty;
        public string Status = string.Empty;
        public DateTime? StatusDate;
        public readonly List<KeyValuePair<string, DateTime>> Approvals = new List<KeyValuePair<string, DateTime>>();
    }

    /// <summary>
    /// Verbindung zur ARIA-Datenbank aus aria-sql.ini: nur Server und Datenbank, Anmeldung immer mit Windows-Konto.
    /// Suchreihenfolge: Umgebungsvariable SUMMIT_ARIA_SQL_CONFIG · aria-sql.ini im Arbeitsordner ·
    /// %APPDATA%\ScriptingSummit\aria-sql.ini · %LOCALAPPDATA%\ScriptingSummit\aria-sql.ini.
    /// </summary>
    internal sealed class AriaSqlConfig
    {
        public string Server = string.Empty;
        public string Database = string.Empty;
        public string Source = string.Empty;
        public string Problem = string.Empty;   // leer = einsatzbereit

        public bool IsReady { get { return Problem.Length == 0; } }

        public string ConnectionString
        {
            get
            {
                var builder = new SqlConnectionStringBuilder
                {
                    DataSource = Server,
                    InitialCatalog = Database,
                    IntegratedSecurity = true,                       // Windows-Anmeldung, keine Passwörter
                    ApplicationIntent = ApplicationIntent.ReadOnly,  // Absicht: nur lesen
                    ConnectTimeout = 5,
                    ApplicationName = "ScriptingSummit-12-PlanAriaStatus"
                };
                return builder.ConnectionString;
            }
        }

        public static AriaSqlConfig Find()
        {
            var candidates = new List<string>();
            string fromEnvironment = Environment.GetEnvironmentVariable("SUMMIT_ARIA_SQL_CONFIG");
            if (!string.IsNullOrEmpty(fromEnvironment)) candidates.Add(fromEnvironment);
            candidates.Add(Path.Combine(Environment.CurrentDirectory, "aria-sql.ini"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScriptingSummit", "aria-sql.ini"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScriptingSummit", "aria-sql.ini"));
            foreach (string path in candidates)
            {
                if (File.Exists(path)) return Parse(File.ReadAllText(path), path);
            }
            return new AriaSqlConfig { Problem = "nicht eingerichtet: aria-sql.ini fehlt (Vorlage aria-sql.example.ini, siehe README)" };
        }

        public static AriaSqlConfig Parse(string text, string source)
        {
            var config = new AriaSqlConfig { Source = source ?? string.Empty };
            foreach (string raw in (text ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("[")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string value = line.Substring(eq + 1).Trim();
                if (key == "server") config.Server = value;
                else if (key == "database") config.Database = value;
                else if (key == "user id" || key == "uid" || key == "user" || key == "password" || key == "pwd")
                    config.Problem = "abgelehnt: aria-sql.ini darf keine Zugangsdaten enthalten – nur Windows-Anmeldung";
            }
            if (config.Problem.Length > 0) return config;
            if (config.Server.Length == 0 || config.Database.Length == 0) config.Problem = "unvollständig: Server und Database eintragen";
            else if (config.Server.StartsWith("<") || config.Database.StartsWith("<")) config.Problem = "nicht eingerichtet: Platzhalter in aria-sql.ini ersetzen";
            return config;
        }
    }

    /// <summary>Die SQL-Seite. Nur SELECT, nur mit Parametern. Schema am 19.11.2026 lesend geprüft (Eclipse/ARIA 18).</summary>
    internal static class AriaQueries
    {
        // Plan über seine DICOM-UID finden: dbo.RTPlan verbindet die UID mit dem Plan in ARIA.
        public const string PlanSql =
            "SELECT TOP (2) c.CourseId, ps.PlanSetupId, ps.Status, ps.StatusDate, ps.PlanSetupSer " +
            "FROM dbo.RTPlan rp " +
            "JOIN dbo.PlanSetup ps ON ps.PlanSetupSer = rp.PlanSetupSer " +
            "JOIN dbo.Course c ON c.CourseSer = ps.CourseSer " +
            "WHERE rp.PlanUID = @planUid";

        // Freigabe-Verlauf des Plans (ohne Benutzernamen): jeder Statuswechsel mit Zeitpunkt.
        public const string HistorySql =
            "SELECT a.Status, a.StatusDate FROM dbo.Approval a " +
            "WHERE a.ApprovalType = 'PlanSetup' AND a.TypeSer = @planSetupSer " +
            "ORDER BY a.StatusDate";

        public static AriaPlanRows Read(AriaSqlConfig config, string planUid)
        {
            using (var connection = new SqlConnection(config.ConnectionString))
            {
                connection.Open();
                var rows = new AriaPlanRows();
                long planSetupSer;
                using (var command = new SqlCommand(PlanSql, connection))
                {
                    command.CommandTimeout = 15;
                    command.Parameters.Add("@planUid", SqlDbType.VarChar, 64).Value = planUid;
                    using (SqlDataReader reader = command.ExecuteReader())
                    {
                        if (!reader.Read()) return null;                       // Plan nicht in dieser Datenbank
                        rows.CourseId = Convert.ToString(reader["CourseId"]);
                        rows.PlanSetupId = Convert.ToString(reader["PlanSetupId"]);
                        rows.Status = Convert.ToString(reader["Status"]);
                        rows.StatusDate = reader["StatusDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(reader["StatusDate"]);
                        planSetupSer = Convert.ToInt64(reader["PlanSetupSer"]);
                        if (reader.Read()) throw new InvalidOperationException("Plan-UID ist in ARIA nicht eindeutig.");
                    }
                }
                using (var command = new SqlCommand(HistorySql, connection))
                {
                    command.CommandTimeout = 15;
                    command.Parameters.Add("@planSetupSer", SqlDbType.BigInt).Value = planSetupSer;
                    using (SqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            if (reader["StatusDate"] != DBNull.Value)
                                rows.Approvals.Add(new KeyValuePair<string, DateTime>(Convert.ToString(reader["Status"]), Convert.ToDateTime(reader["StatusDate"])));
                    }
                }
                return rows;
            }
        }

        /// <summary>SQL-Fehler in Klartext: kein Leserecht, Anmeldung abgelehnt, Server nicht erreichbar.</summary>
        public static string Explain(Exception exception)
        {
            var sql = exception as SqlException;
            if (sql == null) return exception.GetType().Name + ": " + exception.Message;
            switch (sql.Number)
            {
                case 229: return "kein Leserecht auf die Tabellen – Lese-Rolle für euer Windows-Konto bei der IT beantragen";
                case 18456: return "Anmeldung abgelehnt – das Windows-Konto ist auf dem Server nicht eingerichtet";
                case 4060: return "Datenbank nicht zugreifbar – Name in aria-sql.ini prüfen";
                case -2: return "Zeitüberschreitung – Server erreichbar, aber langsam";
                default: return "Server nicht erreichbar oder Fehler " + sql.Number + " – Servername in aria-sql.ini prüfen";
            }
        }
    }

    /// <summary>Ergebnis: Plan aus ESAPI, ARIA-Teil, Freigabe-Verlauf und ein Vergleich – einfache Texte für das Fenster.</summary>
    internal sealed class AriaFacts
    {
        public string Title = string.Empty;
        public List<KeyValuePair<string, string>> Plan = new List<KeyValuePair<string, string>>();
        public List<KeyValuePair<string, string>> Aria = new List<KeyValuePair<string, string>>();
        public List<string[]> History = new List<string[]>();
        public Light AriaLight = Light.None;
        public string AriaMessage = string.Empty;
        public bool StatusMatches;
    }

    /// <summary>Die Kernlogik: ESAPI-Daten und SQL zusammenführen. Der Lesezugriff kommt als Funktion herein (testbar).</summary>
    internal static class PlanAriaStatus
    {
        public static AriaFacts Build(PlanInfo plan, AriaSqlConfig config, Func<AriaSqlConfig, string, AriaPlanRows> read)
        {
            var facts = new AriaFacts();
            facts.Title = "Plan " + plan.PlanId + (plan.CourseId.Length > 0 ? "  ·  Course " + plan.CourseId : string.Empty);
            facts.Plan.Add(Pair("Freigabestatus (ESAPI)", plan.ApprovalStatus));
            facts.Plan.Add(Pair("Plan-UID", plan.PlanUid));
            facts.Aria.Add(Pair("Verbindung", config.IsReady ? "Windows-Anmeldung, nur lesend" : "–"));

            if (!config.IsReady)
            {
                facts.AriaLight = Light.Warn;
                facts.AriaMessage = "ARIA-Datenbank " + config.Problem + ". Der ESAPI-Teil oben gilt trotzdem.";
                return facts;
            }
            AriaPlanRows rows;
            try
            {
                rows = read(config, plan.PlanUid);
            }
            catch (Exception exception)
            {
                facts.AriaLight = Light.Warn;
                facts.AriaMessage = "ARIA-Datenbank: " + AriaQueries.Explain(exception) + ". Der ESAPI-Teil oben gilt trotzdem.";
                return facts;
            }
            if (rows == null)
            {
                facts.AriaLight = Light.Warn;
                facts.AriaMessage = "Plan-UID in dieser ARIA-Datenbank nicht gefunden (anderes System oder noch nicht gespeichert).";
                return facts;
            }
            facts.Aria.Add(Pair("Plan in ARIA", rows.CourseId + " / " + rows.PlanSetupId));
            facts.Aria.Add(Pair("Status in ARIA", rows.Status));
            facts.Aria.Add(Pair("Status seit", rows.StatusDate.HasValue ? rows.StatusDate.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "–"));
            foreach (KeyValuePair<string, DateTime> approval in rows.Approvals)
                facts.History.Add(new[] { approval.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), approval.Key });

            facts.StatusMatches = string.Equals(Normalize(rows.Status), Normalize(plan.ApprovalStatus), StringComparison.OrdinalIgnoreCase);
            facts.AriaLight = facts.StatusMatches ? Light.Ok : Light.Warn;
            facts.AriaMessage = facts.StatusMatches
                ? "ESAPI und ARIA-Datenbank zeigen denselben Freigabestatus. " + rows.Approvals.Count + " Statuswechsel im Verlauf."
                : "ESAPI und ARIA-Datenbank zeigen verschiedene Status – Plan neu laden oder Speichern in Eclipse prüfen.";
            return facts;
        }

        /// <summary>ESAPI nennt den Status z. B. "PlanningApproved", die Datenbank "PlanApproval" – auf einen Nenner bringen.</summary>
        public static string Normalize(string status)
        {
            switch ((status ?? string.Empty).Replace(" ", string.Empty).ToLowerInvariant())
            {
                case "planapproval": case "planningapproved": return "planning-approved";
                case "treatapproval": case "treatmentapproved": return "treatment-approved";
                case "unapproved": return "unapproved";
                case "reviewed": return "reviewed";
                case "rejected": return "rejected";
                case "retired": return "retired";
                case "completed": return "completed";
                case "completedearly": return "completed-early";
                case "externalapproval": case "externallyapproved": return "externally-approved";
                default: return (status ?? string.Empty).ToLowerInvariant();
            }
        }

        private static KeyValuePair<string, string> Pair(string name, string value)
        {
            return new KeyValuePair<string, string>(name, string.IsNullOrEmpty(value) ? "–" : value);
        }
    }

    /// <summary>Die Ansicht: bekommt nur Daten und baut das Fenster – oder denselben Inhalt als JSON.</summary>
    internal static class PlanAriaView
    {
        public static readonly string[] HistoryHeaders = { "Zeitpunkt", "Status" };
        public const string Done = "Gelesen über context.PlanSetup und zwei SELECT-Abfragen mit der Plan-UID. Das Skript hat nichts verändert.";
        public const string Status = "ESAPI + SQL  ·  nur lesen";

        public static SummitWindow Build(AriaFacts facts)
        {
            var window = new SummitWindow("Plan in ARIA", facts.Title, 820, 620);
            window.AddCard("Plan aus ESAPI", Ui.KeyValues(facts.Plan));
            window.AddCard("ARIA-Datenbank", Ui.Stack(Ui.Notice(facts.AriaLight, facts.AriaMessage), Ui.KeyValues(facts.Aria)));
            if (facts.History.Count > 0) window.AddCard("Freigabe-Verlauf", Ui.Table(HistoryHeaders, facts.History, null));
            window.AddCard("Was gerade passiert ist", Ui.Notice(Light.Info, Done));
            window.SetStatus(Status);
            window.AddButton("Schließen", true, window.Close);
            return window;
        }

        public static string ToJson(AriaFacts facts)
        {
            var cards = new List<string> { Json.ValuesCard("Plan aus ESAPI", facts.Plan), Json.NoticeCard("ARIA-Datenbank", facts.AriaLight, facts.AriaMessage), Json.ValuesCard("Verbindung", facts.Aria) };
            if (facts.History.Count > 0) cards.Add(Json.TableCard("Freigabe-Verlauf", HistoryHeaders, facts.History, null, null));
            cards.Add(Json.NoticeCard("Was gerade passiert ist", Light.Info, Done));
            return Json.View("12_SqlInEsapi", "Plan in ARIA", facts.Title, cards.ToArray(), Status, "Schließen");
        }
    }

    /// <summary>Zweiter Einstieg ohne Fenster: dieselbe Logik, Befund als Textdatei (ohne Patientenkennung).</summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("12_SqlInEsapi");
            try
            {
                if (context.PlanSetup == null)
                {
                    report.Add(Light.Fail, "context", "kein Plan im Kontext");
                }
                else
                {
                    PlanInfo plan = PlanInfo.From(context.PlanSetup);
                    report.Add(plan.PlanUid.Length > 0 ? Light.Ok : Light.Fail, "plan_uid_present", plan.PlanUid.Length > 0);
                    AriaSqlConfig config = AriaSqlConfig.Find();
                    report.Add(config.IsReady ? Light.Ok : Light.Warn, "config", config.IsReady ? "bereit" : config.Problem);
                    AriaFacts facts = PlanAriaStatus.Build(plan, config, AriaQueries.Read);
                    report.Add(facts.AriaLight, "aria", facts.AriaMessage);
                    report.Add("history_rows", facts.History.Count);
                    SummitWindow window = PlanAriaView.Build(facts);
                    report.Add(Light.Ok, "window_layout_height", Math.Round(window.ProbeLayout()));
                    window.Close();
                    report.SetView(PlanAriaView.ToJson(facts));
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
