////////////////////////////////////////////////////////////////////////////////
// PatientDataDiscovery.cs
//
// ESAPI Single-File Plugin – "Discovery-API"
// Durchläuft alle Daten eines geöffneten Patienten und schreibt eine
// Semikolon-separierte CSV mit UIDs, Modalitäten, Dates, Comments
// und dem benötigten movescu-Export-Befehl.
//
// Ausgabe: CSV-Datei + WPF-Fenster mit Zusammenfassung
//
// Autor: MG / Antigravity
// Datum:  2026-05-20
////////////////////////////////////////////////////////////////////////////////

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

namespace VMS.TPS
{
    public class Script
    {
        public Script() { }

        // ── Workshop-Beispielwerte für die erzeugten Export-Befehle ──
        private const string AET = "DEMO_SCU";
        private const string AEC = "DEMO_DB";
        private const string AEM = "DEMO_FILE";
        private const string SERVER_IP = "192.0.2.20";
        private const int SERVER_PORT = 11112;

        // ── CSV-Ausgabepfad ──
        private static readonly string CSV_OUTPUT_DIR = Path.GetTempPath();

        // ── movescu-Vorlage ──
        private static string MoveScu(string level, string tag, string uid)
        {
            return string.Format(
                "movescu -v -aet {0} -aec {1} -aem {2} -S -k \"0008,0052={3}\" -k \"{4}={5}\" {6} {7}",
                AET, AEC, AEM, level, tag, uid, SERVER_IP, SERVER_PORT);
        }

        // ── CSV-Zeile ──
        private class CsvRow
        {
            public string Ebene;
            public string Objekt;
            public string Id;
            public string UID;
            public string Modalitaet;
            public string Datum;
            public string Comment;
            public string Details;
            public string ExportBefehl;

            public string ToLine()
            {
                // Semikolon-Trennung; Felder mit Semikolon/Newline escapen
                return string.Join(";", new[]
                {
                    Esc(Ebene), Esc(Objekt), Esc(Id), Esc(UID),
                    Esc(Modalitaet), Esc(Datum), Esc(Comment),
                    Esc(Details), Esc(ExportBefehl)
                });
            }

            private static string Esc(string s)
            {
                if (string.IsNullOrEmpty(s)) return "";
                if (s.Contains(";") || s.Contains("\"") || s.Contains("\n"))
                    return "\"" + s.Replace("\"", "\"\"") + "\"";
                return s;
            }
        }

        // ══════════════════════════════════════════════════════════════
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Execute(ScriptContext context, Window window)
        {
            if (context.Patient == null)
            {
                MessageBox.Show("Kein Patient geöffnet.", "PatientDataDiscovery");
                return;
            }

            Patient pat = context.Patient;
            List<CsvRow> rows = new List<CsvRow>();

            // ─────────── 1. Patient ───────────
            rows.Add(new CsvRow
            {
                Ebene = "Patient",
                Objekt = "Patient",
                Id = pat.Id,
                Modalitaet = "",
                Datum = pat.CreationDateTime.HasValue ? pat.CreationDateTime.Value.ToString("yyyy-MM-dd HH:mm") : "",
                Comment = "",
                Details = string.Format("Name={0}; Sex={1}; DOB={2}; Hospital={3}",
                    Safe(() => pat.Name),
                    Safe(() => pat.Sex),
                    pat.DateOfBirth.HasValue ? pat.DateOfBirth.Value.ToString("yyyy-MM-dd") : "",
                    Safe(() => pat.Hospital != null ? pat.Hospital.Id : "")),
                ExportBefehl = ""
            });

            // ─────────── 2. Studies → Series → Images ───────────
            foreach (Study study in pat.Studies)
            {
                rows.Add(new CsvRow
                {
                    Ebene = "Study",
                    Objekt = "Study",
                    Id = Safe(() => study.Id),
                    UID = Safe(() => study.UID),
                    Modalitaet = "",
                    Datum = study.CreationDateTime.HasValue ? study.CreationDateTime.Value.ToString("yyyy-MM-dd HH:mm") : "",
                    Comment = Safe(() => study.Comment),
                    Details = string.Format("Name={0}", Safe(() => study.Name)),
                    ExportBefehl = ""
                });

                foreach (Series ser in study.Series)
                {
                    string mod = Safe(() => ser.Modality.ToString());

                    rows.Add(new CsvRow
                    {
                        Ebene = "Series",
                        Objekt = string.Format("Study[{0}].Series", Safe(() => study.Id)),
                        Id = Safe(() => ser.Id),
                        UID = Safe(() => ser.UID),
                        Modalitaet = mod,
                        Datum = "",
                        Comment = Safe(() => ser.Comment),
                        Details = string.Format("FOR={0}; ImageCount={1}",
                            Safe(() => ser.FOR),
                            Safe(() => ser.Images.Count().ToString())),
                        ExportBefehl = !string.IsNullOrEmpty(Safe(() => ser.UID))
                            ? MoveScu("SERIES", "0020,000E", ser.UID)
                            : ""
                    });

                    int imgIdx = 0;
                    foreach (VMS.TPS.Common.Model.API.Image img in ser.Images)
                    {
                        imgIdx++;
                        if (imgIdx > 5)
                        {
                            // Nur erste 5 Images pro Serie auflisten, Rest zusammenfassen
                            if (imgIdx == 6)
                            {
                                rows.Add(new CsvRow
                                {
                                    Ebene = "Image",
                                    Objekt = string.Format("Series[{0}].Images", Safe(() => ser.Id)),
                                    Id = string.Format("... +{0} weitere", ser.Images.Count() - 5),
                                    Modalitaet = mod,
                                    Details = "Zusammenfassung – vollständiger Export über Series-UID",
                                    ExportBefehl = MoveScu("SERIES", "0020,000E", ser.UID)
                                });
                            }
                            continue;
                        }

                        rows.Add(new CsvRow
                        {
                            Ebene = "Image",
                            Objekt = string.Format("Series[{0}].Images", Safe(() => ser.Id)),
                            Id = Safe(() => img.Id),
                            UID = Safe(() => img.UID),
                            Modalitaet = mod,
                            Datum = img.CreationDateTime.HasValue ? img.CreationDateTime.Value.ToString("yyyy-MM-dd HH:mm") : "",
                            Comment = Safe(() => img.Comment),
                            Details = string.Format("ImageType={0}; Size={1}x{2}x{3}; Res={4}x{5}x{6}mm",
                                Safe(() => img.ImageType),
                                Safe(() => img.XSize.ToString()),
                                Safe(() => img.YSize.ToString()),
                                Safe(() => img.ZSize.ToString()),
                                Safe(() => Math.Round(img.XRes, 2).ToString()),
                                Safe(() => Math.Round(img.YRes, 2).ToString()),
                                Safe(() => Math.Round(img.ZRes, 2).ToString())),
                            ExportBefehl = !string.IsNullOrEmpty(Safe(() => img.UID))
                                ? MoveScu("IMAGE", "0008,0018", img.UID)
                                : ""
                        });
                    }
                }
            }

            // ─────────── 3. StructureSets ───────────
            foreach (StructureSet ss in pat.StructureSets)
            {
                string ssImgInfo = "";
                string ssSeriesExport = "";
                try
                {
                    if (ss.Image != null)
                    {
                        ssImgInfo = string.Format("Image={0}; ImageDate={1}",
                            ss.Image.Id,
                            ss.Image.CreationDateTime.HasValue ? ss.Image.CreationDateTime.Value.ToString("yyyy-MM-dd") : "");
                        if (ss.Image.Series != null)
                            ssSeriesExport = MoveScu("SERIES", "0020,000E", ss.Image.Series.UID);
                    }
                }
                catch { }

                rows.Add(new CsvRow
                {
                    Ebene = "StructureSet",
                    Objekt = "Patient.StructureSets",
                    Id = Safe(() => ss.Id),
                    UID = Safe(() => ss.UID),
                    Modalitaet = "RTSTRUCT",
                    Datum = "",
                    Comment = Safe(() => ss.Comment),
                    Details = string.Format("{0}; StructureCount={1}",
                        ssImgInfo,
                        Safe(() => ss.Structures.Count().ToString())),
                    ExportBefehl = !string.IsNullOrEmpty(Safe(() => ss.UID))
                        ? MoveScu("IMAGE", "0008,0018", ss.UID) + "  |  CT: " + ssSeriesExport
                        : ""
                });

                // Strukturen kurz auflisten (nur Zusammenfassung)
                try
                {
                    var structs = ss.Structures
                        .Where(s => s != null && !s.IsEmpty)
                        .Select(s => string.Format("{0}({1},{2:0.#}cc)", s.Id, s.DicomType, s.Volume))
                        .ToList();

                    if (structs.Count > 0)
                    {
                        rows.Add(new CsvRow
                        {
                            Ebene = "Structures",
                            Objekt = string.Format("StructureSet[{0}]", Safe(() => ss.Id)),
                            Id = string.Format("{0} Strukturen", structs.Count),
                            Details = string.Join(", ", structs.Take(20).ToArray())
                                + (structs.Count > 20 ? string.Format(" ... +{0} weitere", structs.Count - 20) : "")
                        });
                    }
                }
                catch { }
            }

            // ─────────── 4. Courses → PlanSetups → Beams, Dose ───────────
            foreach (Course course in pat.Courses)
            {
                rows.Add(new CsvRow
                {
                    Ebene = "Course",
                    Objekt = "Patient.Courses",
                    Id = Safe(() => course.Id),
                    Datum = course.StartDateTime.HasValue ? course.StartDateTime.Value.ToString("yyyy-MM-dd") : "",
                    Comment = Safe(() => course.Comment),
                    Details = string.Format("Status={0}; Intent={1}; Plans={2}; PlanSums={3}",
                        Safe(() => course.ClinicalStatus.ToString()),
                        Safe(() => course.Intent),
                        Safe(() => course.PlanSetups.Count().ToString()),
                        Safe(() => course.PlanSums.Count().ToString()))
                });

                // ── PlanSetups ──
                foreach (PlanSetup ps in course.PlanSetups)
                {
                    string technik = "";
                    string linac = "";
                    int beamCount = 0;
                    string energies = "";
                    try
                    {
                        var txBeams = ps.Beams.Where(x => !x.IsSetupField).ToList();
                        beamCount = txBeams.Count;
                        if (txBeams.Any())
                        {
                            bool hasVMAT = txBeams.Any(b => b.MLCPlanType.ToString().ToLower() == "vmat");
                            bool hasStatic = txBeams.Any(b => b.MLCPlanType.ToString().ToLower() == "static");
                            technik = hasVMAT && hasStatic ? "Hybrid"
                                : hasVMAT ? "VMAT"
                                : hasStatic ? "Static"
                                : txBeams.First().MLCPlanType.ToString();

                            linac = txBeams.First().TreatmentUnit != null
                                ? txBeams.First().TreatmentUnit.Id : "";

                            energies = string.Join("/",
                                txBeams.Select(b => Safe(() => b.EnergyModeDisplayName))
                                       .Distinct().ToArray());
                        }
                    }
                    catch { }

                    string doseInfo = "";
                    string doseExport = "";
                    try
                    {
                        if (ps.Dose != null)
                        {
                            doseInfo = string.Format("DoseUID={0}; DoseMax3D={1}",
                                Safe(() => ps.Dose.UID),
                                Safe(() => ps.Dose.DoseMax3D.ToString()));
                            doseExport = MoveScu("IMAGE", "0008,0018", ps.Dose.UID);
                        }
                    }
                    catch { }

                    string ssInfo = "";
                    try
                    {
                        if (ps.StructureSet != null)
                            ssInfo = string.Format("SS={0}(UID={1})", ps.StructureSet.Id, ps.StructureSet.UID);
                    }
                    catch { }

                    string rxInfo = "";
                    try
                    {
                        if (ps.RTPrescription != null)
                            rxInfo = string.Format("Rx={0}/{1}", ps.RTPrescription.Id, ps.RTPrescription.Name);
                    }
                    catch { }

                    int treatedFx = 0;
                    try
                    {
                        treatedFx = ps.TreatmentSessions
                            .Where(x => x.Status == TreatmentSessionStatus.Completed).Count();
                    }
                    catch { }

                    string approver = "";
                    try
                    {
                        approver = string.Format("PlanAppr={0}; TxAppr={1}",
                            Safe(() => ps.PlanningApproverDisplayName),
                            Safe(() => ps.TreatmentApproverDisplayName));
                    }
                    catch { }

                    string calcModel = "";
                    try
                    {
                        calcModel = Safe(() => ps.PhotonCalculationModel);
                        var gridOpt = ps.PhotonCalculationOptions
                            .Where(x => x.Key == "CalculationGridSizeInCM").FirstOrDefault();
                        if (gridOpt.Value != null)
                            calcModel += string.Format(" (Grid={0}cm)", gridOpt.Value);
                    }
                    catch { }

                    rows.Add(new CsvRow
                    {
                        Ebene = "PlanSetup",
                        Objekt = string.Format("Course[{0}].PlanSetups", Safe(() => course.Id)),
                        Id = Safe(() => ps.Id),
                        UID = Safe(() => ps.UID),
                        Modalitaet = "RTPLAN",
                        Datum = ps.CreationDateTime.HasValue ? ps.CreationDateTime.Value.ToString("yyyy-MM-dd HH:mm") : "",
                        Comment = Safe(() => ps.Comment),
                        Details = string.Format(
                            "IsTreated={0}; Fx={1}/{2}; DosePerFx={3}; TotalDose={4}; " +
                            "Target={5}; Technik={6}; Beams={7}; Energie={8}; Linac={9}; " +
                            "Gating={10}; Bolus={11}; {12}; {13}; {14}; {15}; Calc={16}",
                            Safe(() => ps.IsTreated.ToString()),
                            treatedFx,
                            Safe(() => ps.NumberOfFractions.ToString()),
                            Safe(() => Math.Round(ps.DosePerFraction.Dose, 2).ToString() + "Gy"),
                            Safe(() => Math.Round(ps.TotalDose.Dose, 2).ToString() + "Gy"),
                            Safe(() => ps.TargetVolumeID),
                            technik,
                            beamCount,
                            energies,
                            linac,
                            Safe(() => ps.UseGating.ToString()),
                            Safe(() => ps.Beams.Any(x => x.Boluses.Count() > 0).ToString()),
                            ssInfo,
                            rxInfo,
                            approver,
                            doseInfo,
                            calcModel),
                        ExportBefehl = !string.IsNullOrEmpty(Safe(() => ps.UID))
                            ? MoveScu("IMAGE", "0008,0018", ps.UID)
                              + (string.IsNullOrEmpty(doseExport) ? "" : "  |  RD: " + doseExport)
                            : ""
                    });

                    // ── Einzelne Beams auflisten ──
                    try
                    {
                        foreach (Beam b in ps.Beams)
                        {
                            rows.Add(new CsvRow
                            {
                                Ebene = "Beam",
                                Objekt = string.Format("Plan[{0}].Beams", Safe(() => ps.Id)),
                                Id = Safe(() => b.Id),
                                Modalitaet = Safe(() => b.IsSetupField ? "SETUP" : b.MLCPlanType.ToString()),
                                Details = string.Format(
                                    "IsSetup={0}; Energie={1}; MLC={2}; MU={3}; " +
                                    "DoseRate={4}; Linac={5}; Wedges={6}; Bolus={7}",
                                    b.IsSetupField,
                                    Safe(() => b.EnergyModeDisplayName),
                                    Safe(() => b.MLCPlanType.ToString()),
                                    Safe(() => b.Meterset.Value.ToString("0.##")),
                                    Safe(() => b.DoseRate.ToString()),
                                    Safe(() => b.TreatmentUnit != null ? b.TreatmentUnit.Id : ""),
                                    Safe(() => b.Wedges.Count().ToString()),
                                    Safe(() => b.Boluses.Count().ToString()))
                            });
                        }
                    }
                    catch { }
                }

                // ── PlanSums ──
                try
                {
                    foreach (PlanSum psum in course.PlanSums)
                    {
                        string planIds = "";
                        try
                        {
                            planIds = string.Join(", ",
                                psum.PlanSetups.Select(p => p.Id).ToArray());
                        }
                        catch { }

                        rows.Add(new CsvRow
                        {
                            Ebene = "PlanSum",
                            Objekt = string.Format("Course[{0}].PlanSums", Safe(() => course.Id)),
                            Id = Safe(() => psum.Id),
                            Modalitaet = "PLANSUM",
                            Details = string.Format("EnthälPläne={0}; HasDose={1}",
                                planIds,
                                Safe(() => (psum.Dose != null).ToString()))
                        });
                    }
                }
                catch { }
            }
            // ─────────── 5. Registrations ───────────
            try
            {
                var regProp = pat.GetType().GetProperty("Registrations");
                if (regProp != null)
                {
                    var regs = regProp.GetValue(pat, null) as System.Collections.IEnumerable;

                    if (regs != null)
                    {
                        foreach (var reg in regs)
                        {
                            string id = "";
                            string uid = "";
                            string comment = "";

                            try
                            {
                                var p = reg.GetType().GetProperty("Id");
                                if (p != null)
                                {
                                    var v = p.GetValue(reg, null);
                                    if (v != null) id = v.ToString();
                                }
                            }
                            catch { }

                            try
                            {
                                var p = reg.GetType().GetProperty("UID");
                                if (p != null)
                                {
                                    var v = p.GetValue(reg, null);
                                    if (v != null) uid = v.ToString();
                                }
                            }
                            catch { }

                            try
                            {
                                var p = reg.GetType().GetProperty("Comment");
                                if (p != null)
                                {
                                    var v = p.GetValue(reg, null);
                                    if (v != null) comment = v.ToString();
                                }
                            }
                            catch { }

                            string details = "";
                            try
                            {
                                var props = reg.GetType().GetProperties();
                                details = string.Join("; ",
                                    props
                                    .Where(p =>
                                        p.Name.ToLower().Contains("image") ||
                                        p.Name.ToLower().Contains("frame") ||
                                        p.Name.ToLower().Contains("source") ||
                                        p.Name.ToLower().Contains("target") ||
                                        p.Name.ToLower().Contains("study") ||
                                        p.Name.ToLower().Contains("series"))
                                    .Select(p =>
                                    {
                                        try
                                        {
                                            var val = p.GetValue(reg, null);
                                            return p.Name + "=" + (val != null ? val.ToString() : "");
                                        }
                                        catch { return p.Name + "="; }
                                    })
                                    .ToArray());
                            }
                            catch { }

                            string allProps = "";
                            try
                            {
                                allProps = string.Join("; ",
                                    reg.GetType().GetProperties()
                                    .Select(p =>
                                    {
                                        try
                                        {
                                            var v = p.GetValue(reg, null);
                                            return p.Name + "=" + (v != null ? v.ToString() : "");
                                        }
                                        catch { return p.Name + "="; }
                                    })
                                    .ToArray());
                            }
                            catch { }
                            id = GetPropString(reg,
                                        "Id",
                                        "ID",
                                        "RegistrationId",
                                        "RegistrationID",
                                        "Name",
                                        "RegistrationName");

                            details = details + "; AllProps={" + allProps + "}";

                            rows.Add(new CsvRow
                            {
                                Ebene = "Registration",
                                Objekt = "Patient.Registrations",
                                Id = id,
                                UID = uid,
                                Modalitaet = "REG",
                                Datum = "",
                                Comment = comment,
                                Details = details,
                                ExportBefehl = !string.IsNullOrEmpty(uid)
                                    ? MoveScu("IMAGE", "0008,0018", uid)
                                    : ""
                            });
                        }
                    }
                }
            }
            catch { }
            // ─────────── CSV schreiben ───────────
            string csvPath = Path.Combine(CSV_OUTPUT_DIR,
                string.Format("PatientDiscovery_{0}_{1}.csv",
                    MakeFilenameValid(pat.Id),
                    DateTime.Now.ToString("yyyyMMdd_HHmmss")));

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Ebene;Objekt;Id;UID;Modalitaet;Datum;Comment;Details;ExportBefehl");
            foreach (var r in rows)
                sb.AppendLine(r.ToLine());

            try
            {
                File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // Fallback auf Temp
                csvPath = Path.Combine(Path.GetTempPath(),
                    string.Format("PatientDiscovery_{0}_{1}.csv",
                        MakeFilenameValid(pat.Id),
                        DateTime.Now.ToString("yyyyMMdd_HHmmss")));
                File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
            }

            // ─────────── WPF-Fenster ───────────
            window.Title = string.Format("Patient Data Discovery – {0} ({1})", pat.Name, pat.Id);
            window.Width = 1200;
            window.Height = 700;
            window.Background = new SolidColorBrush(Color.FromRgb(237, 243, 255));
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var mainStack = new StackPanel { Margin = new Thickness(10) };

            // Header
            var header = new TextBlock
            {
                Text = string.Format("Patient: {0} ({1})  |  {2} Datenobjekte gefunden", pat.Name, pat.Id, rows.Count),
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 5)
            };
            mainStack.Children.Add(header);

            var csvInfo = new TextBlock
            {
                Text = string.Format("CSV gespeichert: {0}", csvPath),
                FontSize = 11,
                Foreground = Brushes.DimGray,
                Margin = new Thickness(0, 0, 0, 10)
            };
            mainStack.Children.Add(csvInfo);

            // Zusammenfassung
            int studyCount = rows.Count(r => r.Ebene == "Study");
            int seriesCount = rows.Count(r => r.Ebene == "Series");
            int ssCount = rows.Count(r => r.Ebene == "StructureSet");
            int courseCount = rows.Count(r => r.Ebene == "Course");
            int planCount = rows.Count(r => r.Ebene == "PlanSetup");
            int beamCount2 = rows.Count(r => r.Ebene == "Beam");
            int planSumCount = rows.Count(r => r.Ebene == "PlanSum");

            var summary = new TextBlock
            {
                Text = string.Format(
                    "Studies: {0}  |  Series: {1}  |  StructureSets: {2}  |  Courses: {3}  |  Plans: {4}  |  Beams: {5}  |  PlanSums: {6}",
                    studyCount, seriesCount, ssCount, courseCount, planCount, beamCount2, planSumCount),
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 10),
                FontWeight = FontWeights.SemiBold
            };
            mainStack.Children.Add(summary);

            // Modalitäten-Übersicht
            var modalGroups = rows
                .Where(r => !string.IsNullOrEmpty(r.Modalitaet))
                .GroupBy(r => r.Modalitaet)
                .Select(g => string.Format("{0}: {1}", g.Key, g.Count()))
                .ToArray();

            if (modalGroups.Length > 0)
            {
                var modLine = new TextBlock
                {
                    Text = "Modalitäten: " + string.Join("  |  ", modalGroups),
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 0, 10),
                    Foreground = new SolidColorBrush(Color.FromRgb(37, 99, 235))
                };
                mainStack.Children.Add(modLine);
            }

            // Daten-Tabelle (ScrollViewer + Grid)
            var scrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 500
            };

            var grid = new Grid { Margin = new Thickness(0) };

            // Spalten
            string[] colHeaders = { "Ebene", "Objekt", "Id", "UID (Anfang)", "Modalität", "Datum", "Details" };
            double[] colWidths = { 90, 180, 120, 140, 80, 120, 500 };
            for (int c = 0; c < colHeaders.Length; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(colWidths[c]) });

            // Header-Zeile
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < colHeaders.Length; c++)
            {
                var hdr = new TextBlock
                {
                    Text = colHeaders[c],
                    FontWeight = FontWeights.Bold,
                    FontSize = 11,
                    Padding = new Thickness(4, 2, 4, 2),
                    Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                    Foreground = Brushes.White
                };
                Grid.SetRow(hdr, 0);
                Grid.SetColumn(hdr, c);
                grid.Children.Add(hdr);
            }

            // Farben nach Ebene
            var ebeneColors = new Dictionary<string, Brush>
            {
                { "Patient", new SolidColorBrush(Color.FromRgb(219, 234, 254)) },
                { "Study", new SolidColorBrush(Color.FromRgb(237, 233, 254)) },
                { "Series", new SolidColorBrush(Color.FromRgb(243, 232, 255)) },
                { "Image", new SolidColorBrush(Color.FromRgb(252, 231, 243)) },
                { "StructureSet", new SolidColorBrush(Color.FromRgb(254, 243, 199)) },
                { "Structures", new SolidColorBrush(Color.FromRgb(254, 249, 195)) },
                { "Course", new SolidColorBrush(Color.FromRgb(209, 250, 229)) },
                { "PlanSetup", new SolidColorBrush(Color.FromRgb(167, 243, 208)) },
                { "Beam", new SolidColorBrush(Color.FromRgb(204, 251, 241)) },
                { "PlanSum", new SolidColorBrush(Color.FromRgb(186, 230, 253)) },
                { "Registration", new SolidColorBrush(Color.FromRgb(221, 214, 254)) },
            };

            Brush defaultBg = new SolidColorBrush(Color.FromRgb(248, 250, 252));

            // Datenzeilen (max 500 zur Performance)
            int maxRows = Math.Min(rows.Count, 500);
            for (int i = 0; i < maxRows; i++)
            {
                var r = rows[i];
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                Brush bg;
                if (!ebeneColors.TryGetValue(r.Ebene ?? "", out bg))
                    bg = defaultBg;

                string uidShort = "";
                if (!string.IsNullOrEmpty(r.UID))
                    uidShort = r.UID.Length > 24 ? r.UID.Substring(0, 24) + "..." : r.UID;

                string[] vals = {
                    r.Ebene ?? "",
                    r.Objekt ?? "",
                    r.Id ?? "",
                    uidShort,
                    r.Modalitaet ?? "",
                    r.Datum ?? "",
                    r.Details ?? ""
                };

                for (int c = 0; c < vals.Length; c++)
                {
                    var tb = new TextBlock
                    {
                        Text = vals[c],
                        FontSize = 10,
                        Padding = new Thickness(4, 1, 4, 1),
                        Background = bg,
                        TextWrapping = TextWrapping.Wrap
                    };
                    Grid.SetRow(tb, i + 1);
                    Grid.SetColumn(tb, c);
                    grid.Children.Add(tb);
                }
            }

            scrollViewer.Content = grid;
            mainStack.Children.Add(scrollViewer);

            // Clipboard-Button
            var btnCopy = new Button
            {
                Content = "CSV-Pfad in Zwischenablage kopieren",
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                FontSize = 12
            };
            string csvPathForClipboard = csvPath;
            btnCopy.Click += (s, e) =>
            {
                Clipboard.SetText(csvPathForClipboard);
                MessageBox.Show("Pfad kopiert:\n" + csvPathForClipboard);
            };
            mainStack.Children.Add(btnCopy);

            window.Content = mainStack;
        }

        // ── Hilfsmethoden ──

        private static string Safe(Func<string> getter)
        {
            try { return getter() ?? ""; }
            catch { return ""; }
        }

        private static string MakeFilenameValid(string s)
        {
            if (string.IsNullOrEmpty(s)) return "unknown";
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (char ch in invalid)
                s = s.Replace(ch, '_');
            return s;
        }

        private static string GetPropString(object obj, params string[] names)
        {
            if (obj == null) return "";

            foreach (string name in names)
            {
                try
                {
                    var p = obj.GetType().GetProperty(name);
                    if (p != null)
                    {
                        var v = p.GetValue(obj, null);
                        if (v != null && !string.IsNullOrEmpty(v.ToString()))
                            return v.ToString();
                    }
                }
                catch { }
            }

            try { return obj.ToString(); }
            catch { return ""; }
        }
    }
}
