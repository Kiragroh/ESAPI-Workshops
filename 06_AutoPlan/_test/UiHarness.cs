// Lokaler Oberflächentest ohne Eclipse und ohne Patientendaten.
// Zeigt das echte AutoPlan-Fenster mit einer Attrappen-Engine (erfundene Zahlen) und speichert Bildschirmfotos.
// Bauen und starten: _test\Test-Ui.ps1
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Summit;
using Summit.AutoPlan;

public static class UiHarness
{
    private static readonly string[] Names = { "Eingangsprüfung", "Hilfsstrukturen erzeugen", "Plan und Felder anlegen",
        "Optimierungsziele setzen", "Optimieren und Dosis rechnen", "Plan gegen Ziele auswerten" };
    private static readonly string[] Details = { "7 von 7 Rollen zugeordnet (CT_Demo) · KBP-Vorhersage für 5 Risikoorgane", "7 Hilfsstrukturen in zSummit_AP",
        "zSummit_AP / zAutoPlan1 · 2 Bögen · Halcyon (Beispiel)", "14 Ziele + automatisches Normalgewebsziel", "612 MU · normiert auf D50% = 68,0 Gy",
        "9 erfüllt, 1 knapp, 1 verfehlt" };

    /// <summary>Muss auf einem STA-Thread laufen (Windows PowerShell 5.1 ist STA).</summary>
    public static int Run(string output)
    {
        var planner = FakePlanner(0, null);
        var view = new AutoPlanView(planner, delegate(Action work) { work(); });   // ohne Eclipse: Auftrag sofort ausführen
        var window = Field<Window>(view, "window");
        var next = Field<Button>(view, "next");
        var extras = Field<List<Button>>(view, "extras");
        window.Show();
        Snap(window, Path.Combine(output, "autoplan_ui_0_start.png"));
        for (int i = 0; i < planner.Steps.Count; i++)
        {
            Click(window, next);
            if (i == 0 || i == 5) Snap(window, Path.Combine(output, "autoplan_ui_" + (i + 1) + ".png"));
        }
        bool planned = (string)next.Content == "Fertig" && extras.All(b => b.IsEnabled);
        Click(window, extras[0]);                                                  // Planziele nachschärfen
        Click(window, extras[1]);                                                  // Dosislöcher und Hotspots
        Snap(window, Path.Combine(output, "autoplan_ui_7.png"));
        bool chart = Field<StackPanel>(view, "spotPanel").Visibility == Visibility.Visible && planner.SpotHistory.Count == 2;
        bool tuned = Tune(window, planner, output);
        Click(window, extras[2]);                                                  // Neuer Plan
        bool restarted = (string)next.Content == "Schritt 3 ausführen" && next.IsEnabled && !extras[0].IsEnabled;
        Click(window, next);
        bool again = (string)next.Content == "Schritt 4 ausführen";
        window.Close();
        bool ok = planned && restarted && again && chart && tuned;
        Console.WriteLine((ok ? "UI OK" : "UI FEHLER") + ": 6 Schritte = " + planned + ", neuer Plan setzt auf Schritt 3 zurück = " + restarted + ", Schritt 3 läuft erneut = " + again +
            ", Verlauf Löcher/Hotspots = " + chart + ", Einstellungsfenster übernimmt = " + tuned);
        return ok ? 0 : 1;
    }

    /// <summary>Einstellungsfenster der Optimierung: zeigen, Werte ändern, übernehmen – landet es in planner.Settings?</summary>
    private static bool Tune(Window owner, Planner planner, string output)
    {
        var dialog = new OptimizerDialog(owner, planner);
        var window = Field<Window>(dialog, "window");
        window.Show();
        Snap(window, Path.Combine(output, "autoplan_ui_settings.png"));
        Field<RadioButton[]>(dialog, "start")[2].IsChecked = true;
        Field<ComboBox>(dialog, "cycles").SelectedIndex = 2;
        Field<RadioButton>(dialog, "manual").IsChecked = true;
        var options = Field<List<KeyValuePair<string[], ComboBox>>>(dialog, "options");
        if (options[0].Value.IsEditable || !options[1].Value.IsEditable) return false;   // feste Liste vs. Eingabezeile
        var gpu = options.Last().Value;                                                  // Optionsname mit Pfad wie in Eclipse
        if (gpu.IsEditable || !gpu.Items.Contains("Yes") || !gpu.Items.Contains("No")) return false;
        options[0].Value.SelectedItem = "OFF";
        dialog.Apply();
        var s = planner.Settings;
        return s.Start == 2 && s.Cycles == 3 && s.ManualNto && s.Overrides.Count == 1 && s.Describe().Contains("3 Zyklen");
    }

    /// <summary>
    /// Prüft die Aufteilung auf zwei Threads wie im echten Lauf: Stage.Show blockiert den aufrufenden ("ESAPI"-)Thread,
    /// das Fenster läuft auf einem eigenen. Jeder Schritt dauert hier 0,6 s; währenddessen muss das Fenster weiterlaufen.
    /// </summary>
    public static int RunThreaded()
    {
        var stepThreads = new List<int>();
        var planner = FakePlanner(600, stepThreads);
        int uiThread = 0, ticksWhileBusy = 0;
        bool finished = false;
        Stage.Opened = delegate(AutoPlanView view)
        {
            uiThread = Thread.CurrentThread.ManagedThreadId;
            var window = Field<Window>(view, "window");
            var busy = typeof(AutoPlanView).GetField("busy", BindingFlags.NonPublic | BindingFlags.Instance);
            var next = Field<Button>(view, "next");
            var all = Field<Button>(view, "all");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            int age = 0;
            timer.Tick += delegate
            {
                if (++age == 5) all.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));   // "Alle Schritte"
                if ((bool)busy.GetValue(view)) ticksWhileBusy++;
                if ((string)next.Content != "Fertig" && age < 300) return;
                finished = (string)next.Content == "Fertig";
                timer.Stop();
                window.Close();
            };
            timer.Start();
        };
        int caller = Thread.CurrentThread.ManagedThreadId;
        Stage.Show(planner);
        Stage.Opened = null;
        bool onCaller = stepThreads.Count == planner.Steps.Count && stepThreads.All(id => id == caller);
        bool ok = finished && onCaller && uiThread != caller && ticksWhileBusy >= 20;
        Console.WriteLine((ok ? "THREAD OK" : "THREAD FEHLER") + ": Schritte auf dem aufrufenden Thread = " + onCaller + ", Fenster auf eigenem Thread = " +
            (uiThread != caller) + ", Fenster-Takte während der Schritte = " + ticksWhileBusy + ", fertig = " + finished);
        return ok ? 0 : 1;
    }

    /// <summary>Schichtansicht mit einem erfundenen Phantom (Kreise statt Anatomie, glockenförmige Dosis).</summary>
    public static int RunSlices(string output)
    {
        var image = new CaseImage { Width = 256, Height = 256, X0 = -255, Y0 = -255, Dx = 2, Dy = 2, RxGy = 68,
            Z = Enumerable.Range(0, 41).Select(k => -60.0 + 3 * k).ToArray(), Gray = new byte[41][],
            DoseWidth = 100, DoseHeight = 100, DoseX0 = -125, DoseY0 = -125, DoseDx = 2.5, DoseDy = 2.5,
            DoseZ = Enumerable.Range(0, 31).Select(k => -45.0 + 3 * k).ToArray(), Dose = new float[31][] };
        for (int k = 0; k < image.Z.Length; k++)
        {
            image.Gray[k] = new byte[256 * 256];
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                {
                    double px = -255 + 2 * x, py = -255 + 2 * y, body = px * px / (170.0 * 170) + py * py / (115.0 * 115);
                    image.Gray[k][y * 256 + x] = (byte)(body > 1 ? 0 : Math.Sqrt(px * px + (py - 40) * (py - 40)) < 18 ? 70 : 130);
                }
        }
        for (int k = 0; k < image.DoseZ.Length; k++)
        {
            image.Dose[k] = new float[100 * 100];
            for (int y = 0; y < 100; y++)
                for (int x = 0; x < 100; x++)
                {
                    double px = -125 + 2.5 * x, py = -125 + 2.5 * y, pz = image.DoseZ[k];
                    image.Dose[k][y * 100 + x] = (float)(70 * Math.Exp(-(px * px + py * py) / (2 * 38.0 * 38) - pz * pz / (2 * 30.0 * 30)));
                }
        }
        foreach (var s in new[] { new object[] { "PTV", 0.0, 0.0, 30.0, new byte[] { 255, 0, 0 } }, new object[] { "Rectum", 0.0, 40.0, 18.0, new byte[] { 150, 90, 40 } },
            new object[] { "Bladder", 0.0, -45.0, 28.0, new byte[] { 255, 220, 0 } }, new object[] { "zRing", 0.0, 0.0, 44.0, new byte[] { 160, 160, 160 } },
            new object[] { "Loch 1", -16.0, 12.0, 7.0, new byte[] { 0, 190, 255 } }, new object[] { "Hotspot 1", 14.0, -10.0, 6.0, new byte[] { 255, 0, 220 } } })
        {
            var planes = new List<float[]>[image.Z.Length];
            for (int k = 0; k < planes.Length; k++)
            {
                planes[k] = new List<float[]>();
                if (Math.Abs(image.Z[k]) > 30) continue;
                double radius = (double)s[3] * Math.Sqrt(1 - image.Z[k] * image.Z[k] / 1000.0);
                planes[k].Add(Enumerable.Range(0, 48).SelectMany(i => new[] { (float)((double)s[1] + radius * Math.Cos(i * Math.PI / 24)),
                    (float)((double)s[2] + radius * Math.Sin(i * Math.PI / 24)) }).ToArray());
            }
            image.Contours[(string)s[0]] = planes;
            image.Colors[(string)s[0]] = (byte[])s[4];
        }
        var owner = new Window { Width = 10, Height = 10, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        owner.Show();
        var view = new SliceView(owner);
        view.Show(image);
        var window = Field<Window>(view, "window");
        var slider = Field<Slider>(view, "slider");
        Snap(window, Path.Combine(output, "autoplan_slices_1.png"));
        slider.Value += 6;
        Snap(window, Path.Combine(output, "autoplan_slices_2.png"));
        bool ok = view.IsOpen && Field<Canvas>(view, "canvas").Children.Count >= 4;
        owner.Close();
        Console.WriteLine((ok ? "SLICES OK" : "SLICES FEHLER") + ": Schichtansicht mit erfundenem Phantom gezeichnet");
        return ok ? 0 : 1;
    }

    private static Planner FakePlanner(int stepMilliseconds, List<int> stepThreads)
    {
        var planner = (Planner)FormatterServices.GetUninitializedObject(typeof(Planner));
        // Bilder für die Folien: Protokoll 02 (56/68 Gy), Gerätename durch einen allgemeinen ersetzt (keine interne Kennung im Bild)
        var protocol = new Dictionary<string, object>(Protocol.LoadAll().First(p => Protocol.Str(p, "name").Contains("56/68")));
        var machine = new Dictionary<string, object>(Protocol.Map(protocol["machine"]));
        machine["id"] = "Halcyon (Beispiel)";
        protocol["machine"] = machine;
        Set(planner, "P", protocol);
        Set(planner, "Steps", new List<Step>());
        Set(planner, "Extras", new List<Step>());
        Set(planner, "CheckRows", new List<string[]>());
        Set(planner, "ScoreRows", new List<string[]>());
        Set(planner, "CheckLights", new List<Light>());
        Set(planner, "ScoreLights", new List<Light>());
        Set(planner, "Dvh", new Dictionary<string, DvhData>());
        Set(planner, "NoticeLog", new List<string>());
        Set(planner, "SpotHistory", new List<double[]>());
        Set(planner, "SpotLabels", new List<string>());
        Set(planner, "SpotSeries", new List<string> { "Löcher 68 Gy", "Hotspots 68 Gy", "Löcher 56 Gy", "Hotspots 56 Gy" });
        planner.Settings = OptimizerSettings.From(planner.P);
        planner.ModelOptions = new List<string[]>   // erfundene Namen und Werte
        {
            new[] { "DOSIS_DEMO", "HeterogeneityCorrection", "ON", "ON" },
            new[] { "DOSIS_DEMO", "Beispieloption ohne Liste", "1", "1" },
            new[] { "DOSIS_DEMO", "CalculationGridSizeInCM", "0.25", "0.25" },
            new[] { "OPT_DEMO", "VMAT/ApertureShapeController", "Off", "Off" },
            new[] { "OPT_DEMO", "VMAT/MRLevelAtRestart", "MR4", "MR4" },
            new[] { "OPT_DEMO", "General/GpuSettings/UseGPU", "No", "No" }
        };
        planner.Acknowledge = true;
        typeof(Planner).GetProperty("SetId").SetValue(planner, "CT_Demo", null);
        Set(planner, "model", new Dictionary<string, object>());   // schaltet den wissensbasierten Weg im Fenster frei
        planner.KbpNote = "Eigenes Modell aus 22 früheren Plänen: Abstand zum PTV → erreichbares DVH.";
        for (int i = 0; i < Names.Length; i++)
        {
            int index = i;
            planner.Steps.Add(new Step
            {
                Name = Names[i],
                Run = delegate
                {
                    if (stepThreads != null) stepThreads.Add(Thread.CurrentThread.ManagedThreadId);
                    Thread.Sleep(stepMilliseconds);
                    Fake(planner, index);
                    return Details[index];
                }
            });
        }
        planner.Extras.Add(new Step { Name = "Planziele nachschärfen", Run = delegate { Fake(planner, 6); return "2 Ziele nachgeschärft · 10 erfüllt, 1 knapp, 0 verfehlt"; } });
        planner.Extras.Add(new Step { Name = "Dosislöcher und Hotspots", Run = delegate { Fake(planner, 6); Spot(planner); return "Loch in PTV_68 0,8 cm³, Hotspot in zPTV56_far 1,9 cm³ · 10 erfüllt, 1 knapp, 0 verfehlt"; } });
        planner.Extras.Add(new Step { Name = "Neuer Plan", Run = delegate { return "zAutoPlan1 bleibt im Kurs; Schritte 3–6 legen den nächsten Plan an"; } });
        return planner;
    }

    // Erfundene Werte: Struktur, Kennzahl, Ziel, erster Durchlauf, nach der Iteration, KBP-Vorhersage, Rolle, Ampel 1, Ampel 2
    private static readonly object[][] Goals =
    {
        new object[] { "PTV_68", "D98%", "≥ 64,6 Gy", "65,4 Gy", "65,3 Gy", "–", "ptv_high", Light.Ok, Light.Ok },
        new object[] { "PTV_68", "D2%", "≤ 72,8 Gy", "70,9 Gy", "71,0 Gy", "–", "ptv_high", Light.Ok, Light.Ok },
        new object[] { "zPTV56_opt", "D98%", "≥ 53,2 Gy", "54,1 Gy", "53,9 Gy", "–", "zPTV56_opt", Light.Ok, Light.Ok },
        new object[] { "Rectum", "V60Gy", "≤ 15,0 %", "16,9 %", "13,8 %", "12,4 %", "rectum", Light.Warn, Light.Ok },
        new object[] { "Rectum", "V50Gy", "≤ 30,0 %", "27,5 %", "24,1 %", "22,8 %", "rectum", Light.Ok, Light.Ok },
        new object[] { "Rectum", "V40Gy", "≤ 32,0 %", "41,7 %", "35,2 %", "33,0 %", "rectum", Light.Fail, Light.Warn },
        new object[] { "Bladder", "V60Gy", "≤ 20,0 %", "9,6 %", "9,4 %", "8,1 %", "bladder", Light.Ok, Light.Ok },
        new object[] { "Bladder", "V50Gy", "≤ 35,0 %", "15,3 %", "15,0 %", "13,9 %", "bladder", Light.Ok, Light.Ok },
        new object[] { "Femur_L", "D2%", "≤ 45,0 Gy", "31,2 Gy", "31,5 Gy", "27,6 Gy", "femur_l", Light.Ok, Light.Ok },
        new object[] { "Femur_R", "D2%", "≤ 45,0 Gy", "29,8 Gy", "30,1 Gy", "26,9 Gy", "femur_r", Light.Ok, Light.Ok },
        new object[] { "BowelSpace", "D2%", "≤ 57,0 Gy", "55,8 Gy", "55,5 Gy", "54,9 Gy", "bowel", Light.Ok, Light.Ok }
    };

    /// <summary>Füllt die Anzeige-Daten wie die echte Engine; step 6 steht für "nach einer weiteren Iteration".</summary>
    private static void Fake(Planner planner, int step)
    {
        if (step == 0)
        {
            Add(planner.CheckRows, planner.CheckLights, Light.Ok, "ptv_high", "PTV_68", "52,3 cm³");
            Add(planner.CheckRows, planner.CheckLights, Light.Ok, "ptv_low", "PTV_56", "684,0 cm³");
            Add(planner.CheckRows, planner.CheckLights, Light.Ok, "rectum", "Rectum", "81,4 cm³");
            Add(planner.CheckRows, planner.CheckLights, Light.Ok, "bladder", "Bladder", "265,9 cm³");
            Add(planner.CheckRows, planner.CheckLights, Light.Ok, "femur_l", "Femur_L", "198,2 cm³");
            Add(planner.CheckRows, planner.CheckLights, Light.Ok, "femur_r", "Femur_R", "201,7 cm³");
            Add(planner.CheckRows, planner.CheckLights, Light.Ok, "bowel", "BowelSpace", "1406,5 cm³");
            foreach (var organ in new[] { new object[] { "rectum", "Rectum", 24.0, new byte[] { 150, 90, 40 } }, new object[] { "bladder", "Bladder", 12.0, new byte[] { 230, 200, 30 } } })
            {
                var data = planner.Dvh[(string)organ[0]] = new DvhData { Title = (string)organ[1], Rgb = (byte[])organ[3] };
                for (double gy = 0; gy <= 74; gy += 2)
                {
                    double v = Sigmoid(gy, (double)organ[2], 9);
                    data.Predicted.Add(new[] { gy, v });
                    data.Low.Add(new[] { gy, Math.Max(0, v - 9 * v * (100 - v) / 2500) });
                    data.High.Add(new[] { gy, Math.Min(100, v + 11 * v * (100 - v) / 2500) });
                }
                data.Goals.Add(new[] { 60.0, 15.0, 0.0 });
                data.Goals.Add(new[] { 40.0, 32.0, 0.0 });
            }
        }
        if (step == 3)
            foreach (var data in planner.Dvh.Values)
                foreach (double volume in new[] { 10.0, 25.0, 40.0, 60.0 })
                    data.Objectives.Add(new[] { data.Predicted.First(p => p[1] <= volume)[0] * 0.95, volume, 0.0 });
        if (step == 4) planner.NoticeLog.Add("Quittiert: Hinweis – erfundener Beispieltext eines Hinweises aus der Dosisberechnung.");
        if (step != 0 && step != 5 && step != 6) return;
        if (step != 0)
        {
            if (!planner.Dvh.ContainsKey("ptv_high")) planner.Dvh["ptv_high"] = new DvhData { Title = "PTV_68", Rgb = new byte[] { 220, 30, 30 } };
            foreach (var entry in planner.Dvh)
            {
                bool target = entry.Key == "ptv_high";
                if (step == 6) entry.Value.Before = entry.Value.Achieved;
                entry.Value.Achieved = Enumerable.Range(0, 38).Select(i => new[] { i * 2.0, target ? Sigmoid(i * 2.0, 67.5, 0.8)
                    : Sigmoid(i * 2.0, (entry.Key == "rectum" ? 27.0 : 13.0) - (step == 6 ? 3 : 0), 9) }).ToList();
                entry.Value.Goals.Clear();
                if (target) entry.Value.Goals.Add(new[] { 64.6, 98.0, (double)(int)Light.Ok });
                else
                {
                    entry.Value.Goals.Add(new[] { 60.0, 15.0, (double)(int)Light.Ok });
                    entry.Value.Goals.Add(new[] { 40.0, 32.0, (double)(int)(step == 6 || entry.Key == "bladder" ? Light.Warn : Light.Fail) });
                }
            }
        }
        planner.ScoreRows.Clear();
        planner.ScoreLights.Clear();
        foreach (var g in Goals)
            Add(planner.ScoreRows, planner.ScoreLights, step == 0 ? Light.None : (Light)g[step == 5 ? 7 : 8], (string)g[0], (string)g[1], (string)g[2],
                step == 0 ? "–" : (string)g[step == 5 ? 3 : 4], step == 6 ? (string)g[3] : string.Empty, (string)g[5], (string)g[6]);
    }

    /// <summary>Erfundener Verlauf je Dosislevel (68 / 56 Gy), danach je Runde kleiner.</summary>
    private static void Spot(Planner planner)
    {
        if (planner.SpotHistory.Count == 0) { planner.SpotHistory.Add(new[] { 0.6, 1.3, 2.1, 2.8 }); planner.SpotLabels.Add("Start"); }
        var last = planner.SpotHistory.Last();
        planner.SpotHistory.Add(new[] { last[0] * 0.3, last[1] * 0.2, last[2] * 0.5, last[3] * 0.6 });
        planner.SpotLabels.Add("nach " + (planner.SpotHistory.Count - 1));
    }

    private static double Sigmoid(double gy, double half, double width) { return 100 / (1 + Math.Exp((gy - half) / width)); }

    private static void Add(List<string[]> rows, List<Light> lights, Light light, params string[] cells)
    {
        rows.Add(cells);
        lights.Add(light);
    }

    private static void Set(object target, string field, object value)
    {
        target.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).SetValue(target, value);
    }

    private static T Field<T>(object target, string field)
    {
        return (T)target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);
    }

    private static void Click(Window window, Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));   // Ergebnis des Schritts anzeigen lassen
    }

    private static void Snap(Window window, string path)
    {
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            context.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path)) encoder.Save(stream);
    }
}
