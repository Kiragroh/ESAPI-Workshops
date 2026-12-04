// =====================================================================================
//  MarkerKreuz.cs – Lasermarkierungen eines Markers als 3D-Struktur auf der Haut zeigen
// -------------------------------------------------------------------------------------
//  Kleines Single-file-Skript für Eclipse (ESAPI 16.1 und neuer, getestet mit C# 5).
//  Start: Patient mit Struktursatz öffnen, Tools > Scripts, diese Datei wählen.
//
//  Idee: Die Raumlaser bilden am Marker (z. B. Referenzpunkt der Lagerung, DICOM-Typ MARKER oder
//  ISOCENTER) ein Kreuz. Wo dieses Kreuz die Haut trifft, sitzen die Hautmarkierungen.
//  Das Skript baut genau diese Stellen als Struktur „zMarker3D“:
//    1. zwei schmale Balken durch den Marker, einer links–rechts, einer anterior–posterior,
//       jeweils über die ganze Bildbreite und wenige Millimeter dick (in z);
//    2. ein dünner Ring außen um die Körperkontur;
//    3. Schnitt aus Balken und Ring = vier kleine Flecken auf der Haut (links, rechts, vorn, hinten).
//  In 3D-Ansicht und DRR sieht man so, wo die Markierungen am Patienten liegen.
//
//  Vorschau zuerst (nur lesen), dann Rückfrage, dann schreiben. Nichts wird automatisch gespeichert.
//  Demo-Code, keine klinische Freigabe. Grundlage: der DosimetryHelper von Maximilian Grohmann.
//
//  Aufbau der Datei:
//    Script.Execute   Einstieg, den Eclipse aufruft
//    MarkerCross      die eigentliche ESAPI-Logik (Marker finden, Balken, Ring, Schnitt)
//    SelfTest         dieselbe Vorschau ohne Fenster und ohne Schreiben, Befund als Textdatei
// =====================================================================================
using System;
using System.Collections.Generic;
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
        // Leer = der einzige Marker im Struktursatz. Bei mehreren Markern hier die ID eintragen.
        public const string MarkerId = "";

        // Name der neuen Struktur (Präfix z = Hilfsstruktur, höchstens 16 Zeichen).
        public const string OutputId = "zMarker3D";

        // Breite der Balken (quer zur Laserlinie) und Dicke in Kopf-Fuß-Richtung, jeweils in mm.
        public const double BarWidthMm = 10;
        public const double BarThicknessMm = 10;

        // Dicke des Rings außen um die Körperkontur in mm (so tief „steht“ die Markierung ab).
        public const double SkinRingMm = 5;
    }

    // ---------------------------------------------------------------- Einstieg für Eclipse
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            StructureSet ss = context.StructureSet;
            if (ss == null)
            {
                MessageBox.Show("Bitte zuerst einen Patienten mit Struktursatz öffnen.", "Marker-Kreuz");
                return;
            }

            MarkerPreview preview = MarkerCross.Preview(ss);
            if (!preview.CanRun)
            {
                MessageBox.Show(preview.Text, "Marker-Kreuz – nicht möglich", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (MessageBox.Show(preview.Text + "\n\nStruktur " + Settings.OutputId + " jetzt anlegen?", "Marker-Kreuz – Vorschau",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            context.Patient.BeginModifications();
            string result = MarkerCross.Build(ss, preview);
            MessageBox.Show(result + "\n\nNichts ist gespeichert. Bitte im Bild prüfen und in Eclipse speichern oder verwerfen.",
                "Marker-Kreuz – Ergebnis");
        }
    }

    // ---------------------------------------------------------------- ESAPI-Logik
    internal class MarkerPreview
    {
        public bool CanRun;
        public string Text;
        public Structure Marker;
        public Structure Body;
        public List<int> Planes = new List<int>();   // Bildebenen, auf denen die Balken liegen
    }

    internal static class MarkerCross
    {
        // Nur lesen: Marker, Körperkontur, Bildlage und betroffene Schichten bestimmen.
        public static MarkerPreview Preview(StructureSet ss)
        {
            var p = new MarkerPreview();
            var text = new StringBuilder();
            VMS.TPS.Common.Model.API.Image image = ss.Image;

            // Punkte (POIs) sind in ESAPI Strukturen mit DICOM-Typ MARKER oder ISOCENTER.
            List<Structure> markers = ss.Structures.Where(s => s.DicomType == "MARKER" || s.DicomType == "ISOCENTER").ToList();
            if (Settings.MarkerId.Length > 0) markers = markers.Where(s => s.Id == Settings.MarkerId).ToList();
            if (markers.Count != 1)
            {
                text.AppendLine(markers.Count == 0
                    ? "Kein Marker gefunden (DICOM-Typ MARKER oder ISOCENTER" + (Settings.MarkerId.Length > 0 ? ", ID " + Settings.MarkerId : "") + ")."
                    : "Mehrere Marker gefunden: " + string.Join(", ", markers.Select(s => s.Id)) + ". Bitte MarkerId oben im Skript eintragen.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            p.Marker = markers[0];
            VVector m = p.Marker.CenterPoint;
            text.AppendLine(string.Format("Marker: {0} bei x = {1:F1} cm, y = {2:F1} cm, z = {3:F1} cm (DICOM-Koordinaten)",
                p.Marker.Id, m.x / 10, m.y / 10, m.z / 10));

            p.Body = ss.Structures.FirstOrDefault(s => !s.IsEmpty && (s.DicomType == "EXTERNAL" || s.DicomType == "BODY"));
            if (p.Body == null) { text.AppendLine("Keine Körperkontur (DICOM-Typ EXTERNAL) gefunden."); p.Text = text.ToString().TrimEnd(); return p; }
            text.AppendLine("Körperkontur: " + p.Body.Id + (p.Body.IsPointInsideSegment(m) ? "" : "  (Achtung: Marker liegt außerhalb)"));

            // Die Balken werden als achsparallele Rechtecke gezeichnet. Das geht nur, wenn die Bildachsen
            // parallel zu den Patientenachsen liegen (Richtung +1 oder −1, kleine Rundungsfehler erlaubt).
            if (Math.Abs(image.XDirection.x) < 0.999 || Math.Abs(image.YDirection.y) < 0.999 || Math.Abs(image.ZDirection.z) < 0.999)
            {
                text.AppendLine("Das Bild ist gedreht; dieses Beispiel rechnet nur mit Bildern parallel zu den Patientenachsen.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }

            // Alle Schichten, deren Mitte höchstens halbe Balkendicke vom Marker entfernt ist.
            for (int k = 0; k < image.ZSize; k++)
                if (Math.Abs(image.Origin.z + k * image.ZRes * image.ZDirection.z - m.z) <= Settings.BarThicknessMm / 2 + 1e-3) p.Planes.Add(k);
            if (p.Planes.Count == 0)
            {
                text.AppendLine("Der Marker liegt außerhalb des Bildes in Kopf-Fuß-Richtung.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            text.AppendLine(string.Format("Schichten: {0} (Schichtabstand {1:F1} mm)", p.Planes.Count, image.ZRes));

            if (ss.Structures.Any(s => s.Id == Settings.OutputId))
            {
                text.AppendLine("Eine Struktur " + Settings.OutputId + " gibt es schon. Bitte löschen oder OutputId ändern.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            p.CanRun = ss.CanAddStructure("CONTROL", Settings.OutputId);
            if (!p.CanRun) text.AppendLine("Eclipse erlaubt hier keine neue Struktur (Skript ohne Schreibrecht oder Struktursatz gesperrt).");
            p.Text = text.ToString().TrimEnd();
            return p;
        }

        // Schreibt: Balken, Ring, Schnitt. Hilfsstrukturen werden am Ende wieder entfernt.
        public static string Build(StructureSet ss, MarkerPreview p)
        {
            VMS.TPS.Common.Model.API.Image image = ss.Image;
            VVector m = p.Marker.CenterPoint;
            double w = Settings.BarWidthMm / 2;

            // Bildgrenzen in mm (Origin ist die Mitte des ersten Voxels), mit 1 mm Abstand zum Rand.
            double x0, x1, y0, y1;
            Extent(image.Origin.x, image.XRes * image.XDirection.x, image.XSize, out x0, out x1);
            Extent(image.Origin.y, image.YRes * image.YDirection.y, image.YSize, out y0, out y1);

            // Zwei getrennte Strukturen, weil sich überlappende Konturen in derselben Struktur
            // gegenseitig aufheben würden (Eclipse rechnet dann „entweder–oder“).
            Structure barLR = ss.AddStructure("CONTROL", "zTmpBarLR");   // links–rechts
            Structure barAP = ss.AddStructure("CONTROL", "zTmpBarAP");   // anterior–posterior
            foreach (int k in p.Planes)
            {
                barLR.AddContourOnImagePlane(Rectangle(x0, m.y - w, x1, m.y + w), k);
                barAP.AddContourOnImagePlane(Rectangle(m.x - w, y0, m.x + w, y1), k);
            }

            // Ring außen um die Haut: Körper plus Rand, minus Körper.
            Structure ring = ss.AddStructure("CONTROL", "zTmpSkinRing");
            ring.SegmentVolume = p.Body.Margin(Settings.SkinRingMm).Sub(p.Body.SegmentVolume);

            // Kreuz = beide Balken; Markierungen = Kreuz geschnitten mit dem Ring.
            Structure result = ss.AddStructure("CONTROL", Settings.OutputId);
            result.SegmentVolume = barLR.Or(barAP).And(ring.SegmentVolume);
            result.Comment = "Lasermarkierungen am Marker " + p.Marker.Id;

            ss.RemoveStructure(barLR);
            ss.RemoveStructure(barAP);
            ss.RemoveStructure(ring);

            // Kontrolle: Bei einem Marker im Körper erwartet man genau vier Flecken.
            int parts = result.IsEmpty ? 0 : result.GetNumberOfSeparateParts();
            string check = parts == 4 ? "4 Teile wie erwartet (links, rechts, vorn, hinten)."
                                      : "Achtung: " + parts + " Teile statt 4. Bitte im Bild prüfen (Marker außerhalb? Körperkontur offen?).";
            return string.Format("{0} angelegt: {1:F2} cm³. {2}", Settings.OutputId, result.Volume, check);
        }

        // Kleinste und größte Koordinate einer Bildachse in mm, 1 mm vom Rand entfernt.
        // step ist Voxelgröße mal Richtung und darf negativ sein.
        static void Extent(double origin, double step, int size, out double min, out double max)
        {
            double a = origin - step / 2, b = origin + (size - 0.5) * step;
            min = Math.Min(a, b) + 1;
            max = Math.Max(a, b) - 1;
        }

        // Rechteck als Kontur (vier Eckpunkte in mm). Die z-Koordinate ignoriert ESAPI hier.
        static VVector[] Rectangle(double xa, double ya, double xb, double yb)
        {
            return new[] { new VVector(xa, ya, 0), new VVector(xb, ya, 0), new VVector(xb, yb, 0), new VVector(xa, yb, 0) };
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
                    MarkerPreview p = MarkerCross.Preview(context.StructureSet);
                    text = (p.CanRun ? "OK " : "STOP ") + p.Text;
                }
            }
            catch (Exception e) { text = "FAIL " + e.GetType().Name + ": " + e.Message; }
            Report.Save("marker-kreuz", text);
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
