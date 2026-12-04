// =====================================================================================
//  TischEinfuegen.cs – Behandlungstisch als Strukturen in den Struktursatz einfügen
// -------------------------------------------------------------------------------------
//  Kleines Single-file-Skript für Eclipse (ESAPI 16.1 und neuer, getestet mit C# 5).
//  Start: Patient mit Struktursatz öffnen, Tools > Scripts, diese Datei wählen.
//
//  Was es tut:
//    1. Vorschau (nur lesen): Ist ein Tisch möglich? Gibt es schon einen? Wo ist die Körperkontur?
//    2. Nach Ihrer Bestätigung: Eclipse fügt das Tischmodell ein (StructureSet.AddCouchStructures).
//    3. Messung: Abstand zwischen Unterkante des eingefügten Tischmodells und Unterkante
//       des Tisches, der im CT zu sehen ist.
//    4. Optional (Einstellung ExpectedGapMm): Tisch senkrecht verschieben, bis dieser Abstand
//       dem Wert entspricht, den Sie für Ihr CT und Ihren Tisch einmal ausgemessen haben.
//
//  Gespeichert wird nichts automatisch. Prüfen Sie den Tisch im Bild und speichern Sie selbst.
//  Demo-Code, keine klinische Freigabe. Grundlage: der DosimetryHelper von Maximilian Grohmann.
//
//  Aufbau der Datei:
//    Script.Execute   Einstieg, den Eclipse aufruft (Vorschau, Rückfrage, Schreiben)
//    Couch            die eigentliche ESAPI-Logik (Prüfen, Einfügen, Messen, Verschieben)
//    SelfTest         dieselbe Prüfung ohne Fenster und ohne Schreiben, Befund als Textdatei
// =====================================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

// Ohne diese Zeile darf ein Single-file-Skript nichts verändern (BeginModifications wirft dann).
[assembly: ESAPIScript(IsWriteable = true)]

namespace VMS.TPS
{
    // ---------------------------------------------------------------- Einstellungen
    internal static class Settings
    {
        // Name des Tischmodells, wie Eclipse ihn kennt. Die verfügbaren Namen hängen von Ihrer
        // Eclipse-Konfiguration ab. Beispiele aus dem Leipziger Alltag:
        //   "Exact_IGRT_Couch_Top_medium", "BrainLAB_iBeam_Couch_Top", "BrainLAB_iBeam_Couch_H_N_Extension"
        // Weitere Namen: Eclipse > Struktur einfügen > Tischstrukturen, bzw. Reference Guide.
        public const string CouchModel = "Exact_IGRT_Couch_Top_medium";

        // Seitenschienen: RailPosition.In (eingeschoben) oder RailPosition.Out (ausgezogen).
        public static readonly RailPosition RailA = RailPosition.In;
        public static readonly RailPosition RailB = RailPosition.Out;

        // Hounsfield-Einheiten für Oberfläche, Inneres und Schienen. null = Eclipse-Vorgabe des Modells.
        public static readonly double? SurfaceHU = null;
        public static readonly double? InteriorHU = null;
        public static readonly double? RailHU = null;

        // Ab diesem HU-Wert zählt ein Voxel unterhalb des Patienten als „CT-Tisch“.
        public const double CtCouchHU = -300;

        // Abstand in mm zwischen Unterkante Tischmodell und Unterkante CT-Tisch, der bei Ihnen „passt“.
        // 0 = nur messen und anzeigen, nicht verschieben.
        // Den Wert einmal an einem gut sitzenden Fall messen; er hängt von CT-Tisch und Tischmodell ab.
        public static readonly double ExpectedGapMm = 0;

        // Größere Abweichungen als diese gelten als Messfehler, dann wird nicht verschoben.
        public const double MaxShiftMm = 100;
    }

    // ---------------------------------------------------------------- Einstieg für Eclipse
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            StructureSet ss = context.StructureSet;
            if (ss == null)
            {
                MessageBox.Show("Bitte zuerst einen Patienten mit Struktursatz öffnen.", "Tisch einfügen");
                return;
            }

            // Schritt 1: nur lesen und zeigen, was passieren würde.
            CouchCheck check = Couch.Check(ss);
            if (!check.CanAdd)
            {
                MessageBox.Show(check.Text, "Tisch einfügen – nicht möglich", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            MessageBoxResult answer = MessageBox.Show(check.Text + "\n\nTisch jetzt einfügen?",
                "Tisch einfügen – Vorschau", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            // Schritt 2: ab hier wird geschrieben (nur im geöffneten Struktursatz, nicht gespeichert).
            context.Patient.BeginModifications();
            string result = Couch.Insert(ss);
            MessageBox.Show(result + "\n\nNichts ist gespeichert. Bitte im Bild prüfen und in Eclipse speichern oder verwerfen.",
                "Tisch einfügen – Ergebnis");
        }
    }

    // ---------------------------------------------------------------- ESAPI-Logik
    internal class CouchCheck
    {
        public bool CanAdd;
        public string Text;
    }

    internal static class Couch
    {
        // Körperkontur: zuerst über den DICOM-Typ, dann über übliche Namen.
        public static Structure FindBody(StructureSet ss)
        {
            return ss.Structures.FirstOrDefault(s => !s.IsEmpty &&
                       (s.DicomType == "EXTERNAL" || s.DicomType == "BODY"))
                ?? ss.Structures.FirstOrDefault(s => !s.IsEmpty &&
                       (s.Id.ToUpper() == "BODY" || s.Id.ToUpper() == "KÖRPER" || s.Id.ToUpper().Contains("OUTER CONTOUR")));
        }

        // Nur lesen: Lässt Eclipse einen Tisch zu, und was ist schon da?
        public static CouchCheck Check(StructureSet ss)
        {
            var text = new StringBuilder();
            text.AppendLine("Struktursatz: " + ss.Id);
            text.AppendLine("Bildlage: " + ss.Image.ImagingOrientation);
            text.AppendLine("Tischmodell: " + Settings.CouchModel);

            Structure body = FindBody(ss);
            text.AppendLine("Körperkontur: " + (body != null ? body.Id : "nicht gefunden (Messung des Abstands entfällt)"));

            // Vorhandene Tischstrukturen haben den DICOM-Typ SUPPORT.
            List<string> existing = ss.Structures.Where(s => s.DicomType == "SUPPORT").Select(s => s.Id).ToList();
            if (existing.Count > 0) text.AppendLine("Schon vorhanden: " + string.Join(", ", existing));

            string error;
            bool canAdd = ss.CanAddCouchStructures(out error);
            if (!canAdd) text.AppendLine("Eclipse meldet: " + error);

            return new CouchCheck { CanAdd = canAdd && existing.Count == 0, Text = text.ToString().TrimEnd() };
        }

        // Schreibt: Tisch einfügen, Abstand messen, optional verschieben.
        public static string Insert(StructureSet ss)
        {
            IReadOnlyList<Structure> added;
            bool imageResized;
            string error;
            bool ok = ss.AddCouchStructures(Settings.CouchModel, ss.Image.ImagingOrientation,
                Settings.RailA, Settings.RailB, Settings.SurfaceHU, Settings.InteriorHU, Settings.RailHU,
                out added, out imageResized, out error);
            if (!ok) return "Eclipse hat den Tisch nicht eingefügt: " + error;

            var text = new StringBuilder();
            text.AppendLine("Eingefügt: " + string.Join(", ", added.Select(s => s.Id)));
            if (imageResized)
                text.AppendLine("Achtung: Das Bild war zu klein und wurde von Eclipse vergrößert.");

            // Die Oberfläche („CouchSurface“) ist die äußere Hülle des Tischmodells.
            Structure surface = added.FirstOrDefault(s => s.Id.Contains("CouchSurface"));
            Structure body = FindBody(ss);
            if (surface == null || body == null)
            {
                text.AppendLine("Abstand nicht gemessen (keine Tischoberfläche oder keine Körperkontur).");
                return text.ToString().TrimEnd();
            }

            double gap = MeasureGapMm(ss, surface, body);
            if (double.IsNaN(gap))
            {
                text.AppendLine("Kein CT-Tisch unter dem Patienten gefunden (kein Voxel über " + Settings.CtCouchHU + " HU).");
                return text.ToString().TrimEnd();
            }
            text.AppendLine(string.Format("Abstand Unterkante Tischmodell → Unterkante CT-Tisch: {0:F1} mm", gap));

            if (Settings.ExpectedGapMm <= 0)
            {
                text.AppendLine("Nicht verschoben (ExpectedGapMm = 0).");
                return text.ToString().TrimEnd();
            }

            // Verschieben um die Differenz zum erwarteten Abstand (in y, also anterior/posterior).
            double shift = gap - Settings.ExpectedGapMm;
            if (Math.Abs(shift) < 0.5)
                text.AppendLine("Lage passt (Abweichung unter 0,5 mm), nicht verschoben.");
            else if (Math.Abs(shift) > Settings.MaxShiftMm)
                text.AppendLine(string.Format("Abweichung {0:F1} mm ist größer als MaxShiftMm – wohl ein Messfehler, nicht verschoben.", shift));
            else
            {
                ShiftVertically(ss, added, shift);
                text.AppendLine(string.Format("Tisch um {0:F1} mm verschoben.", shift));
            }
            return text.ToString().TrimEnd();
        }

        // Abstand in mm (positiv: CT-Tisch liegt weiter posterior als die Unterkante des Modells).
        // Gemessen in einer Voxelspalte unter der Tischmitte: von posterior nach anterior bis zum
        // ersten Voxel über CtCouchHU; Abbruch, sobald die Spalte die Körperkontur erreicht.
        static double MeasureGapMm(StructureSet ss, Structure surface, Structure body)
        {
            VMS.TPS.Common.Model.API.Image image = ss.Image;
            // DICOM-Patientenkoordinaten: +y zeigt nach posterior. Unterkante = größtes y.
            double modelBottomY = surface.MeshGeometry.Bounds.Y + surface.MeshGeometry.Bounds.SizeY;
            VVector centre = surface.CenterPoint;

            int plane = (int)Math.Round((centre.z - image.Origin.z) / (image.ZRes * image.ZDirection.z));
            int column = (int)Math.Round((centre.x - image.Origin.x) / (image.XRes * image.XDirection.x));
            if (plane < 0 || plane >= image.ZSize || column < 0 || column >= image.XSize) return double.NaN;

            var voxels = new int[image.XSize, image.YSize];
            image.GetVoxels(plane, voxels);
            // Zeilen von posterior (großes y) nach anterior durchgehen. Je nach Bildrichtung ist das
            // die letzte oder die erste Bildzeile.
            bool lastRowIsPosterior = image.YDirection.y > 0;
            for (int n = 0; n < image.YSize; n++)
            {
                int row = lastRowIsPosterior ? image.YSize - 1 - n : n;
                double y = image.Origin.y + row * image.YRes * image.YDirection.y;
                if (body.IsPointInsideSegment(new VVector(centre.x, y, centre.z))) break;   // Patient erreicht
                if (image.VoxelToDisplayValue(voxels[column, row]) > Settings.CtCouchHU)
                    return y - modelBottomY;
            }
            return double.NaN;
        }

        // Verschiebt alle eingefügten Tischstrukturen um shiftMm in y. ESAPI kann Strukturen nicht direkt
        // verschieben; deshalb werden die Konturen Schicht für Schicht in eine neue Struktur kopiert.
        static void ShiftVertically(StructureSet ss, IReadOnlyList<Structure> added, double shiftMm)
        {
            var moved = new List<Structure>();
            foreach (Structure original in added)
            {
                Structure copy = ss.AddStructure("SUPPORT", ShortId(original.Id + "M"));
                for (int z = 0; z < ss.Image.ZSize; z++)
                {
                    foreach (VVector[] contour in original.GetContoursOnImagePlane(z))
                    {
                        var shifted = contour.Select(p => new VVector(p.x, p.y + shiftMm, p.z)).ToArray();
                        copy.AddContourOnImagePlane(shifted, z);
                    }
                }
                double hu;
                if (original.GetAssignedHU(out hu)) copy.SetAssignedHU(hu);   // HU-Zuweisung mitnehmen
                copy.Comment = original.Id + " verschoben um " + shiftMm.ToString("F1") + " mm, " + Settings.CouchModel;
                moved.Add(copy);
            }

            // Oberfläche ist eine Hülle: Das Innere wieder abziehen, falls die Kopie es mit gefüllt hat.
            Structure surface = moved.FirstOrDefault(s => s.Id.Contains("CouchSurface"));
            Structure interior = moved.FirstOrDefault(s => s.Id.Contains("CouchInterior"));
            if (surface != null && interior != null) surface.SegmentVolume = surface.Sub(interior);

            foreach (Structure original in added.ToList()) ss.RemoveStructure(original);
        }

        // Struktur-IDs dürfen höchstens 16 Zeichen haben.
        static string ShortId(string id)
        {
            return id.Length <= 16 ? id : id.Substring(0, 16);
        }
    }

    // ---------------------------------------------------------------- Selbsttest ohne Fenster
    // Für automatische Läufe (z. B. ESAPI-Runner-Hub): nur die Vorschau, kein Schreiben.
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
                    CouchCheck c = Couch.Check(context.StructureSet);
                    text = (c.CanAdd ? "OK " : "STOP ") + c.Text;
                }
            }
            catch (Exception e) { text = "FAIL " + e.GetType().Name + ": " + e.Message; }
            Report.Save("tisch-einfuegen", text);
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
