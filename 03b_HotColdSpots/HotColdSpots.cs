// ============================================================================================
// 03b_HotColdSpots – Zwischenstufe nach dem Structure Builder: Dosislöcher und Hotspots als Strukturen. SCHREIBT.
//
// Lernziele
//   - Dosis wird Geometrie: Structure.ConvertDoseLevelToStructure macht aus einer Isodose eine Struktur
//   - Danach dieselben Mengenoperationen wie in Stufe 3: Loch = Target − Isodose, Hotspot = Target ∩ Isodose
//   - Vorschau ohne zu schreiben: dieselben Volumina direkt aus dem DVH (GetVolumeAtDose)
//   - Optional je Struktur ein Optimierungsziel (Lower bzw. Upper) – so geht man mit wenig Aufwand
//     noch eine Runde in die Optimierung. Stufe 6 (AutoPlan) macht genau das automatisch.
//
// Sicherheit im Demo: Es entstehen nur NEUE Strukturen mit Präfix "z" im Struktursatz des Plans; die
// Isodosen-Hilfsstrukturen (zIso…) werden sofort wieder gelöscht. Optimierungsziele ergänzt das Skript nur,
// wenn der Haken gesetzt ist – das ändert den geöffneten Plan. Gespeichert wird erst, wenn der Mensch es bestätigt.
//
// Start: Plan mit gerechneter Dosis öffnen, Tools > Scripts > HotColdSpots.cs
// Demo-Code für den Eclipse Scripting API Workshop. Grenzwerte sind Beispielwerte. Keine klinische Freigabe.
//
// Lesereihenfolge – zuerst diese drei Stellen anschauen:
//   1) HotColdSpots.Preview  – Volumina aus dem DVH, OHNE zu schreiben
//   2) HotColdSpots.MakeSpot – Isodose → Struktur, dann Sub (Loch) bzw. And (Hotspot)
//   3) HotColdSpots.Apply    – der schreibende Teil: BeginModifications, AddStructure, AddPointObjective
// Den eingebetteten UI-Kit-Block ganz unten (zwischen den <SummitUi-Embed>-Markern) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Summit;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;
using M3 = System.Windows.Media.Media3D;    // 3D-Ansicht (WPF); Kurznamen, damit nichts mit ESAPI-Typen kollidiert
using Med = System.Windows.Media;
using Wpf = System.Windows.Controls;

[assembly: ESAPIScript(IsWriteable = true)]

namespace VMS.TPS
{
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            PlanSetup plan = context.PlanSetup;
            string problem = HotColdSpots.Problem(plan);
            if (problem != null)
            {
                System.Windows.MessageBox.Show(problem, "Löcher & Hotspots");
                return;
            }

            var view = new HotColdSpotsView("Plan " + plan.Id, HotColdSpots.Targets(plan.StructureSet),
                delegate(string targetId) { return HotColdSpots.DefaultLevel(plan, targetId); },
                delegate(string targetId) { return HotColdSpots.TargetItem(plan.StructureSet, targetId); },
                delegate(SpotOptions options) { return HotColdSpots.Preview(plan, options); },
                delegate(SpotOptions options, Func<string, bool> progress) { return HotColdSpots.Apply(context.Patient, plan, options, progress); });
            view.Window.ShowDialog();
        }
    }

    internal sealed class SpotOptions
    {
        public string TargetId = string.Empty;
        public double LevelGy;                    // Dosislevel des Targets (aus dem Namen oder der Verschreibung)
        public double ColdPercent = 98.5;         // Loch: Teil des Targets unter diesem Anteil des Levels
        public double ColdEdgeMm = 2.0;           // Loch erst ab diesem Abstand zum Target-Rand suchen – am Rand darf die Dosis abfallen
        public double HotPercent = 105.0;         // Hotspot im Target: über diesem Anteil
        public bool HotOutside = true;            // auch außerhalb des Targets suchen (Body − Target)
        public double HotOutsidePercent = 102.0;
        public double MinCm3 = 0.1;               // Kleinstteile nicht anlegen
        public bool AddObjectives;                // ändert den geöffneten Plan – deshalb standardmäßig aus
        public double Priority = 150;
    }

    internal enum SpotKind { Cold, Hot, HotOutside }

    /// <summary>Ein Loch bzw. Hotspot – reine Daten für Vorschau und Ergebnis.</summary>
    internal sealed class Spot
    {
        public SpotKind Kind;
        public string Id;
        public double ThresholdGy;    // die Isodose, aus der die Struktur entsteht
        public string Recipe;
        public string Objective;      // das Ziel, das beim Anlegen ergänzt würde
        public Light Light = Light.Ok;
        public string Status = string.Empty;
        public bool WillCreate;       // Vorschau: groß genug und Name frei
        public double VolumeCm3 = double.NaN;   // nach dem Anlegen
        public string Diagnosis = string.Empty;   // nach dem Anlegen: wie groß die Isodose war – erklärt, warum etwas leer bleibt
        public M3.MeshGeometry3D Mesh;          // nach dem Anlegen: Dreiecksnetz für die 3D-Ansicht
    }

    internal sealed class SpotResult
    {
        public List<Spot> Items = new List<Spot>();
        public string Where = string.Empty;
        public bool Cancelled;   // „Abbrechen“ gedrückt: diese Runde wurde zurückgenommen
    }

    internal static class HotColdSpots
    {
        public const string Prefix = "z";
        public const int MaximumIdLength = 16;
        public const double Pull = 0.985;     // Hotspot-Ziel knapp unter die Schwelle legen

        public static string Problem(PlanSetup plan)
        {
            if (plan == null) return "Bitte zuerst einen Plan öffnen.";
            if (plan.StructureSet == null) return "Der Plan hat keinen Struktursatz.";
            if (plan.Dose == null) return "Der Plan hat noch keine gerechnete Dosis – erst rechnen, dann Löcher und Hotspots suchen.";
            return null;
        }

        // ---- Auswahl: Targets und ihr Dosislevel ------------------------------------------------

        private static readonly string[] TargetKinds = { "PTV", "CTV", "GTV" };

        private static int TargetRank(Structure structure)
        {
            int byType = Array.IndexOf(TargetKinds, structure.DicomType);
            if (byType >= 0) return byType;
            for (int i = 0; i < TargetKinds.Length; i++)
                if (structure.Id.StartsWith(TargetKinds[i], StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>PTV vor CTV vor GTV, ohne Hilfsstrukturen, höhere Dosis im Namen zuerst (wie in Stufe 3).</summary>
        public static List<string> Targets(StructureSet structureSet)
        {
            return structureSet.Structures.Where(s => !s.IsEmpty && TargetRank(s) >= 0 && !TargetPick.IsHelper(s.Id))
                .OrderBy(s => TargetRank(s)).ThenByDescending(s => TargetPick.DoseInName(s.Id)).ThenBy(s => s.Id).Select(s => s.Id).ToList();
        }

        /// <summary>Level aus dem Namen („PTV_68" → 68 Gy, „PTV_5600" → 56 Gy), sonst die Verschreibung des Plans.</summary>
        public static double DefaultLevel(PlanSetup plan, string targetId)
        {
            double prescription = plan.TotalDose.Dose > 0 && plan.TotalDose.Unit != DoseValue.DoseUnit.Percent ? Gy(plan.TotalDose) : 0;
            int number = TargetPick.DoseInName(targetId);
            double fromName = number >= 1000 ? number / 100.0 : number;
            if (fromName >= 10 && (prescription <= 0 || fromName <= prescription * 1.2)) return fromName;
            return prescription;
        }

        // ---- Vorschau: liest nur ----------------------------------------------------------------

        private static List<Spot> Plan(SpotOptions o)
        {
            double cold = o.LevelGy * o.ColdPercent / 100.0;
            double hot = o.LevelGy * o.HotPercent / 100.0;
            double outside = o.LevelGy * o.HotOutsidePercent / 100.0;
            var list = new List<Spot>();
            list.Add(New(SpotKind.Cold, MakeId("Cold_" + o.TargetId), cold,
                (o.ColdEdgeMm > 0 ? "(" + o.TargetId + " − " + Ui.N(o.ColdEdgeMm, 1) + " mm)" : o.TargetId) + " − Isodose " + Ui.N(cold, 1) + " Gy",
                "Lower: 100 % ≥ " + Ui.N(o.LevelGy, 1) + " Gy"));
            list.Add(New(SpotKind.Hot, MakeId("Hot_" + o.TargetId), hot,
                o.TargetId + " ∩ Isodose " + Ui.N(hot, 1) + " Gy", "Upper: 0 % ≤ " + Ui.N(hot * Pull, 1) + " Gy"));
            if (o.HotOutside)
                list.Add(New(SpotKind.HotOutside, MakeId("HotOut_" + o.TargetId), outside,
                    "Isodose " + Ui.N(outside, 1) + " Gy − " + o.TargetId, "Upper: 0 % ≤ " + Ui.N(outside * Pull, 1) + " Gy"));
            return list;
        }

        /// <summary>
        /// Wie groß wären Löcher und Hotspots? Das DVH weiß es schon, ohne dass eine Struktur entsteht:
        /// Loch = Targetvolumen − Volumen über der Schwelle, Hotspot = Volumen über der Schwelle.
        /// </summary>
        public static List<Spot> Preview(PlanSetup plan, SpotOptions o)
        {
            var items = Plan(o);
            StructureSet set = plan.StructureSet;
            Structure target = Find(set, o.TargetId);
            Structure body = Body(set);
            foreach (Spot s in items)
            {
                if (target == null) { Set(s, Light.Fail, "kein Target gewählt bzw. Target ist leer"); continue; }
                if (o.LevelGy <= 0 || o.ColdPercent <= 0 || o.HotPercent <= 0) { Set(s, Light.Fail, "Dosislevel und Prozentwerte müssen größer 0 sein"); continue; }
                if (s.Kind == SpotKind.HotOutside && body == null) { Set(s, Light.Fail, "Body-Kontur fehlt (Typ EXTERNAL oder Name BODY)"); continue; }
                if (set.Structures.Any(x => string.Equals(x.Id, s.Id, StringComparison.OrdinalIgnoreCase))) { Set(s, Light.Warn, "ID bereits belegt – wird übersprungen"); continue; }

                double volume = Estimate(plan, s, target, body);
                // Mit Randabstand ist das DVH des ganzen Targets nur eine Obergrenze: Der Rand zählt hier noch mit.
                string about = s.Kind == SpotKind.Cold && o.ColdEdgeMm > 0 ? "höchstens ≈ " : "≈ ";
                if (volume < o.MinCm3)
                    Set(s, Light.Ok, about + Ui.N(volume, 1) + " cm³ – unter " + Ui.N(o.MinCm3, 1) + " cm³, nichts zu tun");
                else
                {
                    s.WillCreate = true;
                    Set(s, Light.Warn, about + Ui.N(volume, 1) + " cm³ – wird angelegt" + (about.Length > 2 ? " (Rand zählt erst beim Anlegen nicht mit)" : string.Empty));
                }
            }
            return items;
        }

        private static double Estimate(PlanSetup plan, Spot s, Structure target, Structure body)
        {
            DoseValue threshold = Dose(plan, s.ThresholdGy);
            double inTarget = plan.GetVolumeAtDose(target, threshold, VolumePresentation.AbsoluteCm3);
            if (s.Kind == SpotKind.Cold) return Math.Max(0, target.Volume - inTarget);
            if (s.Kind == SpotKind.Hot) return inTarget;
            return Math.Max(0, plan.GetVolumeAtDose(body, threshold, VolumePresentation.AbsoluteCm3) - inTarget);
        }

        // ---- Anlegen: schreibt ------------------------------------------------------------------

        /// <param name="progress">meldet den Schritt; gibt false zurück, wenn der Mensch „Abbrechen“ gedrückt hat</param>
        public static SpotResult Apply(Patient patient, PlanSetup plan, SpotOptions o, Func<string, bool> progress)
        {
            patient.BeginModifications();   // ab hier darf das Skript ändern; gespeichert wird später durch den Menschen
            plan.DoseValuePresentation = DoseValuePresentation.Absolute;

            StructureSet set = plan.StructureSet;
            var result = new SpotResult();
            result.Where = "Struktursatz „" + set.Id + "“ des Plans " + plan.Id + (o.AddObjectives ? " · Ziele im Plan ergänzt" : " · ohne Ziele");
            result.Items = Preview(plan, o);

            Structure target = Find(set, o.TargetId);
            var temps = new Dictionary<string, Structure>();   // Isodosen und hochauflösende Kopien, nur zum Rechnen
            var made = new List<Structure>();                  // in dieser Runde angelegt – wird bei „Abbrechen“ zurückgenommen
            var addedGoals = new List<OptimizationObjective>();
            var todo = result.Items.Where(x => x.WillCreate).ToList();
            try
            {
                for (int i = 0; i < todo.Count; i++)
                {
                    Spot s = todo[i];
                    if (!progress((i + 1) + " von " + todo.Count + ": " + s.Id + " – Isodose " + Ui.N(s.ThresholdGy, 1) + " Gy wird berechnet …"))
                    {
                        result.Cancelled = true;
                        break;
                    }
                    Structure created = null;
                    try
                    {
                        created = set.AddStructure("CONTROL", s.Id);
                        FillSpot(set, plan, s, target, created, o.ColdEdgeMm, temps);
                        if (created.IsEmpty || created.Volume < o.MinCm3)
                        {
                            set.RemoveStructure(created);
                            Set(s, Light.Info, (s.Kind == SpotKind.Cold && o.ColdEdgeMm > 0
                                ? "Loch nach Abzug von " + Ui.N(o.ColdEdgeMm, 1) + " mm Rand leer bzw. unter " + Ui.N(o.MinCm3, 1) + " cm³ – nicht angelegt"
                                : "kleiner als " + Ui.N(o.MinCm3, 1) + " cm³ – nicht angelegt") + " · " + s.Diagnosis);
                            continue;
                        }
                        Set(s, Light.Ok, "angelegt, " + Ui.N(created.Volume, 1) + " cm³ · " + s.Diagnosis);
                        s.VolumeCm3 = created.Volume;
                        s.Mesh = CopyMesh(created);   // nur zur Anzeige
                        made.Add(created);

                    }
                    catch (Exception exception)
                    {
                        if (created != null) set.RemoveStructure(created);
                        Set(s, Light.Fail, "nicht angelegt: " + exception.Message);
                        continue;
                    }
                    if (!o.AddObjectives) continue;
                    try
                    {
                        addedGoals.Add(AddObjective(plan, created, s, o));
                        s.Status += " · Ziel ergänzt";
                    }
                    catch (Exception exception)
                    {
                        Set(s, Light.Warn, s.Status + " · Ziel nicht ergänzt: " + exception.Message);
                    }
                }
            }
            finally
            {
                // Hilfsstrukturen wieder entfernen – sie waren nur zum Rechnen da.
                foreach (Structure temp in temps.Values) set.RemoveStructure(temp);
            }
            if (result.Cancelled)
            {
                // Abgebrochen: alles aus dieser Runde zurücknehmen, samt Zielen – der Plan sieht aus wie vorher.
                foreach (OptimizationObjective goal in addedGoals) plan.OptimizationSetup.RemoveObjective(goal);
                foreach (Structure structure in made) set.RemoveStructure(structure);
                foreach (Spot s in result.Items) { s.Mesh = null; s.VolumeCm3 = double.NaN; }
                foreach (Spot s in result.Items.Where(x => x.WillCreate)) Set(s, Light.Info, "abgebrochen – nichts angelegt");
            }
            return result;
        }

        /// <summary>
        /// Isodose → Struktur → Mengenoperation. Die Isodosen-Struktur „zIso…" ist nur eine Hilfe und wird in Apply gelöscht.
        /// Bleibt die Isodose leer (nichts über der Schwelle), ist beim Loch das ganze Target ein Loch, beim Hotspot nichts.
        /// </summary>
        private static void FillSpot(StructureSet set, PlanSetup plan, Spot s, Structure target, Structure spot, double coldEdgeMm,
            Dictionary<string, Structure> temps)
        {
            Structure iso = set.AddStructure("CONTROL", FreeId(set, "zIso"));
            temps["iso:" + iso.Id] = iso;
            ConvertIsodose(plan, iso, s.ThresholdGy);   // alles, was mindestens diese Dosis erhält
            s.Diagnosis = "Isodose ≥ " + Ui.N(s.ThresholdGy, 1) + " Gy: " + (iso.IsEmpty ? "leer" : Ui.N(iso.Volume, 1) + " cm³");

            // Auflösung richtet sich nach dem Target. Die Isodose ist nur eine Hilfe und wird direkt umgewandelt – keine Kopie
            // großer Strukturen (das war bei großen Targets langsam). Body wird gar nicht gebraucht.
            bool high = target.IsHighResolution;
            if (high && !iso.IsHighResolution && iso.CanConvertToHighResolution()) iso.ConvertToHighResolution();
            high = high || iso.IsHighResolution;
            Func<Structure, SegmentVolume> seg = delegate(Structure x) { return Segment(set, x, high, temps); };

            if (high && spot.CanConvertToHighResolution()) spot.ConvertToHighResolution();
            if (s.Kind == SpotKind.Cold)
            {
                // Loch erst ab coldEdgeMm innerhalb des Target-Rands: am Rand darf die Dosis abfallen (wie in Stufe 6).
                SegmentVolume inner = coldEdgeMm > 0 ? seg(target).Margin(-coldEdgeMm) : seg(target);
                spot.SegmentVolume = iso.IsEmpty ? inner : inner.Sub(seg(iso));
            }
            else if (!iso.IsEmpty && s.Kind == SpotKind.Hot)
                spot.SegmentVolume = seg(target).And(seg(iso));
            else if (!iso.IsEmpty)
                spot.SegmentVolume = seg(iso).Sub(seg(target));   // Hotspot außerhalb: Isodose ohne Target (Dosis gibt es nur im Körper)
        }

        /// <summary>
        /// Isodose → Struktur. Wie im Plug-in ContourDoseHoles in Prozent der Verschreibung (robust gegenüber Gy/cGy);
        /// ohne Verschreibung absolut.
        /// </summary>
        private static void ConvertIsodose(PlanSetup plan, Structure iso, double thresholdGy)
        {
            bool prescribed = plan.TotalDose.Dose > 0 && plan.TotalDose.Unit != DoseValue.DoseUnit.Percent;
            if (!prescribed)
            {
                plan.DoseValuePresentation = DoseValuePresentation.Absolute;
                iso.ConvertDoseLevelToStructure(plan.Dose, Dose(plan, thresholdGy));
                return;
            }
            plan.DoseValuePresentation = DoseValuePresentation.Relative;
            try
            {
                iso.ConvertDoseLevelToStructure(plan.Dose, new DoseValue(100.0 * thresholdGy / Gy(plan.TotalDose), DoseValue.DoseUnit.Percent));
            }
            finally
            {
                plan.DoseValuePresentation = DoseValuePresentation.Absolute;
            }
        }

        /// <summary>Loch: wieder das volle Level verlangen. Hotspot: knapp unter die Schwelle drücken.</summary>
        internal static OptimizationObjective AddObjective(PlanSetup plan, Structure spot, Spot s, SpotOptions o)
        {
            bool cold = s.Kind == SpotKind.Cold;
            return plan.OptimizationSetup.AddPointObjective(spot,
                cold ? OptimizationObjectiveOperator.Lower : OptimizationObjectiveOperator.Upper,
                Dose(plan, cold ? o.LevelGy : s.ThresholdGy * Pull), cold ? 100.0 : 0.0, o.Priority);
        }

        /// <summary>Segment in der gewünschten Auflösung; bei Bedarf über eine hochauflösende Hilfskopie „zTmp…" (wie Stufe 3).</summary>
        private static SegmentVolume Segment(StructureSet set, Structure structure, bool high, Dictionary<string, Structure> temps)
        {
            if (!high || structure.IsHighResolution) return structure.SegmentVolume;
            Structure temp;
            if (!temps.TryGetValue(structure.Id, out temp))
            {
                temp = set.AddStructure("CONTROL", FreeId(set, "zTmp"));
                temps[structure.Id] = temp;   // vor der Umwandlung merken, damit sie sicher wieder entfernt wird
                temp.SegmentVolume = structure.SegmentVolume;
                if (!temp.CanConvertToHighResolution())
                    throw new InvalidOperationException(structure.Id + " lässt sich nicht hochauflösend umwandeln");
                temp.ConvertToHighResolution();
            }
            return temp.SegmentVolume;
        }

        // ---- 3D-Ansicht: nur lesen ---------------------------------------------------------------

        /// <summary>
        /// Kopie des Dreiecksnetzes einer Struktur (Structure.MeshGeometry, in mm, Patientenkoordinaten).
        /// Die Kopie ist eingefroren und hängt nicht mehr an ESAPI – die 3D-Ansicht braucht nur Punkte und Dreiecke.
        /// </summary>
        public static M3.MeshGeometry3D CopyMesh(Structure structure)
        {
            if (structure == null || structure.IsEmpty) return null;
            M3.MeshGeometry3D source = structure.MeshGeometry;
            if (source == null || source.Positions.Count == 0) return null;
            var copy = new M3.MeshGeometry3D
            {
                Positions = new M3.Point3DCollection(source.Positions),
                TriangleIndices = new Med.Int32Collection(source.TriangleIndices)
            };
            if (source.Normals != null && source.Normals.Count == source.Positions.Count) copy.Normals = new M3.Vector3DCollection(source.Normals);
            copy.Freeze();
            return copy;
        }

        /// <summary>Das Target für die 3D-Ansicht: hellblau und durchsichtig.</summary>
        public static SceneItem TargetItem(StructureSet set, string targetId)
        {
            Structure target = Find(set, targetId);
            return new SceneItem
            {
                Name = targetId, VolumeCm3 = target == null ? double.NaN : target.Volume,
                Color = SpotScene.TargetColor, Opacity = SpotScene.TargetOpacity, Mesh = CopyMesh(target)
            };
        }

        // ---- Hilfen -----------------------------------------------------------------------------

        /// <summary>Absolute Dosis in der Einheit des Plans (Gy oder cGy) – ESAPI erwartet passende Einheiten.</summary>
        public static DoseValue Dose(PlanSetup plan, double gy)
        {
            return plan.TotalDose.Unit == DoseValue.DoseUnit.cGy
                ? new DoseValue(gy * 100.0, DoseValue.DoseUnit.cGy)
                : new DoseValue(gy, DoseValue.DoseUnit.Gy);
        }

        public static double Gy(DoseValue dose)
        {
            if (dose.Unit == DoseValue.DoseUnit.Gy) return dose.Dose;
            if (dose.Unit == DoseValue.DoseUnit.cGy) return dose.Dose / 100.0;
            throw new InvalidOperationException("Erwartet war eine absolute Dosis, bekommen: " + dose.UnitAsString);
        }

        public static Structure Find(StructureSet set, string id)
        {
            return set.Structures.FirstOrDefault(s => s.Id == id && !s.IsEmpty);
        }

        public static Structure Body(StructureSet set)
        {
            string[] names = { "BODY", "EXTERNAL", "AUSSENKONTUR", "AUßENKONTUR", "KÖRPER", "KOERPER", "HAUT" };
            return set.Structures.FirstOrDefault(s => !s.IsEmpty && (s.DicomType == "EXTERNAL" || names.Contains(s.Id.ToUpperInvariant())));
        }

        private static string FreeId(StructureSet set, string stem)
        {
            int n = 0;
            while (set.Structures.Any(s => string.Equals(s.Id, stem + n, StringComparison.OrdinalIgnoreCase))) n++;
            return stem + n;
        }

        private static Spot New(SpotKind kind, string id, double thresholdGy, string recipe, string objective)
        {
            return new Spot { Kind = kind, Id = id, ThresholdGy = thresholdGy, Recipe = recipe, Objective = objective };
        }

        private static void Set(Spot s, Light light, string status)
        {
            s.Light = light;
            s.Status = status;
        }

        private static string MakeId(string name) { return name.Length + Prefix.Length <= MaximumIdLength ? Prefix + name : (Prefix + name).Substring(0, MaximumIdLength); }
    }

    /// <summary>Fenster quer in drei Karten: Eingabe neben der 3D-Ansicht -> Vorschau (aus dem DVH) -> Ergebnis.</summary>
    internal sealed class HotColdSpotsView
    {
        public readonly SummitWindow Window;
        public int SceneTriangles;   // für den Selbsttest: wie viele Dreiecke die 3D-Ansicht gerade zeigt
        private readonly Func<SpotOptions, List<Spot>> preview;
        private readonly Func<SpotOptions, Func<string, bool>, SpotResult> apply;
        private bool running, cancelRequested;
        private readonly Func<string, double> levelFor;
        private readonly Func<string, SceneItem> targetItem;
        private readonly SpotScene scene = new SpotScene(430);
        private readonly System.Windows.Controls.ComboBox target;
        private readonly System.Windows.Controls.TextBox level = Ui.Input("", 60);
        private readonly System.Windows.Controls.TextBox cold = Ui.Input("98.5", 60);
        private readonly System.Windows.Controls.TextBox edge = Ui.Input("2", 60);
        private readonly System.Windows.Controls.TextBox hot = Ui.Input("105", 60);
        private readonly System.Windows.Controls.CheckBox outside = Ui.Check("Hotspots auch außerhalb des Targets suchen", true);
        private readonly System.Windows.Controls.TextBox outsidePercent = Ui.Input("102", 60);
        private readonly System.Windows.Controls.TextBox minimum = Ui.Input("0.1", 60);
        private readonly System.Windows.Controls.CheckBox objectives = Ui.Check("Optimierungsziele im geöffneten Plan ergänzen (ändert den Plan)", false);
        private readonly System.Windows.Controls.TextBox priority = Ui.Input("150", 60);
        private readonly System.Windows.Controls.Border previewHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border resultHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Button applyButton;

        public HotColdSpotsView(string title, List<string> targets, Func<string, double> levelFor, Func<string, SceneItem> targetItem,
            Func<SpotOptions, List<Spot>> preview, Func<SpotOptions, Func<string, bool>, SpotResult> apply)
        {
            this.preview = preview;
            this.apply = apply;
            this.levelFor = levelFor;
            this.targetItem = targetItem;
            Window = new SummitWindow("Löcher & Hotspots", title, 1060, 860);   // quer: Eingabe links, 3D rechts

            target = Ui.Combo(targets, targets.FirstOrDefault());
            target.SelectionChanged += delegate { FillLevel(); RefreshPreview(); ShowTargetOnly(); };
            var input = Ui.Stack(
                Ui.Field("Target", target),
                Ui.Field("Dosislevel des Targets (Gy)", level),
                Ui.Field("Loch: Dosis unter … % des Levels (höher = mehr Loch)", cold),
                Ui.Field("Loch: Abstand zum Target-Rand (mm)", edge),
                Ui.Field("Hotspot im Target: über … % des Levels", hot),
                outside,
                Ui.Field("Hotspot außerhalb: über … % des Levels", outsidePercent),
                Ui.Field("Kleinstteile weglassen unter (cm³)", minimum),
                objectives,
                Ui.Field("Priorität der Ziele", priority),
                Ui.Hint("Beispielwerte. Loch = Teil des Targets, der weniger als die Schwelle bekommt; Hotspot = mehr als die Schwelle. Nach dem Anlegen in Eclipse eine weitere Optimierungsrunde rechnen."));
            var reset = Ui.FlatButton("Werte zurücksetzen", false);
            reset.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            reset.Margin = new System.Windows.Thickness(0, 8, 0, 0);
            reset.Click += delegate { ResetInputs(); };
            input.Children.Add(reset);
            if (targets.Count == 0)
                input.Children.Insert(0, Ui.Notice(Light.Fail,
                    "Kein Zielvolumen gefunden. Erwartet wird eine konturierte Struktur vom Typ PTV, CTV oder GTV (oder mit so beginnendem Namen)."));

            // Eingabe und 3D-Ansicht nebeneinander, damit das Fenster nicht zu lang wird.
            var side = new Wpf.Grid();
            side.ColumnDefinitions.Add(new Wpf.ColumnDefinition { Width = new System.Windows.GridLength(400) });
            side.ColumnDefinitions.Add(new Wpf.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            scene.Element.Margin = new System.Windows.Thickness(16, 0, 0, 0);
            Wpf.Grid.SetColumn(scene.Element, 1);
            side.Children.Add(input);
            side.Children.Add(scene.Element);

            Window.AddCard("1 · Eingabe  ·  3D-Ansicht: Target durchsichtig, Löcher grün, Hotspots magenta", side);
            Window.AddCard("2 · Vorschau – aus dem DVH, schreibt nichts", previewHolder);
            Window.AddCard("3 · Ergebnis", resultHolder);
            resultHolder.Child = Ui.Notice(Light.Info, "Noch nichts angelegt.");

            Window.AddButton("Vorschau aktualisieren", false, RefreshPreview);
            applyButton = Window.AddButton("Löcher & Hotspots anlegen", true, Apply);
            applyButton.IsEnabled = targets.Count > 0;
            Window.AddButton("Schließen", false, Window.Close);
            FillLevel();
            RefreshPreview();
            ShowTargetOnly();
        }

        /// <summary>Vorschau schreibt nichts – Löcher und Hotspots gibt es als Netz erst nach „anlegen“.</summary>
        private void ShowTargetOnly()
        {
            string id = target.SelectedItem as string;
            if (id == null) return;
            ShowScene(new List<SceneItem> { targetItem(id) },
                "Vorschau: nur das Target. Löcher (grün) und Hotspots (magenta) erscheinen nach „anlegen“ – die Vorschau schreibt nichts.");
            Window.SetStatus(StatusPreview);
        }

        private void ShowScene(List<SceneItem> items, string note)
        {
            try
            {
                Window.SetStatus("Baue 3D-Ansicht …");   // große Netze brauchen einen Moment
                SceneTriangles = scene.Show(items, note + "  ·  Linke Maustaste: drehen · Mausrad: zoomen · Blick von vorn, oben kranial.");
            }
            catch (Exception exception)
            {
                SceneTriangles = 0;
                scene.Show(new List<SceneItem>(), "3D-Ansicht nicht möglich: " + exception.Message);
            }
        }

        private void FillLevel()
        {
            string id = target.SelectedItem as string;
            if (id != null) level.Text = levelFor(id).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        private SpotOptions ReadOptions()
        {
            var options = new SpotOptions();
            options.TargetId = target.SelectedItem as string ?? string.Empty;
            options.LevelGy = Ui.Number(level, 0);
            options.ColdPercent = Ui.Number(cold, 98.5);
            options.ColdEdgeMm = Math.Max(0, Ui.Number(edge, 2));
            options.HotPercent = Ui.Number(hot, 105);
            options.HotOutside = outside.IsChecked == true;
            options.HotOutsidePercent = Ui.Number(outsidePercent, 102);
            options.MinCm3 = Ui.Number(minimum, 0.1);
            options.AddObjectives = objectives.IsChecked == true;
            options.Priority = Ui.Number(priority, 150);
            return options;
        }

        public void RefreshPreview()
        {
            try
            {
                previewHolder.Child = Table(preview(ReadOptions()));
                Window.SetStatus(StatusPreview);
            }
            catch (Exception exception)
            {
                previewHolder.Child = Ui.Notice(Light.Fail, "Vorschau nicht möglich: " + exception.Message);
            }
        }

        /// <summary>
        /// Hauptknopf: legt an – und wird währenddessen zu „Abbrechen“. Abbrechen greift nach der gerade laufenden
        /// Struktur (ein ESAPI-Aufruf lässt sich nicht mittendrin stoppen) und nimmt die ganze Runde zurück.
        /// </summary>
        public void Apply()
        {
            if (running)
            {
                cancelRequested = true;
                applyButton.Content = "Breche ab …";
                applyButton.IsEnabled = false;
                return;
            }
            running = true;
            cancelRequested = false;
            applyButton.Content = "Abbrechen";
            SpotResult result = null;
            try
            {
                Window.SetStatus("Lege Löcher und Hotspots an …");
                SpotOptions options = ReadOptions();
                previewHolder.Child = Table(preview(options));   // Vorschau mit genau den Werten, die jetzt angelegt werden
                result = apply(options, delegate(string step)
                {
                    Window.SetStatus(step + "   (Abbrechen möglich)");   // SetStatus pumpt – so kommt ein Klick auf „Abbrechen“ an
                    return !cancelRequested;
                });
                bool failed = result.Items.Any(x => x.Light == Light.Fail);
                resultHolder.Child = Ui.Stack(
                    result.Cancelled ? Ui.Notice(Light.Warn, "Abgebrochen – diese Runde wurde zurückgenommen, der Plan ist wie vorher.")
                    : failed ? Ui.Notice(Light.Fail, "Mindestens eine Struktur wurde nicht angelegt – den Grund zeigt die Tabelle. In: " + result.Where)
                    : Ui.Notice(Light.Info, "Angelegt in: " + result.Where),
                    Table(result.Items));
                var items = new List<SceneItem> { targetItem(target.SelectedItem as string ?? string.Empty) };
                foreach (Spot s in result.Items)   // auch nicht Angelegtes in die Legende, mit Grund
                    items.Add(new SceneItem
                    {
                        Name = s.Id, VolumeCm3 = s.VolumeCm3, Mesh = s.Mesh,
                        Color = s.Kind == SpotKind.Cold ? SpotScene.HoleColor : SpotScene.HotColor,
                        Note = s.Mesh == null ? (s.Light == Light.Fail ? "Fehler – Grund in der Tabelle"
                            : s.Kind == SpotKind.Cold && s.Status.StartsWith("Loch nach") ? "nicht angelegt: nach Randabzug leer" : "nicht angelegt") : null
                    });
                ShowScene(items, items.Skip(1).Any(i => i.Mesh != null) ? "Angelegte Löcher und Hotspots im Target." : "Nichts angelegt – nur das Target.");
                Window.SetStatus(result.Cancelled ? StatusCancelled : StatusDone);
            }
            catch (Exception exception)
            {
                resultHolder.Child = Ui.Notice(Light.Fail, "Abgebrochen: " + exception.Message + "  Bitte ohne Speichern schließen.");
                Window.SetStatus("Fehler – nichts speichern.");
            }
            running = false;
            applyButton.Content = "Löcher & Hotspots anlegen";
            applyButton.IsEnabled = result != null && result.Cancelled;
        }

        /// <summary>Eingaben zurück auf die Beispielwerte; ändert am Plan nichts.</summary>
        public void ResetInputs()
        {
            cold.Text = "98.5";
            edge.Text = "2";
            hot.Text = "105";
            outside.IsChecked = true;
            outsidePercent.Text = "102";
            minimum.Text = "0.1";
            objectives.IsChecked = false;
            priority.Text = "150";
            FillLevel();
            RefreshPreview();
            ShowTargetOnly();
        }

        public static readonly string[] TableHeaders = { "Struktur", "Befund", "Rezept", "Ziel (falls ergänzt)" };
        public const string StatusPreview = "Stufe 3b von 7  ·  schreibend  ·  Vorschau liest nur (DVH)";
        public const string StatusDone = "Fertig. In Eclipse weiter optimieren oder ohne Speichern schließen – Speichern entscheidest du.";
        public const string StatusCancelled = "Abgebrochen. Vorschau prüfen oder schließen.";

        private static System.Windows.UIElement Table(List<Spot> items)
        {
            return Ui.Table(TableHeaders, Rows(items), Lights(items));
        }

        private static List<string[]> Rows(List<Spot> items) { return items.Select(s => new[] { s.Id, s.Status, s.Recipe, s.Objective }).ToList(); }

        private static List<Light> Lights(List<Spot> items) { return items.Select(s => s.Light).ToList(); }

        /// <summary>Fensterinhalt (Eingabe, Vorschau, Ergebnis) als JSON – daraus baut die Präsentation editierbare Objekte.</summary>
        public static string ToJson(string title, SpotOptions options, List<Spot> preview, SpotResult result)
        {
            var input = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Target", options.TargetId),
                new KeyValuePair<string, string>("Dosislevel des Targets (Gy)", Ui.N(options.LevelGy, 1)),
                new KeyValuePair<string, string>("Loch: unter … % des Levels", Ui.N(options.ColdPercent, 1)),
                new KeyValuePair<string, string>("Loch: Abstand zum Target-Rand (mm)", Ui.N(options.ColdEdgeMm, 1)),
                new KeyValuePair<string, string>("Hotspot im Target: über … % des Levels", Ui.N(options.HotPercent, 1)),
                new KeyValuePair<string, string>("Hotspot außerhalb: über … % des Levels", options.HotOutside ? Ui.N(options.HotOutsidePercent, 1) : "nicht gesucht"),
                new KeyValuePair<string, string>("Kleinstteile weglassen unter (cm³)", Ui.N(options.MinCm3, 1)),
                new KeyValuePair<string, string>("Optimierungsziele ergänzen", options.AddObjectives ? "ja, Priorität " + Ui.N(options.Priority, 0) : "nein")
            };
            bool done = result != null && result.Items.Count > 0;
            return Json.View("03b_HotColdSpots", "Löcher & Hotspots", title, new[]
                {
                    Json.ValuesCard("1 · Eingabe", input),
                    Json.TableCard("2 · Vorschau – aus dem DVH, schreibt nichts", TableHeaders, Rows(preview), Lights(preview), null),
                    done
                        ? Json.TableCard("3 · Ergebnis", TableHeaders, Rows(result.Items), Lights(result.Items),
                            Json.Notice(Light.Info, "Angelegt in: " + result.Where))
                        : Json.NoticeCard("3 · Ergebnis", Light.Info, "Noch nichts angelegt.")
                }, done ? StatusDone : StatusPreview, "Vorschau aktualisieren", "Löcher & Hotspots anlegen", "Schließen");
        }
    }

    /// <summary>
    /// Netze als JSON für die Präsentation: ausgedünnt (Vertex-Clustering auf einem Gitter), in mm um den
    /// Target-Mittelpunkt zentriert, auf 0,1 mm gerundet. Enthält nur Strukturnamen und Volumen, keine Kennungen.
    /// </summary>
    internal static class MeshExport
    {
        private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;

        public static string ToJson(string run, string planId, string targetId, SceneItem target, List<KeyValuePair<string, SceneItem>> spots,
            int targetBudget, int spotBudget, out int triangles)
        {
            M3.Rect3D box = target.Mesh != null ? target.Mesh.Bounds : M3.Rect3D.Empty;
            var c = box.IsEmpty ? new M3.Point3D(0, 0, 0) : new M3.Point3D(box.X + box.SizeX / 2, box.Y + box.SizeY / 2, box.Z + box.SizeZ / 2);
            int spotTriangles = Math.Max(1, spots.Where(s => s.Value.Mesh != null).Sum(s => s.Value.Mesh.TriangleIndices.Count / 3));
            var parts = new List<string>();
            triangles = 0;
            int count;
            parts.Add(Part("target", target, targetBudget, c, out count));
            triangles += count;
            foreach (KeyValuePair<string, SceneItem> spot in spots)
            {
                if (spot.Value.Mesh == null) continue;
                int share = Math.Max(200, spotBudget * (spot.Value.Mesh.TriangleIndices.Count / 3) / spotTriangles);
                parts.Add(Part(spot.Key, spot.Value, share, c, out count));
                triangles += count;
            }
            return "{\"source\":" + Json.Obj("run", Json.Str(run), "date", Json.Str(DateTime.Now.ToString("dd.MM.yyyy", Invariant)),
                    "plan", Json.Str(planId), "target", Json.Str(targetId))
                + ",\"axes\":" + Json.Str("DICOM-Patientenkoordinaten in mm, um den Target-Mittelpunkt zentriert: x = rechts → links (+ links), y = anterior → posterior (+ posterior), z = kaudal → kranial (+ kranial)")
                + ",\"triangles\":" + triangles.ToString(Invariant)
                + ",\"structures\":[" + string.Join(",", parts) + "]}";
        }

        private static string Part(string kind, SceneItem item, int budget, M3.Point3D c, out int count)
        {
            List<M3.Point3D> points;
            List<int> indices;
            Thin(item.Mesh, budget, out points, out indices);
            count = indices.Count / 3;
            var sb = new System.Text.StringBuilder();
            sb.Append("{\"name\":").Append(Json.Str(item.Name)).Append(",\"kind\":").Append(Json.Str(kind))
              .Append(",\"color\":").Append(Json.Str("#" + item.Color.R.ToString("X2") + item.Color.G.ToString("X2") + item.Color.B.ToString("X2")))
              .Append(",\"opacity\":").Append(item.Opacity.ToString("0.##", Invariant))
              .Append(",\"volume_cm3\":").Append(double.IsNaN(item.VolumeCm3) ? "null" : item.VolumeCm3.ToString("0.0", Invariant))
              .Append(",\"positions\":[");
            for (int i = 0; i < points.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append((points[i].X - c.X).ToString("0.0", Invariant)).Append(',')
                  .Append((points[i].Y - c.Y).ToString("0.0", Invariant)).Append(',')
                  .Append((points[i].Z - c.Z).ToString("0.0", Invariant));
            }
            sb.Append("],\"triangles\":[").Append(string.Join(",", indices.Select(n => n.ToString(Invariant)))).Append("]}");
            return sb.ToString();
        }

        /// <summary>Dünnt ein Netz aus: Punkte, die in dieselbe Gitterzelle fallen, werden zu ihrem Mittel zusammengefasst.</summary>
        private static void Thin(M3.MeshGeometry3D mesh, int budget, out List<M3.Point3D> points, out List<int> indices)
        {
            points = new List<M3.Point3D>();
            indices = new List<int>();
            if (mesh == null) return;
            if (mesh.TriangleIndices.Count / 3 <= budget)
            {
                points.AddRange(mesh.Positions);
                indices.AddRange(mesh.TriangleIndices);
                return;
            }
            M3.Rect3D box = mesh.Bounds;
            double size = Math.Max(box.SizeX, Math.Max(box.SizeY, box.SizeZ));
            for (int cells = 96; cells >= 4; cells = (int)(cells * 0.85))
            {
                double step = size / cells;
                var slot = new Dictionary<long, int>();
                var sums = new List<M3.Vector3D>();
                var counts = new List<int>();
                var map = new int[mesh.Positions.Count];
                for (int i = 0; i < mesh.Positions.Count; i++)
                {
                    M3.Point3D p = mesh.Positions[i];
                    long key = ((long)((p.X - box.X) / step) * 1000003L + (long)((p.Y - box.Y) / step)) * 1000003L + (long)((p.Z - box.Z) / step);
                    int index;
                    if (!slot.TryGetValue(key, out index))
                    {
                        index = sums.Count;
                        slot[key] = index;
                        sums.Add(new M3.Vector3D());
                        counts.Add(0);
                    }
                    sums[index] += new M3.Vector3D(p.X, p.Y, p.Z);
                    counts[index]++;
                    map[i] = index;
                }
                var seen = new HashSet<string>();
                var kept = new List<int>();
                for (int t = 0; t + 2 < mesh.TriangleIndices.Count; t += 3)
                {
                    int a = map[mesh.TriangleIndices[t]], b = map[mesh.TriangleIndices[t + 1]], d = map[mesh.TriangleIndices[t + 2]];
                    if (a == b || b == d || a == d) continue;   // zu einem Punkt oder einer Linie geschrumpft
                    int[] sorted = { a, b, d };
                    Array.Sort(sorted);
                    if (!seen.Add(sorted[0] + "," + sorted[1] + "," + sorted[2])) continue;
                    kept.Add(a); kept.Add(b); kept.Add(d);
                }
                if (kept.Count / 3 > budget && cells > 4) continue;
                points = sums.Select((v, i) => new M3.Point3D(v.X / counts[i], v.Y / counts[i], v.Z / counts[i])).ToList();
                indices = kept;
                return;
            }
        }
    }

    /// <summary>Ein Eintrag der 3D-Ansicht: Name, Volumen, Farbe, Deckkraft und das Dreiecksnetz (mm).</summary>
    internal sealed class SceneItem
    {
        public string Name = string.Empty;
        public double VolumeCm3 = double.NaN;
        public Med.Color Color;
        public double Opacity = 1.0;
        public M3.MeshGeometry3D Mesh;
        public string Note;   // Hinweis in der Legende, wenn kein Netz da ist (z. B. „nicht angelegt“)
    }

    /// <summary>
    /// 3D-Ansicht nur zur Anzeige, ohne ESAPI: bekommt fertige Dreiecksnetze. Target durchsichtig, Löcher kräftig grün,
    /// Hotspots kräftig magenta. Linke Maustaste ziehen = drehen, Mausrad = zoomen, „Ansicht zurücksetzen“.
    /// Kamera von vorn (anterior), oben ist kranial – passend zu den DICOM-Patientenkoordinaten (x, y, z in mm).
    /// </summary>
    internal sealed class SpotScene
    {
        public static readonly Med.Color TargetColor = Med.Color.FromRgb(160, 200, 245);   // hellblau
        public static readonly Med.Color HoleColor = Med.Color.FromRgb(0, 200, 70);        // kräftig grün
        public static readonly Med.Color HotColor = Med.Color.FromRgb(230, 0, 200);        // kräftig magenta
        public const double TargetOpacity = 0.16;   // deutlich durchsichtig: innen liegende Löcher und Hotspots bleiben sichtbar
        private const double StartYaw = 25, StartPitch = 15;

        public readonly Wpf.StackPanel Element = new Wpf.StackPanel();
        private readonly M3.PerspectiveCamera camera = new M3.PerspectiveCamera
        {
            FieldOfView = 40, LookDirection = new M3.Vector3D(0, 1, 0), UpDirection = new M3.Vector3D(0, 0, 1)
        };
        private readonly M3.AxisAngleRotation3D yaw = new M3.AxisAngleRotation3D(new M3.Vector3D(0, 0, 1), StartYaw);
        private readonly M3.AxisAngleRotation3D pitch = new M3.AxisAngleRotation3D(new M3.Vector3D(1, 0, 0), StartPitch);
        private readonly M3.TranslateTransform3D center = new M3.TranslateTransform3D();
        private readonly M3.ModelVisual3D models = new M3.ModelVisual3D();
        private readonly Wpf.WrapPanel legend = new Wpf.WrapPanel { Margin = new System.Windows.Thickness(0, 6, 0, 0) };
        private readonly Wpf.TextBlock note = Ui.Hint(string.Empty);
        private readonly Wpf.Border stage;
        private double distance = 300, startDistance = 300;
        private System.Windows.Point last;
        private bool dragging;

        public SpotScene(double height)
        {
            var viewport = new Wpf.Viewport3D { Camera = camera };
            var lights = new M3.Model3DGroup();   // Licht dreht nicht mit – so bleibt die Szene von vorn beleuchtet
            lights.Children.Add(new M3.AmbientLight(Med.Color.FromRgb(100, 100, 100)));
            lights.Children.Add(new M3.DirectionalLight(Med.Colors.White, new M3.Vector3D(-0.4, 1, -0.6)));
            lights.Children.Add(new M3.DirectionalLight(Med.Color.FromRgb(110, 110, 110), new M3.Vector3D(0.5, -0.3, 0.8)));
            viewport.Children.Add(new M3.ModelVisual3D { Content = lights });
            var turn = new M3.Transform3DGroup();
            turn.Children.Add(center);                          // erst ins Zentrum des Targets schieben,
            turn.Children.Add(new M3.RotateTransform3D(yaw));   // dann um die Längsachse drehen,
            turn.Children.Add(new M3.RotateTransform3D(pitch)); // dann kippen
            models.Transform = turn;
            viewport.Children.Add(models);

            // Die Fläche hinter der Szene fängt die Maus (Viewport3D allein reagiert nur auf getroffene Dreiecke).
            stage = new Wpf.Border
            {
                Height = height, Background = new Med.SolidColorBrush(Med.Color.FromRgb(22, 32, 50)),
                CornerRadius = new System.Windows.CornerRadius(4), ClipToBounds = true, Child = viewport,
                Cursor = System.Windows.Input.Cursors.SizeAll
            };
            stage.MouseLeftButtonDown += delegate(object sender, System.Windows.Input.MouseButtonEventArgs e)
            {
                dragging = true;
                last = e.GetPosition(stage);
                stage.CaptureMouse();
            };
            stage.MouseLeftButtonUp += delegate { dragging = false; stage.ReleaseMouseCapture(); };
            stage.MouseMove += delegate(object sender, System.Windows.Input.MouseEventArgs e)
            {
                if (!dragging) return;
                System.Windows.Point now = e.GetPosition(stage);
                yaw.Angle += (now.X - last.X) * 0.5;
                pitch.Angle = Math.Max(-89, Math.Min(89, pitch.Angle + (now.Y - last.Y) * 0.5));
                last = now;
            };
            stage.MouseWheel += delegate(object sender, System.Windows.Input.MouseWheelEventArgs e)
            {
                distance *= e.Delta > 0 ? 0.88 : 1.14;
                PlaceCamera();
                e.Handled = true;   // sonst scrollt das Fenster mit
            };

            var reset = new Wpf.Button
            {
                Content = "Ansicht zurücksetzen", Padding = new System.Windows.Thickness(10, 3, 10, 3),
                Margin = new System.Windows.Thickness(12, 6, 0, 0), Background = Med.Brushes.White, VerticalAlignment = System.Windows.VerticalAlignment.Top
            };
            reset.Click += delegate { Reset(); };
            var bar = new Wpf.DockPanel();
            Wpf.DockPanel.SetDock(reset, Wpf.Dock.Right);
            bar.Children.Add(reset);
            bar.Children.Add(legend);
            Element.Children.Add(stage);
            Element.Children.Add(bar);
            Element.Children.Add(note);
            PlaceCamera();
        }

        /// <summary>Zeigt die Netze; Durchsichtiges zuletzt, damit WPF die Farben richtig mischt. Gibt die Zahl der Dreiecke zurück.</summary>
        public int Show(IList<SceneItem> items, string text)
        {
            var group = new M3.Model3DGroup();
            legend.Children.Clear();
            var shown = items.Where(i => i != null && i.Mesh != null && i.Mesh.Positions.Count > 0).ToList();
            foreach (SceneItem item in shown.OrderByDescending(i => i.Opacity))
            {
                var material = new M3.MaterialGroup();
                material.Children.Add(new M3.DiffuseMaterial(new Med.SolidColorBrush(item.Color) { Opacity = item.Opacity }));
                if (item.Opacity >= 1)   // Löcher und Hotspots leuchten leicht, damit sie auch im Schatten kräftig bleiben
                    material.Children.Add(new M3.EmissiveMaterial(new Med.SolidColorBrush(Med.Color.FromArgb(90, item.Color.R, item.Color.G, item.Color.B))));
                // Durchsichtiges nur mit Vorderseiten: Mit Rückseiten mischt WPF je nach Zeichenreihenfolge zwei Lagen,
                // dann wirkt das Target fast undurchsichtig grau.
                var model = new M3.GeometryModel3D(item.Mesh, material);
                if (item.Opacity >= 1) model.BackMaterial = material;
                group.Children.Add(model);
            }
            foreach (SceneItem item in items.Where(i => i != null)) legend.Children.Add(LegendEntry(item));
            models.Content = group;
            var bounds = M3.Rect3D.Empty;   // alles soll ins Bild, auch ein Hotspot neben dem Target
            foreach (SceneItem item in shown) bounds.Union(item.Mesh.Bounds);
            Frame(bounds);
            note.Text = text;
            return shown.Sum(i => i.Mesh.TriangleIndices.Count / 3);
        }

        /// <summary>Startansicht: Target in der Mitte, ganz im Bild, leicht gedreht und gekippt.</summary>
        public void Reset()
        {
            yaw.Angle = StartYaw;
            pitch.Angle = StartPitch;
            distance = startDistance;
            PlaceCamera();
        }

        private void Frame(M3.Rect3D bounds)
        {
            if (bounds.IsEmpty) return;
            center.OffsetX = -(bounds.X + bounds.SizeX / 2);
            center.OffsetY = -(bounds.Y + bounds.SizeY / 2);
            center.OffsetZ = -(bounds.Z + bounds.SizeZ / 2);
            // FieldOfView gilt in WPF für die Breite; die Ansicht ist breiter als hoch, also über die Höhe rechnen.
            double extent = Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeY * bounds.SizeY + bounds.SizeZ * bounds.SizeZ);
            double aspect = stage.ActualWidth > 0 ? stage.Height / stage.ActualWidth : 0.42;
            double halfView = Math.Tan(camera.FieldOfView / 2 * Math.PI / 180) * Math.Min(1.0, aspect);
            startDistance = extent / 2 / halfView * 0.8 + 10;   // die Raumdiagonale ist großzügig – 0,8 füllt das Bild
            Reset();
        }

        private void PlaceCamera() { camera.Position = new M3.Point3D(0, -distance, 0); }

        private static System.Windows.UIElement LegendEntry(SceneItem item)
        {
            var swatch = new Wpf.Border
            {
                Width = 14, Height = 14, BorderBrush = Ui.Line, BorderThickness = new System.Windows.Thickness(1),
                Background = new Med.SolidColorBrush(item.Color) { Opacity = Math.Max(item.Opacity, 0.4) },
                Margin = new System.Windows.Thickness(0, 0, 6, 0), VerticalAlignment = System.Windows.VerticalAlignment.Center
            };
            string text = item.Name + "  ·  " + (double.IsNaN(item.VolumeCm3) ? "–" : Ui.N(item.VolumeCm3, 1) + " cm³")
                + (item.Opacity < 1 ? "  ·  durchsichtig" : string.Empty) + (item.Mesh == null ? "  ·  " + (item.Note ?? "kein Netz") : string.Empty);
            var entry = new Wpf.StackPanel { Orientation = Wpf.Orientation.Horizontal, Margin = new System.Windows.Thickness(0, 2, 18, 2) };
            entry.Children.Add(swatch);
            entry.Children.Add(Ui.Text(text, 12, System.Windows.FontWeights.Normal, Ui.Ink));
            return entry;
        }
    }

    /// <summary>
    /// Einstieg ohne Fenster, liest nur: Vorschau aus dem DVH, Fensteraufbau und – falls schon gespeichert –
    /// die angelegten z-Strukturen mit ihren Volumen und Zielen. Vor und nach einer Optimierungsrunde laufen
    /// lassen: Der Vergleich der Vorschau-Volumina ist die Zahl für die Folie.
    /// </summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("03b_HotColdSpots");
            try
            {
                PlanSetup plan = context.PlanSetup;
                string problem = HotColdSpots.Problem(plan);
                if (problem != null)
                {
                    report.Add(Light.Fail, "context", problem);
                }
                else
                {
                    SpotOptions options = Defaults(plan, report);
                    List<Spot> planned = HotColdSpots.Preview(plan, options);
                    foreach (Spot s in planned) report.Add(s.Light, "preview " + s.Id, s.Status);
                    Scan(plan, options, report);

                    var view = new HotColdSpotsView("Selbsttest", HotColdSpots.Targets(plan.StructureSet),
                        delegate(string id) { return HotColdSpots.DefaultLevel(plan, id); },
                        delegate(string id) { return HotColdSpots.TargetItem(plan.StructureSet, id); },
                        delegate(SpotOptions o) { return HotColdSpots.Preview(plan, o); },
                        delegate(SpotOptions o, Func<string, bool> progress) { return new SpotResult(); });
                    report.Add(Light.Ok, "window_layout_height", Math.Round(view.Window.ProbeLayout()));
                    report.Add(view.SceneTriangles > 0 ? Light.Ok : Light.Warn, "scene_target_triangles", view.SceneTriangles);
                    view.Window.Close();

                    SpotResult saved = SavedResult(plan, planned, report);
                    report.SetView(HotColdSpotsView.ToJson("Plan " + plan.Id, options, planned, saved));
                    if (saved != null) AttachMeshes(plan, options, saved, report);
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
            }
            report.Save();
        }

        /// <summary>Netze der gespeicherten Löcher und Hotspots samt Target für eine drehbare Ansicht im Deck (ohne Body, ohne Kennungen).</summary>
        private static void AttachMeshes(PlanSetup plan, SpotOptions options, SpotResult saved, Report report)
        {
            SceneItem target = HotColdSpots.TargetItem(plan.StructureSet, options.TargetId);
            var spots = new List<KeyValuePair<string, SceneItem>>();
            foreach (Spot s in saved.Items)
            {
                Structure structure = HotColdSpots.Find(plan.StructureSet, s.Id);
                if (structure == null) continue;
                spots.Add(new KeyValuePair<string, SceneItem>(s.Kind == SpotKind.Cold ? "cold" : "hot", new SceneItem
                {
                    Name = s.Id, VolumeCm3 = structure.Volume, Mesh = HotColdSpots.CopyMesh(structure),
                    Color = s.Kind == SpotKind.Cold ? SpotScene.HoleColor : SpotScene.HotColor
                }));
            }
            int triangles;
            string json = MeshExport.ToJson("HotColdSpots.SelfTest", plan.Id, options.TargetId, target, spots, 4500, 3000, out triangles);
            report.Attach("mesh.json", json);
            report.Add(triangles <= 8000 ? Light.Ok : Light.Warn, "mesh_export_triangles", triangles);
        }

        /// <summary>Wie hängen die Volumina an der Schwelle? Hilft, passende Beispielwerte für die Demo zu wählen.</summary>
        private static void Scan(PlanSetup plan, SpotOptions options, Report report)
        {
            Structure target = HotColdSpots.Find(plan.StructureSet, options.TargetId);
            if (target == null || options.LevelGy <= 0) return;
            foreach (double percent in new[] { 95.0, 97.0, 98.5, 100.0, 102.0, 105.0, 107.0, 110.0 })
            {
                double above = plan.GetVolumeAtDose(target, HotColdSpots.Dose(plan, options.LevelGy * percent / 100.0), VolumePresentation.AbsoluteCm3);
                report.Add("scan " + percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %",
                    "unter " + Ui.N(Math.Max(0, target.Volume - above), 1) + " cm³ · über " + Ui.N(above, 1) + " cm³");
            }
            report.Add("target_volume_cm3", Math.Round(target.Volume, 1));
        }

        /// <summary>Liest bereits gespeicherte zCold/zHot-Strukturen und zählt ihre Ziele im Plan. null, wenn keine da sind.</summary>
        internal static SpotResult SavedResult(PlanSetup plan, List<Spot> planned, Report report)
        {
            var result = new SpotResult();
            foreach (Spot p in planned)
            {
                Structure s = HotColdSpots.Find(plan.StructureSet, p.Id);
                if (s == null) continue;
                int goals = plan.OptimizationSetup.Objectives.Count(o => o.StructureId == s.Id);
                var item = new Spot { Kind = p.Kind, Id = p.Id, ThresholdGy = p.ThresholdGy, Recipe = p.Recipe, Objective = p.Objective };
                item.Light = Light.Ok;
                item.Status = "gespeichert, " + Ui.N(s.Volume, 1) + " cm³" + (goals > 0 ? " · " + goals + " Ziel(e) im Plan" : string.Empty);
                result.Items.Add(item);
                report.Add("saved " + item.Id, item.Status);
            }
            if (result.Items.Count == 0)
            {
                report.Add(Light.Info, "saved", "keine gespeicherten zCold/zHot-Strukturen");
                return null;
            }
            result.Where = "Struktursatz „" + plan.StructureSet.Id + "“ des Plans " + plan.Id;
            return result;
        }

        internal static SpotOptions Defaults(PlanSetup plan, Report report)
        {
            List<string> targets = HotColdSpots.Targets(plan.StructureSet);
            report.Add(targets.Count > 0 ? Light.Ok : Light.Fail, "target_candidates", targets.Count);
            var options = new SpotOptions();
            options.TargetId = targets.FirstOrDefault() ?? string.Empty;
            options.LevelGy = HotColdSpots.DefaultLevel(plan, options.TargetId);
            report.Add("target", options.TargetId);
            report.Add("level_gy", options.LevelGy);
            report.Add("dose_unit", plan.TotalDose.UnitAsString);
            return options;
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
