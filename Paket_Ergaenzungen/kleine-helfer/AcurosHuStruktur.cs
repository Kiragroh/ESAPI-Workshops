// =====================================================================================
//  AcurosHuStruktur.cs – Struktur aus allen Voxeln oberhalb einer HU-Schwelle (z. B. für Acuros)
// -------------------------------------------------------------------------------------
//  Kleines Single-file-Skript für Eclipse (ESAPI 16.1 und neuer, getestet mit C# 5).
//  Start: Patient mit Struktursatz öffnen, Tools > Scripts, diese Datei wählen.
//
//  Wozu: Acuros XB rechnet mit Materialien. Sehr dichte Bereiche (Metall, Implantate, Zahnfüllungen)
//  liegen oft über dem Bereich der CT-Kalibrierkurve. Man konturiert sie, um ihnen ein Material oder
//  einen HU-Wert zuzuweisen. Dieses Skript findet sie automatisch: alle Voxel ab LowerHU im Körper.
//
//  Wie: ESAPI hat keinen „Schwellwert-Pinsel“. Die einzige Schwellwert-Funktion ist die Körpersuche
//  (StructureSet.CreateAndSearchBody). Sie legt aber immer die Körperkontur an und gibt eine
//  vorhandene zurück, statt neu zu suchen. Deshalb:
//    1. Körperkontur in eine Hilfsstruktur sichern und die Körperkontur entfernen,
//    2. Körpersuche mit LowerHUThreshold = LowerHU laufen lassen → findet nur die dichten Bereiche,
//    3. Ergebnis (im alten Körper) in die neue Struktur „zAcuros“ übernehmen,
//    4. Körperkontur wiederherstellen (gleiche Kontur, gleiche ID, gleiche HU-Zuweisung).
//  Schritt 4 erzeugt technisch eine neue Körperstruktur. Prüfen Sie sie vor dem Speichern.
//
//  Vorschau zuerst (nur lesen: zählt die Voxel über der Schwelle), dann Rückfrage, dann schreiben.
//  Demo-Code, keine klinische Freigabe. Welche Schwelle und welches Material passen, entscheidet
//  Ihre Physik. Grundlage: das Skript AcurosStructure von Maximilian Grohmann (Schwelle 1600 HU).
//
//  Aufbau der Datei:
//    Script.Execute   Einstieg, den Eclipse aufruft
//    HuStructure      die eigentliche ESAPI-Logik (Voxel zählen, Körpersuche, Wiederherstellen)
//    SelfTest         dieselbe Vorschau ohne Fenster und ohne Schreiben, Befund als Textdatei
// =====================================================================================
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

[assembly: ESAPIScript(IsWriteable = true)]

namespace VMS.TPS
{
    // ---------------------------------------------------------------- Einstellungen
    internal static class Settings
    {
        // Untere Schwelle in HU (ganze Zahl). Alles ab diesem Wert (im Körper) kommt in die neue Struktur.
        public const int LowerHU = 1600;

        // Name der neuen Struktur (Präfix z = Hilfsstruktur, höchstens 16 Zeichen).
        public const string OutputId = "zAcuros";

        // Optional: diesen HU-Wert der neuen Struktur zuweisen. null = nichts zuweisen,
        // dann in Eclipse selbst Material oder HU festlegen.
        public static readonly double? AssignHU = null;
    }

    // ---------------------------------------------------------------- Einstieg für Eclipse
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            StructureSet ss = context.StructureSet;
            if (ss == null)
            {
                MessageBox.Show("Bitte zuerst einen Patienten mit Struktursatz öffnen.", "HU-Struktur");
                return;
            }

            HuPreview preview = HuStructure.Preview(ss);
            if (!preview.CanRun)
            {
                MessageBox.Show(preview.Text, "HU-Struktur – nicht möglich", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (MessageBox.Show(preview.Text + "\n\nStruktur " + Settings.OutputId + " jetzt anlegen?\n(Die Körperkontur wird dafür kurz entfernt und danach wiederhergestellt.)",
                    "HU-Struktur – Vorschau", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            context.Patient.BeginModifications();
            string result = HuStructure.Build(ss, preview.Body);
            MessageBox.Show(result + "\n\nNichts ist gespeichert. Bitte im Bild prüfen und in Eclipse speichern oder verwerfen.",
                "HU-Struktur – Ergebnis");
        }
    }

    // ---------------------------------------------------------------- ESAPI-Logik
    internal class HuPreview
    {
        public bool CanRun;
        public string Text;
        public Structure Body;
    }

    internal static class HuStructure
    {
        // Nur lesen: Wie viele Voxel innerhalb der Körper-Begrenzungsbox liegen über der Schwelle?
        // Das ist eine schnelle Abschätzung; die Box ist etwas größer als der Körper.
        public static HuPreview Preview(StructureSet ss)
        {
            var p = new HuPreview();
            var text = new StringBuilder();
            VMS.TPS.Common.Model.API.Image image = ss.Image;
            text.AppendLine(string.Format("Schwelle: ab {0:F0} HU", Settings.LowerHU));

            p.Body = ss.Structures.FirstOrDefault(s => !s.IsEmpty && (s.DicomType == "EXTERNAL" || s.DicomType == "BODY"));
            if (p.Body == null) { text.AppendLine("Keine Körperkontur (DICOM-Typ EXTERNAL) gefunden."); p.Text = text.ToString().TrimEnd(); return p; }
            text.AppendLine("Körperkontur: " + p.Body.Id);

            // Bildachsen müssen parallel zu den Patientenachsen liegen. Die Richtung darf +1 oder −1 sein
            // (z. B. Schichten von Fuß nach Kopf), kleine Rundungsfehler sind erlaubt.
            if (Math.Abs(image.XDirection.x) < 0.999 || Math.Abs(image.YDirection.y) < 0.999 || Math.Abs(image.ZDirection.z) < 0.999)
            {
                text.AppendLine("Das Bild ist gedreht; die Vorschau rechnet nur mit Bildern parallel zu den Patientenachsen.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }

            // Begrenzungsbox des Körpers in Voxel-Indizes umrechnen (Index = Abstand zum Ursprung / Schrittweite).
            var box = p.Body.MeshGeometry.Bounds;
            int i0, i1, j0, j1, k0, k1;
            IndexRange(box.X, box.X + box.SizeX, image.Origin.x, image.XRes * image.XDirection.x, image.XSize, out i0, out i1);
            IndexRange(box.Y, box.Y + box.SizeY, image.Origin.y, image.YRes * image.YDirection.y, image.YSize, out j0, out j1);
            IndexRange(box.Z, box.Z + box.SizeZ, image.Origin.z, image.ZRes * image.ZDirection.z, image.ZSize, out k0, out k1);

            // Schicht für Schicht lesen: GetVoxels liefert Rohwerte, VoxelToDisplayValue macht HU daraus.
            // Die Umrechnung ist linear (HU = a + b · Rohwert). Statt sie für jedes Voxel aufzurufen,
            // rechnen wir die Schwelle einmal in einen Rohwert um und vergleichen nur Rohwerte.
            // Das macht die Vorschau vielfach schneller.
            double a = image.VoxelToDisplayValue(0);
            double b = (image.VoxelToDisplayValue(10000) - a) / 10000.0;
            if (b <= 0) { text.AppendLine("Unerwartete HU-Umrechnung des Bildes."); p.Text = text.ToString().TrimEnd(); return p; }
            double rawThreshold = (Settings.LowerHU - a) / b;

            long count = 0;
            int maxRaw = int.MinValue;
            var voxels = new int[image.XSize, image.YSize];
            for (int k = k0; k <= k1; k++)
            {
                image.GetVoxels(k, voxels);
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        int raw = voxels[i, j];
                        if (raw > maxRaw) maxRaw = raw;
                        if (raw >= rawThreshold) count++;
                    }
            }
            double maxHU = image.VoxelToDisplayValue(maxRaw);
            double cm3 = count * image.XRes * image.YRes * image.ZRes / 1000.0;
            text.AppendLine(string.Format("Höchster Wert in der Körperbox: {0:F0} HU", maxHU));
            text.AppendLine(string.Format("Voxel ab Schwelle: {0} (etwa {1:F2} cm³)", count, cm3));

            if (count == 0)
            {
                text.AppendLine("Nichts über der Schwelle – es gibt nichts anzulegen.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            if (ss.Structures.Any(s => s.Id == Settings.OutputId))
            {
                text.AppendLine("Eine Struktur " + Settings.OutputId + " gibt es schon. Bitte löschen oder OutputId ändern.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            p.CanRun = ss.CanAddStructure("CONTROL", Settings.OutputId) && ss.CanRemoveStructure(p.Body);
            if (!p.CanRun) text.AppendLine("Eclipse erlaubt die Änderung nicht (Skript ohne Schreibrecht, Struktursatz gesperrt oder Körperkontur nicht löschbar).");
            p.Text = text.ToString().TrimEnd();
            return p;
        }

        // Schreibt: Körper sichern, Körpersuche mit hoher Schwelle, Ergebnis übernehmen, Körper zurück.
        public static string Build(StructureSet ss, Structure body)
        {
            // 1. Körper sichern (Kontur, ID, HU-Zuweisung) und entfernen.
            string bodyId = body.Id;
            double bodyHU;
            bool bodyHasHU = body.GetAssignedHU(out bodyHU);
            Structure backup = ss.AddStructure("CONTROL", "zTmpBodyCopy");
            backup.SegmentVolume = body.SegmentVolume;
            ss.RemoveStructure(body);

            // 2. Körpersuche mit hoher Schwelle. Alle Nachbearbeitungen aus, damit nur die Schwelle wirkt.
            SearchBodyParameters search = ss.GetDefaultSearchBodyParameters();
            search.LowerHUThreshold = Settings.LowerHU;
            search.KeepLargestParts = false;   // alle Teile behalten (z. B. mehrere Zahnfüllungen)
            search.FillAllCavities = false;
            search.PreCloseOpenings = false;
            search.PreDisconnect = false;
            search.Smoothing = false;
            Structure dense = ss.CreateAndSearchBody(search);

            // 3. Nur das übernehmen, was im alten Körper liegt (Tisch und Lagerungshilfen bleiben draußen).
            Structure result = ss.AddStructure("CONTROL", Settings.OutputId);
            result.SegmentVolume = dense.And(backup);
            result.Comment = string.Format("Voxel ab {0:F0} HU im Körper", Settings.LowerHU);

            // 4. Die Körperstruktur aus der Suche bekommt wieder die alte Kontur, ID und HU-Zuweisung.
            dense.SegmentVolume = backup.SegmentVolume;
            dense.Id = bodyId;
            if (bodyHasHU) dense.SetAssignedHU(bodyHU);
            ss.RemoveStructure(backup);

            if (result.IsEmpty)
            {
                ss.RemoveStructure(result);
                return string.Format("Im Körper liegt kein Voxel ab {0:F0} HU. Keine Struktur angelegt; Körperkontur wiederhergestellt.", Settings.LowerHU);
            }

            var text = new StringBuilder();
            text.AppendLine(string.Format("{0} angelegt: {1:F2} cm³ in {2} Teil(en).", Settings.OutputId, result.Volume, result.GetNumberOfSeparateParts()));
            text.AppendLine("Körperkontur " + bodyId + " wiederhergestellt.");
            if (Settings.AssignHU.HasValue)
            {
                string error;
                if (result.CanSetAssignedHU(out error))
                {
                    result.SetAssignedHU(Settings.AssignHU.Value);
                    text.AppendLine(string.Format("Zugewiesen: {0:F0} HU.", Settings.AssignHU.Value));
                }
                else text.AppendLine("HU-Zuweisung nicht möglich: " + error);
            }
            else text.AppendLine("Material oder HU bitte in Eclipse zuweisen.");
            return text.ToString().TrimEnd();
        }

        // Koordinatenbereich [from, to] in mm → Indexbereich [first, last], auch bei negativer Schrittweite.
        static void IndexRange(double from, double to, double origin, double step, int size, out int first, out int last)
        {
            double a = (from - origin) / step, b = (to - origin) / step;
            first = Clamp((int)Math.Floor(Math.Min(a, b)), size);
            last = Clamp((int)Math.Ceiling(Math.Max(a, b)), size);
        }

        static int Clamp(int value, int size)
        {
            return Math.Max(0, Math.Min(size - 1, value));
        }
    }

    // ---------------------------------------------------------------- Selbsttest ohne Fenster
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            string text;
            try
            {
                if (context.StructureSet == null) text = "FAIL kein Struktursatz im Kontext";
                else
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    HuPreview p = HuStructure.Preview(context.StructureSet);
                    text = (p.CanRun ? "OK " : "STOP ") + p.Text + string.Format("\nDauer Vorschau: {0:F1} s", watch.Elapsed.TotalSeconds);
                }
            }
            catch (Exception e) { text = "FAIL " + e.GetType().Name + ": " + e.Message; }
            Report.Save("acuros-hu-struktur", text);
        }
    }

    internal static class Report
    {
        // Ablage: LogDirectory aus settings.ini neben dem Host-Programm, sonst der Temp-Ordner.
        public static void Save(string name, string text)
        {
            string root = null;
            try
            {
                string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
                if (File.Exists(ini))
                {
                    string line = File.ReadAllLines(ini).FirstOrDefault(l => l.TrimStart().StartsWith("LogDirectory=", StringComparison.OrdinalIgnoreCase));
                    if (line != null) root = Path.Combine(Environment.ExpandEnvironmentVariables(line.Substring(line.IndexOf('=') + 1).Trim()), "diagnostics", "summit");
                }
            }
            catch (Exception) { root = null; }
            if (string.IsNullOrEmpty(root)) root = Path.Combine(Path.GetTempPath(), "ESAPI_KleineHelfer");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, name + "_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt"), text, Encoding.UTF8);
        }
    }
}
