// ============================================================================================
// 03_StructureBuilder – Stufe 3: Hilfs- und Optimierungsstrukturen anlegen. SCHREIBT.
//
// Lernziele
//   - Schreibendes Skript: [assembly: ESAPIScript(IsWriteable = true)] und Patient.BeginModifications()
//   - Strukturen rechnen: SegmentVolume.Margin / Sub / And (Boolesche Operationen)
//   - Erst Vorschau (liest nur), dann Anlegen – und danach zeigen, was wirklich entstanden ist
//   - Typische Fallen: ID höchstens 16 Zeichen, Namen schon vergeben, gemischte Auflösung
//     (wird über hochauflösende Hilfskopien angeglichen – siehe StructureBuilder.Segment)
//
// Sicherheit im Demo: Es entstehen nur NEUE Strukturen mit Präfix "z", vorhandene werden nie
// geändert. Standardmäßig arbeitet das Skript in einer Kopie des Struktursatzes.
// Gespeichert wird erst, wenn der Mensch es in Eclipse bzw. im Runner bestätigt.
//
// Start: Struktursatz (oder Plan) öffnen, Tools > Scripts > StructureBuilder.cs
// Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge – zuerst diese drei Stellen anschauen:
//   1) StructureBuilder.Preview – plant die Strukturen und prüft sie, OHNE zu schreiben
//   2) StructureBuilder.Compute – die Geometrie in einer Zeile je Rezept (Margin / Sub / And)
//   3) StructureBuilder.Apply   – der einzige schreibende Teil: BeginModifications, Kopie, AddStructure
// Den eingebetteten UI-Kit-Block ganz unten (zwischen den <SummitUi-Embed>-Markern) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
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
            StructureSet structureSet = context.StructureSet;
            if (structureSet == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Struktursatz oder Plan öffnen.", "Structure Builder");
                return;
            }

            var view = new StructureBuilderView("Struktursatz " + structureSet.Id,
                StructureBuilder.Targets(structureSet), StructureBuilder.Organs(structureSet),
                delegate(BuildOptions options) { return StructureBuilder.Preview(structureSet, options); },
                delegate(BuildOptions options) { return StructureBuilder.Apply(context.Patient, structureSet, options); });
            view.Window.ShowDialog();
        }
    }

    internal sealed class BuildOptions
    {
        public string TargetId = string.Empty;
        public double RingGapMm = 3.0;     // Abstand Target -> Ring
        public double RingWidthMm = 10.0;  // Breite des Rings
        public double CropMm = 3.0;        // Abzug um das Target bzw. unter der Haut
        public List<string> OrganIds = new List<string>();
        public bool WorkInCopy = true;
    }

    internal enum Recipe { Ring, TargetInsideBody, NormalTissue, OrganMinusTarget }

    /// <summary>Eine geplante bzw. angelegte Struktur – reine Daten für Vorschau und Ergebnis.</summary>
    internal sealed class PlannedStructure
    {
        public string Id;
        public Recipe Recipe;
        public string SourceId;     // nur für OrganMinusTarget
        public string Description;
        public Light Light = Light.Ok;
        public string Status = "neu";
        public bool AlignResolution;   // gemischte Auflösung: beim Anlegen über hochauflösende Hilfskopien rechnen
    }

    internal sealed class BuildResult
    {
        public List<PlannedStructure> Items = new List<PlannedStructure>();
        public string Where = string.Empty;
    }

    internal static class StructureBuilder
    {
        public const string Prefix = "z";       // alles, was dieses Skript anlegt, beginnt so
        public const int MaximumIdLength = 16;  // Grenze in Eclipse
        public const double MaximumMarginMm = 50.0;

        // ---- Kandidaten für die Auswahl ---------------------------------------------------------

        // Erkannt wird am DICOM-Typ; fehlt er (z. B. nach Import oder Anonymisierung), am Namensanfang.
        // Strukturnamen selbst sind nirgends fest verdrahtet – der Mensch wählt aus der Liste.

        private static readonly string[] TargetKinds = { "PTV", "CTV", "GTV" };

        private static int TargetRank(Structure structure)
        {
            int byType = Array.IndexOf(TargetKinds, structure.DicomType);
            if (byType >= 0) return byType;
            for (int i = 0; i < TargetKinds.Length; i++)
                if (structure.Id.StartsWith(TargetKinds[i], StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public static List<string> Targets(StructureSet structureSet)
        {
            // Hilfs-/Optimierungsstrukturen (Ring, Total, opt, …) sind kein Ziel und werden nicht angeboten;
            // höhere Dosis im Namen zuerst (PTV_68 vor PTV_56). Dieselbe Regel nutzen 02 und 04.
            return structureSet.Structures.Where(s => !s.IsEmpty && TargetRank(s) >= 0 && !TargetPick.IsHelper(s.Id))
                .OrderBy(s => TargetRank(s)).ThenByDescending(s => TargetPick.DoseInName(s.Id)).ThenBy(s => s.Id).Select(s => s.Id).ToList();
        }

        public static List<string> Organs(StructureSet structureSet)
        {
            List<Structure> filled = structureSet.Structures.Where(s => !s.IsEmpty).ToList();
            List<Structure> organs = filled.Where(s => s.DicomType == "ORGAN").ToList();
            if (organs.Count == 0)   // kein Typ gepflegt: alles, was weder Target noch Body, Hilfsstruktur oder Lagerung ist
                organs = filled.Where(s => TargetRank(s) < 0 && !IsBody(s) && s.DicomType != "SUPPORT" && s.DicomType != "MARKER"
                    && !s.Id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            return organs.OrderBy(s => s.Id).Select(s => s.Id).Take(10).ToList();
        }

        private static bool IsBody(Structure structure)
        {
            string[] names = { "BODY", "EXTERNAL", "AUSSENKONTUR", "AUßENKONTUR", "KÖRPER", "KOERPER", "HAUT" };
            return structure.DicomType == "EXTERNAL" || names.Contains(structure.Id.ToUpperInvariant());
        }

        // ---- Vorschau: liest nur ----------------------------------------------------------------

        public static List<PlannedStructure> Preview(StructureSet structureSet, BuildOptions options)
        {
            string target = options.TargetId;
            var plan = new List<PlannedStructure>();
            plan.Add(New(Recipe.Ring, MakeId("Ring_" + target), null,
                "(" + target + " + " + (options.RingGapMm + options.RingWidthMm) + " mm) − (" + target + " + " + options.RingGapMm + " mm), im Body"));
            plan.Add(New(Recipe.TargetInsideBody, MakeId("Opt_" + target), null,
                target + " ∩ (Body − " + options.CropMm + " mm)"));
            plan.Add(New(Recipe.NormalTissue, MakeId("NT_" + target), null,
                "Body − (" + target + " + " + (options.RingGapMm + options.RingWidthMm) + " mm)"));
            foreach (string organ in options.OrganIds)
            {
                // Langer Organname + "-PTV" passt nicht in 16 Zeichen: kürzen und, falls zwei gleich enden, durchzählen.
                int room = MaximumIdLength - Prefix.Length - 4;
                string id = MakeId(Cut(organ, room) + "-PTV");
                for (int n = 2; n <= 9 && plan.Any(p => p.Id == id); n++) id = MakeId(Cut(organ, room - 1) + n + "-PTV");
                plan.Add(New(Recipe.OrganMinusTarget, id, organ, organ + " − (" + target + " + " + options.CropMm + " mm)"));
            }

            foreach (PlannedStructure item in plan) Judge(item, plan, structureSet, options);
            return plan;
        }

        /// <summary>Entscheidet je Struktur, ob sie angelegt werden kann – und sagt sonst, warum nicht.</summary>
        private static void Judge(PlannedStructure item, List<PlannedStructure> plan, StructureSet structureSet, BuildOptions options)
        {
            Structure target = Find(structureSet, options.TargetId);
            Structure body = Body(structureSet);
            Structure source = item.Recipe == Recipe.OrganMinusTarget ? Find(structureSet, item.SourceId) : body;
            double largestMargin = Math.Max(options.RingGapMm + options.RingWidthMm, options.CropMm);

            if (target == null) Set(item, Light.Fail, "kein Target gewählt bzw. Target ist leer");
            else if (source == null) Set(item, Light.Fail, item.Recipe == Recipe.OrganMinusTarget
                ? "Organ fehlt oder ist leer" : "Body-Kontur fehlt (Typ EXTERNAL oder Name BODY)");
            else if (largestMargin > MaximumMarginMm || options.RingGapMm < 0 || options.RingWidthMm <= 0 || options.CropMm < 0)
                Set(item, Light.Fail, "Abstände müssen zwischen 0 und " + MaximumMarginMm + " mm liegen");
            else if (structureSet.Structures.Any(s => s.Id == item.Id)) Set(item, Light.Warn, "existiert bereits – wird übersprungen");
            else if (plan.Count(p => p.Id == item.Id) > 1) Set(item, Light.Warn, "Name nach Kürzen doppelt – wird übersprungen");
            else if (!options.WorkInCopy && !structureSet.CanAddStructure("CONTROL", item.Id))
                Set(item, Light.Fail, "Struktursatz erlaubt keine neue Struktur");
            else if (target.IsHighResolution != source.IsHighResolution)
            {
                // Praxisfalle gemischte Auflösung: Boolesche Operationen gehen nur zwischen Segmenten gleicher
                // Auflösung. Statt zu überspringen, rechnet Apply mit hochauflösenden Hilfskopien (siehe Segment).
                item.AlignResolution = true;
                Set(item, Light.Info, "neu – Auflösung wird angeglichen (hochauflösend)");
            }
        }

        // ---- Anlegen: schreibt ------------------------------------------------------------------

        public static BuildResult Apply(Patient patient, StructureSet source, BuildOptions options)
        {
            patient.BeginModifications();   // ab hier darf das Skript ändern; gespeichert wird später durch den Menschen

            StructureSet work = options.WorkInCopy ? source.Copy() : source;
            var result = new BuildResult();
            result.Where = options.WorkInCopy
                ? "Arbeitskopie „" + work.Id + "“ (Original unverändert)"
                : "Struktursatz „" + work.Id + "“";
            result.Items = Preview(work, options);

            Structure target = Find(work, options.TargetId);
            Structure body = Body(work);
            var temps = new Dictionary<string, Structure>();   // hochauflösende Hilfskopien, nur zum Rechnen
            try
            {
                foreach (PlannedStructure item in result.Items.Where(p => p.Light == Light.Ok || p.Light == Light.Info))
                {
                    Structure other = item.Recipe == Recipe.OrganMinusTarget ? Find(work, item.SourceId) : body;
                    // Ist eine Eingabe hochauflösend, rechnen wir alles hochauflösend (gleiche Auflösung nötig).
                    bool high = target.IsHighResolution || other.IsHighResolution;
                    Structure created = null;
                    try
                    {
                        created = work.AddStructure("CONTROL", item.Id);
                        if (high && created.CanConvertToHighResolution()) created.ConvertToHighResolution();
                        created.SegmentVolume = Compute(item, work, target, body, options,
                            delegate(Structure s) { return Segment(work, s, high, temps); });
                        string note = item.AlignResolution ? " · Auflösung angeglichen" : string.Empty;
                        Set(item, created.IsEmpty ? Light.Warn : Light.Ok,
                            (created.IsEmpty ? "angelegt, aber leer" : "angelegt, " + Ui.N(created.Volume, 1) + " cm³") + note);
                    }
                    catch (Exception exception)
                    {
                        // Eine halb fertige Struktur nicht stehen lassen.
                        if (created != null && work.CanRemoveStructure(created)) work.RemoveStructure(created);
                        Set(item, Light.Fail, "nicht angelegt: " + exception.Message);
                    }
                }
            }
            finally
            {
                // Hilfskopien wieder entfernen – sie waren nur zum Rechnen da.
                foreach (Structure temp in temps.Values) if (work.CanRemoveStructure(temp)) work.RemoveStructure(temp);
            }
            return result;
        }

        /// <summary>
        /// Liefert das Segment einer Struktur in der gewünschten Auflösung. Ist sie normal aufgelöst, wir brauchen
        /// aber hochauflösend, entsteht einmalig eine neue Hilfskopie „zTmp…" – die Originalstruktur wird nie verändert.
        /// </summary>
        private static SegmentVolume Segment(StructureSet work, Structure structure, bool high, Dictionary<string, Structure> temps)
        {
            if (!high || structure.IsHighResolution) return structure.SegmentVolume;
            Structure temp;
            if (!temps.TryGetValue(structure.Id, out temp))
            {
                int n = temps.Count;
                while (work.Structures.Any(s => s.Id == "zTmp" + n)) n++;
                temp = work.AddStructure("CONTROL", "zTmp" + n);
                temps[structure.Id] = temp;   // vor der Umwandlung merken, damit finally sie sicher entfernt
                temp.SegmentVolume = structure.SegmentVolume;
                if (!temp.CanConvertToHighResolution())
                    throw new InvalidOperationException(structure.Id + " lässt sich nicht hochauflösend umwandeln");
                temp.ConvertToHighResolution();
            }
            return temp.SegmentVolume;
        }

        /// <summary>
        /// Die eigentliche Geometrie: vier Rezepte aus Margin, Sub (ohne) und And (Schnitt).
        /// seg liefert das Segment einer Struktur in passender Auflösung (beim Anlegen ggf. als Hilfskopie).
        /// </summary>
        public static SegmentVolume Compute(PlannedStructure item, StructureSet structureSet, Structure target, Structure body,
            BuildOptions options, Func<Structure, SegmentVolume> seg)
        {
            SegmentVolume t = seg(target);
            double outer = options.RingGapMm + options.RingWidthMm;
            switch (item.Recipe)
            {
                case Recipe.Ring:
                    return t.Margin(outer).Sub(t.Margin(options.RingGapMm)).And(seg(body));
                case Recipe.TargetInsideBody:
                    return t.And(seg(body).Margin(-options.CropMm));
                case Recipe.NormalTissue:
                    return seg(body).Sub(t.Margin(outer));
                default:
                    return seg(Find(structureSet, item.SourceId)).Sub(t.Margin(options.CropMm));
            }
        }

        // ---- Hilfen -----------------------------------------------------------------------------

        public static Structure Find(StructureSet structureSet, string id)
        {
            return structureSet.Structures.FirstOrDefault(s => s.Id == id && !s.IsEmpty);
        }

        public static Structure Body(StructureSet structureSet)
        {
            return structureSet.Structures.FirstOrDefault(s => IsBody(s) && !s.IsEmpty);
        }

        private static PlannedStructure New(Recipe recipe, string id, string sourceId, string description)
        {
            return new PlannedStructure { Recipe = recipe, Id = id, SourceId = sourceId, Description = description };
        }

        private static void Set(PlannedStructure item, Light light, string status)
        {
            item.Light = light;
            item.Status = status;
        }

        private static string MakeId(string name) { return Cut(Prefix + name, MaximumIdLength); }

        private static string Cut(string text, int length) { return text.Length <= length ? text : text.Substring(0, length); }
    }

    /// <summary>Fenster in drei Karten: Eingabe -> Vorschau -> Ergebnis.</summary>
    internal sealed class StructureBuilderView
    {
        public readonly SummitWindow Window;
        private readonly Func<BuildOptions, List<PlannedStructure>> preview;
        private readonly Func<BuildOptions, BuildResult> apply;
        private readonly System.Windows.Controls.ComboBox target;
        private readonly System.Windows.Controls.TextBox gap = Ui.Input("3", 60);
        private readonly System.Windows.Controls.TextBox width = Ui.Input("10", 60);
        private readonly System.Windows.Controls.TextBox crop = Ui.Input("3", 60);
        private readonly System.Windows.Controls.CheckBox copy = Ui.Check("In einer Kopie des Struktursatzes arbeiten (empfohlen)", true);
        private readonly List<System.Windows.Controls.CheckBox> organs = new List<System.Windows.Controls.CheckBox>();
        private readonly System.Windows.Controls.Border previewHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border resultHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Button applyButton;

        public StructureBuilderView(string title, List<string> targets, List<string> organIds,
            Func<BuildOptions, List<PlannedStructure>> preview, Func<BuildOptions, BuildResult> apply)
        {
            this.preview = preview;
            this.apply = apply;
            Window = new SummitWindow("Structure Builder", title, 900, 780);

            target = Ui.Combo(targets, targets.FirstOrDefault());
            target.SelectionChanged += delegate { RefreshPreview(); };
            var input = Ui.Stack(
                Ui.Field("Target", target),
                Ui.Field("Ring: Abstand zum Target (mm)", gap),
                Ui.Field("Ring: Breite (mm)", width),
                Ui.Field("Abzug um Target / unter der Haut (mm)", crop),
                Ui.Hint("Organe, von denen das Target abgezogen wird:"));
            for (int i = 0; i < organIds.Count; i++)
            {
                var box = Ui.Check(organIds[i], i < 3);
                box.Tag = organIds[i];
                organs.Add(box);
                input.Children.Add(box);
            }
            input.Children.Add(copy);
            if (targets.Count == 0)
                input.Children.Insert(0, Ui.Notice(Light.Fail,
                    "Kein Zielvolumen gefunden. Erwartet wird eine konturierte Struktur vom Typ PTV, CTV oder GTV (oder mit so beginnendem Namen)."));

            Window.AddCard("1 · Eingabe", input);
            Window.AddCard("2 · Vorschau – das würde angelegt", previewHolder);
            Window.AddCard("3 · Ergebnis", resultHolder);
            resultHolder.Child = Ui.Notice(Light.Info, "Noch nichts angelegt.");

            Window.AddButton("Vorschau aktualisieren", false, RefreshPreview);
            applyButton = Window.AddButton("Strukturen anlegen", true, Apply);
            applyButton.IsEnabled = targets.Count > 0;
            Window.AddButton("Schließen", false, Window.Close);
            RefreshPreview();
        }

        private BuildOptions ReadOptions()
        {
            var options = new BuildOptions();
            options.TargetId = target.SelectedItem as string ?? string.Empty;
            options.RingGapMm = Ui.Number(gap, 3.0);
            options.RingWidthMm = Ui.Number(width, 10.0);
            options.CropMm = Ui.Number(crop, 3.0);
            options.OrganIds = organs.Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToList();
            options.WorkInCopy = copy.IsChecked == true;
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

        public void Apply()
        {
            applyButton.IsEnabled = false;   // genau ein Schreibvorgang je Start
            try
            {
                Window.SetStatus("Lege Strukturen an …");
                BuildResult result = apply(ReadOptions());
                resultHolder.Child = Ui.Stack(Ui.Notice(Light.Info, "Angelegt in: " + result.Where), Table(result.Items));
                Window.SetStatus(StatusDone);
            }
            catch (Exception exception)
            {
                resultHolder.Child = Ui.Notice(Light.Fail, "Abgebrochen: " + exception.Message + "  Bitte ohne Speichern schließen.");
                Window.SetStatus("Fehler – nichts speichern.");
            }
        }

        public static readonly string[] TableHeaders = { "Struktur", "Status", "Rezept" };
        public const string StatusPreview = "Stufe 3 von 7  ·  schreibend  ·  Vorschau liest nur";
        public const string StatusDone = "Fertig. Speichern oder Verwerfen entscheidest du nach dem Schließen.";

        private static System.Windows.UIElement Table(List<PlannedStructure> items)
        {
            return Ui.Table(TableHeaders, Rows(items), Lights(items));
        }

        private static List<string[]> Rows(List<PlannedStructure> items) { return items.Select(item => new[] { item.Id, item.Status, item.Description }).ToList(); }

        private static List<Light> Lights(List<PlannedStructure> items) { return items.Select(item => item.Light).ToList(); }

        /// <summary>Fensterinhalt (Eingabe, Vorschau, Ergebnis) als JSON – daraus baut die Präsentation editierbare Objekte.</summary>
        public static string ToJson(string title, BuildOptions options, List<PlannedStructure> preview, BuildResult result)
        {
            var input = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Target", options.TargetId),
                new KeyValuePair<string, string>("Ring: Abstand zum Target (mm)", Ui.N(options.RingGapMm, 0)),
                new KeyValuePair<string, string>("Ring: Breite (mm)", Ui.N(options.RingWidthMm, 0)),
                new KeyValuePair<string, string>("Abzug um Target / unter der Haut (mm)", Ui.N(options.CropMm, 0)),
                new KeyValuePair<string, string>("Organe, von denen das Target abgezogen wird", string.Join(", ", options.OrganIds)),
                new KeyValuePair<string, string>("In einer Kopie des Struktursatzes arbeiten", options.WorkInCopy ? "ja" : "nein")
            };
            bool done = result != null && result.Items.Count > 0;
            return Json.View("03_StructureBuilder", "Structure Builder", title, new[]
                {
                    Json.ValuesCard("1 · Eingabe", input),
                    Json.TableCard("2 · Vorschau – das würde angelegt", TableHeaders, Rows(preview), Lights(preview), null),
                    done
                        ? Json.TableCard("3 · Ergebnis", TableHeaders, Rows(result.Items), Lights(result.Items),
                            Json.Notice(Light.Info, "Angelegt in: " + result.Where))
                        : Json.NoticeCard("3 · Ergebnis", Light.Info, "Noch nichts angelegt.")
                }, done ? StatusDone : StatusPreview, "Vorschau aktualisieren", "Strukturen anlegen", "Schließen");
        }
    }

    /// <summary>Einstieg ohne Fenster, liest nur: prüft Kandidaten, Vorschau und die Geometrie-Rechnung.</summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("03_StructureBuilder");
            try
            {
                StructureSet structureSet = context.StructureSet;
                if (structureSet == null)
                {
                    report.Add(Light.Fail, "context", "kein Struktursatz im Kontext");
                }
                else
                {
                    BuildOptions options = Defaults(structureSet, report);
                    Structure target = StructureBuilder.Find(structureSet, options.TargetId);
                    Structure body = StructureBuilder.Body(structureSet);
                    foreach (PlannedStructure item in StructureBuilder.Preview(structureSet, options))
                    {
                        report.Add(item.Light, "preview " + item.Id, item.Status);
                        if (item.AlignResolution) { report.Add(Light.Info, "compute " + item.Id, "Angleich nur beim Anlegen (Hilfskopie)"); continue; }
                        if (item.Light != Light.Ok) continue;
                        // Rechnen ohne zu schreiben: SegmentVolume-Operationen ändern den Patienten nicht.
                        SegmentVolume volume = StructureBuilder.Compute(item, structureSet, target, body, options,
                            delegate(Structure s) { return s.SegmentVolume; });
                        report.Add(volume != null ? Light.Ok : Light.Fail, "compute " + item.Id, volume != null);
                    }
                    var view = new StructureBuilderView("Selbsttest", StructureBuilder.Targets(structureSet), StructureBuilder.Organs(structureSet),
                        delegate(BuildOptions o) { return StructureBuilder.Preview(structureSet, o); },
                        delegate(BuildOptions o) { return new BuildResult(); });
                    report.Add(Light.Ok, "window_layout_height", Math.Round(view.Window.ProbeLayout()));
                    view.Window.Close();

                    // Ergebnis aus einer gespeicherten Arbeitskopie im selben Bezugssystem lesen. Findet diese frische
                    // Nur-lesen-Sitzung die z-Strukturen, ist das zugleich der Nachweis, dass das Speichern ankam.
                    List<PlannedStructure> planned = StructureBuilder.Preview(structureSet, options);
                    BuildResult saved = SavedResult(context.Patient, structureSet, planned, report);
                    report.SetView(StructureBuilderView.ToJson("Struktursatz " + structureSet.Id, options, planned, saved));
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
            }
            report.Save();
        }

        /// <summary>
        /// Sucht im selben Bezugssystem (Frame of Reference) eine Kopie des Struktursatzes, in der die geplanten z-Strukturen schon liegen,
        /// und liest ihre Volumen. Gibt null zurück, wenn keine gespeicherte Kopie gefunden wird.
        /// </summary>
        internal static BuildResult SavedResult(Patient patient, StructureSet original, List<PlannedStructure> planned, Report report)
        {
            StructureSet best = null;
            int bestMatches = 0;
            foreach (StructureSet other in patient.StructureSets)
            {
                // StructureSet.Copy() legt auch eine Kopie des Bildes an – die Bild-ID unterscheidet sich also.
                // Gleich bleibt das Bezugssystem (Frame of Reference); daran erkennen wir die Arbeitskopie.
                if (other.Id == original.Id || other.Image == null || original.Image == null || other.Image.FOR != original.Image.FOR) continue;
                int matches = planned.Count(p => other.Structures.Any(s => s.Id == p.Id && !s.IsEmpty));
                if (matches == 0) continue;
                report.Add("saved_copy " + other.Id, matches + " von " + planned.Count + " geplanten z-Strukturen");
                if (matches >= bestMatches) { best = other; bestMatches = matches; }
            }
            if (best == null)
            {
                report.Add(Light.Info, "saved_copy", "keine gespeicherte Arbeitskopie gefunden");
                return null;
            }

            var result = new BuildResult();
            result.Where = "Arbeitskopie „" + best.Id + "“ (Original unverändert)";
            foreach (PlannedStructure p in planned)
            {
                Structure s = best.Structures.FirstOrDefault(x => x.Id == p.Id && !x.IsEmpty);
                var item = new PlannedStructure();
                item.Id = p.Id;
                item.Recipe = p.Recipe;
                item.SourceId = p.SourceId;
                item.Description = p.Description;
                item.AlignResolution = p.AlignResolution;
                item.Light = s != null ? Light.Ok : Light.Warn;
                item.Status = s != null
                    ? "angelegt, " + Ui.N(s.Volume, 1) + " cm³" + (p.AlignResolution ? " · Auflösung angeglichen" : string.Empty)
                    : "nicht in der Kopie";
                result.Items.Add(item);
                report.Add(item.Light, "saved " + item.Id, item.Status);
            }
            return result;
        }

        internal static BuildOptions Defaults(StructureSet structureSet, Report report)
        {
            List<string> targets = StructureBuilder.Targets(structureSet);
            List<string> organs = StructureBuilder.Organs(structureSet);
            report.Add(targets.Count > 0 ? Light.Ok : Light.Fail, "target_candidates", targets.Count);
            report.Add(organs.Count > 0 ? Light.Ok : Light.Warn, "organ_candidates", organs.Count);
            var options = new BuildOptions();
            options.TargetId = targets.FirstOrDefault() ?? string.Empty;
            options.OrganIds = organs.Take(3).ToList();
            return options;
        }
    }

    /// <summary>
    /// Einstieg ohne Fenster, der wirklich anlegt (in der Arbeitskopie). Nur zusammen mit
    /// "ausführen und verwerfen" bzw. einer bewussten Speichern-Entscheidung verwenden.
    /// </summary>
    public class WriteTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("03_StructureBuilder-write");
            try
            {
                BuildOptions options = SelfTest.Defaults(context.StructureSet, report);
                BuildResult result = StructureBuilder.Apply(context.Patient, context.StructureSet, options);
                report.Add("work_in_copy", options.WorkInCopy);
                foreach (PlannedStructure item in result.Items) report.Add(item.Light, "created " + item.Id, item.Status);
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
