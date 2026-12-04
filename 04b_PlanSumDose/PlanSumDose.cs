// ============================================================================================
// 04b_PlanSumDose – Zwischenstufe 4b: die Dosis einer Plansumme als eigenen Auswerteplan ablegen. SCHREIBT.
//
// Lernziele
//   - Eine Plansumme lesen: Komponenten, Verschreibungen, Gewichte, Dosisgitter
//   - Einen Plan ohne Dosisberechnung mit fremder Dosis füllen: CopyEvaluationDose + SetVoxels
//   - Dosis über PHYSIKALISCHE Koordinaten übertragen, nicht über Voxel-Indizes (die Lernstelle, siehe Resample)
//   - Geprüft wird der gespeicherte Zustand, nicht die Sitzung: der Selbsttest vergleicht nach dem Speichern
//     in frischer Sitzung PTV-Mittel, -Maximum und D95 mit der Plansumme
//
// Die Fallgeschichte dahinter: Eclipse übernimmt beim Kopieren Größe und Auflösung des Dosisgitters, speichert
// das Gitter aber mittig zum CT – mit anderem Ursprung. Wer die Voxel einfach kopiert, sieht in der Sitzung
// die richtige Maximaldosis; nach dem Speichern liegt die Dosis verschoben im Patienten. Darum belegt das Skript
// jedes Voxel für den Ursprung, den das Gitter nach dem Speichern hat.
//
// Bewusst NICHT enthalten: Dosisberechnung, DICOM-Transfer, Genehmigung. Der Export (Karte 7) ist ein Trockenlauf nach dem
// Muster aus 05b: Aufträge für den gespeicherten, geprüften Auswerteplan; der Transfer ist nicht eingebaut. Die Verschreibung des neuen Plans ist
// eine technische Darstellung (1 Fraktion = Summe der Komponenten-Verschreibungen), keine klinische Fraktionierung.
//
// Sicherheit im Demo: Plansumme und Komponenten werden nur gelesen. Neu entsteht genau ein Plan "zSum_…" im Kurs
// der Plansumme. Geschrieben wird erst nach Auswahl und Bestätigung; gespeichert erst, wenn der Mensch es in Eclipse
// bzw. im Runner bestätigt.
//
// Start: Patienten öffnen (eine Plansumme muss existieren), Tools > Scripts > PlanSumDose.cs
// Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge – zuerst diese drei Stellen anschauen:
//   1) PlanSumDose.Inspect  – liest die Plansumme und sagt das Gitter nach dem Speichern voraus (nur lesend)
//   2) PlanSumDose.Apply    – die Schritte Plan -> Verschreibung -> Gitter kopieren -> neu belegen -> prüfen
//   3) PlanSumDose.Resample – jedes Ziel-Voxel über seine Lage im Raum aus der Plansumme interpolieren
// Den eingebetteten UI-Kit-Block ganz unten (zwischen den <SummitUi-Embed>-Markern) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
            if (context.Patient == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Patienten öffnen.", "Plan Sum Dose");
                return;
            }
            List<SumChoice> choices = PlanSumDose.InspectAll(context.Patient);
            if (choices.Count == 0)
            {
                System.Windows.MessageBox.Show("Für diesen Patienten gibt es keine Plansumme.", "Plan Sum Dose");
                return;
            }
            var view = new PlanSumDoseView(context.Patient, choices, PlanSumDose.Preferred(choices, context));
            view.Window.ShowDialog();
        }
    }

    /// <summary>Eine Plansumme mit allem, was das Fenster vor dem Schreiben zeigt (alles nur gelesen).</summary>
    internal sealed class SumChoice
    {
        public PlanSum Sum;
        public string Label = string.Empty;                     // "Kurs / Plansumme"
        public List<string[]> Components = new List<string[]>();
        public List<Light> ComponentLights = new List<Light>();
        public List<KeyValuePair<string, string>> Preview = new List<KeyValuePair<string, string>>();
        public List<string[]> Checks = new List<string[]>();
        public List<Light> Lights = new List<Light>();
        public bool CanRun = true;

        public double TotalGy;        // Summe der Komponenten-Verschreibungen = technische Verschreibung
        public double MaxGy;          // DoseMax3D der Plansumme, nur für den Vergleich am Ende
        public string NewPlanId = string.Empty;
        public VVector SavedOrigin;   // vorhergesagter Ursprung des Gitters nach dem Speichern
        public ExternalBeamMachineParameters Machine;   // für das Setup-Feld, vom ersten Behandlungsfeld

        /// <summary>Nur Fail sperrt das Anlegen; Warn heißt "geht, bitte ansehen".</summary>
        public void Check(Light light, string name, string value)
        {
            Checks.Add(new[] { name, value });
            Lights.Add(light);
            if (light == Light.Fail) CanRun = false;
        }
    }

    internal sealed class SumResult
    {
        public string Where = string.Empty;
        public List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
        public ExternalPlanSetup Plan;
    }

    /// <summary>Vergleich eines gespeicherten Auswerteplans mit seiner Plansumme (frische Sitzung).</summary>
    internal sealed class SavedCheck
    {
        public string PlanId = string.Empty;
        public List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
        public List<string[]> Rows = new List<string[]>();
        public List<Light> Lights = new List<Light>();
        public Light Verdict = Light.Info;
        public string Summary = string.Empty;
    }

    internal static class PlanSumDose
    {
        public const string PlanPrefix = "zSum_";
        public const string Marker = "Summit04b";   // steht im Kommentar des neuen Plans, mit Kurs/Plansumme der Quelle
        public const double MinToleranceGy = 0.15;  // Beispielwerte: Abweichung höchstens max(0,15 Gy; 2 %)
        public const double RelativeTolerance = 0.02;

        public static readonly string[] Steps =
        {
            "Schreiben freigeben (BeginModifications)", "Plan im Kurs der Plansumme anlegen",
            "Technische Verschreibung setzen (1 Fraktion, 100 %)", "Dosisgitter kopieren (CopyEvaluationDose)",
            "Jedes Voxel über seine Lage im Raum neu belegen", "Setup-Feld anlegen",
            "DoseMax3D in Gy mit der Plansumme vergleichen"
        };

        // ---- Lesen: alle Plansummen des Patienten -----------------------------------------------

        public static List<SumChoice> InspectAll(Patient patient)
        {
            var taken = new HashSet<string>(patient.Courses.SelectMany(c =>
                c.PlanSetups.Select(p => p.Id).Concat(c.PlanSums.Select(s => s.Id))), StringComparer.OrdinalIgnoreCase);
            var choices = new List<SumChoice>();
            foreach (Course course in patient.Courses.OrderBy(c => c.Id))
                foreach (PlanSum sum in course.PlanSums.OrderBy(s => s.Id))
                    choices.Add(Inspect(sum, taken));
            return choices;
        }

        /// <summary>Kommt der Runner mit einer bestimmten Plansumme, wird sie vorgewählt; sonst die erste, die geht.</summary>
        public static SumChoice Preferred(List<SumChoice> choices, ScriptContext context)
        {
            PlanSum wanted = null;
            try { wanted = context.PlanSum ?? (context.PlanSumsInScope == null ? null : context.PlanSumsInScope.FirstOrDefault()); }
            catch (Exception) { /* klassischer Start ohne Plansummen-Kontext */ }
            SumChoice match = wanted == null ? null : choices.FirstOrDefault(c => c.Sum.Id == wanted.Id && c.Sum.Course.Id == wanted.Course.Id);
            return match ?? choices.FirstOrDefault(c => c.CanRun) ?? choices.FirstOrDefault();
        }

        /// <summary>Vorab-Prüfung einer Plansumme. Liest nur; bei Rot bleibt das Anlegen gesperrt.</summary>
        public static SumChoice Inspect(PlanSum sum, ICollection<string> takenIds)
        {
            var c = new SumChoice();
            c.Sum = sum;
            c.Label = sum.Course.Id + " / " + sum.Id;

            // 1) Komponenten: Verschreibung, Gewicht, Rechenzeichen
            bool allPrescribed = true, plainSum = true;
            foreach (PlanSetup plan in sum.PlanSetups.OrderBy(p => p.Course.Id).ThenBy(p => p.Id))
            {
                int? fractions = null;
                double? perFraction = null, total = null;
                double weight = 1.0;
                string operation = "?";
                try { fractions = plan.NumberOfFractions; } catch (Exception) { }
                try { perFraction = Gy(plan.DosePerFraction); } catch (Exception) { }
                try { total = Gy(plan.TotalDose); } catch (Exception) { }
                try { weight = sum.GetPlanWeight(plan); } catch (Exception) { }
                try { operation = sum.GetPlanSumOperation(plan) == PlanSumOperation.Subtraction ? "−" : "+"; } catch (Exception) { }

                bool prescribed = total.HasValue && total.Value > 0;
                if (prescribed) c.TotalGy += total.Value; else allPrescribed = false;
                if (Math.Abs(weight - 1.0) > 1e-6 || operation != "+") plainSum = false;
                c.Components.Add(new[]
                {
                    plan.Course.Id, plan.Id, fractions.HasValue ? fractions.Value.ToString() : "–",
                    perFraction.HasValue ? Ui.N(perFraction.Value, 3) : "–", total.HasValue ? Ui.N(total.Value, 3) : "–",
                    operation + " " + Ui.N(weight, 2), plan.IsDoseValid ? "gültig" : "ungültig"
                });
                c.ComponentLights.Add(prescribed && plan.IsDoseValid ? Light.Ok : Light.Warn);
            }

            // 2) Die Vorab-Prüfung
            Dose dose = sum.Dose;
            StructureSet set = sum.StructureSet;
            double? max = dose == null ? null : Gy(dose.DoseMax3D);
            c.MaxGy = max.HasValue ? max.Value : 0;
            c.Check(max.HasValue && max.Value > 0 ? Light.Ok : Light.Fail, "Dosis der Plansumme",
                max.HasValue ? "berechnet, Maximum " + Ui.N(max.Value, 2) + " Gy" : "keine Dosis in Gy lesbar");
            c.Check(set != null && set.Image != null ? Light.Ok : Light.Fail, "Struktursatz und Bild",
                set == null ? "fehlt" : set.Image == null ? set.Id + " ohne Bild" : set.Id);
            c.Check(allPrescribed && c.Components.Count > 0 ? Light.Ok : Light.Fail, "Verschreibung der Komponenten",
                allPrescribed && c.Components.Count > 0 ? "alle vorhanden, Summe " + Ui.N(c.TotalGy, 3) + " Gy"
                    : "mindestens ein Plan ohne Verschreibung in Gy");
            c.Check(plainSum ? Light.Ok : Light.Warn, "Gewichte und Rechenzeichen", plainSum ? "einfache Summe (alle + 1)"
                : "Gewichte/Abzug wirken nur auf die Dosis; die technische Verschreibung bleibt die einfache Summe");

            Beam beam = sum.PlanSetups.SelectMany(p => p.Beams).FirstOrDefault(b => !b.IsSetupField && b.TreatmentUnit != null);
            if (beam != null) c.Machine = Machine(beam);
            c.Check(beam != null ? Light.Ok : Light.Fail, "Gerät für das Setup-Feld",
                beam != null ? beam.TreatmentUnit.Id + ", " + beam.EnergyModeDisplayName : "kein Behandlungsfeld mit Gerät");

            if (dose != null && set != null && set.Image != null)
            {
                c.SavedOrigin = SavedOrigin(set.Image, dose);
                List<string> cut = Targets(set, dose).Where(s => !Contains(dose, c.SavedOrigin, s)).Select(s => s.Id).ToList();
                c.Check(cut.Count == 0 ? Light.Ok : Light.Fail, "PTV im gespeicherten Gitter",
                    cut.Count == 0 ? "alle " + Targets(set, dose).Count() + " PTV vollständig enthalten" : "würde abschneiden: " + string.Join(", ", cut));
            }

            c.NewPlanId = FreePlanId(sum.Id, takenIds);
            int saved = Copies(sum).Count;
            c.Check(saved == 0 ? Light.Ok : Light.Info, "Frühere Auswertepläne", saved == 0 ? "keine"
                : saved + " vorhanden (" + string.Join(", ", Copies(sum).Select(p => p.Id)) + ")");

            // 3) Vorschau dessen, was angelegt würde
            c.Preview.Add(Pair("Neuer Plan", c.NewPlanId + " im Kurs " + sum.Course.Id));
            c.Preview.Add(Pair("Technische Verschreibung", "1 × " + Ui.N(c.TotalGy, 3) + " Gy = " + Ui.N(c.TotalGy, 3) + " Gy"));
            c.Preview.Add(Pair("Plan-Normierung", "100 %"));
            if (dose != null)
            {
                c.Preview.Add(Pair("Dosisgitter", dose.XSize + " × " + dose.YSize + " × " + dose.ZSize + " Voxel, "
                    + Ui.N(dose.XRes, 2) + " × " + Ui.N(dose.YRes, 2) + " × " + Ui.N(dose.ZRes, 2) + " mm"));
                c.Preview.Add(Pair("Ursprung der Plansumme", Mm(dose.Origin)));
                if (set != null && set.Image != null)
                {
                    c.Preview.Add(Pair("Ursprung nach dem Speichern", Mm(c.SavedOrigin) + "  (Vorhersage: mittig zum CT)"));
                    c.Preview.Add(Pair("Versatz", Ui.N(Distance(dose.Origin, c.SavedOrigin), 1) + " mm – darum Resampling statt Kopie"));
                }
            }
            return c;
        }

        // ---- Anlegen: schreibt ------------------------------------------------------------------

        /// <param name="step">Meldet den Fortschritt: (Schrittnummer, Ampel, Detail).</param>
        public static SumResult Apply(Patient patient, SumChoice c, Action<int, Light, string> step)
        {
            if (!c.CanRun) throw new InvalidOperationException("Die Vorab-Prüfung ist nicht erfüllt.");
            PlanSum sum = c.Sum;
            Course course = sum.Course;
            StructureSet set = sum.StructureSet;
            Dose source = sum.Dose;
            ExternalPlanSetup plan = null;
            int current = 0;
            try
            {
                step(current, Light.Info, null);
                patient.BeginModifications();   // ab hier darf das Skript ändern
                if (!course.CanAddPlanSetup(set))
                    throw new InvalidOperationException("Eclipse erlaubt im Kurs " + course.Id + " keinen neuen Plan auf " + set.Id + ".");
                step(current, Light.Ok, null);

                current = 1;
                step(current, Light.Info, null);
                plan = course.AddExternalPlanSetup(set);
                plan.Id = c.NewPlanId;
                step(current, Light.Ok, plan.Id);

                current = 2;
                step(current, Light.Info, null);
                plan.SetPrescription(1, new DoseValue(c.TotalGy, DoseValue.DoseUnit.Gy), 1.0);
                plan.PlanNormalizationValue = 100.0;
                // Die Auswertedosis übernimmt die Darstellung des Plans. Absolut vorher setzen,
                // damit DoseValueToVoxel unten Werte in Gy annimmt.
                plan.DoseValuePresentation = DoseValuePresentation.Absolute;
                step(current, Light.Ok, "1 × " + Ui.N(c.TotalGy, 3) + " Gy, Normierung 100 %");

                current = 3;
                step(current, Light.Info, null);
                EvaluationDose target = plan.CopyEvaluationDose(source);
                if (target == null || target.XSize != source.XSize || target.YSize != source.YSize || target.ZSize != source.ZSize)
                    throw new InvalidOperationException("Die Kopie hat nicht die Größe des Plansummen-Gitters.");
                step(current, Light.Ok, "Sitzung: " + Mm(target.Origin) + " · gespeichert wird: " + Mm(c.SavedOrigin));

                current = 4;
                step(current, Light.Info, null);
                int planes = Resample(source, target, c.SavedOrigin, delegate(int done, int all)
                {
                    if (done % 10 == 0) step(4, Light.Info, "Ebene " + done + " von " + all);
                });
                step(current, Light.Ok, planes + " Ebenen, trilinear über DICOM-Koordinaten");

                current = 5;
                step(current, Light.Info, null);
                // Erst nach dem Befüllen: ein Setup-Feld mit Gerät/Energie vom Komponentenplan (wie im Vorbild).
                plan.AddSetupBeam(c.Machine, new VRect<double>(-50, -50, 50, 50), 0, 0, 0, set.Image.UserOrigin);
                step(current, Light.Ok, c.Machine.MachineId + ", " + c.Machine.EnergyModeId);

                current = 6;
                step(current, Light.Info, null);
                // Ein neuer Plan kann DoseMax3D in % liefern – vor dem Lesen ausdrücklich absolut stellen.
                plan.DoseValuePresentation = DoseValuePresentation.Absolute;
                double? max = plan.Dose == null ? null : Gy(plan.Dose.DoseMax3D);
                if (!max.HasValue || !Matches(c.MaxGy, max.Value))
                    throw new InvalidOperationException("DoseMax3D passt nicht: Plansumme " + Ui.N(c.MaxGy, 3) + " Gy, neuer Plan "
                        + (max.HasValue ? Ui.N(max.Value, 3) + " Gy" : "nicht lesbar") + ".");
                plan.Comment = Marker + " source=" + course.Id + "/" + sum.Id + " | Pruefung nach dem Speichern: Selbsttest";
                step(current, Light.Ok, Ui.N(c.MaxGy, 3) + " Gy → " + Ui.N(max.Value, 3) + " Gy");

                var result = new SumResult();
                result.Plan = plan;
                result.Where = "Kurs " + course.Id + ", Plan " + plan.Id;
                result.Values.Add(Pair("Neuer Plan", result.Where));
                result.Values.Add(Pair("Technische Verschreibung", "1 × " + Ui.N(c.TotalGy, 3) + " Gy, Normierung 100 %"));
                result.Values.Add(Pair("DoseMax3D Plansumme / Plan", Ui.N(c.MaxGy, 3) + " Gy / " + Ui.N(max.Value, 3) + " Gy"));
                result.Values.Add(Pair("Gitter belegt für Ursprung", Mm(c.SavedOrigin)));
                result.Values.Add(Pair("Noch offen", "PTV-Vergleich nach dem Speichern (Selbsttest, frische Sitzung)"));
                return result;
            }
            catch (Exception)
            {
                // Aufräumen: den halb fertigen Plan wieder entfernen. Speichern muss der Mensch trotzdem ablehnen.
                if (plan != null)
                {
                    try { course.RemovePlanSetup(plan); }
                    catch (Exception) { /* bleibt stehen – der Hinweis im Fenster sagt: ohne Speichern schließen */ }
                }
                throw;
            }
        }

        /// <summary>
        /// DIE LERNSTELLE. Belegt jedes Voxel der Auswertedosis aus der Plansumme – über seine Lage im Raum.
        ///
        /// Ziel-Voxel (i, j, k) liegt bei  targetOrigin + i·XRes·XDirection + j·YRes·YDirection + k·ZRes·ZDirection.
        /// Derselbe Punkt hat im Plansummen-Gitter den (Komma-)Index  (Punkt − sourceOrigin)·Richtung / Auflösung.
        /// Zwischen den acht Nachbarn wird trilinear interpoliert. Liegt der Punkt außerhalb, bleibt das Voxel 0.
        ///
        /// targetOrigin ist der Ursprung NACH dem Speichern – nicht target.Origin aus der Sitzung.
        /// Rohwerte (int) werden über Gy umgerechnet, weil beide Gitter eine eigene Skalierung haben.
        /// </summary>
        public static int Resample(Dose source, EvaluationDose target, VVector targetOrigin, Action<int, int> progress)
        {
            if (!Same(source.XDirection, target.XDirection) || !Same(source.YDirection, target.YDirection) || !Same(source.ZDirection, target.ZDirection))
                throw new InvalidOperationException("Die Gitter sind unterschiedlich ausgerichtet – abgebrochen statt zu raten.");

            // Index im Quellgitter, an dem Ziel-Index 0 liegt, und Schrittweite je Ziel-Voxel (in Quell-Voxeln).
            Axis[] ax = BuildAxis(target.XSize, source.XSize, Project(targetOrigin, source.Origin, source.XDirection) / source.XRes, target.XRes / source.XRes);
            Axis[] ay = BuildAxis(target.YSize, source.YSize, Project(targetOrigin, source.Origin, source.YDirection) / source.YRes, target.YRes / source.YRes);
            Axis[] az = BuildAxis(target.ZSize, source.ZSize, Project(targetOrigin, source.Origin, source.ZDirection) / source.ZRes, target.ZRes / source.ZRes);

            // Skalierung: Quelle Rohwert -> Gy, Gy -> Ziel-Rohwert (beides linear).
            const int probe = 1000000;
            double zeroGy = Gy(source.VoxelToDoseValue(0)).Value;
            double gyPerRaw = (Gy(source.VoxelToDoseValue(probe)).Value - zeroGy) / probe;
            int targetZero = target.DoseValueToVoxel(new DoseValue(0.0, DoseValue.DoseUnit.Gy));
            int rawPerGy = target.DoseValueToVoxel(new DoseValue(1.0, DoseValue.DoseUnit.Gy)) - targetZero;
            if (gyPerRaw <= 0 || rawPerGy <= 0) throw new InvalidOperationException("Die Dosis-Skalierung der Gitter ist nicht positiv.");

            var low = new int[source.XSize, source.YSize];
            var high = new int[source.XSize, source.YSize];
            int lowIndex = -1, highIndex = -1;
            for (int k = 0; k < target.ZSize; k++)
            {
                var plane = new int[target.XSize, target.YSize];
                Axis z = az[k];
                if (z.Inside)
                {
                    // Nur die zwei Quell-Ebenen lesen, zwischen denen der Punkt liegt (und wiederverwenden).
                    if (lowIndex != z.Low) { if (highIndex == z.Low) { var swap = low; low = high; high = swap; lowIndex = z.Low; highIndex = -1; } else { source.GetVoxels(z.Low, low); lowIndex = z.Low; } }
                    if (highIndex != z.High) { source.GetVoxels(z.High, high); highIndex = z.High; }

                    for (int i = 0; i < target.XSize; i++)
                    {
                        Axis x = ax[i];
                        if (!x.Inside) continue;
                        for (int j = 0; j < target.YSize; j++)
                        {
                            Axis y = ay[j];
                            if (!y.Inside) continue;
                            double raw = Trilinear(
                                low[x.Low, y.Low], low[x.High, y.Low], low[x.Low, y.High], low[x.High, y.High],
                                high[x.Low, y.Low], high[x.High, y.Low], high[x.Low, y.High], high[x.High, y.High],
                                x.Fraction, y.Fraction, z.Fraction);
                            double gy = zeroGy + raw * gyPerRaw;
                            plane[i, j] = (int)Math.Round(targetZero + gy * rawPerGy, MidpointRounding.AwayFromZero);
                        }
                    }
                }
                target.SetVoxels(k, plane);
                if (progress != null) progress(k + 1, target.ZSize);
            }
            return target.ZSize;
        }

        /// <summary>Lineare Interpolation in x, dann y, dann z zwischen den acht Nachbarn c[xyz].</summary>
        public static double Trilinear(double c000, double c100, double c010, double c110,
            double c001, double c101, double c011, double c111, double fx, double fy, double fz)
        {
            double c00 = c000 + (c100 - c000) * fx, c10 = c010 + (c110 - c010) * fx;
            double c01 = c001 + (c101 - c001) * fx, c11 = c011 + (c111 - c011) * fx;
            double c0 = c00 + (c10 - c00) * fy, c1 = c01 + (c11 - c01) * fy;
            return c0 + (c1 - c0) * fz;
        }

        // ---- Prüfen in frischer Sitzung: liest nur ----------------------------------------------

        /// <summary>
        /// Vergleicht einen GESPEICHERTEN Auswerteplan mit seiner Plansumme: je PTV Mittel, Maximum und D95 (absolut).
        /// In der Sitzung, die den Plan angelegt hat, ist das nicht aussagekräftig – dort hat das Gitter noch den alten Ursprung.
        /// </summary>
        public static SavedCheck Compare(PlanSum sum, ExternalPlanSetup saved)
        {
            var check = new SavedCheck();
            check.PlanId = saved.Id;
            Dose dose = saved.Dose;
            if (dose == null)
            {
                check.Verdict = Light.Fail;
                check.Summary = saved.Id + " hat keine Dosis.";
                return check;
            }
            VVector predicted = SavedOrigin(sum.StructureSet.Image, sum.Dose);
            double miss = Distance(dose.Origin, predicted);
            check.Values.Add(Pair("Geprüfter Plan", saved.Id + " (Kurs " + saved.Course.Id + ")"));
            check.Values.Add(Pair("Ursprung gespeichert", Mm(dose.Origin)));
            check.Values.Add(Pair("Vorhersage beim Anlegen", Mm(predicted) + (miss < 0.5 ? "  – getroffen" : "  – Abweichung " + Ui.N(miss, 1) + " mm")));

            bool allOk = true;
            foreach (Structure s in Targets(sum.StructureSet, dose).OrderBy(t => t.Id))
            {
                DVHData a = sum.GetDVHCumulativeData(s, DoseValuePresentation.Absolute, VolumePresentation.Relative, 0.01);
                DVHData b = saved.GetDVHCumulativeData(s, DoseValuePresentation.Absolute, VolumePresentation.Relative, 0.01);
                if (a == null || b == null) continue;
                double? d95a = Gy(sum.GetDoseAtVolume(s, 95.0, VolumePresentation.Relative, DoseValuePresentation.Absolute));
                double? d95b = Gy(saved.GetDoseAtVolume(s, 95.0, VolumePresentation.Relative, DoseValuePresentation.Absolute));
                double? meanA = Gy(a.MeanDose), meanB = Gy(b.MeanDose), maxA = Gy(a.MaxDose), maxB = Gy(b.MaxDose);
                bool ok = Matches(meanA, meanB) && Matches(maxA, maxB) && (!d95a.HasValue || Matches(d95a, d95b));
                if (!ok) allOk = false;
                check.Rows.Add(new[] { s.Id, Pairs(meanA, meanB), Pairs(maxA, maxB), Pairs(d95a, d95b) });
                check.Lights.Add(ok ? Light.Ok : Light.Fail);
            }
            if (check.Rows.Count == 0)
            {
                check.Verdict = Light.Warn;
                check.Summary = "Kein PTV mit lesbarem DVH – nichts verglichen.";
            }
            else
            {
                check.Verdict = allOk ? Light.Ok : Light.Fail;
                check.Summary = allOk
                    ? "Gespeicherter Stand stimmt mit der Plansumme überein (" + check.Rows.Count + " PTV, Toleranz max(0,15 Gy; 2 %))."
                    : "Gespeicherter Stand weicht ab – Plan nicht verwenden, entfernen und Ursache suchen.";
            }
            return check;
        }

        /// <summary>
        /// Gegenprobe ohne DVH und ohne eigenes Resampling: Eclipse-Punktdosis (Dose.GetDoseToPoint) in physikalischen
        /// Koordinaten am Schwerpunkt jedes PTV und ±10 mm in jeder Achse, Plansumme gegen Auswerteplan. Eine Verschiebung
        /// des Gitters fällt an den Randpunkten auf. Liest nur. Prozentwerte des Plans werden über seine Verschreibung umgerechnet.
        /// </summary>
        public static List<KeyValuePair<Light, string>> PointCheck(PlanSum sum, ExternalPlanSetup plan)
        {
            var rows = new List<KeyValuePair<Light, string>>();
            if (sum.Dose == null || plan.Dose == null) return rows;
            double? total = Gy(plan.TotalDose);
            double norm = double.IsNaN(plan.PlanNormalizationValue) || plan.PlanNormalizationValue <= 0 ? 100.0 : plan.PlanNormalizationValue;
            var offsets = new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 }, new[] { -10.0, 0, 0 }, new[] { 0.0, 10, 0 },
                new[] { 0.0, -10, 0 }, new[] { 0.0, 0, 10 }, new[] { 0.0, 0, -10 } };
            foreach (Structure s in Targets(sum.StructureSet, plan.Dose).OrderBy(t => t.Id))
            {
                VVector c = s.CenterPoint;
                int n = 0, ok = 0;
                double worst = 0;
                var cells = new List<string>();
                foreach (double[] o in offsets)
                {
                    var p = new VVector(c.x + o[0], c.y + o[1], c.z + o[2]);
                    double? a = Gy(sum.Dose.GetDoseToPoint(p));
                    double? b = Absolute(plan.Dose.GetDoseToPoint(p), total, norm);
                    if (!a.HasValue || !b.HasValue) continue;
                    n++;
                    if (Matches(a, b)) ok++;
                    worst = Math.Max(worst, Math.Abs(a.Value - b.Value));
                    cells.Add(Ui.N(a.Value, 2) + "/" + Ui.N(b.Value, 2));
                }
                if (n == 0) continue;
                rows.Add(new KeyValuePair<Light, string>(ok == n ? Light.Ok : Light.Fail,
                    s.Id + ": " + ok + " von " + n + " Punkten gleich, größte Differenz " + Ui.N(worst, 2) + " Gy (Summe/Plan: "
                    + string.Join(" ", cells) + ")"));
            }
            return rows;
        }

        /// <summary>
        /// Beleg für „Eclipse speichert das Gitter mittig zum CT“: Mitte des Planungs-CT (Ursprung + (Anzahl − 1) × Abstand / 2
        /// je Achse), Mitte des gespeicherten Gitters und des Plansummen-Gitters, Mitte der Body-Kontur. Liest nur.
        /// </summary>
        public static List<KeyValuePair<string, string>> Geometry(PlanSum sum, ExternalPlanSetup plan)
        {
            var rows = new List<KeyValuePair<string, string>>();
            Image image = sum.StructureSet.Image;
            VVector ct = Center(image.Origin, image.XDirection, image.XSize, image.XRes, image.YDirection, image.YSize, image.YRes,
                image.ZDirection, image.ZSize, image.ZRes);
            rows.Add(Pair("ct", "Ursprung " + Mm(image.Origin) + ", " + image.XSize + "×" + image.YSize + "×" + image.ZSize + " Voxel, "
                + Ui.N(image.XRes, 3) + "×" + Ui.N(image.YRes, 3) + "×" + Ui.N(image.ZRes, 3) + " mm, Mitte " + Mm(ct)));
            foreach (var d in new[] { new KeyValuePair<string, Dose>("saved_dose", plan.Dose), new KeyValuePair<string, Dose>("sum_dose", sum.Dose) })
            {
                if (d.Value == null) continue;
                Dose dose = d.Value;
                VVector c = Center(dose.Origin, dose.XDirection, dose.XSize, dose.XRes, dose.YDirection, dose.YSize, dose.YRes,
                    dose.ZDirection, dose.ZSize, dose.ZRes);
                rows.Add(Pair(d.Key, "Ursprung " + Mm(dose.Origin) + ", Mitte " + Mm(c) + ", Mitte − CT-Mitte = " + Mm(Diff(c, ct))
                    + " (" + Ui.N(Distance(c, ct), 1) + " mm)"));
            }
            Structure body = sum.StructureSet.Structures.FirstOrDefault(s => s.DicomType == "EXTERNAL" && !s.IsEmpty);
            if (body != null && body.MeshGeometry != null)
            {
                var b = body.MeshGeometry.Bounds;
                var bc = new VVector(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
                rows.Add(Pair("body", "Mitte der Body-Kontur " + Mm(bc) + ", − CT-Mitte = " + Mm(Diff(bc, ct))));
            }
            return rows;
        }

        private static VVector Center(VVector origin, VVector xd, int xs, double xr, VVector yd, int ys, double yr, VVector zd, int zs, double zr)
        {
            return Move(origin, xd, (xs - 1) * xr / 2.0, yd, (ys - 1) * yr / 2.0, zd, (zs - 1) * zr / 2.0);
        }

        private static VVector Diff(VVector a, VVector b) { return new VVector(a.x - b.x, a.y - b.y, a.z - b.z); }

        private static double? Absolute(DoseValue value, double? totalGy, double normalization)
        {
            if (double.IsNaN(value.Dose)) return null;
            if (value.Unit == DoseValue.DoseUnit.Percent)
                return totalGy.HasValue ? value.Dose / 100.0 * totalGy.Value * 100.0 / normalization : (double?)null;
            return Gy(value);
        }

        /// <summary>Auswertepläne, die dieses Skript früher für diese Plansumme angelegt hat (Kommentar-Marke).</summary>
        public static List<ExternalPlanSetup> Copies(PlanSum sum)
        {
            string mark = Marker + " source=" + sum.Course.Id + "/" + sum.Id + " ";
            return sum.Course.PlanSetups.OfType<ExternalPlanSetup>()
                .Where(p => p.Id.StartsWith(PlanPrefix) && p.Comment != null && p.Comment.StartsWith(mark))
                // Ältester zuerst, jüngster zuletzt (LastOrDefault = zuletzt angelegter). Nach der ID sortiert käme
                // „zSum_…_2“ vor „zSum_…S“ – dann hätte man am 19.11.2026 den älteren Plan geprüft.
                .OrderBy(p => p.CreationDateTime.HasValue ? p.CreationDateTime.Value : DateTime.MinValue).ThenBy(p => p.Id).ToList();
        }

        /// <summary>Entfernt Auswertepläne dieses Skripts (nur ungenehmigte). Gibt die Zahl der entfernten zurück.</summary>
        public static int Remove(Patient patient, IEnumerable<ExternalPlanSetup> plans)
        {
            patient.BeginModifications();
            int removed = 0;
            foreach (ExternalPlanSetup plan in plans.ToList())
            {
                Course course = plan.Course;
                if (plan.ApprovalStatus != PlanSetupApprovalStatus.UnApproved || !course.CanRemovePlanSetup(plan)) continue;
                course.RemovePlanSetup(plan);
                removed++;
            }
            return removed;
        }

        // ---- Hilfen: Geometrie ------------------------------------------------------------------

        /// <summary>
        /// Wo liegt das Gitter nach dem Speichern? Beobachtung in Eclipse 18: Größe und Auflösung bleiben, das Gitter
        /// wird aber mittig zum CT abgelegt. Ursprung = CT-Mitte minus halbe Gitter-Ausdehnung. Ob die Vorhersage
        /// stimmt, zeigt der Selbsttest nach dem Speichern ("getroffen").
        /// </summary>
        public static VVector SavedOrigin(Image image, Dose dose)
        {
            VVector center = Move(image.Origin,
                image.XDirection, (image.XSize - 1) * image.XRes / 2.0,
                image.YDirection, (image.YSize - 1) * image.YRes / 2.0,
                image.ZDirection, (image.ZSize - 1) * image.ZRes / 2.0);
            return Move(center,
                dose.XDirection, -(dose.XSize - 1) * dose.XRes / 2.0,
                dose.YDirection, -(dose.YSize - 1) * dose.YRes / 2.0,
                dose.ZDirection, -(dose.ZSize - 1) * dose.ZRes / 2.0);
        }

        /// <summary>Zielvolumen für Prüfung und Vergleich: PTV (DICOM-Typ oder Namensanfang), keine Hilfsstruktur, mind. 10 Voxel.</summary>
        public static IEnumerable<Structure> Targets(StructureSet set, Dose dose)
        {
            double voxelCm3 = dose.XRes * dose.YRes * dose.ZRes / 1000.0;
            return set.Structures.Where(s => !s.IsEmpty
                && (s.DicomType == "PTV" || s.Id.StartsWith("PTV", StringComparison.OrdinalIgnoreCase))
                && !TargetPick.IsHelper(s.Id) && s.Volume >= 10 * voxelCm3);
        }

        /// <summary>Liegen alle Netzpunkte der Struktur im Gitter mit diesem Ursprung?</summary>
        private static bool Contains(Dose dose, VVector origin, Structure s)
        {
            foreach (System.Windows.Media.Media3D.Point3D p in s.MeshGeometry.Positions)
            {
                var point = new VVector(p.X, p.Y, p.Z);
                double x = Project(point, origin, dose.XDirection) / dose.XRes;
                double y = Project(point, origin, dose.YDirection) / dose.YRes;
                double z = Project(point, origin, dose.ZDirection) / dose.ZRes;
                if (x < -0.5 || x > dose.XSize - 0.5 || y < -0.5 || y > dose.YSize - 0.5 || z < -0.5 || z > dose.ZSize - 0.5) return false;
            }
            return true;
        }

        private struct Axis
        {
            public bool Inside;
            public int Low, High;
            public double Fraction;
        }

        private static Axis[] BuildAxis(int targetSize, int sourceSize, double sourceAtZero, double step)
        {
            var axis = new Axis[targetSize];
            for (int t = 0; t < targetSize; t++)
            {
                double index = sourceAtZero + t * step;
                if (index < 0 || index > sourceSize - 1) continue;   // außerhalb: Inside bleibt false
                int low = (int)Math.Floor(index);
                axis[t] = new Axis { Inside = true, Low = low, High = Math.Min(low + 1, sourceSize - 1), Fraction = index - low };
            }
            return axis;
        }

        private static double Project(VVector point, VVector origin, VVector direction)
        {
            return (point.x - origin.x) * direction.x + (point.y - origin.y) * direction.y + (point.z - origin.z) * direction.z;
        }

        private static VVector Move(VVector p, VVector d1, double s1, VVector d2, double s2, VVector d3, double s3)
        {
            return new VVector(p.x + d1.x * s1 + d2.x * s2 + d3.x * s3,
                p.y + d1.y * s1 + d2.y * s2 + d3.y * s3,
                p.z + d1.z * s1 + d2.z * s2 + d3.z * s3);
        }

        private static bool Same(VVector a, VVector b)
        {
            return Math.Abs(a.x - b.x) < 1e-6 && Math.Abs(a.y - b.y) < 1e-6 && Math.Abs(a.z - b.z) < 1e-6;
        }

        private static double Distance(VVector a, VVector b)
        {
            return Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y) + (a.z - b.z) * (a.z - b.z));
        }

        // ---- Hilfen: Werte ----------------------------------------------------------------------

        /// <summary>DoseValue in Gy; null bei relativer Darstellung oder unbekanntem Wert.</summary>
        internal static double? Gy(DoseValue value)
        {
            if (double.IsNaN(value.Dose)) return null;
            if (value.Unit == DoseValue.DoseUnit.Gy) return value.Dose;
            if (value.Unit == DoseValue.DoseUnit.cGy) return value.Dose / 100.0;
            return null;
        }

        internal static bool Matches(double? expected, double? actual)
        {
            if (!expected.HasValue || !actual.HasValue) return false;
            return Math.Abs(expected.Value - actual.Value) <= Math.Max(MinToleranceGy, Math.Abs(expected.Value) * RelativeTolerance);
        }

        /// <summary>Gerät, Energie und Dosisleistung vom Behandlungsfeld; "6X-FFF" wird zu Energie "6X" + Fluenz "FFF".</summary>
        private static ExternalBeamMachineParameters Machine(Beam beam)
        {
            string[] parts = beam.EnergyModeDisplayName.Split('-');
            return new ExternalBeamMachineParameters(beam.TreatmentUnit.Id, parts[0], beam.DoseRate, "STATIC", parts.Length > 1 ? parts[1] : null);
        }

        /// <summary>Kurze, wiederholbare Plan-ID (höchstens 13 Zeichen): zSum_&lt;Plansumme&gt;, bei Bedarf mit _2, _3 …</summary>
        internal static string FreePlanId(string sumId, ICollection<string> taken)
        {
            var clean = new StringBuilder();
            foreach (char ch in sumId ?? string.Empty) if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') clean.Append(ch);
            string core = PlanPrefix + clean;
            string first = core.Length > 13 ? core.Substring(0, 13) : core;
            if (!taken.Contains(first)) return first;
            for (int n = 2; n < 100; n++)
            {
                string suffix = "_" + n;
                string id = (core.Length > 13 - suffix.Length ? core.Substring(0, 13 - suffix.Length) : core) + suffix;
                if (!taken.Contains(id)) return id;
            }
            throw new InvalidOperationException("Keine freie Plan-ID für " + sumId + ".");
        }

        internal static string Mm(VVector v)
        {
            return "(" + Ui.N(v.x, 1) + "; " + Ui.N(v.y, 1) + "; " + Ui.N(v.z, 1) + ") mm";
        }

        private static string Pairs(double? a, double? b)
        {
            return (a.HasValue ? Ui.N(a.Value, 2) : "–") + " / " + (b.HasValue ? Ui.N(b.Value, 2) : "–");
        }

        internal static KeyValuePair<string, string> Pair(string key, string value)
        {
            return new KeyValuePair<string, string>(key, value);
        }
    }

    /// <summary>Fenster: Plansumme wählen -> Vorschau -> Vorab-Prüfung -> Ablauf -> Ergebnis -> gespeicherten Stand prüfen.</summary>
    /// <summary>
    /// Export des gespeicherten Auswerteplans als TROCKENLAUF, nach dem Muster aus 05b: welche Objekte (CT, RTSTRUCT,
    /// RTPLAN, RTDOSE) und welche C-MOVE-Aufträge an den ARIA DICOM DB Daemon. Exportiert werden kann nur, was gespeichert
    /// ist – den Plan aus der laufenden Sitzung kennt der Daemon nicht. Und erst nach dem PTV-Vergleich in frischer Sitzung.
    /// Der Transfer fehlt absichtlich: kein Netzwerkcode, kein Fremdprogramm. MoveJob und DicomConfig sind aus 05b eingebettet.
    /// </summary>
    internal static class PlanSumExport
    {
        public const bool TransferEnabled = false;
        public const string TransferOff = "In dieser Vorführfassung deaktiviert: Der Transfer ist nicht eingebaut. "
            + "Wie der C-MOVE aussieht, zeigt Stufe 5b (dort ebenfalls hinter einem Schalter).";
        public const string NotSaved = "Exportiert wird nur der gespeicherte Auswerteplan: erst speichern, dann in neuer Sitzung "
            + "den PTV-Vergleich rechnen, dann exportieren.";
        public static readonly string[] Headers = { "Art", "Objekt", "Auftrag (UID als Platzhalter)" };

        /// <summary>Die C-MOVE-Aufträge für einen gespeicherten Auswerteplan. Liest nur.</summary>
        public static List<MoveJob> Jobs(ExternalPlanSetup plan)
        {
            var jobs = new List<MoveJob>();
            if (plan == null) return jobs;
            string name = plan.Course.Id + "/" + plan.Id;
            StructureSet set = plan.StructureSet;
            if (set != null && set.Image != null && set.Image.Series != null)
                Add(jobs, "CT", "SERIES", "0020,000E", set.Image.Series.UID, name + " · Planungs-CT");
            if (set != null) Add(jobs, "RS", "IMAGE", "0008,0018", set.UID, name + " · RTSTRUCT");
            Add(jobs, "RP", "IMAGE", "0008,0018", plan.UID, name + " · RTPLAN (mit Setup-Feld)");
            if (plan.Dose != null) Add(jobs, "RD", "IMAGE", "0008,0018", plan.Dose.UID, name + " · RTDOSE (Summendosis)");
            return jobs;
        }

        private static void Add(List<MoveJob> jobs, string kind, string level, string tag, string uid, string label)
        {
            if (string.IsNullOrWhiteSpace(uid)) return;
            jobs.Add(new MoveJob { Kind = kind, Level = level, Tag = tag, Uid = uid, Label = label });
        }

        /// <summary>Tabellenzeilen fürs Fenster und JSON – ohne UID (Platzhalter), ohne Patientenbezug.</summary>
        public static List<string[]> Rows(IEnumerable<MoveJob> jobs, DicomConfig c)
        {
            return jobs.Select(j => new[] { j.Kind, j.Label, DicomConfig.Describe(j, c, false) }).ToList();
        }

        /// <summary>Nur ob eine Verbindung eingetragen ist – den Pfad der Datei zeigt das Fenster nicht.</summary>
        public static string ConfigText(DicomConfig c)
        {
            return c == null
                ? "Keine dicom-export.ini gefunden – die Aufträge zeigen Platzhalter (Vorlage: 05b_DicomExport\\dicom-export.example.ini)."
                : "dicom-export.ini gefunden, " + (c.Complete ? "vollständig." : "unvollständig – Angaben fehlen.");
        }
    }

    internal sealed class PlanSumDoseView
    {
        public readonly SummitWindow Window;
        private readonly Patient patient;
        private readonly List<SumChoice> choices;
        private readonly System.Windows.Controls.ComboBox pick;
        private readonly System.Windows.Controls.Border components = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border preview = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border checks = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border stepsHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border resultHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border savedHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border exportHolder = new System.Windows.Controls.Border();
        private readonly DicomConfig config = DicomConfig.Load(null);
        private ExternalPlanSetup verified;  // gespeicherter Auswerteplan, dessen PTV-Vergleich in dieser Sitzung ok war
        private readonly System.Windows.Controls.Button compareButton = Ui.FlatButton("PTV-Vergleich rechnen", false);
        private readonly System.Windows.Controls.Button applyButton;
        private readonly System.Windows.Controls.Button removeButton;
        private StepList steps;
        private ExternalPlanSetup created;   // in dieser Sitzung angelegt – noch nicht gespeichert
        private bool wrote;

        public static readonly string[] ComponentHeaders = { "Kurs", "Plan", "Fx", "Gy/Fx", "Gesamt (Gy)", "± Gewicht", "Dosis" };
        public static readonly string[] CheckHeaders = { "Voraussetzung", "Gefunden" };
        public static readonly string[] CompareHeaders = { "PTV", "Mittel (Gy) Summe / Plan", "Maximum (Gy)", "D95 (Gy)" };
        public const string StatusReady = "Stufe 4b von 7  ·  schreibend  ·  Plansumme und Komponenten werden nur gelesen";
        public const string StatusBlocked = "Vorab-Prüfung nicht erfüllt – es wird nichts angelegt.";
        public const string StatusDone = "Fertig. Speichern entscheidest du nach dem Schließen; danach den Selbsttest starten.";
        public const string ResultEmpty = "Noch nichts angelegt.";
        public const string SavedHint = "Nach dem Speichern in einer neuen Sitzung prüfen: Mittel, Maximum und D95 je PTV gegen die Plansumme.";

        public PlanSumDoseView(Patient patient, List<SumChoice> choices, SumChoice selected)
        {
            this.patient = patient;
            this.choices = choices;
            Window = new SummitWindow("Plan Sum Dose", "Patient-Kontext  ·  " + choices.Count + " Plansumme(n)", 960, 900);
            pick = Ui.Combo(choices.Select(c => c.Label), selected == null ? null : selected.Label);
            pick.SelectionChanged += delegate { Show(); };
            Window.AddCard("1 · Plansumme wählen", Ui.Stack(Ui.Field("Plansumme", pick), components));
            Window.AddCard("2 · Vorschau: technische Verschreibung und Gitter", preview);
            Window.AddCard("3 · Vorab-Prüfung", checks);
            Window.AddCard("4 · Ablauf", stepsHolder);
            Window.AddCard("5 · Ergebnis", resultHolder);
            compareButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            compareButton.Click += delegate { CompareSaved(); };
            Window.AddCard("6 · Gespeicherten Stand prüfen (frische Sitzung)", savedHolder);
            Window.AddCard("7 · Export (Trockenlauf)", exportHolder);

            applyButton = Window.AddButton("Auswerteplan anlegen", true, Apply);
            removeButton = Window.AddButton("Angelegte entfernen", false, RemoveCopies);
            Window.AddButton("Schließen", false, Window.Close);
            Show();
        }

        /// <summary>
        /// Für den Selbsttest: baut den Inhalt zweimal neu (wie nach „Auswerteplan anlegen“), ohne etwas zu schreiben.
        /// Fängt den Fehler „already the logical child of another element“ ab, der am 19.11.2026 nativ auftrat.
        /// </summary>
        public int ProbeRebuild()
        {
            Show();
            RefreshSaved();
            Show();
            return 3;
        }

        private SumChoice Current
        {
            get { return pick.SelectedIndex < 0 ? null : choices[pick.SelectedIndex]; }
        }

        /// <summary>Zeigt die gewählte Plansumme; Schrittliste und Ergebnis beginnen von vorn.</summary>
        private void Show()
        {
            SumChoice c = Current;
            if (c == null) return;
            components.Child = Ui.Table(ComponentHeaders, c.Components, c.ComponentLights);
            preview.Child = Ui.Stack(Ui.KeyValues(c.Preview),
                Ui.Hint("Die Verschreibung ist eine technische Darstellung (1 Fraktion = Summe der Komponenten), keine klinische Fraktionierung."));
            checks.Child = Ui.Table(CheckHeaders, c.Checks, c.Lights);
            steps = new StepList(PlanSumDose.Steps);
            stepsHolder.Child = steps;
            if (!wrote) resultHolder.Child = Ui.Notice(Light.Info, ResultEmpty);
            applyButton.IsEnabled = c.CanRun && !wrote;
            RefreshSaved();
            Window.SetStatus(wrote ? StatusDone : c.CanRun ? StatusReady : StatusBlocked);
        }

        private List<ExternalPlanSetup> SavedCopies(SumChoice c)
        {
            return PlanSumDose.Copies(c.Sum).Where(p => !IsCreated(p)).ToList();
        }

        /// <summary>
        /// Ist das der in dieser Sitzung angelegte, noch ungespeicherte Plan? Vergleich über Kurs und Plan-ID, nicht über
        /// ReferenceEquals: ESAPI liefert je Zugriff ein neues Objekt (wie bei Course). Mit ReferenceEquals galt der neue Plan
        /// am 19.11.2026 als „gespeichert“; Karte 6 verglich dann den Sitzungsstand (Gitter noch mit dem Ursprung der
        /// Plansumme) und meldete fälschlich „weicht ab“. Der gespeicherte Stand war in frischer Sitzung richtig.
        /// </summary>
        private bool IsCreated(PlanSetup p)
        {
            return created != null && p != null && p.Id == created.Id && p.Course.Id == created.Course.Id;
        }

        private void RefreshSaved()
        {
            SumChoice c = Current;
            List<ExternalPlanSetup> saved = SavedCopies(c);
            int all = saved.Count + (PlanSumDose.Copies(c.Sum).Any(IsCreated) ? 1 : 0);
            removeButton.Content = "Angelegte entfernen (" + all + ")";
            removeButton.IsEnabled = all > 0;
            compareButton.IsEnabled = saved.Count > 0;
            string pending = created != null && PlanSumDose.Copies(c.Sum).Any(IsCreated)
                ? " Eben angelegt und noch nicht gespeichert: " + created.Id + " – in dieser Sitzung nicht vergleichbar, weil Eclipse das Gitter erst beim Speichern verschiebt."
                : string.Empty;
            savedHolder.Child = Ui.Stack(Ui.Notice(Light.Info, (saved.Count == 0
                    ? "Kein gespeicherter Auswerteplan für diese Plansumme. " + SavedHint
                    : "Gespeichert: " + string.Join(", ", saved.Select(p => p.Id)) + ". " + SavedHint) + pending),
                compareButton);
            ShowExport();
        }

        /// <summary>Karte 7: Aufträge für den zuletzt gespeicherten Auswerteplan; Transfer immer aus. Baut neue Elemente.</summary>
        private void ShowExport()
        {
            SumChoice c = Current;
            ExternalPlanSetup last = c == null ? null : SavedCopies(c).LastOrDefault();
            if (last == null)
            {
                exportHolder.Child = Ui.Notice(Light.Info, PlanSumExport.NotSaved);
                return;
            }
            bool checkedOk = verified != null && verified.Id == last.Id && verified.Course.Id == last.Course.Id;
            var transfer = Ui.Check("DICOM-Transfer ausführen", false);
            transfer.IsEnabled = PlanSumExport.TransferEnabled;   // Vorführfassung: immer ausgegraut
            exportHolder.Child = Ui.Stack(
                checkedOk ? Ui.Notice(Light.Ok, "PTV-Vergleich für " + last.Id + " ok – diese Aufträge würde der Export senden.")
                          : Ui.Notice(Light.Warn, "Erst den PTV-Vergleich rechnen (Karte 6) – exportiert wird nur ein geprüfter Stand von " + last.Id + "."),
                Ui.Table(PlanSumExport.Headers, PlanSumExport.Rows(PlanSumExport.Jobs(last), config), null),
                Ui.Hint(PlanSumExport.ConfigText(config)),
                transfer,
                Ui.Notice(Light.Info, PlanSumExport.TransferOff));
        }

        private void CompareSaved()
        {
            SumChoice c = Current;
            ExternalPlanSetup last = SavedCopies(c).LastOrDefault();
            if (last == null) return;
            Window.SetStatus("Rechne DVH für Plansumme und " + last.Id + " …");
            try
            {
                SavedCheck check = PlanSumDose.Compare(c.Sum, last);
                savedHolder.Child = Ui.Stack(Ui.Notice(check.Verdict, check.Summary), Ui.KeyValues(check.Values),
                    Ui.Table(CompareHeaders, check.Rows, check.Lights));
                verified = check.Verdict == Light.Ok ? last : null;
                ShowExport();
                Window.SetStatus(check.Verdict == Light.Ok ? "Gespeicherter Stand geprüft." : "Gespeicherter Stand weicht ab.");
            }
            catch (Exception exception)
            {
                savedHolder.Child = Ui.Notice(Light.Fail, "Vergleich nicht möglich: " + exception.Message);
                Window.SetStatus("Vergleich fehlgeschlagen.");
            }
        }

        public void Apply()
        {
            SumChoice c = Current;
            if (c == null || !c.CanRun || wrote) return;
            string question = "Auswerteplan anlegen?\n\n"
                + "Plansumme: " + c.Label + "\n"
                + "Neuer Plan: " + c.NewPlanId + " im Kurs " + c.Sum.Course.Id + "\n"
                + "Technische Verschreibung: 1 × " + Ui.N(c.TotalGy, 3) + " Gy, Normierung 100 %\n\n"
                + "Die Plansumme und ihre Pläne bleiben unverändert. Gespeichert wird erst, wenn du es nach dem Schließen bestätigst.";
            if (System.Windows.MessageBox.Show(question, "Plan Sum Dose", System.Windows.MessageBoxButton.OKCancel,
                    System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.OK) return;

            applyButton.IsEnabled = false;   // genau ein Schreibvorgang je Start
            wrote = true;
            int current = 0;
            try
            {
                SumResult result = PlanSumDose.Apply(patient, c, delegate(int index, Light light, string detail)
                {
                    current = index;
                    steps.Set(index, light, detail);
                    Window.Pump();   // Fenster neu zeichnen, während ESAPI weiterarbeitet
                });
                created = result.Plan;
                resultHolder.Child = Ui.Stack(Ui.Notice(Light.Ok, "Angelegt: " + result.Where), Ui.KeyValues(result.Values));
                Window.SetStatus(StatusDone);
            }
            catch (Exception exception)
            {
                steps.Set(current, Light.Fail, exception.Message);
                resultHolder.Child = Ui.Notice(Light.Fail, "Abgebrochen in Schritt " + (current + 1) + ". Bitte ohne Speichern schließen.");
                Window.SetStatus("Fehler – nichts speichern.");
            }
            RefreshSaved();
        }

        private void RemoveCopies()
        {
            SumChoice c = Current;
            List<ExternalPlanSetup> plans = PlanSumDose.Copies(c.Sum);
            if (plans.Count == 0) return;
            string question = "Diese Auswertepläne entfernen?\n\n" + string.Join(", ", plans.Select(p => p.Id))
                + "\n\nEntfernt werden nur ungenehmigte Pläne mit der Marke dieses Skripts. Wirksam wird es erst, wenn du speicherst.";
            if (System.Windows.MessageBox.Show(question, "Plan Sum Dose", System.Windows.MessageBoxButton.OKCancel,
                    System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.OK) return;
            try
            {
                int removed = PlanSumDose.Remove(patient, plans);
                if (created != null && !PlanSumDose.Copies(c.Sum).Any(IsCreated)) created = null;
                Window.SetStatus(removed + " von " + plans.Count + " entfernt. Speichern entscheidest du nach dem Schließen.");
            }
            catch (Exception exception)
            {
                Window.SetStatus("Entfernen fehlgeschlagen: " + exception.Message);
            }
            RefreshSaved();
        }

        /// <summary>Karte 7 als JSON: Aufträge für den zuletzt gespeicherten Auswerteplan, ohne UIDs.</summary>
        private static string ExportJson(SumChoice c, SavedCheck saved)
        {
            ExternalPlanSetup last = PlanSumDose.Copies(c.Sum).LastOrDefault();
            if (last == null) return Json.NoticeCard("7 · Export (Trockenlauf)", Light.Info, PlanSumExport.NotSaved);
            bool ok = saved != null && saved.Verdict == Light.Ok;
            return Json.TableCard("7 · Export (Trockenlauf)", PlanSumExport.Headers,
                PlanSumExport.Rows(PlanSumExport.Jobs(last), DicomConfig.Load(null)), null,
                Json.Notice(ok ? Light.Ok : Light.Warn, ok ? "PTV-Vergleich ok – diese Aufträge würde der Export senden."
                    : "Erst den PTV-Vergleich rechnen – exportiert wird nur ein geprüfter Stand."));
        }

        /// <summary>
        /// Fensterinhalt als JSON – daraus baut die Präsentation editierbare Objekte. steps, result und saved dürfen
        /// null sein; dann sieht es aus wie vor dem Anlegen.
        /// </summary>
        public static string ToJson(SumChoice c, int sumCount, IList<KeyValuePair<Light, string>> steps, SumResult result, SavedCheck saved)
        {
            var stepItems = new List<KeyValuePair<Light, string>>();
            for (int i = 0; i < PlanSumDose.Steps.Length; i++)
            {
                bool known = steps != null && i < steps.Count;
                stepItems.Add(new KeyValuePair<Light, string>(known ? steps[i].Key : Light.None,
                    (i + 1) + ". " + PlanSumDose.Steps[i] + (known && !string.IsNullOrEmpty(steps[i].Value) ? "  –  " + steps[i].Value : string.Empty)));
            }
            bool done = result != null;
            return Json.View("04b_PlanSumDose", "Plan Sum Dose", "Patient-Kontext  ·  " + sumCount + " Plansumme(n)", new[]
                {
                    Json.TableCard("1 · Plansumme wählen", ComponentHeaders, c.Components, c.ComponentLights,
                        Json.Notice(Light.Info, "Plansumme: " + c.Label)),
                    Json.ValuesCard("2 · Vorschau: technische Verschreibung und Gitter", c.Preview),
                    Json.TableCard("3 · Vorab-Prüfung", CheckHeaders, c.Checks, c.Lights, null),
                    Json.StepsCard("4 · Ablauf", stepItems),
                    done ? Json.ValuesCard("5 · Ergebnis", result.Values) : Json.NoticeCard("5 · Ergebnis", Light.Info, ResultEmpty),
                    saved == null
                        ? Json.NoticeCard("6 · Gespeicherten Stand prüfen (frische Sitzung)", Light.Info, SavedHint)
                        : Json.TableCard("6 · Gespeicherten Stand prüfen (frische Sitzung)", CompareHeaders, saved.Rows, saved.Lights,
                            Json.Notice(saved.Verdict, saved.Summary)),
                    ExportJson(c, saved)
                }, done ? StatusDone : c.CanRun ? StatusReady : StatusBlocked, "Auswerteplan anlegen", "Angelegte entfernen", "Schließen");
        }
    }

    /// <summary>
    /// Einstieg ohne Fenster, liest nur: alle Plansummen, Vorab-Prüfung, Fensteraufbau – und, falls schon ein
    /// Auswerteplan gespeichert ist, der PTV-Vergleich in dieser frischen Sitzung (der eigentliche Nachweis).
    /// </summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("04b_PlanSumDose");
            try
            {
                if (context.Patient == null)
                {
                    report.Add(Light.Fail, "context", "kein Patient im Kontext");
                }
                else
                {
                    List<SumChoice> choices = PlanSumDose.InspectAll(context.Patient);
                    report.Add(choices.Count > 0 ? Light.Ok : Light.Warn, "plan_sums", choices.Count);
                    if (choices.Count == 0)
                        foreach (string line in Candidates(context.Patient)) report.Add(Light.Info, "candidate", line);
                    for (int n = 0; n < choices.Count; n++)
                    {
                        SumChoice c = choices[n];
                        string key = "sum" + (n + 1);
                        report.Add(key, c.Label + ", " + c.Components.Count + " Komponenten, Summe " + Ui.N(c.TotalGy, 3)
                            + " Gy, DoseMax3D " + Ui.N(c.MaxGy, 3) + " Gy");
                        for (int i = 0; i < c.Checks.Count; i++) report.Add(c.Lights[i] == Light.Fail ? Light.Warn : c.Lights[i], key + " " + c.Checks[i][0], c.Checks[i][1]);
                        foreach (KeyValuePair<string, string> pair in c.Preview) report.Add(key + " " + pair.Key, pair.Value);
                        report.Add(key + " can_run", c.CanRun);
                        // Komponenten lesend nachweisen: verschiedene Pläne (UID), alle im Kurs der Summe, Erstelldaten (keine UIDs ausgeben).
                        List<PlanSetup> parts = c.Sum.PlanSetups.ToList();
                        HashSet<string> courseUids = new HashSet<string>(context.Patient.Courses.Where(k => k.Id == c.Sum.Course.Id)
                            .SelectMany(k => k.PlanSetups).Select(p => p.UID));
                        report.Add(Light.Info, key + " components", parts.Count + " Pläne, verschiedene UIDs: "
                            + (parts.Select(p => p.UID).Distinct().Count() == parts.Count)
                            + ", alle im Kurs der Summe: " + parts.All(p => courseUids.Contains(p.UID))
                            + ", erstellt " + string.Join(" / ", parts.Select(p => p.CreationDateTime.HasValue ? p.CreationDateTime.Value.ToString("yyyy-MM-dd") : "?").OrderBy(d => d)));
                    }

                    SumChoice chosen = PlanSumDose.Preferred(choices, context);
                    if (chosen != null)
                    {
                        report.Add(Light.Info, "chosen", chosen.Label);
                        var view = new PlanSumDoseView(context.Patient, choices, chosen);
                        report.Add(Light.Ok, "window_layout_height", Math.Round(view.Window.ProbeLayout()));
                        report.Add(Light.Ok, "window_rebuild", view.ProbeRebuild() + " Neuaufbauten ohne WPF-Fehler");
                        view.Window.Close();

                        SavedCheck saved = null;
                        ExternalPlanSetup last = PlanSumDose.Copies(chosen.Sum).LastOrDefault();
                        if (last == null)
                        {
                            report.Add(Light.Info, "saved_plan", "kein gespeicherter Auswerteplan");
                        }
                        else
                        {
                            saved = PlanSumDose.Compare(chosen.Sum, last);
                            foreach (KeyValuePair<string, string> pair in saved.Values) report.Add("saved " + pair.Key, pair.Value);
                            for (int i = 0; i < saved.Rows.Count; i++)
                                report.Add(saved.Lights[i], "saved PTV " + saved.Rows[i][0],
                                    "Mittel " + saved.Rows[i][1] + " | Maximum " + saved.Rows[i][2] + " | D95 " + saved.Rows[i][3]);
                            report.Add(saved.Verdict, "saved_verdict", saved.Summary);
                            report.Add(Light.Info, "saved dose_origin_vs_sum", PlanSumDose.Mm(last.Dose.Origin) + " / Summe " + PlanSumDose.Mm(chosen.Sum.Dose.Origin)
                                + ", Gitter " + last.Dose.XSize + "×" + last.Dose.YSize + "×" + last.Dose.ZSize
                                + ", Darstellung Plan " + last.DoseValuePresentation);
                            foreach (KeyValuePair<Light, string> point in PlanSumDose.PointCheck(chosen.Sum, last))
                                report.Add(point.Key, "saved points", point.Value);
                            foreach (KeyValuePair<string, string> g in PlanSumDose.Geometry(chosen.Sum, last))
                                report.Add(Light.Info, "geometry " + g.Key, g.Value);
                            // Auch ältere Auswertepläne prüfen: jeder gespeicherte muss für sich stimmen.
                            foreach (ExternalPlanSetup older in PlanSumDose.Copies(chosen.Sum).Where(p => p.Id != last.Id))
                            {
                                SavedCheck o = PlanSumDose.Compare(chosen.Sum, older);
                                List<KeyValuePair<Light, string>> pts = PlanSumDose.PointCheck(chosen.Sum, older);
                                report.Add(o.Verdict, "saved_other " + older.Id, o.Summary + " Ursprung " + PlanSumDose.Mm(older.Dose.Origin)
                                    + "; Punkte " + pts.Count(x => x.Key == Light.Ok) + " von " + pts.Count + " PTV gleich");
                            }
                        }
                        // Export nur als Trockenlauf: Aufträge zählen, Transfer muss aus sein.
                        report.Add(PlanSumExport.TransferEnabled ? Light.Fail : Light.Ok, "export_transfer_enabled", PlanSumExport.TransferEnabled);
                        List<MoveJob> exportJobs = PlanSumExport.Jobs(last);
                        report.Add(Light.Info, "export_jobs", last == null ? "kein gespeicherter Auswerteplan – Export wartet"
                            : exportJobs.Count + " Aufträge (" + string.Join(", ", exportJobs.Select(j => j.Kind)) + ")"
                              + (saved != null && saved.Verdict == Light.Ok ? ", PTV-Vergleich ok" : ", erst nach PTV-Vergleich"));
                        report.Add(Light.Info, "export_config", PlanSumExport.ConfigText(DicomConfig.Load(null)));
                        report.SetView(PlanSumDoseView.ToJson(chosen, choices.Count, null, null, saved));
                    }
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
            }
            report.Save();
        }

        /// <summary>
        /// Ohne Plansumme: welche Pläne könnten eine bilden? Externe Pläne mit gültiger Dosis und Verschreibung,
        /// gruppiert nach Kurs und Planungs-CT (Bildserie). Nur Gruppen mit mindestens zwei Plänen zuerst. Liest nur.
        /// </summary>
        private static List<string> Candidates(Patient patient)
        {
            var lines = new List<string>();
            var plans = patient.Courses.SelectMany(c => c.PlanSetups.OfType<ExternalPlanSetup>())
                .Where(p => p.IsDoseValid && p.StructureSet != null && p.StructureSet.Image != null && p.StructureSet.Image.Series != null
                    && p.NumberOfFractions.HasValue && PlanSumDose.Gy(p.TotalDose).HasValue)
                .ToList();
            foreach (var group in plans.GroupBy(p => p.Course.Id + "|" + p.StructureSet.Image.Series.UID).OrderByDescending(g => g.Count()))
            {
                ExternalPlanSetup first = group.First();
                lines.Add((group.Count() > 1 ? "[" + group.Count() + " Pläne] " : "[1 Plan] ") + "Kurs " + first.Course.Id + ", Bild " + first.StructureSet.Image.Id
                    + ": " + string.Join(", ", group.Select(p => p.Id + " (SS " + p.StructureSet.Id + ", " + p.NumberOfFractions.Value + " × "
                    + Ui.N(PlanSumDose.Gy(p.DosePerFraction) ?? 0, 2) + " Gy, " + p.ApprovalStatus + ")")));
            }
            // Gleiche Plan-ID mehrfach im selben Kurs? Lesend klären, ob es verschiedene Pläne sind (keine UIDs ausgeben).
            foreach (var same in plans.GroupBy(p => p.Course.Id + "/" + p.Id).Where(g => g.Count() > 1))
            {
                List<ExternalPlanSetup> list = same.ToList();
                lines.Add("doppelte ID " + same.Key + ": " + list.Count + " Einträge, verschiedene UIDs: " + (list.Select(p => p.UID).Distinct().Count() == list.Count)
                    + ", ein Kursobjekt: " + list.All(p => ReferenceEquals(p.Course, list[0].Course))
                    + ", Kurse mit dieser ID: " + patient.Courses.Count(c => c.Id == list[0].Course.Id)
                    + ", gleiche Bildserie: " + (list.Select(p => p.StructureSet.Image.Series.UID).Distinct().Count() == 1)
                    + ", ID-Längen " + string.Join("/", list.Select(p => p.Id.Length.ToString()))
                    + ", Felder " + string.Join("/", list.Select(p => p.Beams.Count(b => !b.IsSetupField).ToString()))
                    + ", erstellt " + string.Join(" / ", list.Select(p => p.CreationDateTime.HasValue ? p.CreationDateTime.Value.ToString("yyyy-MM-dd HH:mm") : "?")));
            }
            if (lines.Count == 0) lines.Add("keine Pläne mit gültiger Dosis und Verschreibung");
            return lines;
        }
    }

    // <DicomMove-Embed>  DICOM-Auftraege aus Stufe 5b - nicht hier aendern (Quelle: 05b_DicomExport/DicomExport.cs)
    /// <summary>Ein C-MOVE-Auftrag: eine Serie (SERIES) oder ein Einzelobjekt (IMAGE), mit allen Zielordnern.</summary>
    internal sealed class MoveJob
    {
        public string Kind;      // CT, RS, RP, RD, MR, PT, REG
        public string Level;     // SERIES oder IMAGE
        public string Tag;       // 0020,000E (SeriesInstanceUID) oder 0008,0018 (SOPInstanceUID)
        public string Uid;
        public string Label;     // z. B. "Kurs/Plan · RD" – ohne Patientenbezug
        public List<string> Targets = new List<string>();
        public int Routed = 0;   // nur mit Transfer: zugeordnete Dateien
    }

    /// <summary>
    /// DICOM-Verbindung aus einer Datei, nie aus dem Code. Gesucht wird: Umgebungsvariable SUMMIT_DICOM_INI,
    /// dann %LOCALAPPDATA%\ScriptingSummit\dicom-export.ini, dann dicom-export.ini neben Programm bzw. Skript.
    /// Vorlage: dicom-export.example.ini. Zugangsdaten gibt es bei C-MOVE nicht – nur AE-Titel, Adresse, Ordner.
    /// In der Vorführfassung dient sie nur dazu, die Auftragszeilen mit echten AE-Titeln zu zeigen.
    /// </summary>
    internal sealed class DicomConfig
    {
        public string Source = string.Empty;
        public string Aet, Aec, Aem, Host, ImportRoot;
        public int Port, MaxParallel = 2;

        public bool Complete
        {
            get
            {
                return !string.IsNullOrWhiteSpace(Aet) && !string.IsNullOrWhiteSpace(Aec) && !string.IsNullOrWhiteSpace(Aem)
                    && !string.IsNullOrWhiteSpace(Host) && Port > 0 && !string.IsNullOrWhiteSpace(ImportRoot);
            }
        }

        public static DicomConfig Load(string scriptFolder)
        {
            var candidates = new List<string>();
            string env = Environment.GetEnvironmentVariable("SUMMIT_DICOM_INI");
            if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env);
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScriptingSummit", "dicom-export.ini"));
            candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dicom-export.ini"));
            if (!string.IsNullOrWhiteSpace(scriptFolder)) candidates.Add(Path.Combine(scriptFolder, "dicom-export.ini"));
            foreach (string path in candidates)
            {
                try { if (File.Exists(path)) return Parse(path, File.ReadAllLines(path)); }
                catch (Exception) { /* nächste Stelle */ }
            }
            return null;
        }

        /// <summary>Zeilen "SCHLÜSSEL=Wert"; # und ; beginnen Kommentare.</summary>
        public static DicomConfig Parse(string source, IEnumerable<string> lines)
        {
            var c = new DicomConfig();
            c.Source = source;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line.IndexOf('=') < 1) continue;
                string key = line.Substring(0, line.IndexOf('=')).Trim().ToUpperInvariant();
                string value = line.Substring(line.IndexOf('=') + 1).Trim();
                int number;
                if (key == "AET") c.Aet = value;
                else if (key == "AEC") c.Aec = value;
                else if (key == "AEM") c.Aem = value;
                else if (key == "DICOM_HOST") c.Host = value;
                else if (key == "DICOM_PORT" && int.TryParse(value, out number)) c.Port = number;
                else if (key == "IMPORT_ROOT") c.ImportRoot = value;
                else if (key == "MAX_PARALLEL" && int.TryParse(value, out number)) c.MaxParallel = Math.Max(1, Math.Min(8, number));
            }
            return c;
        }

        /// <summary>
        /// Ein C-MOVE-Auftrag als Zeile: Ebene und Schlüssel, Ziel-AE, Daemon. Ohne Konfiguration mit Platzhaltern.
        /// withUid = false zeigt statt der UID nur, welche UID gemeint ist (fürs Fenster und die Folien).
        /// </summary>
        public static string Describe(MoveJob job, DicomConfig c, bool withUid)
        {
            string uid = withUid ? job.Uid : job.Level == "SERIES" ? "<SeriesInstanceUID>" : "<SOPInstanceUID>";
            return "C-MOVE " + job.Level + " " + job.Tag + "=" + uid + " → " + Or(c == null ? null : c.Aem, "<AEM>")
                + "  (" + Or(c == null ? null : c.Aet, "<AET>") + " an " + Or(c == null ? null : c.Aec, "<AEC>") + " @ "
                + Or(c == null ? null : c.Host, "<HOST>") + ":" + (c == null || c.Port <= 0 ? "<PORT>" : c.Port.ToString(CultureInfo.InvariantCulture)) + ")";
        }

        private static string Or(string value, string fallback) { return string.IsNullOrWhiteSpace(value) ? fallback : value; }
    }
    // </DicomMove-Embed>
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
