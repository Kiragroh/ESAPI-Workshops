// =====================================================================================
//  MarkerCross.cs – show the laser marks of a marker as a 3D structure on the skin
// -------------------------------------------------------------------------------------
//  Small single-file plug-in for Eclipse (ESAPI 16.1 and newer, written in C# 5).
//  Start: open a patient with a structure set, Tools > Scripts, choose this file.
//
//  Idea: the room lasers form a cross at the marker (e.g. the set-up reference point, DICOM type
//  MARKER or ISOCENTER). Where this cross meets the skin, the skin marks are placed.
//  The script builds exactly these spots as the structure "zMarker3D":
//    1. two narrow bars through the marker, one left–right, one anterior–posterior,
//       each across the full image width and a few millimetres thick (in z);
//    2. a thin ring just outside the body contour;
//    3. intersection of bars and ring = four small spots on the skin (left, right, front, back).
//  In the 3D view and in a DRR you can then see where the marks sit on the patient.
//
//  Preview first (read only), then a question, then writing. Nothing is saved automatically.
//  Demo code, not clinically released. Based on the DosimetryHelper by Maximilian Grohmann.
//
//  Layout of this file:
//    Script.Execute   entry point that Eclipse calls
//    MarkerCross      the actual ESAPI logic (find marker, bars, ring, intersection)
//    SelfTest         the same preview without a window and without writing; result as a text file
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
    // ---------------------------------------------------------------- Settings
    internal static class Settings
    {
        // Empty = the only marker in the structure set. With several markers, enter the ID here.
        public const string MarkerId = "";

        // Name of the new structure (prefix z = helper structure, at most 16 characters).
        public const string OutputId = "zMarker3D";

        // Width of the bars (across the laser line) and thickness in head–foot direction, in mm.
        public const double BarWidthMm = 10;
        public const double BarThicknessMm = 10;

        // Thickness of the ring outside the body contour in mm (how far the mark "stands out").
        public const double SkinRingMm = 5;
    }

    // ---------------------------------------------------------------- Entry point for Eclipse
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            StructureSet ss = context.StructureSet;
            if (ss == null)
            {
                MessageBox.Show("Please open a patient with a structure set first.", "Marker cross");
                return;
            }

            MarkerPreview preview = MarkerCross.Preview(ss);
            if (!preview.CanRun)
            {
                MessageBox.Show(preview.Text, "Marker cross – not possible", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (MessageBox.Show(preview.Text + "\n\nCreate structure " + Settings.OutputId + " now?", "Marker cross – preview",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            context.Patient.BeginModifications();
            string result = MarkerCross.Build(ss, preview);
            MessageBox.Show(result + "\n\nNothing has been saved. Please check the image and save or discard in Eclipse.",
                "Marker cross – result");
        }
    }

    // ---------------------------------------------------------------- ESAPI logic
    internal class MarkerPreview
    {
        public bool CanRun;
        public string Text;
        public Structure Marker;
        public Structure Body;
        public List<int> Planes = new List<int>();   // image planes that the bars lie on
    }

    internal static class MarkerCross
    {
        // Read only: determine marker, body contour, image orientation and affected slices.
        public static MarkerPreview Preview(StructureSet ss)
        {
            var p = new MarkerPreview();
            var text = new StringBuilder();
            VMS.TPS.Common.Model.API.Image image = ss.Image;

            // Points (POIs) are structures in ESAPI, with DICOM type MARKER or ISOCENTER.
            List<Structure> markers = ss.Structures.Where(s => s.DicomType == "MARKER" || s.DicomType == "ISOCENTER").ToList();
            if (Settings.MarkerId.Length > 0) markers = markers.Where(s => s.Id == Settings.MarkerId).ToList();
            if (markers.Count != 1)
            {
                text.AppendLine(markers.Count == 0
                    ? "No marker found (DICOM type MARKER or ISOCENTER" + (Settings.MarkerId.Length > 0 ? ", ID " + Settings.MarkerId : "") + ")."
                    : "Several markers found: " + string.Join(", ", markers.Select(s => s.Id)) + ". Please enter MarkerId at the top of the script.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            p.Marker = markers[0];
            VVector m = p.Marker.CenterPoint;
            text.AppendLine(string.Format("Marker: {0} at x = {1:F1} cm, y = {2:F1} cm, z = {3:F1} cm (DICOM coordinates)",
                p.Marker.Id, m.x / 10, m.y / 10, m.z / 10));

            p.Body = ss.Structures.FirstOrDefault(s => !s.IsEmpty && (s.DicomType == "EXTERNAL" || s.DicomType == "BODY"));
            if (p.Body == null) { text.AppendLine("No body contour (DICOM type EXTERNAL) found."); p.Text = text.ToString().TrimEnd(); return p; }
            text.AppendLine("Body contour: " + p.Body.Id + (p.Body.IsPointInsideSegment(m) ? "" : "  (note: marker lies outside)"));

            // The bars are drawn as axis-aligned rectangles. This only works if the image axes are
            // parallel to the patient axes (direction +1 or −1, small rounding errors allowed).
            if (Math.Abs(image.XDirection.x) < 0.999 || Math.Abs(image.YDirection.y) < 0.999 || Math.Abs(image.ZDirection.z) < 0.999)
            {
                text.AppendLine("The image is rotated; this example only handles images parallel to the patient axes.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }

            // All slices whose centre is at most half a bar thickness away from the marker.
            for (int k = 0; k < image.ZSize; k++)
                if (Math.Abs(image.Origin.z + k * image.ZRes * image.ZDirection.z - m.z) <= Settings.BarThicknessMm / 2 + 1e-3) p.Planes.Add(k);
            if (p.Planes.Count == 0)
            {
                text.AppendLine("The marker lies outside the image in head–foot direction.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            text.AppendLine(string.Format("Slices: {0} (slice spacing {1:F1} mm)", p.Planes.Count, image.ZRes));

            if (ss.Structures.Any(s => s.Id == Settings.OutputId))
            {
                text.AppendLine("A structure " + Settings.OutputId + " already exists. Please delete it or change OutputId.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            p.CanRun = ss.CanAddStructure("CONTROL", Settings.OutputId);
            if (!p.CanRun) text.AppendLine("Eclipse does not allow a new structure here (script without write access or structure set locked).");
            p.Text = text.ToString().TrimEnd();
            return p;
        }

        // Writes: bars, ring, intersection. Helper structures are removed again at the end.
        public static string Build(StructureSet ss, MarkerPreview p)
        {
            VMS.TPS.Common.Model.API.Image image = ss.Image;
            VVector m = p.Marker.CenterPoint;
            double w = Settings.BarWidthMm / 2;

            // Image limits in mm (Origin is the centre of the first voxel), 1 mm inside the edge.
            double x0, x1, y0, y1;
            Extent(image.Origin.x, image.XRes * image.XDirection.x, image.XSize, out x0, out x1);
            Extent(image.Origin.y, image.YRes * image.YDirection.y, image.YSize, out y0, out y1);

            // Two separate structures, because overlapping contours in the same structure would
            // cancel each other out (Eclipse treats them as "either–or").
            Structure barLR = ss.AddStructure("CONTROL", "zTmpBarLR");   // left–right
            Structure barAP = ss.AddStructure("CONTROL", "zTmpBarAP");   // anterior–posterior
            foreach (int k in p.Planes)
            {
                barLR.AddContourOnImagePlane(Rectangle(x0, m.y - w, x1, m.y + w), k);
                barAP.AddContourOnImagePlane(Rectangle(m.x - w, y0, m.x + w, y1), k);
            }

            // Ring outside the skin: body plus margin, minus body.
            Structure ring = ss.AddStructure("CONTROL", "zTmpSkinRing");
            ring.SegmentVolume = p.Body.Margin(Settings.SkinRingMm).Sub(p.Body.SegmentVolume);

            // Cross = both bars; marks = cross intersected with the ring.
            Structure result = ss.AddStructure("CONTROL", Settings.OutputId);
            result.SegmentVolume = barLR.Or(barAP).And(ring.SegmentVolume);
            result.Comment = "Laser marks at marker " + p.Marker.Id;

            ss.RemoveStructure(barLR);
            ss.RemoveStructure(barAP);
            ss.RemoveStructure(ring);

            // Check: with a marker inside the body you expect exactly four spots.
            int parts = result.IsEmpty ? 0 : result.GetNumberOfSeparateParts();
            string check = parts == 4 ? "4 parts as expected (left, right, front, back)."
                                      : "Note: " + parts + " parts instead of 4. Please check the image (marker outside? body contour open?).";
            return string.Format("{0} created: {1:F2} cm³. {2}", Settings.OutputId, result.Volume, check);
        }

        // Smallest and largest coordinate of an image axis in mm, 1 mm inside the edge.
        // step is voxel size times direction and may be negative.
        static void Extent(double origin, double step, int size, out double min, out double max)
        {
            double a = origin - step / 2, b = origin + (size - 0.5) * step;
            min = Math.Min(a, b) + 1;
            max = Math.Max(a, b) - 1;
        }

        // Rectangle as a contour (four corner points in mm). ESAPI ignores the z coordinate here.
        static VVector[] Rectangle(double xa, double ya, double xb, double yb)
        {
            return new[] { new VVector(xa, ya, 0), new VVector(xb, ya, 0), new VVector(xb, yb, 0), new VVector(xa, yb, 0) };
        }
    }

    // ---------------------------------------------------------------- Self-test without a window
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            string text;
            try
            {
                if (context.StructureSet == null) text = "FAIL no structure set in context";
                else
                {
                    MarkerPreview p = MarkerCross.Preview(context.StructureSet);
                    text = (p.CanRun ? "OK " : "STOP ") + p.Text;
                }
            }
            catch (Exception e) { text = "FAIL " + e.GetType().Name + ": " + e.Message; }
            Report.Save("marker-cross", text);
        }
    }

    internal static class Report
    {
        // Location: LogDirectory from a settings.ini next to the host program, otherwise the temp folder.
        public static void Save(string name, string text)
        {
            string root = null;
            try
            {
                string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
                if (File.Exists(ini))
                {
                    string line = File.ReadAllLines(ini).FirstOrDefault(l => l.TrimStart().StartsWith("LogDirectory=", StringComparison.OrdinalIgnoreCase));
                    if (line != null) root = Path.Combine(Environment.ExpandEnvironmentVariables(line.Substring(line.IndexOf('=') + 1).Trim()), "diagnostics", "extra-helpers");
                }
            }
            catch (Exception) { root = null; }
            if (string.IsNullOrEmpty(root)) root = Path.Combine(Path.GetTempPath(), "ESAPI_ExtraHelpers");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, name + "_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt"), text, Encoding.UTF8);
        }
    }
}
