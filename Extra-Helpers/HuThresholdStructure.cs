// =====================================================================================
//  HuThresholdStructure.cs – structure from all voxels above an HU threshold (e.g. for Acuros)
// -------------------------------------------------------------------------------------
//  Small single-file plug-in for Eclipse (ESAPI 16.1 and newer, written in C# 5).
//  Start: open a patient with a structure set, Tools > Scripts, choose this file.
//
//  Why: Acuros XB calculates with materials. Very dense regions (metal, implants, dental fillings)
//  often lie above the range of the CT calibration curve. You contour them to assign a material or
//  an HU value. This script finds them automatically: all voxels from LowerHU upwards inside the body.
//
//  How: ESAPI has no "threshold brush". The only threshold function is the body search
//  (StructureSet.CreateAndSearchBody). But it always creates the body contour, and it returns an
//  existing body instead of searching again. Therefore:
//    1. save the body contour into a helper structure and remove the body contour,
//    2. run the body search with LowerHUThreshold = LowerHU → finds only the dense regions,
//    3. copy the result (inside the old body) into the new structure "zAcuros",
//    4. restore the body contour (same contour, same ID, same HU assignment).
//  Step 4 technically creates a new body structure. Check it before saving.
//
//  Preview first (read only: counts the voxels above the threshold), then a question, then writing.
//  Demo code, not clinically released. Your physics team decides which threshold and which
//  material fit. Based on the script AcurosStructure by Maximilian Grohmann (threshold 1600 HU).
//
//  Layout of this file:
//    Script.Execute   entry point that Eclipse calls
//    HuStructure      the actual ESAPI logic (count voxels, body search, restore)
//    SelfTest         the same preview without a window and without writing; result as a text file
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
    // ---------------------------------------------------------------- Settings
    internal static class Settings
    {
        // Lower threshold in HU (whole number). Everything from this value upwards (inside the body)
        // goes into the new structure.
        public const int LowerHU = 1600;

        // Name of the new structure (prefix z = helper structure, at most 16 characters).
        public const string OutputId = "zAcuros";

        // Optional: assign this HU value to the new structure. null = assign nothing;
        // then set material or HU yourself in Eclipse.
        public static readonly double? AssignHU = null;
    }

    // ---------------------------------------------------------------- Entry point for Eclipse
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            StructureSet ss = context.StructureSet;
            if (ss == null)
            {
                MessageBox.Show("Please open a patient with a structure set first.", "HU structure");
                return;
            }

            HuPreview preview = HuStructure.Preview(ss);
            if (!preview.CanRun)
            {
                MessageBox.Show(preview.Text, "HU structure – not possible", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (MessageBox.Show(preview.Text + "\n\nCreate structure " + Settings.OutputId + " now?\n(The body contour is removed briefly for this and restored afterwards.)",
                    "HU structure – preview", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            context.Patient.BeginModifications();
            string result = HuStructure.Build(ss, preview.Body);
            MessageBox.Show(result + "\n\nNothing has been saved. Please check the image and save or discard in Eclipse.",
                "HU structure – result");
        }
    }

    // ---------------------------------------------------------------- ESAPI logic
    internal class HuPreview
    {
        public bool CanRun;
        public string Text;
        public Structure Body;
    }

    internal static class HuStructure
    {
        // Read only: how many voxels inside the bounding box of the body lie above the threshold?
        // This is a quick estimate; the box is somewhat larger than the body.
        public static HuPreview Preview(StructureSet ss)
        {
            var p = new HuPreview();
            var text = new StringBuilder();
            VMS.TPS.Common.Model.API.Image image = ss.Image;
            text.AppendLine(string.Format("Threshold: from {0:F0} HU", Settings.LowerHU));

            p.Body = ss.Structures.FirstOrDefault(s => !s.IsEmpty && (s.DicomType == "EXTERNAL" || s.DicomType == "BODY"));
            if (p.Body == null) { text.AppendLine("No body contour (DICOM type EXTERNAL) found."); p.Text = text.ToString().TrimEnd(); return p; }
            text.AppendLine("Body contour: " + p.Body.Id);

            // Image axes must be parallel to the patient axes. The direction may be +1 or −1
            // (e.g. slices from foot to head); small rounding errors are allowed.
            if (Math.Abs(image.XDirection.x) < 0.999 || Math.Abs(image.YDirection.y) < 0.999 || Math.Abs(image.ZDirection.z) < 0.999)
            {
                text.AppendLine("The image is rotated; the preview only handles images parallel to the patient axes.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }

            // Convert the bounding box of the body into voxel indices (index = distance to origin / step).
            var box = p.Body.MeshGeometry.Bounds;
            int i0, i1, j0, j1, k0, k1;
            IndexRange(box.X, box.X + box.SizeX, image.Origin.x, image.XRes * image.XDirection.x, image.XSize, out i0, out i1);
            IndexRange(box.Y, box.Y + box.SizeY, image.Origin.y, image.YRes * image.YDirection.y, image.YSize, out j0, out j1);
            IndexRange(box.Z, box.Z + box.SizeZ, image.Origin.z, image.ZRes * image.ZDirection.z, image.ZSize, out k0, out k1);

            // Read slice by slice: GetVoxels returns raw values, VoxelToDisplayValue turns them into HU.
            // The conversion is linear (HU = a + b · raw). Instead of calling it for every voxel,
            // we convert the threshold once into a raw value and only compare raw values.
            // This makes the preview many times faster.
            double a = image.VoxelToDisplayValue(0);
            double b = (image.VoxelToDisplayValue(10000) - a) / 10000.0;
            if (b <= 0) { text.AppendLine("Unexpected HU conversion of the image."); p.Text = text.ToString().TrimEnd(); return p; }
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
            text.AppendLine(string.Format("Highest value in the body box: {0:F0} HU", maxHU));
            text.AppendLine(string.Format("Voxels at or above threshold: {0} (about {1:F2} cm³)", count, cm3));

            if (count == 0)
            {
                text.AppendLine("Nothing above the threshold – there is nothing to create.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            if (ss.Structures.Any(s => s.Id == Settings.OutputId))
            {
                text.AppendLine("A structure " + Settings.OutputId + " already exists. Please delete it or change OutputId.");
                p.Text = text.ToString().TrimEnd();
                return p;
            }
            p.CanRun = ss.CanAddStructure("CONTROL", Settings.OutputId) && ss.CanRemoveStructure(p.Body);
            if (!p.CanRun) text.AppendLine("Eclipse does not allow the change (script without write access, structure set locked, or body contour cannot be removed).");
            p.Text = text.ToString().TrimEnd();
            return p;
        }

        // Writes: save body, body search with high threshold, take over result, restore body.
        public static string Build(StructureSet ss, Structure body)
        {
            // 1. Save the body (contour, ID, HU assignment) and remove it.
            string bodyId = body.Id;
            double bodyHU;
            bool bodyHasHU = body.GetAssignedHU(out bodyHU);
            Structure backup = ss.AddStructure("CONTROL", "zTmpBodyCopy");
            backup.SegmentVolume = body.SegmentVolume;
            ss.RemoveStructure(body);

            // 2. Body search with high threshold. All post-processing off, so that only the threshold acts.
            SearchBodyParameters search = ss.GetDefaultSearchBodyParameters();
            search.LowerHUThreshold = Settings.LowerHU;
            search.KeepLargestParts = false;   // keep all parts (e.g. several dental fillings)
            search.FillAllCavities = false;
            search.PreCloseOpenings = false;
            search.PreDisconnect = false;
            search.Smoothing = false;
            Structure dense = ss.CreateAndSearchBody(search);

            // 3. Take over only what lies inside the old body (couch and positioning aids stay outside).
            Structure result = ss.AddStructure("CONTROL", Settings.OutputId);
            result.SegmentVolume = dense.And(backup);
            result.Comment = string.Format("Voxels from {0:F0} HU inside the body", Settings.LowerHU);

            // 4. The body structure from the search gets back the old contour, ID and HU assignment.
            dense.SegmentVolume = backup.SegmentVolume;
            dense.Id = bodyId;
            if (bodyHasHU) dense.SetAssignedHU(bodyHU);
            ss.RemoveStructure(backup);

            if (result.IsEmpty)
            {
                ss.RemoveStructure(result);
                return string.Format("No voxel from {0:F0} HU lies inside the body. No structure created; body contour restored.", Settings.LowerHU);
            }

            var text = new StringBuilder();
            text.AppendLine(string.Format("{0} created: {1:F2} cm³ in {2} part(s).", Settings.OutputId, result.Volume, result.GetNumberOfSeparateParts()));
            text.AppendLine("Body contour " + bodyId + " restored.");
            if (Settings.AssignHU.HasValue)
            {
                string error;
                if (result.CanSetAssignedHU(out error))
                {
                    result.SetAssignedHU(Settings.AssignHU.Value);
                    text.AppendLine(string.Format("Assigned: {0:F0} HU.", Settings.AssignHU.Value));
                }
                else text.AppendLine("HU assignment not possible: " + error);
            }
            else text.AppendLine("Please assign material or HU in Eclipse.");
            return text.ToString().TrimEnd();
        }

        // Coordinate range [from, to] in mm → index range [first, last], also for a negative step.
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
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    HuPreview p = HuStructure.Preview(context.StructureSet);
                    text = (p.CanRun ? "OK " : "STOP ") + p.Text + string.Format("\nPreview duration: {0:F1} s", watch.Elapsed.TotalSeconds);
                }
            }
            catch (Exception e) { text = "FAIL " + e.GetType().Name + ": " + e.Message; }
            Report.Save("hu-threshold-structure", text);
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
