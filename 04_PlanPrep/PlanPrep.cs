// ============================================================================================
// 04_PlanPrep – Stufe 4: ein Plan-Gerüst anlegen (Kurs, Plan, Verschreibung, Isozentrum, Felder). SCHREIBT.
//
// Lernziele
//   - Plan-Objekte erzeugen: AddCourse, AddExternalPlanSetup, SetPrescription, AddStaticBeam / AddArcBeam
//   - Nichts Hausspezifisches fest verdrahten: Gerät, Energie, Dosisleistung und Verschreibung
//     kommen vom geöffneten Referenzplan
//   - Ablauf sichtbar machen: Vorab-Prüfung -> Schrittliste -> Kontrolle der angelegten Felder
//
// Bewusst NICHT enthalten: Optimierung und Dosisberechnung (das ist Stufe 6, AutoPlan).
//
// Sicherheit im Demo: Der Referenzplan wird nur gelesen. Alles Neue liegt in einem eigenen Kurs
// "zSummit". Gespeichert wird erst, wenn der Mensch es in Eclipse bzw. im Runner bestätigt.
//
// Start: einen externen Photonenplan öffnen, Tools > Scripts > PlanPrep.cs
// Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge – zuerst diese drei Stellen anschauen:
//   1) PlanPrep.Inspect – die Vorab-Prüfung (liest nur); bei Rot bleibt das Anlegen gesperrt
//   2) PlanPrep.Apply   – die Schritte Kurs -> Plan -> Verschreibung -> Isozentrum -> Felder
//   3) Machine(...)     – Gerät, Energie und Dosisleistung kommen vom Referenzfeld, nichts ist hartkodiert
// Den eingebetteten UI-Kit-Block ganz unten (zwischen den <SummitUi-Embed>-Markern) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Summit;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

[assembly: ESAPIScript(IsWriteable = true)]

namespace VMS.TPS
{
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            PlanSetup reference = context.PlanSetup;
            if (reference == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Plan als Referenz öffnen.", "Plan Prep");
                return;
            }

            var view = new PlanPrepView("Referenz: Plan " + reference.Id, PlanPrep.Inspect(reference),
                delegate(PrepOptions options, Action<int, Light, string> step)
                {
                    return PlanPrep.Apply(context.Patient, reference, options, step);
                });
            view.Window.ShowDialog();
        }
    }

    internal sealed class PrepOptions
    {
        public bool UseArcs;          // false = statische Felder, true = zwei Bögen
        public int StaticFieldCount = 5;
    }

    /// <summary>Was aus dem Referenzplan übernommen wird, plus die Vorab-Prüfung.</summary>
    internal sealed class PrepPreview
    {
        public List<KeyValuePair<string, string>> Reference = new List<KeyValuePair<string, string>>();
        public List<string[]> Checks = new List<string[]>();
        public List<Light> Lights = new List<Light>();
        public bool CanRun = true;

        public void Check(bool ok, string name, string value)
        {
            Check(ok ? Light.Ok : Light.Fail, name, value);
        }

        /// <summary>Nur Fail verhindert das Anlegen; Warn heißt "geht, bitte ansehen".</summary>
        public void Check(Light light, string name, string value)
        {
            Checks.Add(new[] { name, value });
            Lights.Add(light);
            if (light == Light.Fail) CanRun = false;
        }
    }

    internal sealed class PrepResult
    {
        public string Where = string.Empty;
        public List<string[]> Fields = new List<string[]>();
    }

    internal static class PlanPrep
    {
        public const string CourseId = "zSummit";   // eigener Kurs für alles, was das Skript anlegt
        public const string PlanPrefix = "zPrep";
        public const double JawMarginMm = 8.0;
        public static readonly string[] Steps =
        {
            "Kurs „" + CourseId + "“ holen oder anlegen", "Plan auf dem Struktursatz anlegen", "Verschreibung übernehmen",
            "Isozentrum in die Target-Mitte legen", "Felder anlegen", "Ergebnis zurücklesen"
        };

        // ---- Vorab-Prüfung: liest nur -----------------------------------------------------------

        public static PrepPreview Inspect(PlanSetup reference)
        {
            var preview = new PrepPreview();
            Beam beam = ReferenceBeam(reference);
            Structure target = Target(reference);

            preview.Check(reference is ExternalPlanSetup, "Plantyp", reference is ExternalPlanSetup ? "externer Plan" : "kein externer Plan");
            preview.Check(reference.StructureSet != null, "Struktursatz", reference.StructureSet != null ? reference.StructureSet.Id : "fehlt");
            preview.Check(beam != null, "Referenzfeld", beam != null ? beam.Id : "kein Behandlungsfeld");
            if (target == null)
                preview.Check(Light.Fail, "Target", "im Plan nicht gesetzt und keine PTV-Struktur gefunden");
            else if (target.Id == reference.TargetVolumeID)
                preview.Check(Light.Ok, "Target", target.Id + ", " + Ui.N(target.Volume, 1) + " cm³");
            else
                preview.Check(Light.Warn, "Target", "im Plan nicht gesetzt – ersatzweise " + target.Id + ", " + Ui.N(target.Volume, 1) + " cm³");
            preview.Check(HasPrescription(reference), "Verschreibung", HasPrescription(reference)
                ? reference.NumberOfFractions.Value + " × " + reference.DosePerFraction.ValueAsString + " " + reference.DosePerFraction.UnitAsString
                : "Referenzplan hat keine Verschreibung (Fraktionen und Dosis je Fraktion)");

            if (beam != null)
            {
                preview.Reference.Add(Pair("Gerät", beam.TreatmentUnit.Id));
                preview.Reference.Add(Pair("Energie", beam.EnergyModeDisplayName));
                preview.Reference.Add(Pair("Dosisleistung", beam.DoseRate + " MU/min"));
            }
            preview.Reference.Add(Pair("Neuer Kurs / Plan", CourseId + " / " + PlanPrefix + "_n"));
            return preview;
        }

        // ---- Anlegen: schreibt ------------------------------------------------------------------

        /// <param name="step">Meldet den Fortschritt: (Schrittnummer, Ampel, Detail).</param>
        public static PrepResult Apply(Patient patient, PlanSetup reference, PrepOptions options, Action<int, Light, string> step)
        {
            Beam referenceBeam = ReferenceBeam(reference);
            Structure target = Target(reference);
            if (referenceBeam == null || target == null || !HasPrescription(reference))
                throw new InvalidOperationException("Die Vorab-Prüfung ist nicht erfüllt.");

            patient.BeginModifications();   // ab hier darf das Skript ändern

            step(0, Light.Info, null);
            Course course = patient.Courses.FirstOrDefault(c => c.Id == CourseId);
            if (course == null)
            {
                course = patient.AddCourse();
                course.Id = CourseId;
            }
            step(0, Light.Ok, course.Id);

            step(1, Light.Info, null);
            ExternalPlanSetup plan = course.AddExternalPlanSetup(reference.StructureSet);
            plan.Id = FreePlanId(course);
            step(1, Light.Ok, plan.Id);

            step(2, Light.Info, null);
            plan.SetPrescription(reference.NumberOfFractions.Value, reference.DosePerFraction, 1.0);
            step(2, Light.Ok, plan.NumberOfFractions + " × " + plan.DosePerFraction.ValueAsString + " " + plan.DosePerFraction.UnitAsString);

            step(3, Light.Info, null);
            VVector isocenter = target.CenterPoint;   // DICOM-Koordinaten in mm
            step(3, Light.Ok, "Mitte von " + target.Id);

            step(4, Light.Info, null);
            if (options.UseArcs) AddArcs(plan, referenceBeam, target, isocenter);
            else AddStaticFields(plan, referenceBeam, target, isocenter, options.StaticFieldCount);
            step(4, Light.Ok, plan.Beams.Count() + " Felder");

            step(5, Light.Info, null);
            var result = new PrepResult();
            result.Where = "Kurs " + course.Id + ", Plan " + plan.Id;
            result.Fields = ReadFields(plan);   // bewusst neu gelesen: zeigt, was wirklich im Plan steht
            step(5, Light.Ok, result.Fields.Count + " Felder gelesen");
            return result;
        }

        /// <summary>Eine Tabellenzeile je Feld, so wie es im Plan steht (Gantry, Kollimator, Feldgröße aus den Blenden).</summary>
        public static List<string[]> ReadFields(PlanSetup plan)
        {
            var fields = new List<string[]>();
            foreach (Beam beam in plan.Beams)
            {
                ControlPoint first = beam.ControlPoints.First();
                ControlPoint last = beam.ControlPoints.Last();
                VRect<double> jaws = first.JawPositions;
                fields.Add(new[]
                {
                    beam.Id, beam.Technique.Id, beam.EnergyModeDisplayName,
                    beam.GantryDirection == GantryDirection.None
                        ? Ui.N(first.GantryAngle, 0) : Ui.N(first.GantryAngle, 0) + " → " + Ui.N(last.GantryAngle, 0),
                    Ui.N(first.CollimatorAngle, 0),
                    Ui.N((jaws.X2 - jaws.X1) / 10.0, 1) + " × " + Ui.N((jaws.Y2 - jaws.Y1) / 10.0, 1) + " cm"
                });
            }
            return fields;
        }

        private static void AddStaticFields(ExternalPlanSetup plan, Beam reference, Structure target, VVector isocenter, int count)
        {
            ExternalBeamMachineParameters machine = Machine(reference, "STATIC");
            var start = new VRect<double>(-50, -50, 50, 50);   // Startblenden, werden gleich an das Target angepasst
            for (int i = 0; i < count; i++)
            {
                double gantry = Math.Round(i * 360.0 / count);
                Beam beam = plan.AddStaticBeam(machine, start, 0.0, gantry, 0.0, isocenter);
                beam.Id = "zG" + gantry.ToString("000");
                beam.FitCollimatorToStructure(new FitToStructureMargins(JawMarginMm), target, true, true, false);
            }
        }

        private static void AddArcs(ExternalPlanSetup plan, Beam reference, Structure target, VVector isocenter)
        {
            ExternalBeamMachineParameters machine = Machine(reference, "ARC");
            // Blenden aus der Ausdehnung des Targets: halbe größte Kantenlänge plus Rand, höchstens 15 cm.
            System.Windows.Media.Media3D.Rect3D bounds = target.MeshGeometry.Bounds;
            double half = Math.Min(150.0, Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ)) / 2.0 + JawMarginMm);
            var jaws = new VRect<double>(-half, -half, half, half);

            Beam clockwise = plan.AddArcBeam(machine, jaws, 30.0, 181.0, 179.0, GantryDirection.Clockwise, 0.0, isocenter);
            clockwise.Id = "zArc_CW";
            Beam counter = plan.AddArcBeam(machine, jaws, 330.0, 179.0, 181.0, GantryDirection.CounterClockwise, 0.0, isocenter);
            counter.Id = "zArc_CCW";
        }

        // ---- Hilfen -----------------------------------------------------------------------------

        /// <summary>Gerät, Energie und Dosisleistung vom Referenzfeld – so bleibt das Skript hausunabhängig.</summary>
        private static ExternalBeamMachineParameters Machine(Beam reference, string technique)
        {
            // Anzeigename z. B. "6X" oder "6X-FFF": Energie und Fluenzmodus trennen.
            string[] parts = reference.EnergyModeDisplayName.Split('-');
            string fluence = parts.Length > 1 ? parts[1] : null;
            return new ExternalBeamMachineParameters(reference.TreatmentUnit.Id, parts[0], reference.DoseRate, technique, fluence);
        }

        private static Beam ReferenceBeam(PlanSetup plan)
        {
            return plan.Beams.FirstOrDefault(b => !b.IsSetupField);
        }

        /// <summary>
        /// Das Target des Referenzplans. Ist im Plan keines gesetzt (häufig bei importierten oder anonymisierten
        /// Fällen), wählt PickFallbackTarget das wahrscheinlichste PTV (Hilfsstrukturen ausgeschlossen, höhere Dosis zuerst).
        /// </summary>
        internal static Structure Target(PlanSetup plan)
        {
            if (plan.StructureSet == null) return null;
            List<Structure> filled = plan.StructureSet.Structures.Where(s => !s.IsEmpty).ToList();
            if (!string.IsNullOrEmpty(plan.TargetVolumeID)) return filled.FirstOrDefault(s => s.Id == plan.TargetVolumeID);
            return PickFallbackTarget(filled);
        }

        /// <summary>
        /// Kein Target im Plan? Dann das wahrscheinlichste echte PTV wählen: Hilfs-/Optimierungsstrukturen
        /// (Ring, Total, opt, Rest, Differenzen, z-Präfix) ausschließen, höhere Dosis im Namen gewinnt
        /// (PTV_68 vor PTV_56), danach das größere Volumen. Dieselbe Regel nutzen 02 und 03.
        /// </summary>
        private static Structure PickFallbackTarget(IEnumerable<Structure> filled)
        {
            return filled
                .Where(s => (s.DicomType == "PTV" || s.Id.StartsWith("PTV", StringComparison.OrdinalIgnoreCase)) && !TargetPick.IsHelper(s.Id))
                .OrderByDescending(s => TargetPick.DoseInName(s.Id))
                .ThenByDescending(s => s.Volume)
                .FirstOrDefault();
        }

        private static bool HasPrescription(PlanSetup plan)
        {
            DoseValue dose = plan.DosePerFraction;
            return plan.NumberOfFractions.HasValue && plan.NumberOfFractions.Value > 0 && dose.Dose > 0
                && (dose.Unit == DoseValue.DoseUnit.Gy || dose.Unit == DoseValue.DoseUnit.cGy);
        }

        private static string FreePlanId(Course course)
        {
            for (int n = 1; n < 100; n++)
            {
                string id = PlanPrefix + "_" + n;
                if (!course.PlanSetups.Any(p => p.Id == id)) return id;
            }
            throw new InvalidOperationException("Kein freier Planname im Kurs " + course.Id + ".");
        }

        private static KeyValuePair<string, string> Pair(string key, string value)
        {
            return new KeyValuePair<string, string>(key, value);
        }
    }

    /// <summary>Fenster: Referenz -> Vorgehen wählen -> Vorab-Prüfung -> Ablauf -> Ergebnis.</summary>
    internal sealed class PlanPrepView
    {
        public readonly SummitWindow Window;
        private readonly Func<PrepOptions, Action<int, Light, string>, PrepResult> apply;
        private readonly System.Windows.Controls.RadioButton fields = Ui.Option("way", "Statische Felder",
            "Gleichmäßig verteilte Felder, Blenden mit Rand an das Target angepasst.", true);
        private readonly System.Windows.Controls.RadioButton arcs = Ui.Option("way", "Zwei Bögen",
            "Voller Bogen im und gegen den Uhrzeigersinn, Kollimator 30° / 330°.", false);
        private readonly System.Windows.Controls.TextBox count = Ui.Input("5", 50);
        private readonly StepList steps = new StepList(PlanPrep.Steps);
        private readonly System.Windows.Controls.Border resultHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Button applyButton;

        public PlanPrepView(string title, PrepPreview preview, Func<PrepOptions, Action<int, Light, string>, PrepResult> apply)
        {
            this.apply = apply;
            Window = new SummitWindow("Plan Prep", title, 880, 800);
            Window.AddCard("1 · Vom Referenzplan übernommen", Ui.KeyValues(preview.Reference));
            Window.AddCard("2 · Vorgehen", Ui.Stack(Ui.Box(fields), Ui.Box(arcs), Ui.Field("Anzahl statischer Felder", count)));
            Window.AddCard("3 · Vorab-Prüfung", Ui.Table(CheckHeaders, preview.Checks, preview.Lights));
            Window.AddCard("4 · Ablauf", steps);
            Window.AddCard("5 · Ergebnis", resultHolder);
            resultHolder.Child = Ui.Notice(Light.Info, "Noch nichts angelegt.");

            applyButton = Window.AddButton("Plan-Gerüst anlegen", true, Apply);
            applyButton.IsEnabled = preview.CanRun;
            Window.AddButton("Schließen", false, Window.Close);
            Window.SetStatus(preview.CanRun ? StatusReady : StatusBlocked);
        }

        public static readonly string[] CheckHeaders = { "Voraussetzung", "Gefunden" };
        public static readonly string[] FieldHeaders = { "Feld", "Technik", "Energie", "Gantry (°)", "Kollimator (°)", "Feldgröße" };
        public const string StatusReady = "Stufe 4 von 7  ·  schreibend  ·  der Referenzplan wird nur gelesen";
        public const string StatusBlocked = "Vorab-Prüfung nicht erfüllt – es wird nichts angelegt.";
        public const string StatusDone = "Fertig. Speichern oder Verwerfen entscheidest du nach dem Schließen.";

        /// <summary>
        /// Fensterinhalt als JSON – daraus baut die Präsentation editierbare Objekte. steps und result dürfen
        /// null sein; dann sieht es aus wie vor dem Anlegen.
        /// </summary>
        public static string ToJson(string title, PrepPreview preview, PrepOptions options,
            IList<KeyValuePair<Light, string>> steps, PrepResult result)
        {
            var way = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Vorgehen", options.UseArcs ? "Zwei Bögen" : "Statische Felder"),
                new KeyValuePair<string, string>("Anzahl statischer Felder", options.StaticFieldCount.ToString())
            };
            var stepItems = new List<KeyValuePair<Light, string>>();
            for (int i = 0; i < PlanPrep.Steps.Length; i++)
            {
                bool known = steps != null && i < steps.Count;
                stepItems.Add(new KeyValuePair<Light, string>(known ? steps[i].Key : Light.None,
                    (i + 1) + ". " + PlanPrep.Steps[i] + (known ? "  –  " + steps[i].Value : string.Empty)));
            }
            bool done = result != null;
            return Json.View("04_PlanPrep", "Plan Prep", title, new[]
                {
                    Json.ValuesCard("1 · Vom Referenzplan übernommen", preview.Reference),
                    Json.ValuesCard("2 · Vorgehen", way),
                    Json.TableCard("3 · Vorab-Prüfung", CheckHeaders, preview.Checks, preview.Lights, null),
                    Json.StepsCard("4 · Ablauf", stepItems),
                    done
                        ? Json.TableCard("5 · Ergebnis", FieldHeaders, result.Fields, null, Json.Notice(Light.Ok, "Angelegt: " + result.Where))
                        : Json.NoticeCard("5 · Ergebnis", Light.Info, "Noch nichts angelegt.")
                }, done ? StatusDone : preview.CanRun ? StatusReady : StatusBlocked, "Plan-Gerüst anlegen", "Schließen");
        }

        public void Apply()
        {
            applyButton.IsEnabled = false;   // genau ein Schreibvorgang je Start
            int current = 0;
            try
            {
                var options = new PrepOptions();
                options.UseArcs = arcs.IsChecked == true;
                options.StaticFieldCount = (int)Math.Max(2, Math.Min(9, Ui.Number(count, 5)));

                PrepResult result = apply(options, delegate(int index, Light light, string detail)
                {
                    current = index;
                    steps.Set(index, light, detail);
                    Window.Pump();   // Fenster neu zeichnen, während ESAPI weiterarbeitet
                });
                resultHolder.Child = Ui.Stack(Ui.Notice(Light.Ok, "Angelegt: " + result.Where), Ui.Table(FieldHeaders, result.Fields, null));
                Window.SetStatus(StatusDone);
            }
            catch (Exception exception)
            {
                steps.Set(current, Light.Fail, exception.Message);
                resultHolder.Child = Ui.Notice(Light.Fail, "Abgebrochen in Schritt " + (current + 1) + ". Bitte ohne Speichern schließen.");
                Window.SetStatus("Fehler – nichts speichern.");
            }
        }
    }

    /// <summary>Einstieg ohne Fenster, liest nur: Vorab-Prüfung und Fensteraufbau.</summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("04_PlanPrep");
            try
            {
                if (context.PlanSetup == null)
                {
                    report.Add(Light.Fail, "context", "kein Plan im Kontext");
                }
                else
                {
                    PrepPreview preview = PlanPrep.Inspect(context.PlanSetup);
                    for (int i = 0; i < preview.Checks.Count; i++) report.Add(preview.Lights[i], preview.Checks[i][0], preview.Checks[i][1]);
                    foreach (KeyValuePair<string, string> pair in preview.Reference) report.Add(pair.Key, pair.Value);
                    report.Add(preview.CanRun ? Light.Ok : Light.Fail, "can_run", preview.CanRun);
                    var view = new PlanPrepView("Selbsttest", preview,
                        delegate(PrepOptions o, Action<int, Light, string> s) { return new PrepResult(); });
                    report.Add(Light.Ok, "window_layout_height", Math.Round(view.Window.ProbeLayout()));
                    view.Window.Close();
                    report.SetView(SavedJson(context, preview, report));   // Fensterinhalt als JSON
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
            }
            report.Save();
        }

        /// <summary>
        /// Liest ein gespeichertes Plan-Gerüst (Kurs zSummit, Plan zPrep_n) in frischer Sitzung und baut daraus den
        /// Fensterinhalt nach dem Anlegen – zugleich der Nachweis, dass das Speichern ankam. Ohne Gerüst: vor dem Anlegen.
        /// </summary>
        internal static string SavedJson(ScriptContext context, PrepPreview preview, Report report)
        {
            var options = new PrepOptions();
            string title = "Referenz: Plan " + context.PlanSetup.Id;
            Course course = context.Patient.Courses.FirstOrDefault(c => c.Id == PlanPrep.CourseId);
            PlanSetup saved = course == null ? null
                : course.PlanSetups.Where(p => p.Id.StartsWith(PlanPrep.PlanPrefix + "_")).OrderBy(p => p.Id).LastOrDefault();
            if (saved == null)
            {
                report.Add(Light.Info, "saved_plan", "kein gespeichertes Plan-Gerüst gefunden");
                return PlanPrepView.ToJson(title, preview, options, null, null);
            }

            var result = new PrepResult();
            result.Where = "Kurs " + course.Id + ", Plan " + saved.Id;
            result.Fields = PlanPrep.ReadFields(saved);
            options.UseArcs = saved.Beams.Any(b => b.GantryDirection != GantryDirection.None);
            options.StaticFieldCount = result.Fields.Count;

            Structure target = PlanPrep.Target(context.PlanSetup);
            Beam field = saved.Beams.FirstOrDefault(b => !b.IsSetupField);
            bool isoInTarget = target != null && field != null && VVector.Distance(field.IsocenterPosition, target.CenterPoint) < 1.0;
            string rx = saved.NumberOfFractions.HasValue
                ? saved.NumberOfFractions.Value + " × " + saved.DosePerFraction.ValueAsString + " " + saved.DosePerFraction.UnitAsString
                : "fehlt";
            var steps = new List<KeyValuePair<Light, string>>
            {
                new KeyValuePair<Light, string>(Light.Ok, course.Id),
                new KeyValuePair<Light, string>(Light.Ok, saved.Id),
                new KeyValuePair<Light, string>(saved.NumberOfFractions.HasValue ? Light.Ok : Light.Warn, rx),
                new KeyValuePair<Light, string>(isoInTarget ? Light.Ok : Light.Warn,
                    isoInTarget ? "Mitte von " + target.Id : "Isozentrum liegt nicht in der Target-Mitte"),
                new KeyValuePair<Light, string>(result.Fields.Count > 0 ? Light.Ok : Light.Fail, result.Fields.Count + " Felder"),
                new KeyValuePair<Light, string>(Light.Ok, result.Fields.Count + " Felder gelesen")
            };
            foreach (KeyValuePair<Light, string> s in steps) report.Add(s.Key, "saved_step", s.Value);
            report.Add(Light.Ok, "saved_plan", result.Where + ", " + result.Fields.Count + " Felder");
            return PlanPrepView.ToJson(title, preview, options, steps, result);
        }
    }

    /// <summary>
    /// Einstieg ohne Fenster, der wirklich anlegt. Nur zusammen mit "ausführen und verwerfen"
    /// bzw. einer bewussten Speichern-Entscheidung verwenden.
    /// </summary>
    public class WriteTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("04_PlanPrep-write");
            try
            {
                foreach (bool useArcs in new[] { false, true })
                {
                    var options = new PrepOptions();
                    options.UseArcs = useArcs;
                    string way = useArcs ? "arcs" : "static";
                    PrepResult result = PlanPrep.Apply(context.Patient, context.PlanSetup, options,
                        delegate(int index, Light light, string detail)
                        {
                            if (light != Light.Info) report.Add(light, way + " step " + (index + 1), detail);
                        });
                    report.Add(result.Fields.Count > 0 ? Light.Ok : Light.Fail, way + " fields", result.Fields.Count);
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
