// AutoPlan.cs – Scripting Summit 2026, Demo-Stufe 6: vom Struktursatz zum bewerteten VMAT-Plan.
//
// WAS LERNE ICH HIER?
//   - Wie ein Skript in ESAPI schreibt: BeginModifications, Kopie des Struktursatzes, neue Hilfsstrukturen,
//     neuer Kurs und Plan, Bögen, Optimierungsziele, OptimizeVMAT, CalculateDose.
//   - Wie man einen Plan automatisch bewertet: DVH-Kennzahlen (D98%, V40Gy) gegen Planziele als Ampel.
//   - Wie man das Fallwissen aus dem Code heraushält: alles steht in einem Protokoll (JSON).
//   - Wie ein kleines wissensbasiertes Modell ohne RapidPlan funktioniert (Klasse Kbp, Ordner "kbp").
//
// LESEREIHENFOLGE FÜR EINSTEIGER (Details: README.md, Abschnitt "Lesepfad für Einsteiger"):
//   1. Script.Execute (gleich unten)            – der Einstieg, drei Zeilen
//   2. Planner-Konstruktor                      – die Liste der Schritte
//   3. Check, Contour, CreatePlan, SetObjectives, Optimize, Evaluate – je ein Schritt, Überschriften "Schritt n"
//   4. Refine, Spots                            – Iterationen nach Schritt 6
//   5. Kbp.Sample / Kbp.Predict                 – der wissensbasierte Weg
//   Alles ab "Oberfläche" (AutoPlanView, SliceView, Diagramme, Dialoge) und der eingebettete Block am Ende
//   ist Darstellung und kann beim ersten Lesen übersprungen werden.
//
// Ablauf:  Eingangsprüfung -> Hilfsstrukturen -> Plan und Felder -> Optimierungsziele
//          -> Optimierung und Dosis -> Auswertung gegen Planziele -> Iterationen (nachschärfen, Löcher/Hotspots).
// Alles Fallspezifische (Strukturnamen, Ableitungen, Maschine, Ziele) steht im Protokoll (JSON, Ordner "protocols").
//
// SCHREIBENDES SKRIPT. Es legt ausschließlich Neues an: Kurs "zSummit_AP", eine Kopie des Struktursatzes
// und einen neuen Plan. Vorhandene Kurse, Pläne und Strukturen werden nicht verändert, nichts wird genehmigt
// oder exportiert. Gespeichert wird erst, wenn Eclipse bzw. der Runner am Ende danach fragt.
// Demo- und Lehrcode: keine klinische Freigabe.
//
// Zwei Wege zu den OAR-Zielen: regelbasiert (Protokoll) oder wissensbasiert (eigenes kleines Modell, Ordner "kbp",
// ohne RapidPlan): aus früheren Plänen gelernte Abstand-Dosis-Statistik sagt das erreichbare DVH vorher.
//
// Einstiege: VMS.TPS.Script (Fenster), VMS.TPS.SelfTest / SelfTestKbp (ohne Fenster, Befund als Datei),
//            VMS.TPS.KbpExtract (nur lesend: anonyme Trainingszählungen für das Modell).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Summit;
using Summit.AutoPlan;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;
using Point3D = System.Windows.Media.Media3D.Point3D;
using Rect3D = System.Windows.Media.Media3D.Rect3D;
using Polygon = System.Windows.Shapes.Polygon;
using Polyline = System.Windows.Shapes.Polyline;
using BitmapSource = System.Windows.Media.Imaging.BitmapSource;

[assembly: ESAPIScript(IsWriteable = true)]

namespace VMS.TPS
{
    public class Script
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Execute(ScriptContext context)
        {
            if (context == null || context.Patient == null)
                throw new InvalidOperationException("AutoPlan braucht einen geöffneten Patienten.");
            Stage.Show(new Planner(context.Patient, Planner.Selected(context), Protocol.LoadAll(), true));
        }
    }

    /// <summary>
    /// Ohne Fenster, für automatische Tests. In einer Kopie ohne Schreibkennzeichen (_build\readonly) läuft nur
    /// die lesende Eingangsprüfung – so lässt sich der Anfang prüfen, ohne dass irgendetwas geändert werden kann.
    /// </summary>
    public class SelfTest
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Execute(ScriptContext context) { Run(context, false); }

        internal static void Run(ScriptContext context, bool useKbp)
        {
            bool writeable = typeof(SelfTest).Assembly.GetCustomAttributes(typeof(ESAPIScriptAttribute), false)
                .Cast<ESAPIScriptAttribute>().Any(a => a.IsWriteable);
            Headless.Run(delegate { return new Planner(context.Patient, Planner.Selected(context), Protocol.LoadAll(), writeable); }, useKbp);
        }
    }

    /// <summary>Wie SelfTest, aber mit dem wissensbasierten Weg (OAR-Ziele aus der Modellvorhersage).</summary>
    public class SelfTestKbp
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Execute(ScriptContext context) { SelfTest.Run(context, true); }
    }

    /// <summary>
    /// Nur lesend, für das Training des Modells: sucht einen früheren Plan mit gültiger Dosis, der zum Protokoll passt,
    /// und schreibt dessen Abstand-Dosis-Zählungen in den Befund. Der Befund enthält keine Kennung des Falls.
    /// </summary>
    public class KbpExtract
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Execute(ScriptContext context)
        {
            var report = new Report("kbp");
            try { report.Add("json", Kbp.ExtractCase(context.Patient, Protocol.LoadAll())); }
            catch (Exception exception) { report.Add(Light.Warn, "skip", exception.GetType().Name + ": " + exception.Message); }
            report.Save();
        }
    }
}

namespace Summit.AutoPlan
{
    /// <summary>Protokoll = geparstes JSON. Zugriff über kleine Helfer statt eigener Klassen.</summary>
    internal static class Protocol
    {
        public static List<Dictionary<string, object>> LoadAll()
        {
            var all = Files().Select(file => Map(Json.Parse(File.ReadAllText(file)))).ToList();
            if (all.Count == 0) throw new FileNotFoundException("Kein Protokoll (*.json) im Ordner 'protocols' gefunden.");
            return all;
        }

        public static IEnumerable<string> Files()
        {
            string folder = Folder("protocols");
            return folder == null ? new string[0] : Directory.GetFiles(folder, "*.json").OrderBy(f => f).ToArray();
        }

        /// <summary>Sucht einen Unterordner neben dieser Quelldatei (für die Testkopie unter _build\readonly: im Demo-Ordner).</summary>
        public static string Folder(string name, [CallerFilePath] string source = "")
        {
            string folder = Path.GetDirectoryName(source) ?? string.Empty;
            return new[] { Path.Combine(folder, name), Path.Combine(folder, @"..\..\06_AutoPlan", name) }.FirstOrDefault(Directory.Exists);
        }

        public static IEnumerable<string> Strings(object list) { return ((List<object>)list).Cast<string>(); }

        public static IEnumerable<double> Numbers(object list)
        {
            return ((List<object>)list).Select(value => Convert.ToDouble(value, CultureInfo.InvariantCulture));
        }

        public static Dictionary<string, object> Map(object value) { return (Dictionary<string, object>)value; }

        public static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> map, string key)
        {
            return map.ContainsKey(key) ? ((List<object>)map[key]).Select(Map) : new Dictionary<string, object>[0];
        }

        public static string Str(Dictionary<string, object> map, string key)
        {
            return map.ContainsKey(key) ? Convert.ToString(map[key], CultureInfo.InvariantCulture) : null;
        }

        public static double Num(Dictionary<string, object> map, string key, double fallback)
        {
            return map.ContainsKey(key) ? Convert.ToDouble(map[key], CultureInfo.InvariantCulture) : fallback;
        }
    }

    /// <summary>Kleiner JSON-Leser (Objekte, Listen, Texte ohne Escape-Zeichen, Zahlen, true/false/null).</summary>
    internal static class Json
    {
        public static object Parse(string text) { int i = 0; return Value(text, ref i); }

        private static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        private static object Value(string s, ref int i)
        {
            Skip(s, ref i);
            if (s[i] == '{')
            {
                var map = new Dictionary<string, object>();
                for (i++, Skip(s, ref i); s[i] != '}'; Skip(s, ref i))
                {
                    var key = (string)Value(s, ref i);
                    Skip(s, ref i);
                    i++; // Doppelpunkt
                    map[key] = Value(s, ref i);
                    Skip(s, ref i);
                    if (s[i] == ',') i++;
                }
                i++;
                return map;
            }
            if (s[i] == '[')
            {
                var list = new List<object>();
                for (i++, Skip(s, ref i); s[i] != ']'; Skip(s, ref i))
                {
                    list.Add(Value(s, ref i));
                    Skip(s, ref i);
                    if (s[i] == ',') i++;
                }
                i++;
                return list;
            }
            if (s[i] == '"')
            {
                int end = s.IndexOf('"', i + 1);
                string text = s.Substring(i + 1, end - i - 1);
                i = end + 1;
                return text;
            }
            int start = i;
            while (i < s.Length && ",}] \r\n\t".IndexOf(s[i]) < 0) i++;
            string token = s.Substring(start, i - start);
            if (token == "true") return true;
            if (token == "false") return false;
            if (token == "null") return null;
            return double.Parse(token, CultureInfo.InvariantCulture);
        }
    }

    internal sealed class Step
    {
        public string Name;
        public Func<string> Run; // gibt eine kurze Ergebniszeile zurück, wirft bei Fehlern
    }

    /// <summary>Daten der DVH-Ansicht einer Struktur. Punkte sind {Dosis in Gy, Volumen in %}.</summary>
    internal sealed class DvhData
    {
        public string Title;
        public byte[] Rgb = { 36, 51, 87 };                                                              // Strukturfarbe aus Eclipse
        public List<double[]> Achieved = new List<double[]>(), Before = new List<double[]>();           // Plan, Plan vor Schritt 7
        public List<double[]> Predicted = new List<double[]>(), Low = new List<double[]>(), High = new List<double[]>();   // KBP-Vorhersage mit Bereich
        public List<double[]> Objectives = new List<double[]>();   // gesetzte Optimierungsziele {Gy, %, Art: 0 = obere, 1 = untere Grenze, 2 = Mittelwert}
        public List<double[]> Goals = new List<double[]>();        // Planziele {Gy, %, Ampel}

        public DvhData Copy()
        {
            return new DvhData
            {
                Title = Title, Rgb = Rgb, Achieved = Achieved.ToList(), Before = Before.ToList(), Predicted = Predicted.ToList(),
                Low = Low.ToList(), High = High.ToList(), Objectives = Objectives.ToList(), Goals = Goals.ToList()
            };
        }
    }

    /// <summary>
    /// Was das Fenster nach einem Schritt anzeigt – als Kopie, weil das Fenster auf einem eigenen Thread läuft
    /// und die Engine (ESAPI) währenddessen weiterarbeiten darf.
    /// </summary>
    internal sealed class Snapshot
    {
        public string Detail;
        public bool Failed;
        public double Seconds;
        public List<string[]> CheckRows, ScoreRows;
        public List<Light> CheckLights, ScoreLights;
        public List<string> Notices;
        public List<DvhData> Curves;
        public CaseImage Image;      // Schichtansicht (null, solange nicht geladen)
        public List<double[]> SpotHistory;   // Löcher und Hotspots in cm³ je Messung
        public List<string> SpotLabels;
        public List<string> SpotSeries;      // Namen der Reihen, z. B. "Löcher 68 Gy"
    }

    /// <summary>
    /// Kopie der Bilddaten für die Schichtansicht: CT-Schichten (schon gefenstert), Konturen und Dosisebenen.
    /// Einmal aus ESAPI gelesen, danach unabhängig davon – so lässt sich auch während der Rechnung scrollen.
    /// Längen in mm im DICOM-System; nur axial ausgerichtete Bilder.
    /// </summary>
    internal sealed class CaseImage
    {
        public int Width, Height, First;                                          // First = Nummer der ersten geladenen Bildebene
        public double X0, Y0, Dx, Dy;
        public double[] Z;                                                        // z-Lage je Schicht
        public byte[][] Gray;                                                     // je Schicht Width × Height Grauwerte
        public double CenterX, CenterY, CenterZ;                                  // Mitte des Zielvolumens
        public Dictionary<string, List<float[]>[]> Contours = new Dictionary<string, List<float[]>[]>();   // Titel → je Schicht Polygone (x, y, x, y, …)
        public Dictionary<string, byte[]> Colors = new Dictionary<string, byte[]>();
        public float[][] Dose;                                                    // je Dosisebene Gy-Werte (null ohne Dosis)
        public int DoseWidth, DoseHeight;
        public double DoseX0, DoseY0, DoseDx, DoseDy, RxGy;
        public double[] DoseZ;

        /// <summary>Neue Hülle mit eigenen Verzeichnissen: Das Fenster zeichnet die alte, die Engine ergänzt die neue.</summary>
        public CaseImage Next()
        {
            var next = (CaseImage)MemberwiseClone();
            next.Contours = new Dictionary<string, List<float[]>[]>(Contours);
            next.Colors = new Dictionary<string, byte[]>(Colors);
            return next;
        }
    }

    /// <summary>
    /// Einstellungen der Optimierung: Vorgaben aus dem Protokoll ("optimizer", "nto", "models"), im Fenster änderbar.
    /// ESAPI 18 nimmt je Optimierungslauf genau eine Vorgabe an: Zwischendosis ja/nein, Startart oder Zahl der Zyklen.
    /// </summary>
    internal sealed class OptimizerSettings
    {
        public static readonly string[] StartModes = { "noIntermediateDose", "intermediateDose", "cycles" };
        public static readonly string[] RepeatModes = { "continueWithPlanDose", "continue", "restart" };
        public int Start;            // erster Lauf (Schritt 5, nach "Neuer Plan" und bei Neustart): Index in StartModes
        public int Cycles = 2;
        public int Repeat;           // weitere Läufe (Nachschärfen, Löcher und Hotspots): Index in RepeatModes
        public bool ManualNto;
        public double NtoPriority = 100, NtoDistanceMm = 5, NtoStartPercent = 105, NtoEndPercent = 60, NtoFallOff = 0.15;
        public double GridCm = 0.25;
        public bool Normalize = true;
        public Dictionary<string, string> Overrides = new Dictionary<string, string>();   // "Modell|Option" → Wert

        public static OptimizerSettings From(Dictionary<string, object> protocol)
        {
            var s = new OptimizerSettings();
            var o = protocol.ContainsKey("optimizer") ? Protocol.Map(protocol["optimizer"]) : new Dictionary<string, object>();
            var nto = protocol.ContainsKey("nto") ? Protocol.Map(protocol["nto"]) : new Dictionary<string, object>();
            s.Start = Math.Max(0, Array.IndexOf(StartModes, Protocol.Str(o, "start")));
            s.Repeat = Math.Max(0, Array.IndexOf(RepeatModes, Protocol.Str(o, "repeat")));
            s.Cycles = (int)Protocol.Num(o, "cycles", 2);
            s.Normalize = !o.ContainsKey("normalize") || (bool)o["normalize"];
            s.ManualNto = nto.ContainsKey("manual") && (bool)nto["manual"];
            s.NtoPriority = Protocol.Num(nto, "priority", 100);
            s.NtoDistanceMm = Protocol.Num(nto, "distanceMm", 5);
            s.NtoStartPercent = Protocol.Num(nto, "startPercent", 105);
            s.NtoEndPercent = Protocol.Num(nto, "endPercent", 60);
            s.NtoFallOff = Protocol.Num(nto, "fallOff", 0.15);
            s.GridCm = Protocol.Num(Protocol.Map(protocol["models"]), "gridCm", 0.25);
            return s;
        }

        public OptimizerSettings Copy()
        {
            var copy = (OptimizerSettings)MemberwiseClone();
            copy.Overrides = new Dictionary<string, string>(Overrides);
            return copy;
        }

        /// <summary>Was Raster und Modelloptionen betrifft – ändert sich das, bekommt der Plan sie neu.</summary>
        public string ModelKey()
        {
            return GridCm.ToString(CultureInfo.InvariantCulture) + ";" + string.Join(";", Overrides.OrderBy(e => e.Key).Select(e => e.Key + "=" + e.Value));
        }

        public string Describe()
        {
            string first = Start == 2 ? Cycles + " Zyklen" : Start == 1 ? "mit Zwischendosis" : "ohne Zwischendosis";
            string again = Repeat == 0 ? "setzen mit Plandosis fort" : Repeat == 1 ? "setzen fort" : "starten neu";
            string nto = ManualNto
                ? "NTO manuell (Prio " + Ui.N(NtoPriority, 0) + ", " + Ui.N(NtoDistanceMm, 0) + " mm, " + Ui.N(NtoStartPercent, 0) + " → " +
                  Ui.N(NtoEndPercent, 0) + " %, Abfall " + Ui.N(NtoFallOff, 2) + ")"
                : "NTO automatisch (Prio " + Ui.N(NtoPriority, 0) + ")";
            return "erster Lauf " + first + " · weitere Läufe " + again + " · " + nto + " · Raster " + Ui.N(GridCm, 2) + " cm · " +
                (Normalize ? "normiert" : "nicht normiert") + (Overrides.Count == 0 ? string.Empty : " · " + Overrides.Count + " Modelloption(en) geändert");
        }
    }

    /// <summary>Die Engine: kennt Patient, Protokoll und die sieben Schritte. Enthält keinen UI-Code.</summary>
    internal sealed class Planner
    {
        public const string CourseId = "zSummit_AP";   // nur dieser Kurs und diese Struktursatz-Kopie werden beschrieben
        public const string CopyId = "zSummit_AP";

        public readonly Dictionary<string, object> P;
        public readonly List<Step> Steps = new List<Step>();
        public readonly List<string[]> CheckRows = new List<string[]>(), ScoreRows = new List<string[]>();
        public readonly List<Light> CheckLights = new List<Light>(), ScoreLights = new List<Light>();
        public readonly Dictionary<string, DvhData> Dvh = new Dictionary<string, DvhData>();   // je Rolle mit Planziel

        private readonly Patient patient;
        private readonly Dictionary<string, Structure> roles = new Dictionary<string, Structure>();
        private readonly Dictionary<string, double> tighten = new Dictionary<string, double>(), boost = new Dictionary<string, double>();
        private StructureSet set;          // erst Quelle, ab Schritt 2 die Kopie
        private ExternalPlanSetup plan;
        private bool optimized;

        // Wissensbasierter Weg: Modell (JSON im Ordner "kbp") und je OAR der vorhergesagte Volumenanteil je Dosisklasse.
        public bool UseKbp;
        public string KbpNote = "Für dieses Protokoll liegt kein Modell im Ordner kbp.";
        private Dictionary<string, object> model;
        private readonly Dictionary<string, double[]> predicted = new Dictionary<string, double[]>();
        public bool KbpAvailable { get { return model != null; } }

        /// <summary>Wählt das Paar aus Protokoll und Struktursatz mit den meisten zugeordneten Rollen (bei Gleichstand das erste).</summary>
        public Planner(Patient patient, StructureSet selected, IEnumerable<Dictionary<string, object>> protocols, bool writeable)
        {
            this.patient = patient;
            int best = -1;
            foreach (var protocol in protocols)
                foreach (var candidate in selected != null ? new[] { selected } : patient.StructureSets)
                {
                    int score = Match(protocol, candidate).Count;
                    if (score <= best) continue;
                    best = score;
                    P = protocol;
                    set = candidate;
                }
            if (set == null) throw new InvalidOperationException("Der Patient hat keinen Struktursatz.");
            SetId = set.Id;
            Settings = OptimizerSettings.From(P);
            string folder = Protocol.Folder("kbp");
            string file = folder == null || !P.ContainsKey("kbp") ? null : Path.Combine(folder, Protocol.Str(Protocol.Map(P["kbp"]), "model"));
            if (file != null && File.Exists(file))
            {
                model = Protocol.Map(Json.Parse(File.ReadAllText(file)));
                KbpNote = "Eigenes Modell aus " + Protocol.Str(model, "cases") + " früheren Plänen: Abstand zum PTV → erreichbares DVH.";
            }
            Steps.Add(new Step { Name = "Eingangsprüfung", Run = Check });
            if (!writeable) return;
            Acknowledge = P.ContainsKey("acknowledgeNotices") && (bool)P["acknowledgeNotices"];
            Steps.Add(new Step { Name = "Hilfsstrukturen erzeugen", Run = Watched(Contour) });
            Steps.Add(new Step { Name = "Plan und Felder anlegen", Run = Watched(CreatePlan) });
            Steps.Add(new Step { Name = "Optimierungsziele setzen", Run = Watched(SetObjectives) });
            Steps.Add(new Step { Name = "Optimieren und Dosis rechnen", Run = Watched(Optimize) });
            Steps.Add(new Step { Name = "Plan gegen Ziele auswerten", Run = Evaluate });
            // Nach Schritt 6 beliebig oft wiederholbar:
            Extras.Add(new Step { Name = "Planziele nachschärfen", Run = Watched(Refine) });
            Extras.Add(new Step { Name = "Dosislöcher und Hotspots", Run = Watched(Spots) });
            Extras.Add(new Step { Name = "Neuer Plan", Run = NewPlan });
        }

        public readonly List<Step> Extras = new List<Step>();

        /// <summary>Hinweisfenster des Rechenmodells während eines Schritts selbst quittieren und in NoticeLog festhalten.</summary>
        public bool Acknowledge;
        public readonly List<string> NoticeLog = new List<string>();

        private Func<string> Watched(Func<string> step)
        {
            return delegate { return Acknowledge ? Notices.Watch(NoticeLog, step) : step(); };
        }

        /// <summary>Führt einen Schritt aus (auf dem ESAPI-Thread) und liefert, was das Fenster danach zeigen soll.</summary>
        public Snapshot RunStep(Step step)
        {
            var shot = new Snapshot();
            var watch = Stopwatch.StartNew();
            try { shot.Detail = step.Run(); }
            catch (Exception exception)
            {
                shot.Failed = true;
                shot.Detail = exception.Message;
            }
            shot.Seconds = watch.Elapsed.TotalSeconds;
            shot.CheckRows = CheckRows.Select(row => row.ToArray()).ToList();
            shot.ScoreRows = ScoreRows.Select(row => row.ToArray()).ToList();
            shot.CheckLights = CheckLights.ToList();
            shot.ScoreLights = ScoreLights.ToList();
            lock (NoticeLog) shot.Notices = NoticeLog.ToList();
            shot.Curves = Dvh.Values.Select(data => data.Copy()).ToList();
            shot.SpotHistory = SpotHistory.ToList();
            shot.SpotLabels = SpotLabels.ToList();
            shot.SpotSeries = SpotSeries.ToList();
            if (image != null && !shot.Failed)   // Schichtansicht nachführen: neue Hilfsstrukturen, neue Dosis
                try { RefreshImage(); } catch (Exception) { }
            shot.Image = image;
            return shot;
        }

        // ---------- Schichtansicht: Bilddaten einmal als Kopie auslesen (liest nur) ----------

        public bool WithImage;        // das Fenster setzt es: Schritt 1 lädt dann auch die Schichtansicht
        private CaseImage image;
        private bool doseChanged;

        /// <summary>
        /// Liest CT (50 mm ober- und unterhalb der Zielvolumenmitte), Konturen der Rollen und – falls vorhanden – die Dosis.
        /// Auftrag des Fensters bei "Fall ansehen".
        /// </summary>
        public string LoadImage()
        {
            var ct = set.Image;
            if (Math.Abs(ct.XDirection.x - 1) > 0.001 || Math.Abs(ct.YDirection.y - 1) > 0.001 || Math.Abs(ct.ZDirection.z - 1) > 0.001)
                return "Die Schichtansicht kann nur axial ausgerichtete Bilder (Kopf voran, Rückenlage) zeigen.";
            var target = roles[Protocol.Str(P, "isocenter")].CenterPoint;
            // Gemessen: rund 0,5 s je Schicht (Image.GetVoxels). Deshalb nur 50 mm ober- und unterhalb der Zielvolumenmitte.
            var planes = Enumerable.Range(0, ct.ZSize).Where(k => Math.Abs(ct.Origin.z + k * ct.ZRes - target.z) <= 50).ToList();
            var loaded = new CaseImage
            {
                Width = ct.XSize, Height = ct.YSize, X0 = ct.Origin.x, Y0 = ct.Origin.y, Dx = ct.XRes, Dy = ct.YRes, First = planes[0],
                Z = planes.Select(k => ct.Origin.z + k * ct.ZRes).ToArray(), Gray = new byte[planes.Count][],
                CenterX = target.x, CenterY = target.y, CenterZ = target.z, RxGy = RxGy
            };
            // Rohwert → HU ist linear; Weichteilfenster (Mitte 40 HU, Breite 400 HU) auf 0..255.
            double offset = ct.VoxelToDisplayValue(0), slope = ct.VoxelToDisplayValue(1000) / 1000.0 - offset / 1000.0;
            var buffer = new int[ct.XSize, ct.YSize];
            var watch = Stopwatch.StartNew();
            double firstPlane = 0;
            for (int i = 0; i < planes.Count; i++)
            {
                ct.GetVoxels(planes[i], buffer);
                if (i == 0) firstPlane = watch.Elapsed.TotalSeconds;
                var gray = loaded.Gray[i] = new byte[ct.XSize * ct.YSize];
                for (int y = 0; y < ct.YSize; y++)
                    for (int x = 0; x < ct.XSize; x++)
                    {
                        double level = (offset + slope * buffer[x, y] + 160) * 0.6375;       // 255 / 400
                        gray[y * ct.XSize + x] = level <= 0 ? (byte)0 : level >= 255 ? (byte)255 : (byte)level;
                    }
            }
            double pictures = watch.Elapsed.TotalSeconds;
            image = loaded;
            doseChanged = plan != null && optimized;
            RefreshImage();
            return image.Z.Length + " Schichten (" + Ui.N(pictures, 1) + " s, davon erste Schicht " + Ui.N(firstPlane, 1) + " s), " +
                image.Contours.Count + " Strukturen" + (image.Dose == null ? string.Empty : " und Dosis") + " (" + Ui.N(watch.Elapsed.TotalSeconds - pictures, 1) + " s)";
        }

        private void RefreshImage()
        {
            bool dose = doseChanged && plan != null && plan.Dose != null;
            if (!dose && roles.Values.All(s => image.Contours.ContainsKey(s.Id))) return;
            image = image.Next();
            foreach (var role in roles.Values.Where(s => !image.Contours.ContainsKey(s.Id)).ToList())
            {
                image.Colors[role.Id] = Rgb(role);
                image.Contours[role.Id] = Planes(role);
            }
            if (dose) ReadDose();
        }

        /// <summary>Konturen einer Struktur je geladener Schicht als Polygone (x, y, x, y, …).</summary>
        private List<float[]>[] Planes(Structure role)
        {
            {
                var planes = new List<float[]>[image.Z.Length];
                var bounds = role.MeshGeometry.Bounds;
                for (int k = 0; k < planes.Length; k++)
                {
                    planes[k] = new List<float[]>();
                    if (image.Z[k] < bounds.Z - 3 || image.Z[k] > bounds.Z + bounds.SizeZ + 3) continue;
                    foreach (var contour in role.GetContoursOnImagePlane(image.First + k))
                    {
                        var points = new float[contour.Length * 2];
                        for (int i = 0; i < contour.Length; i++)
                        {
                            points[2 * i] = (float)contour[i].x;
                            points[2 * i + 1] = (float)contour[i].y;
                        }
                        planes[k].Add(points);
                    }
                }
                return planes;
            }
        }

        private void ReadDose()
        {
            doseChanged = false;
            plan.DoseValuePresentation = DoseValuePresentation.Absolute;
            var grid = plan.Dose;
            double zero = InGy(grid.VoxelToDoseValue(0)), step = (InGy(grid.VoxelToDoseValue(1000)) - zero) / 1000.0;
            var raw = new int[grid.XSize, grid.YSize];
            var planesGy = new float[grid.ZSize][];
            for (int k = 0; k < grid.ZSize; k++)
            {
                grid.GetVoxels(k, raw);
                planesGy[k] = new float[grid.XSize * grid.YSize];
                for (int y = 0; y < grid.YSize; y++)
                    for (int x = 0; x < grid.XSize; x++)
                        planesGy[k][y * grid.XSize + x] = (float)(zero + step * raw[x, y]);
            }
            image.DoseWidth = grid.XSize;
            image.DoseHeight = grid.YSize;
            image.DoseX0 = grid.Origin.x;
            image.DoseY0 = grid.Origin.y;
            image.DoseDx = grid.XRes;
            image.DoseDy = grid.YRes;
            image.DoseZ = Enumerable.Range(0, grid.ZSize).Select(k => grid.Origin.z + k * grid.ZRes).ToArray();
            image.Dose = planesGy;
        }

        private static double InGy(DoseValue value) { return value.Unit == DoseValue.DoseUnit.cGy ? value.Dose / 100 : value.Dose; }

        private static byte[] Rgb(Structure structure) { return new[] { structure.Color.R, structure.Color.G, structure.Color.B }; }

        public string SetId { get; private set; }   // Quelle, ab Schritt 2 die Kopie

        /// <summary>Der in Eclipse geöffnete Struktursatz; ohne geöffneten Plan/Struktursatz null (dann wählt das Protokoll).</summary>
        public static StructureSet Selected(ScriptContext context)
        {
            try { return context.StructureSet; }
            catch (NullReferenceException) { return null; }   // Runner mit reinem Patientenkontext
        }

        public IEnumerable<KeyValuePair<string, string>> Summary()
        {
            var rx = Protocol.Map(P["prescription"]);
            var m = Protocol.Map(P["machine"]);
            var models = Protocol.Map(P["models"]);
            double fx = Protocol.Num(rx, "fractions", 0), dose = Protocol.Num(rx, "dosePerFractionGy", 0);
            return new[]
            {
                Pair("Protokoll", Protocol.Str(P, "name")),
                Pair("Verschreibung", fx + " × " + Ui.N(dose, 2) + " Gy = " + Ui.N(fx * dose, 1) + " Gy"),
                Pair("Maschine", Protocol.Str(m, "id") + " · " + Protocol.Str(m, "energy") +
                    (m.ContainsKey("fluence") ? "-" + Protocol.Str(m, "fluence") : string.Empty) + " · " + Protocol.Str(m, "mlc")),
                Pair("Rechenmodelle", Protocol.Str(models, "dose") + " · " + Protocol.Str(models, "optimizer")),
                Pair("Quelle", "Struktursatz " + SetId),
                Pair("Geschrieben wird nur", "Kurs " + CourseId + ", Struktursatz-Kopie " + CopyId + ", neuer Plan")
            };
        }

        private static KeyValuePair<string, string> Pair(string key, string value) { return new KeyValuePair<string, string>(key, value); }

        // ---------- Schritt 1: Eingangsprüfung (liest nur) ----------

        /// <summary>Ordnet jeder Protokollrolle über ihre Alias-Liste eine Struktur zu (Groß/Klein und Sonderzeichen egal).</summary>
        internal static Dictionary<string, Structure> Match(Dictionary<string, object> protocol, StructureSet candidate)
        {
            var found = new Dictionary<string, Structure>();
            foreach (var role in Protocol.Map(protocol["roles"]))
                foreach (string alias in Protocol.Strings(role.Value))   // die Reihenfolge der Aliasse ist die Rangfolge
                {
                    var hit = candidate.Structures.FirstOrDefault(s => !s.IsEmpty && Like(Norm(s.Id), alias));
                    if (hit == null) continue;
                    found[role.Key] = hit;
                    break;
                }
            return found;
        }

        internal static string Norm(string id) { return new string(id.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant(); }

        /// <summary>Vergleich mit einem Alias; "*" ist Platzhalter, z. B. "PTV*68*".</summary>
        internal static bool Like(string id, string alias)
        {
            string[] parts = alias.Split('*').Select(Norm).ToArray();
            if (parts.Length == 1) return id == parts[0];
            int position = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                int at = id.IndexOf(parts[i], position, StringComparison.Ordinal);
                if (at < 0 || (i == 0 && at != 0)) return false;
                position = at + parts[i].Length;
            }
            return id.EndsWith(parts[parts.Length - 1], StringComparison.Ordinal);
        }

        /// <summary>Schritt 1: Strukturen den Rollen zuordnen, Pflichtrollen prüfen, KBP-Vorhersage und Planziele anzeigen. Liest nur.</summary>
        private string Check()
        {
            var optional = P.ContainsKey("optional") ? ((List<object>)P["optional"]).Cast<string>().ToList() : new List<string>();
            var found = Match(P, set);
            var missing = new List<string>();
            CheckRows.Clear();
            CheckLights.Clear();
            roles.Clear();
            foreach (string role in Protocol.Map(P["roles"]).Keys)
            {
                Structure s;
                bool ok = found.TryGetValue(role, out s);
                if (ok) roles[role] = s;
                else if (!optional.Contains(role))
                    missing.Add(role + " (erwartet: " + string.Join(" / ", ((List<object>)Protocol.Map(P["roles"])[role]).Cast<string>()) + ")");
                CheckRows.Add(new[] { role, ok ? s.Id : "–", ok ? Ui.N(s.Volume, 1) + " cm³" : optional.Contains(role) ? "fehlt (optional)" : "fehlt" });
                CheckLights.Add(ok ? Light.Ok : optional.Contains(role) ? Light.Warn : Light.Fail);
            }
            if (missing.Count > 0)
                throw new InvalidOperationException("Im Struktursatz " + set.Id + " fehlen Pflichtstrukturen: " + string.Join("; ", missing) +
                    ". Struktur umbenennen oder den Namen im Protokoll unter \"roles\" ergänzen.");
            string result = roles.Count + " von " + CheckRows.Count + " Rollen zugeordnet (" + set.Id + ")";
            predicted.Clear();
            Dvh.Clear();
            // Wissensbasiert: allein aus der Geometrie wird je OAR ein erreichbares DVH vorhergesagt (liest nur).
            foreach (var entry in model == null ? new Dictionary<string, object>() : Protocol.Map(model["roles"]))
            {
                Structure oar;
                if (!roles.TryGetValue(entry.Key, out oar)) continue;
                var kbp = Protocol.Map(P["kbp"]);
                var learned = Protocol.Map(entry.Value);
                double[] counts = Kbp.Sample(oar, roles[Protocol.Str(kbp, "targetHigh")], roles[Protocol.Str(kbp, "targetLow")], null, null);
                double[] share = predicted[entry.Key] = Kbp.Predict(counts, (List<object>)learned["classes"]);
                // Kurve für die DVH-Ansicht; der Bereich stammt aus den Leave-one-out-Abweichungen des Trainings.
                var data = Dvh[entry.Key] = new DvhData { Title = oar.Id, Rgb = Rgb(oar) };
                double[] low = learned.ContainsKey("bandLow") ? Protocol.Numbers(learned["bandLow"]).ToArray() : null;
                double[] high = low == null ? null : Protocol.Numbers(learned["bandHigh"]).ToArray();
                for (int b = 0; b <= Kbp.DoseBins; b++)
                {
                    double gy = b * Kbp.DoseBinPercent * RxGy / 100, volume = 100 * share.Skip(b).Sum();
                    data.Predicted.Add(new[] { gy, volume });
                    if (low == null) continue;
                    data.Low.Add(new[] { gy, Math.Max(0, Math.Min(100, volume + low[b])) });
                    data.High.Add(new[] { gy, Math.Max(0, Math.Min(100, volume + high[b])) });
                }
            }
            Score(false);
            result += model == null ? string.Empty : " · KBP-Vorhersage für " + predicted.Count + " Risikoorgane";
            if (!WithImage || image != null) return result;
            return result + " · Schichtbild: " + LoadImage();                             // für das Fenster: CT, Konturen, Dosis als Kopie
        }

        // ---------- Schritt 2: Hilfsstrukturen in einer Kopie des Struktursatzes ----------

        /// <summary>Schritt 2: Kopie des Struktursatzes anlegen und darin die Hilfsstrukturen des Protokolls ableiten.</summary>
        private string Contour()
        {
            // ESAPI-Stolperstelle: Ohne BeginModifications() wirft jeder schreibende Aufruf. Es wirkt nur, wenn die
            // Datei [assembly: ESAPIScript(IsWriteable = true)] trägt. Gespeichert wird damit noch nichts.
            patient.BeginModifications();
            // StructureSet.Copy() legt auch eine Kopie des CT-Bildes an. Eine Kopie aus einem früheren Lauf wird wiederverwendet.
            var copy = patient.StructureSets.FirstOrDefault(s => s.Id == CopyId);
            if (copy == null)
            {
                copy = set.Copy();
                copy.Id = CopyId;
            }
            set = copy;
            SetId = set.Id;
            foreach (string role in roles.Keys.ToList()) roles[role] = set.Structures.First(s => s.Id == roles[role].Id);

            var temps = new List<Structure>();
            int made = 0;
            foreach (var helper in Protocol.Items(P, "helpers"))
            {
                Structure from, minus, within;
                if (!roles.TryGetValue(Protocol.Str(helper, "from") ?? string.Empty, out from)) continue; // optionale Rolle fehlt
                roles.TryGetValue(Protocol.Str(helper, "minus") ?? string.Empty, out minus);
                roles.TryGetValue(Protocol.Str(helper, "within") ?? string.Empty, out within);
                // Praxisfalle: Boolesche Operationen gehen nur zwischen Segmenten gleicher Auflösung.
                bool high = from.IsHighResolution || (minus != null && minus.IsHighResolution) || (within != null && within.IsHighResolution);
                SegmentVolume volume = Grow(Segment(from, high, temps), Protocol.Num(helper, "marginMm", 0));
                if (minus != null) volume = volume.Sub(Grow(Segment(minus, high, temps), Protocol.Num(helper, "minusMarginMm", 0)));
                if (within != null) volume = volume.And(Segment(within, high, temps));

                string id = Protocol.Str(helper, "id");
                var target = set.Structures.FirstOrDefault(s => s.Id == id) ?? set.AddStructure("CONTROL", id);
                if (high && target.CanConvertToHighResolution()) target.ConvertToHighResolution();
                target.SegmentVolume = volume;
                roles[id] = target;
                made++;
            }
            foreach (var temp in temps) set.RemoveStructure(temp);
            return made + " Hilfsstrukturen in " + set.Id;
        }

        private static SegmentVolume Grow(SegmentVolume volume, double marginMm)
        {
            return Math.Abs(marginMm) < 0.01 ? volume : volume.Margin(marginMm);
        }

        private SegmentVolume Segment(Structure structure, bool high, List<Structure> temps)
        {
            if (!high || structure.IsHighResolution) return structure.SegmentVolume;
            var temp = set.AddStructure("CONTROL", "zTmp" + temps.Count);
            temp.SegmentVolume = structure.SegmentVolume;
            temp.ConvertToHighResolution();
            temps.Add(temp);
            return temp.SegmentVolume;
        }

        // ---------- Schritt 3: Kurs, Plan, Verschreibung, Rechenmodelle, Felder ----------

        /// <summary>Schritt 3: Kurs (falls nötig), neuer Plan, Verschreibung, Rechenmodelle und die Bögen aus dem Protokoll.</summary>
        private string CreatePlan()
        {
            var course = patient.Courses.FirstOrDefault(c => c.Id == CourseId);
            if (course == null)
            {
                course = patient.AddCourse();
                course.Id = CourseId;
            }
            plan = course.AddExternalPlanSetup(set);
            int number = 1;
            while (course.PlanSetups.Any(p => p.Id == "zAutoPlan" + number)) number++;
            plan.Id = "zAutoPlan" + number;

            var rx = Protocol.Map(P["prescription"]);
            plan.SetPrescription((int)Protocol.Num(rx, "fractions", 0), Gy(Protocol.Num(rx, "dosePerFractionGy", 0)), 1.0);
            var models = Protocol.Map(P["models"]);
            plan.SetCalculationModel(CalculationType.PhotonVolumeDose, Protocol.Str(models, "dose"));
            plan.SetCalculationModel(CalculationType.PhotonVMATOptimization, Protocol.Str(models, "optimizer"));
            string refused = ApplyModelOptions(Settings, true);   // Rechenraster und Modelloptionen aus den Einstellungen

            var m = Protocol.Map(P["machine"]);
            var machine = new ExternalBeamMachineParameters(Protocol.Str(m, "id"), Protocol.Str(m, "energy"),
                (int)Protocol.Num(m, "doseRate", 600), Protocol.Str(m, "technique"), Protocol.Str(m, "fluence"));
            machine.MLCId = Protocol.Str(m, "mlc");
            bool fixedJaws = m.ContainsKey("fixedJaws") && (bool)m["fixedJaws"];   // Halcyon: keine Blenden
            VVector isocenter = roles[Protocol.Str(P, "isocenter")].CenterPoint;
            int count = 0;
            foreach (var arc in Protocol.Items(P, "arcs"))
            {
                double start = Protocol.Num(arc, "start", 181), stop = Protocol.Num(arc, "stop", 179), collimator = Protocol.Num(arc, "collimator", 0);
                var direction = Protocol.Str(arc, "direction") == "CCW" ? GantryDirection.CounterClockwise : GantryDirection.Clockwise;
                Beam beam;
                if (fixedJaws)
                {
                    var weights = Enumerable.Range(0, 180).Select(i => i / 179.0);   // 180 Kontrollpunkte, gleichmäßig gewichtet
                    beam = plan.AddVMATBeamForFixedJaws(machine, weights, collimator, start, stop, direction, 0, isocenter);
                }
                else
                {
                    beam = plan.AddArcBeam(machine, new VRect<double>(-100, -100, 100, 100), collimator, start, stop, direction, 0, isocenter);
                    if (beam != null) beam.FitCollimatorToStructure(new FitToStructureMargins(8), roles[Protocol.Str(P, "isocenter")], true, true, false);
                }
                if (beam == null) throw new InvalidOperationException("Das Feld ließ sich nicht anlegen (Maschine, Energie, MLC im Protokoll prüfen).");
                beam.Id = "AP" + (++count);
            }
            return course.Id + " / " + plan.Id + " · " + count + " Bögen · " + Protocol.Str(m, "id") + refused;
        }

        private static DoseValue Gy(double value) { return new DoseValue(value, DoseValue.DoseUnit.Gy); }

        // ---------- Schritt 4: Optimierungsziele aus dem Protokoll ----------

        /// <summary>Schritt 4: Optimierungsziele setzen – aus dem Protokoll oder (wissensbasiert) aus dem vorhergesagten DVH.</summary>
        private string SetObjectives()
        {
            var setup = plan.OptimizationSetup;
            foreach (var old in setup.Objectives.ToList()) setup.RemoveObjective(old);
            foreach (var old in setup.Parameters.OfType<OptimizationNormalTissueParameter>().ToList()) setup.RemoveParameter(old);
            int count = 0;
            var kbp = UseKbp && model != null ? Protocol.Map(P["kbp"]) : null;
            foreach (var data in Dvh.Values) data.Objectives.Clear();
            foreach (var o in Protocol.Items(P, "objectives"))
            {
                Structure s;
                string role = Protocol.Str(o, "role"), type = Protocol.Str(o, "type");
                if (!roles.TryGetValue(role, out s)) continue;
                if (kbp != null && predicted.ContainsKey(Source(role))) continue;   // dieses OAR bekommt seine Ziele aus der Vorhersage
                // Nachschärfen (Schritt 7) verschiebt obere Grenzen nach unten und hebt Prioritäten an.
                double factor = type == "lower" || !tighten.ContainsKey(role) ? 1.0 : tighten[role];
                double priority = Protocol.Num(o, "priority", 50) + (boost.ContainsKey(role) ? boost[role] : 0);
                double gy = Protocol.Num(o, "doseGy", 0) * factor, volume = Protocol.Num(o, "volume", type == "lower" ? 100 : 0);
                if (type == "mean") setup.AddMeanDoseObjective(s, Gy(gy), priority);
                else setup.AddPointObjective(s, type == "lower" ? OptimizationObjectiveOperator.Lower : OptimizationObjectiveOperator.Upper, Gy(gy), volume, priority);
                Remember(role, gy, volume, type == "mean" ? 2 : type == "lower" ? 1 : 0);
                count++;
            }
            // Wissensbasiert: Punkte des vorhergesagten DVH (mit kleinem Abschlag) werden zu oberen Zielen am ganzen OAR.
            foreach (var entry in kbp == null ? new Dictionary<string, double[]>() : predicted)
                foreach (double volume in Protocol.Numbers(kbp["volumes"]))
                {
                    double dose = Kbp.DoseAtVolume(entry.Value, volume) * RxGy / 100 * Protocol.Num(kbp, "doseFactor", 0.95) *
                        (tighten.ContainsKey(entry.Key) ? tighten[entry.Key] : 1.0);
                    if (dose < Protocol.Num(kbp, "minDoseGy", 5) || dose > Protocol.Num(kbp, "maxDoseGy", 52)) continue;
                    setup.AddPointObjective(roles[entry.Key], OptimizationObjectiveOperator.Upper, Gy(dose), volume,
                        Protocol.Num(kbp, "priority", 60) + (boost.ContainsKey(entry.Key) ? boost[entry.Key] : 0));
                    Remember(entry.Key, dose, volume, 0);
                    count++;
                }
            return count + " Ziele + " + SetNto(setup, Settings) + (kbp == null ? string.Empty : " · OAR-Ziele aus der KBP-Vorhersage");
        }

        /// <summary>Merkt ein gesetztes Optimierungsziel für die DVH-Ansicht (bei Hilfsstrukturen am Ursprungsorgan).</summary>
        private void Remember(string role, double gy, double volume, int kind)
        {
            DvhData data;
            if (Dvh.TryGetValue(role, out data) || Dvh.TryGetValue(Source(role), out data)) data.Objectives.Add(new[] { gy, volume, kind });
        }

        /// <summary>Rolle, aus der eine Hilfsstruktur abgeleitet ist (sonst die Rolle selbst).</summary>
        private string Source(string role)
        {
            var helper = Protocol.Items(P, "helpers").FirstOrDefault(h => Protocol.Str(h, "id") == role);
            return helper == null ? role : Protocol.Str(helper, "from");
        }

        public double RxGy
        {
            get { var rx = Protocol.Map(P["prescription"]); return Protocol.Num(rx, "fractions", 0) * Protocol.Num(rx, "dosePerFractionGy", 0); }
        }

        // ---------- Schritt 5: optimieren, Dosis rechnen, normieren ----------

        /// <summary>Einstellungen der Optimierung; das Fenster ersetzt das Objekt nur zwischen zwei Schritten.</summary>
        public OptimizerSettings Settings;
        /// <summary>{Modell, Option, Wert des Modells, Wert im Plan} – nach Schritt 3, für das Einstellungsfenster.</summary>
        public List<string[]> ModelOptions = new List<string[]>();
        private string appliedModelKey;

        /// <summary>Gibt Rechenraster und geänderte Modelloptionen an den Plan – nur wenn sie sich geändert haben (oder force).</summary>
        private string ApplyModelOptions(OptimizerSettings s, bool force)
        {
            if (!force && s.ModelKey() == appliedModelKey) return string.Empty;
            var models = Protocol.Map(P["models"]);
            string dose = Protocol.Str(models, "dose"), optimizer = Protocol.Str(models, "optimizer");
            var defaults = new Dictionary<string, string>();
            foreach (var model in new[] { dose, optimizer })
                try { foreach (var option in plan.GetCalculationOptions(model)) defaults[model + "|" + option.Key] = option.Value; }
                catch (Exception) { }
            var refused = new List<string>();
            if (!force)   // zurückgenommene Änderungen: wieder den Wert des Modells setzen
                foreach (var row in ModelOptions.Where(r => r[2] != r[3] && r[1] != "CalculationGridSizeInCM" && !s.Overrides.ContainsKey(r[0] + "|" + r[1])))
                    try { plan.SetCalculationOption(row[0], row[1], row[2]); } catch (Exception) { }
            if (!plan.SetCalculationOption(dose, "CalculationGridSizeInCM", s.GridCm.ToString("0.###", CultureInfo.InvariantCulture))) refused.Add("Rechenraster");
            foreach (var entry in s.Overrides)
            {
                var parts = entry.Key.Split('|');
                bool ok;
                try { ok = plan.SetCalculationOption(parts[0], parts[1], entry.Value); } catch (Exception) { ok = false; }
                if (!ok) refused.Add(parts[1] + " = " + entry.Value);
            }
            var rows = new List<string[]>();
            foreach (var model in new[] { dose, optimizer })
                try
                {
                    foreach (var option in plan.GetCalculationOptions(model))
                    {
                        string first;
                        if (!defaults.TryGetValue(model + "|" + option.Key, out first)) first = option.Value;
                        // Der Wert des Modells bleibt der von vor der ersten Änderung, auch wenn später wieder gesetzt wird.
                        var known = ModelOptions.FirstOrDefault(r => r[0] == model && r[1] == option.Key);
                        rows.Add(new[] { model, option.Key, known != null && !force ? known[2] : first, option.Value });
                    }
                }
                catch (Exception) { }
            ModelOptions = rows;
            appliedModelKey = s.ModelKey();
            return refused.Count == 0 ? string.Empty : " · nicht angenommen: " + string.Join(", ", refused);
        }

        /// <summary>Setzt das Normalgewebsziel nach den Einstellungen neu (automatisch oder manuell).</summary>
        private string SetNto(OptimizationSetup setup, OptimizerSettings s)
        {
            foreach (var old in setup.Parameters.OfType<OptimizationNormalTissueParameter>().ToList()) setup.RemoveParameter(old);
            if (s.ManualNto) setup.AddNormalTissueObjective(s.NtoPriority, s.NtoDistanceMm, s.NtoStartPercent, s.NtoEndPercent, s.NtoFallOff);
            else setup.AddAutomaticNormalTissueObjective(s.NtoPriority);
            return s.ManualNto ? "manuelles Normalgewebsziel" : "automatisches Normalgewebsziel";
        }

        /// <summary>
        /// Schritt 5: VMAT optimieren, Dosis rechnen, normieren. ESAPI-Stolperstellen: beide Aufrufe dauern Minuten und
        /// blockieren den ESAPI-Thread (darum hat das Fenster einen eigenen Thread), und beide können Hinweisfenster
        /// zeigen, die auf einen Klick warten (darum läuft der Schritt unter Notices.Watch, siehe Watched).
        /// </summary>
        private string Optimize()
        {
            var s = Settings;   // einmal lesen: gilt für den ganzen Lauf
            string mlc = Protocol.Str(Protocol.Map(P["machine"]), "mlc");
            string refused = ApplyModelOptions(s, false);
            SetNto(plan.OptimizationSetup, s);
            OptimizationOptionsVMAT options;
            string how;
            bool again = optimized && s.Repeat < 2;
            if (again && s.Repeat == 0 && plan.IsDoseValid)
            {
                options = new OptimizationOptionsVMAT(OptimizationOption.ContinueOptimizationWithPlanDoseAsIntermediateDose, mlc);
                how = "fortgesetzt mit Plandosis";
            }
            else if (again)
            {
                options = new OptimizationOptionsVMAT(OptimizationOption.ContinueOptimization, mlc);
                how = "fortgesetzt";
            }
            else if (s.Start == 2)
            {
                options = new OptimizationOptionsVMAT(Math.Max(1, s.Cycles), mlc);
                how = Math.Max(1, s.Cycles) + " Zyklen";
            }
            else
            {
                options = new OptimizationOptionsVMAT(s.Start == 1 ? OptimizationIntermediateDoseOption.UseIntermediateDose
                    : OptimizationIntermediateDoseOption.NoIntermediateDose, mlc);
                how = s.Start == 1 ? "mit Zwischendosis" : "ohne Zwischendosis";
            }
            var watch = Stopwatch.StartNew();
            if (!plan.OptimizeVMAT(options).Success) throw new InvalidOperationException("Die VMAT-Optimierung ist fehlgeschlagen.");
            double optimizeSeconds = watch.Elapsed.TotalSeconds;
            if (!plan.CalculateDose().Success) throw new InvalidOperationException("Die Dosisberechnung ist fehlgeschlagen.");
            double doseSeconds = watch.Elapsed.TotalSeconds - optimizeSeconds;
            optimized = true;
            doseChanged = true;

            var n = Protocol.Map(P["normalization"]);
            string normalized = "nicht normiert";
            if (s.Normalize)
            {
                double reached = plan.GetDoseAtVolume(roles[Protocol.Str(n, "role")], Protocol.Num(n, "volumePercent", 50),
                    VolumePresentation.Relative, DoseValuePresentation.Absolute).Dose;
                plan.PlanNormalizationValue = plan.PlanNormalizationValue * reached / Protocol.Num(n, "doseGy", reached);
                normalized = "normiert auf D" + Protocol.Num(n, "volumePercent", 50) + "% = " + Ui.N(Protocol.Num(n, "doseGy", reached), 1) + " Gy";
            }
            return Ui.N(plan.Beams.Where(b => !b.IsSetupField).Sum(b => b.Meterset.Value), 0) + " MU · " + normalized + " · " + how +
                ", NTO " + (s.ManualNto ? "manuell" : "automatisch") + " · Optimierung " + Ui.N(optimizeSeconds, 0) + " s, Dosis " + Ui.N(doseSeconds, 0) + " s" + refused;
        }

        // ---------- Schritt 6: Auswertung (Scorecard) ----------

        /// <summary>Schritt 6: jedes Planziel aus dem DVH messen und als Ampel in die Scorecard schreiben.</summary>
        private string Evaluate()
        {
            Score(true);
            if (pending != null) Compared(pending, null);   // nach "Neuer Plan": Werte des vorigen Plans in die Spalte "Vorher"
            pending = null;
            return ScoreLights.Count(l => l == Light.Ok) + " erfüllt, " + ScoreLights.Count(l => l == Light.Warn) +
                " knapp, " + ScoreLights.Count(l => l == Light.Fail) + " verfehlt";
        }

        /// <summary>Füllt die Scorecard. Vor der Planung (planned = false) stehen dort nur Ziel und KBP-Vorhersage.</summary>
        private void Score(bool planned)
        {
            ScoreRows.Clear();
            ScoreLights.Clear();
            foreach (var data in Dvh.Values) data.Goals.Clear();
            foreach (var goal in Protocol.Items(P, "goals"))
            {
                Structure s;
                string role = Protocol.Str(goal, "role"), metric = Protocol.Str(goal, "metric");
                if (!roles.TryGetValue(role, out s)) continue;
                if (!Dvh.ContainsKey(role)) Dvh[role] = new DvhData { Title = s.Id, Rgb = Rgb(s) };
                if (planned && Dvh[role].Goals.Count == 0)   // erreichte Kurve einmal je Struktur lesen
                {
                    var curve = plan.GetDVHCumulativeData(s, DoseValuePresentation.Absolute, VolumePresentation.Relative, 0.5);
                    Dvh[role].Achieved = curve == null ? new List<double[]>() : curve.CurveData.Select(p => new[] { p.DoseValue.Dose, p.Volume }).ToList();
                }
                bool isMax = goal.ContainsKey("max");
                double limit = Protocol.Num(goal, isMax ? "max" : "min", 0), warn = Protocol.Num(goal, "warn", limit);
                double number = double.Parse(metric.Substring(1).TrimEnd('%', 'G', 'y'), CultureInfo.InvariantCulture);
                string unit = metric.StartsWith("V") ? " %" : " Gy";
                double value = planned ? Metric(s, metric) : double.NaN;
                double[] share;
                string forecast = !predicted.TryGetValue(role, out share) ? "–"
                    : Ui.N(metric.StartsWith("D") ? Kbp.DoseAtVolume(share, number) * RxGy / 100 : Kbp.VolumeAtDose(share, 100 * number / RxGy), 1) + unit;
                // Spalten: Struktur, Kennzahl, Ziel, Erreicht, Vor dem Nachschärfen (füllt Schritt 7), KBP-Vorhersage, Rolle
                ScoreRows.Add(new[] { s.Id, metric, (isMax ? "≤ " : "≥ ") + Ui.N(limit, 1) + unit, planned ? Ui.N(value, 1) + unit : "–", string.Empty, forecast, role });
                ScoreLights.Add(!planned ? Light.None
                    : isMax ? (value <= limit ? Light.Ok : value <= warn ? Light.Warn : Light.Fail)
                            : (value >= limit ? Light.Ok : value >= warn ? Light.Warn : Light.Fail));
                // Planziel als Punkt im DVH: "V60Gy ≤ 15" liegt bei (60 Gy, 15 %), "D98% ≥ 64,6" bei (64,6 Gy, 98 %).
                Dvh[role].Goals.Add(metric.StartsWith("V") ? new[] { number, limit, (double)ScoreLights.Last() } : new[] { limit, number, (double)ScoreLights.Last() });
            }
        }

        /// <summary>"D98%" = Dosis in Gy bei 98 % des Volumens, "V60Gy" = Volumen in % ab 60 Gy.</summary>
        private double Metric(Structure s, string metric)
        {
            double number = double.Parse(metric.Substring(1).TrimEnd('%', 'G', 'y'), CultureInfo.InvariantCulture);
            return metric.StartsWith("D")
                ? plan.GetDoseAtVolume(s, number, VolumePresentation.Relative, DoseValuePresentation.Absolute).Dose
                : plan.GetVolumeAtDose(s, Gy(number), VolumePresentation.Relative);
        }

        // ---------- Weitere Iterationen nach Schritt 6 ----------

        /// <summary>Merkt die aktuellen Werte und Kurven als "vorher", damit Scorecard und DVH den Vergleich zeigen.</summary>
        private List<string> Remembered()
        {
            foreach (var data in Dvh.Values) data.Before = data.Achieved;
            return ScoreRows.Select(row => row[3]).ToList();
        }

        private string Compared(List<string> before, string result)
        {
            for (int i = 0; i < ScoreRows.Count && i < before.Count; i++) ScoreRows[i][4] = before[i];
            return result;
        }

        public int Rounds = 1;                       // wie oft eine Iteration hintereinander läuft (Auswahl im Fenster)
        public Action<CaseImage> Publish;            // meldet der Schichtansicht neue Konturen und Dosis schon während eines Schritts

        // Verlauf für die Grafik: je Messung ein Wert (cm³) je Reihe, z. B. "Löcher 68 Gy", "Hotspots 58 Gy";
        // dazu die Beschriftung der Messung ("Start", "nach 1", …).
        public readonly List<string> SpotSeries = new List<string>();
        public readonly List<double[]> SpotHistory = new List<double[]>();
        public readonly List<string> SpotLabels = new List<string>();
        private int spotRounds;

        /// <summary>
        /// Dosislöcher und Hotspots, je Dosislevel nach den Regeln im Protokoll ("spots"): Aus der gerechneten Dosis
        /// entstehen Strukturen (Isodose → Struktur, geschnitten mit der Region des Levels). Sie bekommen für eine weitere
        /// Optimierungsrunde eigene Ziele und werden danach samt ihren Zielen wieder gelöscht. Nach jeder Runde wird neu
        /// gemessen – so zeigt der Verlauf je Dosislevel, ob die Löcher und Hotspots kleiner werden.
        /// </summary>
        private string Spots()
        {
            if (plan == null || !optimized) throw new InvalidOperationException("Erst einen Plan rechnen (Schritte 1–6).");
            var setup = plan.OptimizationSetup;
            var summary = new List<string>();
            var before = Remembered();
            var objectives = new List<OptimizationObjective>();
            Dictionary<string, double> volumes;
            var spots = FindSpots(objectives, out volumes);                  // Zustand vor der ersten Runde
            if (SpotHistory.Count == 0) Measured("Start", volumes);
            for (int round = 1; round <= Rounds && spots.Count > 0; round++)
            {
                ShowSpots(spots);                                           // Konturen in die Schichtansicht, bevor gerechnet wird
                string result;
                try
                {
                    Optimize();
                    result = Evaluate();
                }
                finally   // die Hilfsstrukturen dieser Runde verschwinden wieder, auch wenn die Rechnung scheitert
                {
                    foreach (var objective in objectives) setup.RemoveObjective(objective);
                    foreach (var spot in spots.Where(s => set.CanRemoveStructure(s))) set.RemoveStructure(spot);
                }
                // Neu messen. Folgt noch eine Runde, sind das zugleich ihre Strukturen (mit Zielen), sonst nur die Messung.
                var previous = volumes;
                objectives = new List<OptimizationObjective>();
                spots = FindSpots(round < Rounds ? objectives : null, out volumes);
                Measured("nach " + (++spotRounds), volumes);
                summary.Add("Runde " + round + ": " + string.Join(", ", volumes.Keys.Select(key =>
                    key + " " + Ui.N(previous[key], 1) + " → " + Ui.N(volumes[key], 1) + " cm³")) + " · " + result);
                Announce();
            }
            if (summary.Count == 0) summary.Add("keine Löcher oder Hotspots über der Mindestgröße – nichts zu tun");
            ShowSpots(spots);                                               // was jetzt noch übrig ist, bleibt in der Schichtansicht sichtbar
            foreach (var objective in objectives) setup.RemoveObjective(objective);
            foreach (var spot in spots.Where(s => set.CanRemoveStructure(s))) set.RemoveStructure(spot);
            int left = set.Structures.Count(s => s.Id.StartsWith("zCold") || s.Id.StartsWith("zHot") || s.Id.StartsWith("zIso"));
            return Compared(before, string.Join(" · ", summary) +
                (left == 0 ? " · Hilfsstrukturen wieder gelöscht" : " · " + left + " Hilfsstrukturen ließen sich nicht löschen"));
        }

        /// <summary>Hängt eine Messung an den Verlauf; neue Reihen bekommen in früheren Messungen den Wert 0.</summary>
        private void Measured(string label, Dictionary<string, double> volumes)
        {
            foreach (var key in volumes.Keys.Where(k => !SpotSeries.Contains(k)))
            {
                SpotSeries.Add(key);
                for (int i = 0; i < SpotHistory.Count; i++) SpotHistory[i] = SpotHistory[i].Concat(new[] { 0.0 }).ToArray();
            }
            SpotLabels.Add(label);
            SpotHistory.Add(SpotSeries.Select(key => volumes.ContainsKey(key) ? volumes[key] : 0).ToArray());
        }

        /// <summary>
        /// Sucht nach den Regeln des Protokolls Löcher und Hotspots in der aktuellen Dosis und legt sie als Strukturen an
        /// (zCold…, zHot…). Mit objectives != null bekommen sie Optimierungsziele. Liefert die Volumina je Reihe
        /// ("Löcher 68 Gy" usw.; Regeln mit gleichem Level und gleicher Art werden zusammengezählt, auch wenn nichts gefunden wurde).
        /// </summary>
        private List<Structure> FindSpots(List<OptimizationObjective> objectives, out Dictionary<string, double> volumes)
        {
            var rules = Protocol.Map(P["spots"]);
            plan.DoseValuePresentation = DoseValuePresentation.Absolute;
            var made = new List<Structure>();
            var temps = new List<Structure>();
            volumes = new Dictionary<string, double>();
            foreach (var rule in Protocol.Items(rules, "regions"))
            {
                Structure region;
                if (!roles.TryGetValue(Protocol.Str(rule, "in"), out region)) continue;
                double level = Protocol.Num(rule, "levelGy", RxGy);          // das Dosislevel, zu dem die Region gehört
                foreach (bool cold in new[] { true, false })
                {
                    string key = cold ? "coldBelow" : "hotAbove";
                    if (!rule.ContainsKey(key)) continue;
                    string series = (cold ? "Löcher " : "Hotspots ") + Ui.N(level, 0) + " Gy";
                    if (!volumes.ContainsKey(series)) volumes[series] = 0;
                    double threshold = level * Protocol.Num(rule, key, 1);
                    var iso = set.AddStructure("CONTROL", "zIso" + temps.Count);
                    temps.Add(iso);
                    iso.ConvertDoseLevelToStructure(plan.Dose, Gy(threshold));   // alles, was mindestens diese Dosis erhält
                    bool high = region.IsHighResolution || iso.IsHighResolution;
                    var spot = set.AddStructure("CONTROL", (cold ? "zCold" : "zHot") + (made.Count + 1));
                    if (high && spot.CanConvertToHighResolution()) spot.ConvertToHighResolution();
                    // Löcher erst ab einem Abstand zum Rand der Region suchen: Direkt am PTV-Rand darf die Dosis abfallen,
                    // ein schmaler Saum unter dem Level ist dort kein Loch (Standard 2 mm, im Protokoll "coldEdgeMm").
                    if (cold)
                    {
                        var inner = Grow(Segment(region, high, temps), -Math.Abs(Protocol.Num(rules, "coldEdgeMm", 2)));
                        spot.SegmentVolume = iso.IsEmpty ? inner : inner.Sub(Segment(iso, high, temps));
                    }
                    else if (!iso.IsEmpty) spot.SegmentVolume = Segment(region, high, temps).And(Segment(iso, high, temps));
                    if (spot.IsEmpty || spot.Volume < Protocol.Num(rules, "minCm3", 0.1))
                    {
                        set.RemoveStructure(spot);
                        continue;
                    }
                    made.Add(spot);
                    volumes[series] += spot.Volume;
                    // Loch: wieder das volle Level verlangen. Hotspot: knapp unter die Schwelle drücken.
                    if (objectives != null)
                        objectives.Add(plan.OptimizationSetup.AddPointObjective(spot, cold ? OptimizationObjectiveOperator.Lower : OptimizationObjectiveOperator.Upper,
                            Gy(cold ? level : threshold * 0.985), cold ? 100 : 0, Protocol.Num(rule, "priority", 150)));
                }
            }
            foreach (var temp in temps) set.RemoveStructure(temp);
            return made;
        }

        /// <summary>Konturen der Löcher (hellblau) und Hotspots (magenta) in die Schichtansicht übernehmen; die der vorigen Runde entfallen.</summary>
        private void ShowSpots(List<Structure> spots)
        {
            if (image == null) return;
            image = image.Next();
            foreach (string old in image.Contours.Keys.Where(k => k.StartsWith("Loch ") || k.StartsWith("Hotspot ")).ToList())
            {
                image.Contours.Remove(old);
                image.Colors.Remove(old);
            }
            int cold = 0, hot = 0;
            foreach (var spot in spots)
            {
                bool isCold = spot.Id.StartsWith("zCold");
                string title = isCold ? "Loch " + (++cold) : "Hotspot " + (++hot);
                image.Contours[title] = Planes(spot);
                image.Colors[title] = isCold ? new byte[] { 0, 190, 255 } : new byte[] { 255, 0, 220 };
            }
            if (Publish != null) Publish(image);
        }

        /// <summary>Neue Dosis und neue Strukturen an die Schichtansicht melden (auch mitten in einem Schritt).</summary>
        private void Announce()
        {
            if (image == null) return;
            try { RefreshImage(); } catch (Exception) { }
            if (Publish != null) Publish(image);
        }

        /// <summary>Beginnt im selben Kurs einen weiteren Plan (z. B. mit dem anderen Weg); der bisherige bleibt zum Vergleich stehen.</summary>
        private string NewPlan()
        {
            if (plan == null) throw new InvalidOperationException("Es gibt noch keinen Plan.");
            string previous = plan.Id;
            pending = Remembered();
            plan = null;
            optimized = false;
            tighten.Clear();
            boost.Clear();
            SpotHistory.Clear();
            SpotLabels.Clear();
            SpotSeries.Clear();
            spotRounds = 0;
            foreach (var data in Dvh.Values)
            {
                data.Achieved = new List<double[]>();
                data.Objectives.Clear();
            }
            return previous + " bleibt im Kurs; Schritte 3–6 legen den nächsten Plan an";
        }

        private List<string> pending;   // Werte des vorigen Plans für die Spalte "Vorher"

        /// <summary>Planziele nachschärfen: nicht erfüllte Ziele verschärfen die zugehörigen Optimierungsziele, bis zu Rounds-mal.</summary>
        private string Refine()
        {
            if (plan == null || !optimized) throw new InvalidOperationException("Erst einen Plan rechnen (Schritte 1–6).");
            var refine = Protocol.Map(P["refine"]);
            var summary = new List<string>();
            var before = Remembered();
            for (int round = 1; round <= Rounds; round++)
            {
                int changed = 0;
                for (int i = 0; i < ScoreRows.Count; i++)
                {
                    if (ScoreLights[i] == Light.Ok) continue;
                    string role = ScoreRows[i][6];
                    // Ein Ziel an "rectum" schärft auch die Hilfsstruktur, die im Protokoll daraus abgeleitet ist.
                    foreach (string key in new[] { role }.Concat(Protocol.Items(P, "helpers")
                        .Where(h => Protocol.Str(h, "from") == role).Select(h => Protocol.Str(h, "id"))))
                    {
                        tighten[key] = (tighten.ContainsKey(key) ? tighten[key] : 1.0) * Protocol.Num(refine, "doseFactor", 0.9);
                        boost[key] = (boost.ContainsKey(key) ? boost[key] : 0) + Protocol.Num(refine, "priorityStep", 30);
                    }
                    changed++;
                }
                if (changed == 0)
                {
                    summary.Add(round == 1 ? "nicht nötig – alle Ziele erfüllt" : "Runde " + round + ": alle Ziele erfüllt");
                    break;
                }
                SetObjectives();
                Optimize();
                summary.Add("Runde " + round + ": " + changed + " Ziele nachgeschärft → " + Evaluate());
                Announce();
            }
            return Compared(before, string.Join(" · ", summary));
        }
    }

    /// <summary>
    /// Wissensbasierter Weg ohne RapidPlan. Gelernt wird aus früheren Plänen, welche Dosis ein OAR-Voxel abhängig von
    /// seiner Lage zum Zielvolumen erhält (im PTV, sonst Abstand in 3-mm-Schritten, in oder außerhalb der PTV-Schichten).
    /// Für einen neuen Fall genügt die Geometrie: Voxel je Lageklasse zählen, mit der gelernten Dosisverteilung der
    /// Klasse gewichten – das ergibt ein vorhergesagtes DVH. Training und Vorhersage benutzen dieselbe Funktion Sample.
    /// </summary>
    internal static class Kbp
    {
        public const int DistanceBins = 30, DoseBins = 48;                     // 3-mm-Schritte bis 90 mm; 2,5-%-Schritte bis 120 %
        public const double DistanceBinMm = 3, DoseBinPercent = 2.5, SlabMm = 6;
        public const int Classes = 2 + (DistanceBins + 1) * 2;                 // 0 = im Hochdosis-PTV, 1 = im PTV, dann Abstand × Schichtlage

        /// <summary>Zählt die Voxel eines OAR je Lageklasse; mit dosePercent zusätzlich je Klasse das Dosishistogramm (Training).</summary>
        public static double[] Sample(Structure oar, Structure high, Structure low, Func<VVector, double> dosePercent, double[,] histogram)
        {
            var mesh = low.MeshGeometry.Positions;
            var surface = new List<Point3D>();
            for (int i = 0; i < mesh.Count; i += Math.Max(1, mesh.Count / 4000)) surface.Add(mesh[i]);
            Rect3D target = low.MeshGeometry.Bounds, box = oar.MeshGeometry.Bounds;
            double step = Math.Max(3.0, Math.Pow(oar.Volume * 1000.0 / 6000.0, 1.0 / 3.0));   // etwa 6000 Punkte je Organ
            var counts = new double[Classes];
            for (double z = box.Z + step / 2; z < box.Z + box.SizeZ; z += step)
                for (double y = box.Y + step / 2; y < box.Y + box.SizeY; y += step)
                    for (double x = box.X + step / 2; x < box.X + box.SizeX; x += step)
                    {
                        var point = new VVector(x, y, z);
                        if (!oar.IsPointInsideSegment(point)) continue;
                        int index;
                        if (high.IsPointInsideSegment(point)) index = 0;
                        else if (low.IsPointInsideSegment(point)) index = 1;
                        else
                        {
                            double nearest = double.MaxValue;
                            foreach (var p in surface)
                                nearest = Math.Min(nearest, (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y) + (p.Z - z) * (p.Z - z));
                            bool outside = z < target.Z - SlabMm || z > target.Z + target.SizeZ + SlabMm;   // außerhalb der PTV-Schichten
                            index = 2 + Math.Min(DistanceBins, (int)(Math.Sqrt(nearest) / DistanceBinMm)) * 2 + (outside ? 1 : 0);
                        }
                        counts[index]++;
                        if (histogram == null) continue;
                        double percent = dosePercent(point);
                        histogram[index, double.IsNaN(percent) ? 0 : Math.Max(0, Math.Min(DoseBins - 1, (int)(percent / DoseBinPercent)))]++;
                    }
            return counts;
        }

        /// <summary>Vorhergesagter Volumenanteil je Dosisklasse = Summe über die Lageklassen (Anteil × gelernte Verteilung).</summary>
        public static double[] Predict(double[] counts, List<object> classes)
        {
            var share = new double[DoseBins];
            double total = Math.Max(1, counts.Sum());
            for (int c = 0; c < Classes; c++)
            {
                if (counts[c] == 0) continue;
                var learned = Protocol.Numbers(classes[c]).ToArray();
                for (int b = 0; b < DoseBins; b++) share[b] += counts[c] / total * learned[b];
            }
            return share;
        }

        /// <summary>Volumen in %, das mindestens die Dosis (in % der Verschreibung) erhält.</summary>
        public static double VolumeAtDose(double[] share, double dosePercent)
        {
            double position = dosePercent / DoseBinPercent, volume = 0;
            for (int b = DoseBins - 1; b > (int)position; b--) volume += share[b];
            if ((int)position < DoseBins) volume += share[(int)position] * (1 - (position - (int)position));
            return 100 * volume;
        }

        /// <summary>Dosis in % der Verschreibung, die das angegebene Volumen (in %) mindestens erhält.</summary>
        public static double DoseAtVolume(double[] share, double volumePercent)
        {
            double above = 0;
            for (int b = DoseBins - 1; b >= 0; b--)
            {
                if (share[b] > 0 && above + share[b] >= volumePercent / 100)
                    return (b + 1 - (volumePercent / 100 - above) / share[b]) * DoseBinPercent;
                above += share[b];
            }
            return 0;
        }

        /// <summary>Training: Zählungen eines früheren Plans als JSON-Zeile (ohne jede Kennung). Wirft, wenn kein Plan passt.</summary>
        public static string ExtractCase(Patient patient, IEnumerable<Dictionary<string, object>> protocols)
        {
            int withDose = 0, withRx = 0;
            var targets = new List<string>();     // PTV-Namen der Pläne mit passender Verschreibung, falls die Zuordnung scheitert
            // Protokolle mit "training": false nutzen ein Modell nur, sie liefern keine Trainingsfälle dafür.
            foreach (var protocol in protocols.Where(p => p.ContainsKey("kbp") && !Equals(Protocol.Map(p["kbp"]).ContainsKey("training") ? Protocol.Map(p["kbp"])["training"] : null, false)))
            {
                var kbp = Protocol.Map(protocol["kbp"]);
                var rx = Protocol.Map(protocol["prescription"]);
                double fractions = Protocol.Num(rx, "fractions", 0), rxGy = fractions * Protocol.Num(rx, "dosePerFractionGy", 0);
                // Für das Training zusätzlich die Namen aus dem Planungssystem der früheren Pläne zulassen.
                var roles = Protocol.Map(protocol["roles"]).ToDictionary(r => r.Key, r => (object)Protocol.Strings(r.Value)
                    .Concat(kbp.ContainsKey("trainingAliases") && Protocol.Map(kbp["trainingAliases"]).ContainsKey(r.Key)
                        ? Protocol.Strings(Protocol.Map(kbp["trainingAliases"])[r.Key]) : new string[0]).Cast<object>().ToList());
                var training = new Dictionary<string, object> { { "roles", roles } };
                foreach (var plan in patient.Courses.SelectMany(c => c.ExternalPlanSetups))
                {
                    if (!plan.IsDoseValid || plan.Dose == null || plan.StructureSet == null) continue;
                    withDose++;
                    if (plan.NumberOfFractions != (int)fractions || Math.Abs(InGy(plan.TotalDose) - rxGy) > 0.5) continue;
                    withRx++;
                    // Fälle mit anderem Zielvolumenkonzept (z. B. Lymphabfluss) gehören nicht in dieses Modell.
                    var ptvs = plan.StructureSet.Structures.Where(s => s.DicomType == "PTV" && !s.IsEmpty).Select(s => Planner.Norm(s.Id)).ToList();
                    if (kbp.ContainsKey("trainingExclude") && Protocol.Strings(kbp["trainingExclude"]).Any(x => ptvs.Any(id => Planner.Like(id, x))))
                    {
                        targets.Add("ausgeschlossen (anderes Zielvolumenkonzept)");
                        continue;
                    }
                    var found = Planner.Match(training, plan.StructureSet);
                    Structure high, low;
                    if (!found.TryGetValue(Protocol.Str(kbp, "targetHigh"), out high) || !found.TryGetValue(Protocol.Str(kbp, "targetLow"), out low))
                    {
                        targets.AddRange(plan.StructureSet.Structures.Where(s => s.DicomType == "PTV" && !s.IsEmpty).Select(s => s.Id));
                        continue;
                    }
                    var dose = plan.Dose;
                    var json = new StringBuilder("{\"rxGy\":" + rxGy.ToString(CultureInfo.InvariantCulture) + ",\"roles\":{");
                    int written = 0;
                    foreach (string role in Protocol.Strings(kbp["roles"]))
                    {
                        Structure oar;
                        if (!found.TryGetValue(role, out oar)) continue;
                        var histogram = new double[Classes, DoseBins];
                        Sample(oar, high, low, delegate(VVector point)
                        {
                            DoseValue value = dose.GetDoseToPoint(point);
                            return value.Unit == DoseValue.DoseUnit.Percent ? value.Dose : 100 * InGy(value) / rxGy;
                        }, histogram);
                        json.Append(written++ == 0 ? "\"" : ",\"").Append(role).Append("\":[");
                        for (int c = 0; c < Classes; c++)
                        {
                            json.Append(c == 0 ? "[" : ",[");
                            for (int b = 0; b < DoseBins; b++) json.Append(b == 0 ? string.Empty : ",").Append((int)histogram[c, b]);
                            json.Append("]");
                        }
                        json.Append("]");
                    }
                    if (written > 0) return json.Append("}}").ToString();
                }
            }
            throw new InvalidOperationException(withDose == 0 ? "kein Plan mit gültiger Dosis"
                : withRx == 0 ? "Pläne mit Dosis: " + withDose + ", keiner mit der Verschreibung des Protokolls"
                : "Zielvolumina nicht zugeordnet; PTV-Strukturen: " + string.Join(" | ", targets.Distinct()));
        }

        private static double InGy(DoseValue value) { return value.Unit == DoseValue.DoseUnit.cGy ? value.Dose / 100 : value.Dose; }
    }

    /// <summary>
    /// ESAPI zeigt Warnungen des Rechenmodells als eigene Fenster und wartet auf einen Klick – ein Ablauf ohne Aufsicht
    /// bleibt dann stehen. Dieser Wächter quittiert reine Hinweisfenster (eine Schaltfläche bzw. genau ein „OK“) selbst
    /// und merkt sich Titel und Text, damit sie im Fenster und im Befund erscheinen. Fenster mit einer Entscheidung
    /// (Ja/Nein/Abbrechen), bereits vorher offene Fenster und die Fragen des Runners bleiben unberührt.
    /// </summary>
    internal static class Notices
    {
        private delegate bool EnumProc(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr control);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

        private static readonly string[] OkWords = { "ok", "schließen", "close" };
        private static readonly string[] ChoiceWords = { "ja", "nein", "yes", "no", "abbrechen", "cancel", "wiederholen", "retry" };

        /// <summary>Führt work aus und beobachtet währenddessen alle 1,5 s die Fenster dieses Prozesses.</summary>
        public static T Watch<T>(List<string> log, Func<T> work)
        {
            var known = new HashSet<IntPtr>(TopWindows());          // was schon offen ist, wird nie angefasst
            var ui = Dispatcher.CurrentDispatcher;
            using (new Timer(delegate { Look(known, log, ui); }, null, 1500, 1500))
                return work();
        }

        private static void Look(HashSet<IntPtr> known, List<string> log, Dispatcher ui)
        {
            foreach (IntPtr window in TopWindows())
            {
                lock (known) { if (!known.Add(window)) continue; }
                IntPtr handle = window;
                string title = Read(handle, false);
                if (title.Contains("Script Host")) continue;        // Start- und Speichern-Frage des Runners
                if (Read(handle, true) == "#32770") Win32Dialog(handle, title, log);
                else ui.BeginInvoke(new Action(delegate { WpfDialog(handle, title, log); }));
            }
        }

        private static List<IntPtr> TopWindows()
        {
            var result = new List<IntPtr>();
            uint own = (uint)Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr window, IntPtr parameter)
            {
                uint process;
                GetWindowThreadProcessId(window, out process);
                if (process == own && IsWindowVisible(window)) result.Add(window);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private static string Read(IntPtr window, bool className)
        {
            var text = new StringBuilder(1024);
            if (className) GetClassName(window, text, text.Capacity); else GetWindowText(window, text, text.Capacity);
            return text.ToString();
        }

        /// <summary>Klassisches Meldungsfenster (MessageBox): Texte und Schaltflächen sind Kindfenster.</summary>
        private static void Win32Dialog(IntPtr window, string title, List<string> log)
        {
            var buttons = new List<IntPtr>();
            var text = new StringBuilder();
            EnumChildWindows(window, delegate(IntPtr child, IntPtr parameter)
            {
                if (Read(child, true) == "Button") buttons.Add(child); else text.Append(Read(child, false)).Append(' ');
                return true;
            }, IntPtr.Zero);
            int index = Pick(buttons.Select(b => Read(b, false)).ToList());
            if (index >= 0) PostMessage(window, 0x0111, (IntPtr)GetDlgCtrlID(buttons[index]), buttons[index]);   // WM_COMMAND = Klick
            Note(log, index >= 0, title, text.ToString());
        }

        /// <summary>WPF-Fenster (läuft auf dem Fenster-Thread): Texte und Schaltflächen stehen im visuellen Baum.</summary>
        private static void WpfDialog(IntPtr window, string title, List<string> log)
        {
            try
            {
                var source = HwndSource.FromHwnd(window);
                var root = source == null ? null : source.RootVisual;
                if (root == null) { Note(log, false, title, "Fenster ohne lesbaren Inhalt"); return; }
                var buttons = Descendants<ButtonBase>(root).Where(b => b.IsVisible && b.IsEnabled).ToList();
                string text = string.Join(" ", Descendants<TextBlock>(root).Select(t => t.Text));
                int index = Pick(buttons.Select(b => Convert.ToString(b.Content)).ToList());
                if (index >= 0) typeof(ButtonBase).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(buttons[index], null);
                Note(log, index >= 0, title, text);
            }
            catch (Exception exception) { Note(log, false, title, exception.GetType().Name); }
        }

        /// <summary>Welche Schaltfläche quittiert? Keine (-1), sobald eine Entscheidung angeboten wird.</summary>
        private static int Pick(List<string> captions)
        {
            var clean = captions.Select(c => (c ?? string.Empty).Replace("&", string.Empty).Replace("_", string.Empty).Trim().ToLowerInvariant()).ToList();
            if (clean.Any(c => ChoiceWords.Contains(c))) return -1;
            if (clean.Count == 1) return 0;
            return clean.Count(c => OkWords.Contains(c)) == 1 ? clean.FindIndex(c => OkWords.Contains(c)) : -1;
        }

        private static void Note(List<string> log, bool acknowledged, string title, string text)
        {
            text = string.Join(" ", (text ?? string.Empty).Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            lock (log) log.Add((acknowledged ? "Quittiert: " : "Offen gelassen: ") + (string.IsNullOrWhiteSpace(title) ? "Hinweis" : title) + " – " +
                (text.Length > 400 ? text.Substring(0, 400) + " …" : text));
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T) yield return (T)child;
                foreach (var deeper in Descendants<T>(child)) yield return deeper;
            }
        }
    }

    /// <summary>Automatischer Test: alle Schritte ohne Fenster, Ergebnis als Befunddatei (ohne Patientenbezug).</summary>
    internal static class Headless
    {
        /// <summary>Alle Schritte und zwei Iterationen nacheinander, ohne Fenster; schreibt einen Befund ohne Patientenkennung.</summary>
        public static void Run(Func<Planner> create, bool useKbp)
        {
            var report = new Report("autoplan");
            var total = Stopwatch.StartNew();
            Planner planner = null;
            try
            {
                planner = create();
                planner.UseKbp = useKbp && planner.KbpAvailable;
                report.Add("protocol", Protocol.Str(planner.P, "name"));
                report.Add("way", planner.UseKbp ? "wissensbasiert (KBP)" : useKbp ? "regelbasiert (kein KBP-Modell vorhanden)" : "regelbasiert");
                for (int i = 0; i < planner.Steps.Count; i++)
                {
                    var watch = Stopwatch.StartNew();
                    string detail = planner.Steps[i].Run();
                    report.Add(Light.Ok, "step " + (i + 1) + " " + planner.Steps[i].Name, detail + " | " + watch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
                }
                if (planner.Steps.Count == 1)                   // nur lesende Testkopie: auch das Auslesen der Schichtansicht prüfen
                {
                    var watch = Stopwatch.StartNew();
                    report.Add(Light.Ok, "image", planner.LoadImage() + " | " + watch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
                }
                planner.Rounds = 2;
                foreach (var extra in planner.Extras.Take(2))   // bis zu zwei Runden Nachschärfen und Dosislöcher/Hotspots
                {
                    var watch = Stopwatch.StartNew();
                    string detail = extra.Run();
                    report.Add(Light.Ok, "iteration " + extra.Name, detail + " | " + watch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
                report.Add("stack", exception.ToString());
            }
            for (int i = 0; planner != null && i < planner.CheckRows.Count; i++)
                report.Add(planner.CheckLights[i], "check " + planner.CheckRows[i][0], string.Join(" | ", planner.CheckRows[i]));
            for (int i = 0; planner != null && i < planner.ScoreRows.Count; i++)
                report.Add(planner.ScoreLights[i], "goal " + planner.ScoreRows[i][0] + " " + planner.ScoreRows[i][1], string.Join(" | ", planner.ScoreRows[i]));
            if (planner != null && planner.Settings != null) report.Add("optimizer", planner.Settings.Describe());
            for (int i = 0; planner != null && i < planner.ModelOptions.Count; i++)
                report.Add("model option " + planner.ModelOptions[i][0] + " " + planner.ModelOptions[i][1], planner.ModelOptions[i][2] + " | im Plan " + planner.ModelOptions[i][3]);
            for (int i = 0; planner != null && i < planner.SpotHistory.Count; i++)
                report.Add("spots " + planner.SpotLabels[i], string.Join(" | ", planner.SpotSeries.Select((name, k) =>
                    name + " " + planner.SpotHistory[i][k].ToString("F2", CultureInfo.InvariantCulture) + " cm³")));
            for (int i = 0; planner != null && i < planner.NoticeLog.Count; i++)
                report.Add(planner.NoticeLog[i].StartsWith("Quittiert") ? Light.Info : Light.Warn, "notice " + (i + 1), planner.NoticeLog[i]);
            report.Add("total seconds", total.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture));
            report.Save();
        }
    }

    // ======================================================================================================
    // Oberfläche – ab hier nur Darstellung (Fenster-Thread, Karten, Schichtansicht, Diagramme, Dialoge).
    // Für das Verständnis der Planung nicht nötig.
    // ======================================================================================================

    /// <summary>
    /// Hält das Fenster auf einem eigenen Thread, damit es während Optimierung und Dosisberechnung bedienbar bleibt.
    /// ESAPI darf nur auf dem Thread von Execute benutzt werden – der arbeitet hier die Aufträge des Fensters ab.
    /// </summary>
    internal static class Stage
    {
        public static Action<AutoPlanView> Opened;   // nur für den lokalen Oberflächentest

        /// <summary>Öffnet das Fenster auf einem eigenen Thread und arbeitet hier, auf dem ESAPI-Thread, dessen Aufträge ab.</summary>
        public static void Show(Planner planner)
        {
            var work = new BlockingCollection<Action>();
            Exception failure = null;
            var thread = new Thread(delegate()
            {
                try
                {
                    var view = new AutoPlanView(planner, work.Add);
                    if (Opened != null) Opened(view);
                    view.Show();
                }
                catch (Exception exception) { failure = exception; }
                finally
                {
                    work.CompleteAdding();
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            foreach (var action in work.GetConsumingEnumerable()) action();   // läuft, bis das Fenster geschlossen ist
            thread.Join();
            if (failure != null) throw new InvalidOperationException("Das AutoPlan-Fenster ist abgebrochen: " + failure.Message, failure);
        }
    }

    /// <summary>Das Fenster: Weg und Protokoll, Ablauf mit Iterationen und Eingangsprüfung, darunter DVH-Ansicht und Scorecard.</summary>
    internal sealed class AutoPlanView
    {
        private readonly Planner planner;
        private readonly Action<Action> esapi;                    // reicht einen Auftrag an den ESAPI-Thread weiter
        private readonly SummitWindow window;
        private readonly StepList steps;
        private readonly ProgressBar progress = Ui.Progress();
        private readonly StackPanel checks = new StackPanel(), score = new StackPanel(), iterations = new StackPanel();
        private readonly Expander notices = new Expander { IsExpanded = false, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        private readonly WrapPanel structures = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        private readonly DvhChart chart = new DvhChart();
        private readonly SpotChart spotChart = new SpotChart();
        private readonly StackPanel spotPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
        private readonly HashSet<string> visible = new HashSet<string>();   // im DVH angehakte Strukturen
        private readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly Stopwatch watch = new Stopwatch();
        private readonly Button next, all, look, tune;
        private readonly TextBlock optimizerLine = Ui.Hint(string.Empty);
        private readonly List<Button> extras = new List<Button>();
        private readonly SliceView slices;
        private Action<string> running;                            // zeigt "läuft seit … s" an der passenden Stelle
        private Snapshot shown;
        private CaseImage picture;                                 // aktuelle Daten der Schichtansicht
        private int index;
        private bool busy, failed, runAll;

        /// <summary>Baut das Hauptfenster: Karte 1 Weg und Protokoll, Karte 2 Ablauf, Karte 3 DVH und Scorecard, Knöpfe unten.</summary>
        public AutoPlanView(Planner planner, Action<Action> esapi)
        {
            this.planner = planner;
            this.esapi = esapi;
            window = new SummitWindow("AutoPlan", "Vom Struktursatz zum bewerteten VMAT-Plan · " + planner.SetId, 1240, 1040);

            var rules = Ui.Option("way", "Protokoll (regelbasiert)", "Rollen, Hilfsstrukturen, Felder und Ziele stehen in einer JSON-Datei.", true);
            var learned = Ui.Option("way", "Wissensbasiert (eigenes Modell, ohne RapidPlan)", planner.KbpNote, false);
            var mimic = Ui.Option("way", "Referenzdosis nachahmen (Dose Mimicking)", "Ausblick: Ziele aus dem DVH eines Referenzplans ableiten.", false);
            learned.IsEnabled = planner.KbpAvailable;
            mimic.IsEnabled = false;
            rules.Checked += delegate { planner.UseKbp = false; };
            learned.Checked += delegate { planner.UseKbp = true; };
            var acknowledge = Ui.Check("Hinweisfenster des Rechenmodells selbst quittieren", planner.Acknowledge);
            acknowledge.Checked += delegate { planner.Acknowledge = true; };
            acknowledge.Unchecked += delegate { planner.Acknowledge = false; };
            var facts = planner.Summary().ToList();
            window.AddCard("1 · Weg und Protokoll", Ui.Stack(
                Columns(Ui.Box(rules), Ui.Box(learned), Ui.Box(mimic)),
                Columns(Ui.KeyValues(facts.Take(3)), Ui.KeyValues(facts.Skip(3))),
                acknowledge, optimizerLine));
            optimizerLine.Text = "Optimierung: " + planner.Settings.Describe() + " – ändern über „Optimierung …“";

            // Karte 2: Schritte, darunter die wiederholbaren Iterationen mit Rundenzahl, eingeklappt die quittierten Hinweise.
            steps = new StepList(planner.Steps.Select(s => s.Name).ToArray());
            var rounds = Ui.Combo(new[] { "1 Runde", "2 Runden", "3 Runden", "4 Runden", "5 Runden" }, "1 Runde");
            rounds.MinWidth = 96;
            rounds.Margin = new Thickness(0, 0, 8, 0);
            rounds.SelectionChanged += delegate { planner.Rounds = rounds.SelectedIndex + 1; };
            var more = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
            more.Children.Add(rounds);
            foreach (var extra in planner.Extras)
            {
                var step = extra;
                var button = new Button { Content = step.Name, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 4), Background = Brushes.White, BorderBrush = Ui.Line, Foreground = Ui.Ink };
                button.Click += delegate { RunExtra(step); };
                extras.Add(button);
                more.Children.Add(button);
            }
            window.AddCard("2 · Ablauf und Eingangsprüfung", Columns(
                Ui.Stack(steps, progress, Ui.Hint("Nach Schritt 6 – weitere Iterationen, so oft wie gewählt:"), more, iterations, notices),
                Ui.Stack(checks, spotPanel)));
            spotPanel.Children.Add(Ui.Hint("Löcher (hellblau) und Hotspots (magenta) je Dosislevel in cm³ – zu Beginn und nach jeder Runde; kräftig = höchstes Level:"));
            spotPanel.Children.Add(spotChart);

            window.AddCard("3 · DVH und Planziele", Columns(Ui.Stack(structures, chart, Ui.Hint(DvhChart.Legend), Ui.Hint(DvhChart.Points)), score));
            checks.Children.Add(Ui.Hint("Schritt 1 ordnet die Strukturen den Rollen des Protokolls zu."));
            structures.Children.Add(Ui.Hint("Nach Schritt 1 lassen sich hier die Strukturen für das DVH an- und abwählen."));
            score.Children.Add(Ui.Hint("Planziele und KBP-Vorhersage erscheinen nach Schritt 1, die erreichten Werte nach Schritt 6."));

            next = window.AddButton("Schritt 1 ausführen", true, delegate { runAll = false; RunNext(); });
            all = window.AddButton("Alle Schritte", false, delegate { runAll = true; RunNext(); });
            tune = window.AddButton("Optimierung …", false, OpenSettings);
            look = window.AddButton("Fall ansehen", false, delegate { if (picture != null) slices.Show(picture); });
            window.AddButton("Schließen", false, window.Close);
            slices = new SliceView(window);
            window.SetStatus("Bereit. Es wird nichts gespeichert, bevor Eclipse bzw. der Runner danach fragt.");
            clock.Tick += delegate { if (running != null) running("läuft seit " + (int)watch.Elapsed.TotalSeconds + " s"); };
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (!busy) return;
                e.Cancel = true;                                  // ESAPI rechnet noch – erst fertig werden lassen
                window.SetStatus("Der Schritt läuft noch. Bitte warten und danach schließen.");
            };
            // Schritt 1 lädt die Schichtansicht mit; neue Konturen und Dosis meldet die Engine auch mitten in einem Schritt.
            planner.WithImage = true;
            planner.Publish = delegate(CaseImage data) { window.Dispatcher.BeginInvoke(new Action(delegate { Picture(data); })); };
            Buttons();
        }

        public void Show() { window.ShowDialog(); }

        /// <summary>Gleich breite Spalten nebeneinander.</summary>
        internal static Grid Columns(params UIElement[] cells)
        {
            var grid = new Grid();
            for (int i = 0; i < cells.Length; i++)
            {
                if (i > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(cells[i], 2 * i);
                grid.Children.Add(cells[i]);
            }
            return grid;
        }

        /// <summary>Lässt einen Schritt auf dem ESAPI-Thread laufen; das Fenster bleibt währenddessen bedienbar.</summary>
        private void Launch(Step step, Action<string> showRunning, Action<Snapshot> finished)
        {
            busy = true;
            Buttons();
            progress.IsIndeterminate = true;
            running = showRunning;
            running("läuft …");
            window.SetStatus(step.Name + " … das Fenster bleibt bedienbar, der Fall lässt sich weiter ansehen.");
            watch.Restart();
            clock.Start();
            esapi(delegate
            {
                Snapshot shot = planner.RunStep(step);                               // ESAPI-Thread
                window.Dispatcher.BeginInvoke(new Action(delegate                    // Ergebnis zurück an das Fenster
                {
                    clock.Stop();
                    busy = false;
                    failed = shot.Failed;
                    progress.IsIndeterminate = false;
                    Display(shot);
                    finished(shot);
                    Buttons();
                    window.SetStatus(failed ? "Abgebrochen. Bitte beim Schließen NICHT speichern."
                        : index < planner.Steps.Count ? "Bereit für Schritt " + (index + 1) + ": " + planner.Steps[index].Name
                        : "Plan gerechnet. Weitere Iteration, neuer Plan oder schließen – gespeichert wird erst auf Nachfrage.");
                    if (runAll && !failed && index < planner.Steps.Count) RunNext();
                }));
            });
        }

        private void RunNext()
        {
            if (busy || failed || index >= planner.Steps.Count) return;
            int current = index;
            Launch(planner.Steps[current], delegate(string text) { steps.Set(current, Light.Info, text); }, delegate(Snapshot shot)
            {
                steps.Set(current, shot.Failed ? Light.Fail : Light.Ok, shot.Failed ? shot.Detail : shot.Detail + " · " + Ui.N(shot.Seconds, 0) + " s");
                if (!shot.Failed) index++;
                progress.Value = 100.0 * index / planner.Steps.Count;
            });
        }

        /// <summary>Weitere Iteration oder neuer Plan: bekommt eine eigene Zeile unter den Schaltflächen.</summary>
        private void RunExtra(Step step)
        {
            if (busy || failed || index < planner.Steps.Count) return;
            runAll = false;
            var line = Ui.Text(string.Empty, 13, FontWeights.SemiBold, Ui.Ink);
            line.Margin = new Thickness(0, 2, 0, 2);
            iterations.Children.Add(line);
            Launch(step, delegate(string text) { line.Text = "►  " + step.Name + "  –  " + text; }, delegate(Snapshot shot)
            {
                line.Text = (shot.Failed ? "✗  " : "✓  ") + step.Name + "  –  " + shot.Detail + " · " + Ui.N(shot.Seconds, 0) + " s";
                line.Foreground = shot.Failed ? Ui.Fail : Ui.Ok;
                line.FontWeight = FontWeights.Normal;
                if (shot.Failed || step != planner.Extras.Last()) return;
                index = 2;                                        // "Neuer Plan": zurück vor Schritt 3, Weg darf gewechselt werden
                for (int i = index; i < planner.Steps.Count; i++) steps.Set(i, Light.None, null);
                progress.Value = 100.0 * index / planner.Steps.Count;
            });
        }

        /// <summary>Einstellungsfenster der Optimierung; gilt ab dem nächsten Rechenschritt.</summary>
        private void OpenSettings()
        {
            if (busy) return;
            if (!new OptimizerDialog(window, planner).Ask()) return;
            optimizerLine.Text = "Optimierung: " + planner.Settings.Describe() + " – ändern über „Optimierung …“";
            window.SetStatus("Optimierung neu eingestellt – gilt ab dem nächsten Rechenschritt.");
        }

        private void Buttons()
        {
            bool more = index < planner.Steps.Count;
            next.Content = more ? "Schritt " + (index + 1) + " ausführen" : "Fertig";
            next.IsEnabled = all.IsEnabled = more && !busy && !failed;
            foreach (var button in extras) button.IsEnabled = !more && !busy && !failed;
            look.IsEnabled = picture != null;                     // sobald geladen: auch während der Rechnung
            tune.IsEnabled = !busy;                               // Einstellungen nur zwischen zwei Schritten ändern
        }

        /// <summary>Neue Bilddaten (Konturen, Dosis, Löcher und Hotspots) – kommt auch mitten in einem Schritt.</summary>
        private void Picture(CaseImage data)
        {
            picture = data;
            look.IsEnabled = true;
            if (slices.IsOpen) slices.Update(data);
        }

        private void Display(Snapshot shot)
        {
            shown = shot;
            if (shot.Image != null) Picture(shot.Image);
            if (shot.CheckRows.Count > 0) Fill(checks, new[] { "Rolle", "Struktur", "Volumen" }, shot.CheckRows, shot.CheckLights);
            if (shot.ScoreRows.Count > 0)
                Fill(score, new[] { "Struktur", "Kennzahl", "Ziel", "Erreicht", "Vorher", "KBP-Vorhersage" }, shot.ScoreRows, shot.ScoreLights);

            spotPanel.Visibility = shot.SpotHistory.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            spotChart.Draw(shot.SpotHistory, shot.SpotLabels, shot.SpotSeries);

            // Hinweise des Rechenmodells: eingeklappt, gleiche Texte zusammengefasst.
            int open = shot.Notices.Count(text => !text.StartsWith("Quittiert"));
            notices.Visibility = shot.Notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            notices.Header = Ui.Text("Hinweise des Rechenmodells: " + (shot.Notices.Count - open) + " quittiert" + (open > 0 ? ", " + open + " offen gelassen" : string.Empty) +
                " – zum Lesen aufklappen", 12, FontWeights.Normal, open > 0 ? Ui.Warn : Ui.Muted);
            var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var group in shot.Notices.GroupBy(text => text))
                list.Children.Add(Ui.Notice(group.Key.StartsWith("Quittiert") ? Light.Info : Light.Warn, (group.Count() > 1 ? group.Count() + "× " : string.Empty) + group.Key));
            notices.Content = list;

            // Häkchen je Struktur in ihrer Eclipse-Farbe; anfangs zwei Risikoorgane mit Vorhersage und das erste Zielvolumen.
            if (visible.Count == 0)
                foreach (var data in shot.Curves.Where(c => c.Predicted.Count > 0).Take(2).Concat(shot.Curves.Where(c => c.Predicted.Count == 0).Take(1)))
                    visible.Add(data.Title);
            structures.Children.Clear();
            foreach (var data in shot.Curves)
            {
                string title = data.Title;
                var box = new CheckBox { IsChecked = visible.Contains(title), Margin = new Thickness(0, 0, 16, 2), Content = Ui.Text(title, 12.5, FontWeights.SemiBold, DvhChart.Paint(data)) };
                box.Checked += delegate { visible.Add(title); Redraw(); };
                box.Unchecked += delegate { visible.Remove(title); Redraw(); };
                structures.Children.Add(box);
            }
            Redraw();
        }

        private void Redraw()
        {
            if (shown != null) chart.Draw(shown.Curves.Where(c => visible.Contains(c.Title)).ToList(), planner.RxGy * 1.1);
        }

        private static void Fill(StackPanel host, string[] headers, IList<string[]> rows, IList<Light> lights)
        {
            host.Children.Clear();
            host.Children.Add(Ui.Table(headers, rows, lights));
        }
    }

    /// <summary>
    /// Einstellungsfenster für die Optimierung. Ändert am Plan selbst nichts: Die Werte gelten ab dem nächsten
    /// Rechenschritt (Schritt 5, Nachschärfen, Löcher und Hotspots, neuer Plan).
    /// </summary>
    internal sealed class OptimizerDialog
    {
        private const string GridOption = "CalculationGridSizeInCM";   // hat ein eigenes Feld
        private static readonly double[] Grids = { 0.1, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5 };
        private readonly Planner planner;
        private readonly SummitWindow window;
        private readonly RadioButton[] start = new RadioButton[3], repeat = new RadioButton[3];
        private readonly RadioButton automatic, manual;
        private readonly ComboBox cycles, grid;
        private readonly ComboBox priority, distance, startDose, endDose, fallOff;   // Auswahl üblicher Werte, eigene Zahl erlaubt
        private readonly CheckBox normalize;
        private readonly List<KeyValuePair<string[], ComboBox>> options = new List<KeyValuePair<string[], ComboBox>>();

        // ESAPI 18 meldet je Modell nur den aktuellen Wert einer Option, nicht die erlaubten Werte. Für die Optionen mit
        // fester Werteliste (aus den Eclipse-Rechenoptionen) gibt es deshalb hier eine Auswahl ohne Freitext; Schlüssel ist
        // der letzte Teil des Optionsnamens. Alle anderen Optionen bekommen eine Auswahl mit Modell- und Planwert, die
        // sich überschreiben lässt. Was ein Modell trotzdem ablehnt, meldet Schritt 5 als „nicht angenommen“.
        private static readonly Dictionary<string, string[]> Choices = new Dictionary<string, string[]>
        {
            { "HeterogeneityCorrection", new[] { "ON", "OFF" } },
            { "AutoFeathering", new[] { "On", "Off" } },
            { "UseGPU", new[] { "Yes", "No" } },
            { "DoseCalculationResolution", new[] { "Low", "Normal", "High" } },
            { "DoseCalculationResolutionForSRSAndHyperarc", new[] { "Low", "Normal", "High" } },
            { "ApertureShapeController", new[] { "Off", "Very Low", "Low", "Moderate", "High", "Very High" } },
            { "ConvergenceMode", new[] { "Off", "On", "Extended" } },
            { "MRLevelAtRestart", new[] { "MR1", "MR2", "MR3", "MR4" } },
            { "CalculationGridSizeInCMForSRSAndHyperArc", new[] { "0.1", "0.125", "0.15", "0.2", "0.25" } },
            { "SmoothX", new[] { "0", "10", "20", "30", "40", "50", "60", "70", "80", "90", "100" } },
            { "SmoothY", new[] { "0", "10", "20", "30", "40", "50", "60", "70", "80", "90", "100" } }
        };
        private bool accepted;

        public OptimizerDialog(Window owner, Planner planner)
        {
            this.planner = planner;
            window = new SummitWindow("Optimierung", "Gilt ab dem nächsten Rechenschritt · am Plan ändert sich erst dann etwas", 860, 940);
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            start[0] = Ui.Option("start", "Ohne Zwischendosis", "Schnellster Lauf; die Dosis wird erst am Ende gerechnet.", false);
            start[1] = Ui.Option("start", "Mit Zwischendosis", "Rechnet unterwegs eine volle Dosis und optimiert damit weiter – genauer, dauert länger.", false);
            start[2] = Ui.Option("start", "Mehrere Zyklen", "Optimiert mehrmals hintereinander (Zahl unten).", false);
            cycles = Ui.Combo(new[] { "1", "2", "3", "4", "5" }, "2");
            cycles.MinWidth = 80;
            window.AddCard("Erster Lauf · Schritt 5 und neuer Plan", Ui.Stack(
                AutoPlanView.Columns(Ui.Box(start[0]), Ui.Box(start[1]), Ui.Box(start[2])),
                Ui.Field("Zyklen bei „Mehrere Zyklen“", cycles),
                Ui.Hint("ESAPI 18 nimmt je Lauf nur eine dieser Vorgaben an – Zwischendosis und Zyklenzahl lassen sich nicht kombinieren.")));

            repeat[0] = Ui.Option("repeat", "Fortsetzen mit Plandosis", "Die gerechnete Dosis dient als Zwischendosis (bisheriges Verhalten).", false);
            repeat[1] = Ui.Option("repeat", "Fortsetzen", "Setzt die Optimierung fort, ohne die Plandosis zu nutzen.", false);
            repeat[2] = Ui.Option("repeat", "Neu starten", "Jede Iteration beginnt von vorn, wie beim ersten Lauf eingestellt.", false);
            window.AddCard("Weitere Läufe · Nachschärfen, Löcher und Hotspots", AutoPlanView.Columns(Ui.Box(repeat[0]), Ui.Box(repeat[1]), Ui.Box(repeat[2])));

            automatic = Ui.Option("nto", "Automatisch", "Eclipse wählt Abstand und Abfall selbst; nur die Priorität zählt.", false);
            manual = Ui.Option("nto", "Manuell", "Dosis fällt ab dem Abstand zum Zielrand von der Start- auf die Enddosis ab.", false);
            // Übliche NTO-Werte zur Auswahl (Beispielwerte); jede andere Zahl lässt sich eintragen.
            priority = Numbers(0, new double[] { 50, 80, 100, 120, 150, 200, 300, 500 });
            distance = Numbers(1, new double[] { 1, 2, 3, 5, 7.5, 10, 15, 20 });
            startDose = Numbers(0, new double[] { 95, 100, 102, 105, 108, 110 });
            endDose = Numbers(0, new double[] { 30, 40, 50, 60, 70, 80 });
            fallOff = Numbers(2, new double[] { 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.5 });
            window.AddCard("Normalgewebe (NTO)", Ui.Stack(
                AutoPlanView.Columns(Ui.Box(automatic), Ui.Box(manual)),
                AutoPlanView.Columns(
                    Ui.Stack(Ui.Field("Priorität", priority), Ui.Field("Abstand zum Zielrand (mm)", distance), Ui.Field("Abfall", fallOff)),
                    Ui.Stack(Ui.Field("Startdosis (% der Verschreibung)", startDose), Ui.Field("Enddosis (%)", endDose))),
                Ui.Hint("Abstand, Dosen und Abfall gelten nur für „Manuell“.")));

            var n = Protocol.Map(planner.P["normalization"]);
            grid = Ui.Combo(Grids.Select(g => Ui.N(g, 2) + " cm"), "0,25 cm");
            grid.MinWidth = 110;
            normalize = Ui.Check("Nach jeder Optimierung normieren: D" + Protocol.Num(n, "volumePercent", 50) + "% von " + Protocol.Str(n, "role") +
                " = " + Ui.N(Protocol.Num(n, "doseGy", 0), 1) + " Gy", true);
            window.AddCard("Dosis und Normierung", Ui.Stack(Ui.Field("Rechenraster der Dosis", grid), normalize));

            window.AddCard("Rechenoptionen der Modelle", Models());

            window.AddButton("Übernehmen", true, Apply);
            window.AddButton("Auf Protokoll zurücksetzen", false, delegate { Fill(OptimizerSettings.From(planner.P), true); });
            window.AddButton("Abbrechen", false, window.Close);
            Fill(planner.Settings, false);
            window.SetStatus("Aktuell: " + planner.Settings.Describe());
        }

        /// <summary>Zeigt das Fenster modal; true, wenn übernommen wurde.</summary>
        public bool Ask()
        {
            window.ShowDialog();
            return accepted;
        }

        /// <summary>Tabelle der Optionen, die die Modelle des Plans melden (erst ab Schritt 3 bekannt).</summary>
        private UIElement Models()
        {
            var rows = planner.ModelOptions.Where(row => row[1] != GridOption).ToList();
            if (rows.Count == 0)
                return Ui.Hint("Erscheinen nach Schritt 3: Dann meldet Eclipse, welche Optionen Dosis- und Optimierungsmodell haben.");
            var table = new Grid();
            foreach (double width in new[] { 150.0, 340.0, 200.0 }) table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            int r = 0;
            foreach (var header in new[] { new[] { "Modell", "Option", "Wert" } }.Concat(rows.Select(row => new[] { row[0], row[1], null })))
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < 2; c++)
                {
                    var cell = r == 0 ? Ui.Text(header[c], 12, FontWeights.SemiBold, Ui.Muted) : Ui.Text(header[c]);
                    cell.Margin = new Thickness(0, 2, 8, 2);
                    cell.TextWrapping = TextWrapping.Wrap;
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, c);
                    table.Children.Add(cell);
                }
                FrameworkElement value = r == 0 ? (FrameworkElement)Ui.Text("Wert", 12, FontWeights.SemiBold, Ui.Muted) : Choice(rows[r - 1]);
                if (r > 0) options.Add(new KeyValuePair<string[], ComboBox>(rows[r - 1], (ComboBox)value));
                value.Margin = new Thickness(0, 2, 0, 2);
                Grid.SetRow(value, r);
                Grid.SetColumn(value, 2);
                table.Children.Add(value);
                r++;
            }
            return Ui.Stack(table, Ui.Hint("Auswahl wie in den Eclipse-Rechenoptionen. Felder mit Eingabezeile kennen keine feste Liste: Dort stehen Modell- und Planwert, ein anderer Wert lässt sich eintragen. Was ein Modell nicht annimmt, meldet Schritt 5 als „nicht angenommen“."));
        }

        /// <summary>Auswahl für eine Modelloption: feste Liste, wenn bekannt, sonst Modell- und Planwert mit Eingabezeile.</summary>
        private static ComboBox Choice(string[] row)   // row: Modell, Option, Wert des Modells, Wert im Plan
        {
            string name = row[1].Substring(row[1].LastIndexOf('/') + 1);
            string[] known;
            bool fixedList = Choices.TryGetValue(name, out known);
            var combo = new ComboBox { Width = 190, HorizontalAlignment = HorizontalAlignment.Left, IsEditable = !fixedList };
            foreach (string item in (known ?? new string[0]).Concat(new[] { row[2], row[3] }))
                if (!string.IsNullOrEmpty(item) && !combo.Items.Contains(item)) combo.Items.Add(item);
            return combo;
        }

        private static void Show(ComboBox combo, string value)
        {
            if (!combo.IsEditable && !string.IsNullOrEmpty(value) && !combo.Items.Contains(value)) combo.Items.Add(value);
            if (combo.Items.Contains(value)) combo.SelectedItem = value;
            else combo.Text = value ?? string.Empty;
        }

        private static string Value(ComboBox combo)
        {
            return ((combo.IsEditable ? combo.Text : combo.SelectedItem as string) ?? string.Empty).Trim();
        }

        /// <summary>Zahlenauswahl mit üblichen Werten und Eingabezeile (gleiches Zahlenformat wie die Anzeige).</summary>
        private static ComboBox Numbers(int digits, double[] values)
        {
            var combo = new ComboBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left, IsEditable = true };
            foreach (double v in values) combo.Items.Add(Ui.N(v, digits));
            return combo;
        }

        private static double Number(ComboBox combo, double fallback)
        {
            double value;
            string text = Value(combo).Replace(',', '.');
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private void Fill(OptimizerSettings s, bool defaults)
        {
            for (int i = 0; i < 3; i++)
            {
                start[i].IsChecked = s.Start == i;
                repeat[i].IsChecked = s.Repeat == i;
            }
            cycles.SelectedIndex = Math.Max(0, Math.Min(4, s.Cycles - 1));
            automatic.IsChecked = !s.ManualNto;
            manual.IsChecked = s.ManualNto;
            Show(priority, Ui.N(s.NtoPriority, 0));
            Show(distance, Ui.N(s.NtoDistanceMm, 1));
            Show(startDose, Ui.N(s.NtoStartPercent, 0));
            Show(endDose, Ui.N(s.NtoEndPercent, 0));
            Show(fallOff, Ui.N(s.NtoFallOff, 2));
            int best = 0;
            for (int i = 1; i < Grids.Length; i++) if (Math.Abs(Grids[i] - s.GridCm) < Math.Abs(Grids[best] - s.GridCm)) best = i;
            grid.SelectedIndex = best;
            normalize.IsChecked = s.Normalize;
            foreach (var option in options)   // Spalte 2 = Wert des Modells, Spalte 3 = aktueller Wert im Plan
            {
                string value;
                Show(option.Value, !defaults && s.Overrides.TryGetValue(option.Key[0] + "|" + option.Key[1], out value) ? value : defaults ? option.Key[2] : option.Key[3]);
            }
        }

        private OptimizerSettings Read()
        {
            var s = planner.Settings.Copy();
            s.Start = Array.FindIndex(start, b => b.IsChecked == true);
            s.Repeat = Array.FindIndex(repeat, b => b.IsChecked == true);
            s.Cycles = cycles.SelectedIndex + 1;
            s.ManualNto = manual.IsChecked == true;
            s.NtoPriority = Number(priority, s.NtoPriority);
            s.NtoDistanceMm = Number(distance, s.NtoDistanceMm);
            s.NtoStartPercent = Number(startDose, s.NtoStartPercent);
            s.NtoEndPercent = Number(endDose, s.NtoEndPercent);
            s.NtoFallOff = Number(fallOff, s.NtoFallOff);
            s.GridCm = Grids[Math.Max(0, grid.SelectedIndex)];
            s.Normalize = normalize.IsChecked == true;
            foreach (var option in options)
            {
                string key = option.Key[0] + "|" + option.Key[1], text = Value(option.Value);
                if (text == option.Key[2]) s.Overrides.Remove(key);       // wieder der Wert des Modells
                else s.Overrides[key] = text;
            }
            return s;
        }

        /// <summary>Übernimmt die Eingaben (auch für den lokalen Oberflächentest aufrufbar).</summary>
        public void Apply()
        {
            planner.Settings = Read();
            accepted = true;
            window.Close();
        }
    }

    /// <summary>Schichtansicht: CT mit Konturen und Dosis-Farbschicht zum Durchscrollen (Mausrad oder Regler).</summary>
    internal sealed class SliceView
    {
        private const double Pixels = 600, FieldMm = 320;     // Anzeigefläche und gezeigter Ausschnitt um das Zielvolumen
        private readonly SummitWindow window;
        private readonly Canvas canvas = new Canvas { Width = Pixels, Height = Pixels, Background = Brushes.Black, ClipToBounds = true };
        private readonly Slider slider = new Slider { Orientation = Orientation.Vertical, Height = Pixels, Margin = new Thickness(10, 0, 0, 0), SmallChange = 1, LargeChange = 5 };
        private readonly CheckBox dose = Ui.Check("Dosis als Farbschicht (ab 10 % der Verschreibung)", true);
        private readonly CheckBox helpers = Ui.Check("Hilfsstrukturen der Optimierung zeigen (Namen mit z)", false);
        private readonly TextBlock caption = Ui.Hint(string.Empty);
        private CaseImage image;
        private bool closing;

        public SliceView(Window owner)
        {
            // Querformat: Bild mit Regler links, Erklärung und Schalter rechts – passt neben das AutoPlan-Fenster und auf Beamer.
            window = new SummitWindow("Schichtbild", "CT mit Konturen und Dosis · Mausrad oder Regler", 1060, 860);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(canvas);
            row.Children.Add(slider);
            var side = Ui.Stack(caption, dose, helpers,
                Ui.Hint("Löcher (hellblau) und Hotspots (magenta) der letzten Runde sind gestrichelt und dick gezeichnet."));
            side.Width = 320;
            side.Margin = new Thickness(18, 0, 0, 0);
            foreach (var text in side.Children.OfType<TextBlock>()) text.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(side);
            window.AddCard("Fall", row);
            window.AddButton("Zum nächsten Loch / Hotspot", false, Jump);
            window.AddButton("Ausblenden", true, window.Hide);
            helpers.Checked += delegate { Draw(); };
            helpers.Unchecked += delegate { Draw(); };
            slider.ValueChanged += delegate { Draw(); };
            dose.Checked += delegate { Draw(); };
            dose.Unchecked += delegate { Draw(); };
            canvas.MouseWheel += delegate(object sender, System.Windows.Input.MouseWheelEventArgs e)
            {
                slider.Value = Math.Max(slider.Minimum, Math.Min(slider.Maximum, slider.Value + (e.Delta > 0 ? 1 : -1)));
            };
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (closing) return;
                e.Cancel = true;      // ein geschlossenes WPF-Fenster ließe sich nicht wieder öffnen – nur verstecken
                window.Hide();
            };
            owner.Closed += delegate { closing = true; window.Close(); };
        }

        public bool IsOpen { get { return window.IsVisible; } }

        public void Show(CaseImage data)
        {
            Update(data);
            window.Show();
            window.Activate();
        }

        /// <summary>Neue Daten übernehmen (z. B. Dosis nach einem Schritt); die Schicht bleibt stehen.</summary>
        public void Update(CaseImage data)
        {
            bool first = image == null;
            image = data;
            slider.Maximum = data.Z.Length - 1;
            if (first) slider.Value = Enumerable.Range(0, data.Z.Length).OrderBy(k => Math.Abs(data.Z[k] - data.CenterZ)).First();
            Draw();
        }

        private void Draw()
        {
            canvas.Children.Clear();
            if (image == null) return;
            int k = (int)Math.Round(slider.Value);
            double scale = Pixels / FieldMm, left = image.CenterX - FieldMm / 2, top = image.CenterY - FieldMm / 2;
            Place(BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Gray8, null, image.Gray[k], image.Width),
                (image.X0 - image.Dx / 2 - left) * scale, (image.Y0 - image.Dy / 2 - top) * scale, image.Width * image.Dx * scale, image.Height * image.Dy * scale, 1);

            int plane = image.Dose == null ? -1 : Enumerable.Range(0, image.DoseZ.Length).OrderBy(j => Math.Abs(image.DoseZ[j] - image.Z[k])).First();
            bool withDose = dose.IsChecked == true && plane >= 0 && Math.Abs(image.DoseZ[plane] - image.Z[k]) < 5;
            if (withDose)
            {
                var colors = new byte[image.DoseWidth * image.DoseHeight * 4];          // Blau-Grün-Rot-Deckkraft je Voxel
                for (int i = 0; i < image.Dose[plane].Length; i++)
                {
                    double part = image.Dose[plane][i] / image.RxGy;
                    if (part < 0.1) continue;
                    double t = Math.Min(1, part / 1.05);                                // Farbverlauf blau → grün → gelb → rot
                    colors[4 * i] = Level(1.5 - Math.Abs(4 * t - 1));
                    colors[4 * i + 1] = Level(1.5 - Math.Abs(4 * t - 2));
                    colors[4 * i + 2] = Level(1.5 - Math.Abs(4 * t - 3));
                    colors[4 * i + 3] = 255;
                }
                Place(BitmapSource.Create(image.DoseWidth, image.DoseHeight, 96, 96, PixelFormats.Bgra32, null, colors, image.DoseWidth * 4),
                    (image.DoseX0 - image.DoseDx / 2 - left) * scale, (image.DoseY0 - image.DoseDy / 2 - top) * scale,
                    image.DoseWidth * image.DoseDx * scale, image.DoseHeight * image.DoseDy * scale, 0.42);
            }
            foreach (var structure in image.Contours)
            {
                bool spot = IsSpot(structure.Key);
                if (!spot && structure.Key.StartsWith("z") && helpers.IsChecked != true) continue;
                foreach (var contour in structure.Value[k])
                {
                    var points = new PointCollection();
                    for (int i = 0; i + 1 < contour.Length; i += 2) points.Add(new Point((contour[i] - left) * scale, (contour[i + 1] - top) * scale));
                    byte[] rgb = image.Colors[structure.Key];
                    var outline = new Polygon { Points = points, Stroke = new SolidColorBrush(Color.FromRgb(rgb[0], rgb[1], rgb[2])), StrokeThickness = spot ? 2.8 : 1.6 };
                    if (spot) outline.StrokeDashArray = new DoubleCollection(new[] { 3.0, 1.5 });
                    canvas.Children.Add(outline);
                }
            }
            int spots = image.Contours.Count(c => IsSpot(c.Key) && c.Value[k].Count > 0);
            caption.Text = "Schicht " + (k + 1) + " von " + image.Z.Length + " · z = " + Ui.N(image.Z[k], 1) + " mm · " +
                (image.Dose == null ? "noch keine Dosis gerechnet" : withDose ? "mit Dosis" : "ohne Dosis in dieser Schicht") +
                (spots > 0 ? " · " + spots + " Loch/Hotspot in dieser Schicht" : string.Empty);
        }

        private static byte Level(double value) { return (byte)(255 * Math.Max(0, Math.Min(1, value))); }

        private static bool IsSpot(string title) { return title.StartsWith("Loch ") || title.StartsWith("Hotspot "); }

        /// <summary>Springt zur nächsten Schicht, in der ein Loch oder Hotspot der letzten Runde liegt.</summary>
        private void Jump()
        {
            if (image == null) return;
            int count = image.Z.Length, current = (int)Math.Round(slider.Value);
            for (int step = 1; step <= count; step++)
            {
                int k = (current + step) % count;
                if (!image.Contours.Any(c => IsSpot(c.Key) && c.Value[k].Count > 0)) continue;
                slider.Value = k;
                return;
            }
            caption.Text = "Keine Löcher oder Hotspots vorhanden – sie entstehen in der Iteration „Dosislöcher und Hotspots“.";
        }

        private void Place(BitmapSource bitmap, double x, double y, double width, double height, double opacity)
        {
            var picture = new System.Windows.Controls.Image { Source = bitmap, Width = width, Height = height, Stretch = Stretch.Fill, Opacity = opacity };
            Canvas.SetLeft(picture, x);
            Canvas.SetTop(picture, y);
            canvas.Children.Add(picture);
        }
    }

    /// <summary>
    /// Verlauf der Löcher und Hotspots je Dosislevel: je Messung eine Balkengruppe (cm³), eine Balken je Reihe.
    /// Farbe = Art (hellblau Loch, magenta Hotspot), kräftig = höchstes Dosislevel, blass = niedrigere.
    /// </summary>
    internal sealed class SpotChart : Canvas
    {
        private static readonly Color Cold = Color.FromRgb(0, 190, 255), Hot = Color.FromRgb(255, 0, 220);
        private List<double[]> history = new List<double[]>();
        private List<string> labels = new List<string>(), series = new List<string>();

        public SpotChart()
        {
            Height = 150;
            Background = Brushes.White;
            ClipToBounds = true;
            SizeChanged += delegate { Draw(history, labels, series); };
        }

        /// <summary>Farbe einer Reihe: Art aus dem Namen ("Löcher …"/"Hotspots …"), blass für alle außer dem höchsten Level.</summary>
        public static Brush Paint(string name, IEnumerable<string> all)
        {
            double top = all.Select(Level).DefaultIfEmpty(0).Max();
            var color = name.StartsWith("Löcher") ? Cold : Hot;
            return new SolidColorBrush(Level(name) >= top ? color : Color.FromArgb(110, color.R, color.G, color.B));
        }

        private static double Level(string name)
        {
            double value;
            var parts = name.Split(' ');
            return parts.Length > 1 && double.TryParse(parts[1].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        public void Draw(List<double[]> values, List<string> names, List<string> rows)
        {
            history = values;
            labels = names;
            series = rows;
            Children.Clear();
            if (ActualWidth < 100 || history.Count == 0 || series.Count == 0) return;
            // Legende oben: je Reihe ein Farbfeld mit Namen
            double x0 = 8;
            foreach (var name in series)
            {
                var swatch = new Border { Width = 12, Height = 12, Background = Paint(name, series) };
                SetLeft(swatch, x0);
                SetTop(swatch, 4);
                Children.Add(swatch);
                var text = Ui.Text(name, 11, FontWeights.Normal, Ui.Ink);
                Write(text, x0 + 16, 1);
                x0 += 26 + 7 * name.Length;
            }
            double top = 36, bottom = 20, room = Height - top - bottom;
            double slot = Math.Min(40.0 * series.Count + 30, (ActualWidth - 16) / history.Count), bar = (slot - 20) / series.Count;
            double largest = Math.Max(0.1, history.Max(v => v.Max()));
            for (int i = 0; i < history.Count; i++)
            {
                double x = 8 + i * slot;
                for (int k = 0; k < series.Count && k < history[i].Length; k++)
                {
                    double height = Math.Max(1, room * history[i][k] / largest), left = x + 6 + k * bar;
                    var rect = new Border { Width = Math.Max(2, bar - 2), Height = height, Background = Paint(series[k], series) };
                    SetLeft(rect, left);
                    SetTop(rect, top + room - height);
                    Children.Add(rect);
                    if (history[i][k] > 0 || bar > 24) Write(Ui.Text(Ui.N(history[i][k], 1), 10, FontWeights.Normal, Ui.Ink), left - 1, top + room - height - 14);
                }
                Write(Ui.Text(labels[i], 11, FontWeights.Normal, Ui.Muted), x + 6, Height - bottom + 3);
            }
        }

        private void Write(TextBlock label, double x, double y)
        {
            SetLeft(label, x);
            SetTop(label, y);
            Children.Add(label);
        }
    }

    /// <summary>Kleines DVH-Diagramm aus WPF-Grundformen – ohne Diagramm-Paket, damit das Skript eine Datei bleibt.</summary>
    internal sealed class DvhChart : Canvas
    {
        public const string Legend = "Linien:  ━ Plan   ─ blass: Plan vor der letzten Iteration bzw. voriger Plan   ┅ KBP-Vorhersage; Fläche = Bereich, in dem 70 % der früheren Pläne lagen";
        public const string Points = "Punkte:  ▼ Optimierungsziel „höchstens“ – die Kurve soll links unterhalb bleiben   ▲ „mindestens“ – die Kurve soll rechts oberhalb verlaufen   " +
            "Ø Mittelwert-Ziel (auf der Dosisachse)   ◆ Planziel der Scorecard: Füllung = Ampel, Rand = Strukturfarbe";
        private const double Left = 44, Right = 14, Top = 10, Bottom = 24;
        private List<DvhData> curves = new List<DvhData>();
        private double maxGy = 75;

        public DvhChart()
        {
            Height = 232;
            Background = Brushes.White;
            ClipToBounds = true;
            SizeChanged += delegate { Draw(curves, maxGy); };
        }

        /// <summary>Strukturfarbe aus Eclipse, etwas abgedunkelt, damit auch Gelb auf Weiß lesbar bleibt.</summary>
        public static Brush Paint(DvhData data)
        {
            return new SolidColorBrush(Color.FromRgb((byte)(data.Rgb[0] * 0.82), (byte)(data.Rgb[1] * 0.82), (byte)(data.Rgb[2] * 0.82)));
        }

        public void Draw(List<DvhData> selected, double maxDoseGy)
        {
            curves = selected;
            maxGy = maxDoseGy;
            Children.Clear();
            if (ActualWidth < 100) return;
            for (int volume = 0; volume <= 100; volume += 25)
            {
                Children.Add(Curve(new[] { new[] { 0.0, volume }, new[] { maxGy, volume } }, Ui.Line, 1, false, 1));
                Mark(volume + " %", At(0, volume), -40, -8, Ui.Muted, 11);
            }
            for (int gy = 0; gy <= maxGy; gy += 10)
            {
                Children.Add(Curve(new[] { new[] { gy, 0.0 }, new[] { gy, 100.0 } }, Ui.Line, 1, false, 1));
                Mark(gy + (gy == 0 ? " Gy" : string.Empty), At(gy, 0), -6, 4, Ui.Muted, 11);
            }
            foreach (var data in curves)   // erst die Flächen, damit sie keine Linie verdecken
                if (data.Low.Count > 0)
                    Children.Add(new Polygon { Points = new PointCollection(data.High.Concat(Enumerable.Reverse(data.Low)).Select(p => At(p[0], p[1]))), Fill = Paint(data), Opacity = 0.14 });
            foreach (var data in curves)
            {
                Brush color = Paint(data);
                Children.Add(Curve(data.Predicted, color, 1.5, true, 1));
                Children.Add(Curve(data.Before, color, 1.2, false, 0.45));
                Children.Add(Curve(data.Achieved, color, 2.4, false, 1));
                foreach (var o in data.Objectives)
                    Mark(o[2] == 1 ? "▲" : o[2] == 2 ? "Ø" : "▼", At(o[0], o[2] == 2 ? 3 : o[1]), -6, -9, color, 13);
                foreach (var goal in data.Goals)
                {
                    Mark("◇", At(goal[0], goal[1]), -7.5, -11.5, color, 17);                               // Rand in Strukturfarbe
                    Mark("◆", At(goal[0], goal[1]), -5.8, -8.6, Ui.Color((Light)(int)goal[2]), 13);        // Füllung = Ampel
                }
            }
        }

        private Point At(double gy, double volume)
        {
            return new Point(Left + (ActualWidth - Left - Right) * Math.Min(gy, maxGy) / maxGy, Top + (Height - Top - Bottom) * (1 - volume / 100));
        }

        private Polyline Curve(IEnumerable<double[]> points, Brush color, double thickness, bool dashed, double opacity)
        {
            var line = new Polyline { Points = new PointCollection(points.Select(p => At(p[0], p[1]))), Stroke = color, StrokeThickness = thickness, Opacity = opacity };
            if (dashed) line.StrokeDashArray = new DoubleCollection(new[] { 4.0, 3.0 });
            return line;
        }

        private void Mark(string text, Point at, double dx, double dy, Brush color, double size)
        {
            var label = Ui.Text(text, size, FontWeights.Normal, color);
            SetLeft(label, at.X + dx);
            SetTop(label, at.Y + dy);
            Children.Add(label);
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
            foreach (var child in children) panel.Children.Add(child);
            return panel;
        }

        /// <summary>Karte: dunkles Kopfband mit Titel, darunter helle Fläche mit dem Inhalt.</summary>
        public static Border Card(string header, UIElement content)
        {
            var head = new Border
            {
                Background = Ink, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(4, 4, 0, 0),
                Child = Text(header, 13, FontWeights.SemiBold, Brushes.White)
            };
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

        /// <summary>Schaltfläche unten rechts. primary = violette Hauptaktion; sonst weiß.</summary>
        public Button AddButton(string text, bool primary, Action onClick)
        {
            var button = new Button
            {
                Content = text, MinWidth = 110, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0),
                Background = primary ? Ui.Violet : Brushes.White, Foreground = primary ? Brushes.White : Ui.Ink,
                BorderBrush = primary ? Ui.Violet : Ui.Line, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
            };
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
    /// Kleiner JSON-Baukasten ohne Fremdbibliothek (C# 5, im Runner verfügbar). Reicht für Werte und Tabellen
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
        /// Zielordner: läuft das Skript in einem Runner mit settings.ini neben der Host-EXE, dann dessen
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
