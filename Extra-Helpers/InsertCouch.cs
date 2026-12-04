// =====================================================================================
//  InsertCouch.cs – add the treatment couch as structures to the structure set
// -------------------------------------------------------------------------------------
//  Small single-file plug-in for Eclipse (ESAPI 16.1 and newer, written in C# 5).
//  Start: open a patient with a structure set, Tools > Scripts, choose this file.
//
//  What it does:
//    1. Preview (read only): Can a couch be added? Is there one already? Where is the body?
//    2. After you confirm: Eclipse adds the couch model (StructureSet.AddCouchStructures).
//    3. Measurement: distance between the bottom edge of the inserted couch model and the
//       bottom edge of the couch that is visible in the CT.
//    4. Optional (setting ExpectedGapMm): shift the couch vertically until this distance
//       matches the value you measured once for your CT couch and couch model.
//
//  Nothing is saved automatically. Check the couch in the image and save it yourself.
//  Demo code, not clinically released. Based on the DosimetryHelper by Maximilian Grohmann.
//
//  Layout of this file:
//    Script.Execute   entry point that Eclipse calls (preview, question, write)
//    Couch            the actual ESAPI logic (check, insert, measure, shift)
//    SelfTest         the same check without a window and without writing; result as a text file
// =====================================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

// Without this line a single-file plug-in may not change anything (BeginModifications throws).
[assembly: ESAPIScript(IsWriteable = true)]

namespace VMS.TPS
{
    // ---------------------------------------------------------------- Settings
    internal static class Settings
    {
        // Name of the couch model as Eclipse knows it. The available names depend on your
        // Eclipse configuration. Examples:
        //   "Exact_IGRT_Couch_Top_medium", "BrainLAB_iBeam_Couch_Top", "BrainLAB_iBeam_Couch_H_N_Extension"
        // More names: Eclipse > Insert New Structure > Couch structures, or the Reference Guide.
        public const string CouchModel = "Exact_IGRT_Couch_Top_medium";

        // Side rails: RailPosition.In (pushed in) or RailPosition.Out (pulled out).
        public static readonly RailPosition RailA = RailPosition.In;
        public static readonly RailPosition RailB = RailPosition.Out;

        // Hounsfield units for surface, interior and rails. null = Eclipse default of the model.
        public static readonly double? SurfaceHU = null;
        public static readonly double? InteriorHU = null;
        public static readonly double? RailHU = null;

        // From this HU value on, a voxel below the patient counts as "CT couch".
        public const double CtCouchHU = -300;

        // Distance in mm between bottom of couch model and bottom of CT couch that is right for you.
        // 0 = only measure and show, do not shift.
        // Measure the value once on a case where the couch sits well; it depends on CT couch and model.
        public static readonly double ExpectedGapMm = 0;

        // Deviations larger than this count as measurement errors; then nothing is shifted.
        public const double MaxShiftMm = 100;
    }

    // ---------------------------------------------------------------- Entry point for Eclipse
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            StructureSet ss = context.StructureSet;
            if (ss == null)
            {
                MessageBox.Show("Please open a patient with a structure set first.", "Insert couch");
                return;
            }

            // Step 1: read only and show what would happen.
            CouchCheck check = Couch.Check(ss);
            if (!check.CanAdd)
            {
                MessageBox.Show(check.Text, "Insert couch – not possible", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            MessageBoxResult answer = MessageBox.Show(check.Text + "\n\nInsert the couch now?",
                "Insert couch – preview", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            // Step 2: from here on the script writes (only in the open structure set, not saved).
            context.Patient.BeginModifications();
            string result = Couch.Insert(ss);
            MessageBox.Show(result + "\n\nNothing has been saved. Please check the image and save or discard in Eclipse.",
                "Insert couch – result");
        }
    }

    // ---------------------------------------------------------------- ESAPI logic
    internal class CouchCheck
    {
        public bool CanAdd;
        public string Text;
    }

    internal static class Couch
    {
        // Body contour: first by DICOM type, then by common names.
        public static Structure FindBody(StructureSet ss)
        {
            return ss.Structures.FirstOrDefault(s => !s.IsEmpty &&
                       (s.DicomType == "EXTERNAL" || s.DicomType == "BODY"))
                ?? ss.Structures.FirstOrDefault(s => !s.IsEmpty &&
                       (s.Id.ToUpper() == "BODY" || s.Id.ToUpper() == "KÖRPER" || s.Id.ToUpper().Contains("OUTER CONTOUR")));
        }

        // Read only: does Eclipse allow a couch, and what is already there?
        public static CouchCheck Check(StructureSet ss)
        {
            var text = new StringBuilder();
            text.AppendLine("Structure set: " + ss.Id);
            text.AppendLine("Patient orientation: " + ss.Image.ImagingOrientation);
            text.AppendLine("Couch model: " + Settings.CouchModel);

            Structure body = FindBody(ss);
            text.AppendLine("Body contour: " + (body != null ? body.Id : "not found (distance will not be measured)"));

            // Existing couch structures have the DICOM type SUPPORT.
            List<string> existing = ss.Structures.Where(s => s.DicomType == "SUPPORT").Select(s => s.Id).ToList();
            if (existing.Count > 0) text.AppendLine("Already present: " + string.Join(", ", existing));

            string error;
            bool canAdd = ss.CanAddCouchStructures(out error);
            if (!canAdd) text.AppendLine("Eclipse reports: " + error);

            return new CouchCheck { CanAdd = canAdd && existing.Count == 0, Text = text.ToString().TrimEnd() };
        }

        // Writes: insert couch, measure distance, shift if configured.
        public static string Insert(StructureSet ss)
        {
            IReadOnlyList<Structure> added;
            bool imageResized;
            string error;
            bool ok = ss.AddCouchStructures(Settings.CouchModel, ss.Image.ImagingOrientation,
                Settings.RailA, Settings.RailB, Settings.SurfaceHU, Settings.InteriorHU, Settings.RailHU,
                out added, out imageResized, out error);
            if (!ok) return "Eclipse did not insert the couch: " + error;

            var text = new StringBuilder();
            text.AppendLine("Inserted: " + string.Join(", ", added.Select(s => s.Id)));
            if (imageResized)
                text.AppendLine("Note: the image was too small and Eclipse enlarged it.");

            // The surface ("CouchSurface") is the outer shell of the couch model.
            Structure surface = added.FirstOrDefault(s => s.Id.Contains("CouchSurface"));
            Structure body = FindBody(ss);
            if (surface == null || body == null)
            {
                text.AppendLine("Distance not measured (no couch surface or no body contour).");
                return text.ToString().TrimEnd();
            }

            double gap = MeasureGapMm(ss, surface, body);
            if (double.IsNaN(gap))
            {
                text.AppendLine("No CT couch found below the patient (no voxel above " + Settings.CtCouchHU + " HU).");
                return text.ToString().TrimEnd();
            }
            text.AppendLine(string.Format("Distance bottom of couch model → bottom of CT couch: {0:F1} mm", gap));

            if (Settings.ExpectedGapMm <= 0)
            {
                text.AppendLine("Not shifted (ExpectedGapMm = 0).");
                return text.ToString().TrimEnd();
            }

            // Shift by the difference to the expected distance (in y, i.e. anterior/posterior).
            double shift = gap - Settings.ExpectedGapMm;
            if (Math.Abs(shift) < 0.5)
                text.AppendLine("Position fits (deviation below 0.5 mm), not shifted.");
            else if (Math.Abs(shift) > Settings.MaxShiftMm)
                text.AppendLine(string.Format("Deviation of {0:F1} mm is larger than MaxShiftMm – probably a measurement error, not shifted.", shift));
            else
            {
                ShiftVertically(ss, added, shift);
                text.AppendLine(string.Format("Couch shifted by {0:F1} mm.", shift));
            }
            return text.ToString().TrimEnd();
        }

        // Distance in mm (positive: the CT couch lies further posterior than the bottom of the model).
        // Measured in one voxel column below the couch centre: from posterior to anterior up to the
        // first voxel above CtCouchHU; stops as soon as the column reaches the body contour.
        static double MeasureGapMm(StructureSet ss, Structure surface, Structure body)
        {
            VMS.TPS.Common.Model.API.Image image = ss.Image;
            // DICOM patient coordinates: +y points posterior. Bottom edge = largest y.
            double modelBottomY = surface.MeshGeometry.Bounds.Y + surface.MeshGeometry.Bounds.SizeY;
            VVector centre = surface.CenterPoint;

            int plane = (int)Math.Round((centre.z - image.Origin.z) / (image.ZRes * image.ZDirection.z));
            int column = (int)Math.Round((centre.x - image.Origin.x) / (image.XRes * image.XDirection.x));
            if (plane < 0 || plane >= image.ZSize || column < 0 || column >= image.XSize) return double.NaN;

            var voxels = new int[image.XSize, image.YSize];
            image.GetVoxels(plane, voxels);
            // Walk the rows from posterior (large y) to anterior. Depending on the image direction
            // this starts at the last or at the first image row.
            bool lastRowIsPosterior = image.YDirection.y > 0;
            for (int n = 0; n < image.YSize; n++)
            {
                int row = lastRowIsPosterior ? image.YSize - 1 - n : n;
                double y = image.Origin.y + row * image.YRes * image.YDirection.y;
                if (body.IsPointInsideSegment(new VVector(centre.x, y, centre.z))) break;   // reached the patient
                if (image.VoxelToDisplayValue(voxels[column, row]) > Settings.CtCouchHU)
                    return y - modelBottomY;
            }
            return double.NaN;
        }

        // Shifts all inserted couch structures by shiftMm in y. ESAPI cannot move structures directly,
        // so the contours are copied slice by slice into a new structure.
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
                if (original.GetAssignedHU(out hu)) copy.SetAssignedHU(hu);   // keep the HU assignment
                copy.Comment = original.Id + " shifted by " + shiftMm.ToString("F1") + " mm, " + Settings.CouchModel;
                moved.Add(copy);
            }

            // The surface is a shell: subtract the interior again in case the copy filled it.
            Structure surface = moved.FirstOrDefault(s => s.Id.Contains("CouchSurface"));
            Structure interior = moved.FirstOrDefault(s => s.Id.Contains("CouchInterior"));
            if (surface != null && interior != null) surface.SegmentVolume = surface.Sub(interior);

            foreach (Structure original in added.ToList()) ss.RemoveStructure(original);
        }

        // Structure IDs may have at most 16 characters.
        static string ShortId(string id)
        {
            return id.Length <= 16 ? id : id.Substring(0, 16);
        }
    }

    // ---------------------------------------------------------------- Self-test without a window
    // For unattended runs (e.g. ESAPI-Runner-Hub): preview only, no writing.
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
                    CouchCheck c = Couch.Check(context.StructureSet);
                    text = (c.CanAdd ? "OK " : "STOP ") + c.Text;
                }
            }
            catch (Exception e) { text = "FAIL " + e.GetType().Name + ": " + e.Message; }
            Report.Save("insert-couch", text);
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
