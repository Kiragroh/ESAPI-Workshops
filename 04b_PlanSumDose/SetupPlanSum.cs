// ============================================================================================
// SetupPlanSum.cs – Hilfsskript zu 04b: legt EINE Übungs-Plansumme an. SCHREIBT.
//
// Wofür: 04b braucht eine Plansumme. Auf einem Testpatienten ohne Plansumme legt dieses Skript genau eine an –
//   ID "zSummitSum", im Kurs der ausgewählten Pläne, jede Komponente mit "+" und Gewicht 1.
// Sonst ändert es nichts: keine Pläne, keine Strukturen, keine Genehmigung. Gibt es die ID im Kurs schon: Abbruch.
// Welche Pläne: die im Kontext ausgewählten (PlansInScope, z. B. über den Runner), sonst der geöffnete Plan.
// Alle müssen im selben Kurs liegen, auf demselben Planungs-CT, mit gültiger Dosis.
//
// Gleiche Plan-ID mehrfach: Ein Kurs kann zwei verschiedene Pläne mit derselben ID enthalten (z. B. nach einem
//   Import). Eine Auswahl über die ID ist dann nicht eindeutig. Das Skript sucht deshalb zu jedem ausgewählten
//   Plan alle Pläne mit derselben Kurs- und Plan-ID und unterscheidet sie über die Plan-UID. In diesem Fall
//   muss es genau zwei Treffer geben, mit verschiedener UID und verschiedenem Erstelldatum; sonst Abbruch.
//   In der Rückfrage stehen sie mit Erstelldatum, damit man sieht, welche beiden gemeint sind.
//
// Gespeichert wird erst, wenn der Mensch es nach dem Schließen bestätigt. Danach in frischer Sitzung prüfen
// (04b-Selbsttest). Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

[assembly: ESAPIScript(IsWriteable = true)]

namespace VMS.TPS
{
    public class Script
    {
        public const string SumId = "zSummitSum";
        private const string Title = "Übungs-Plansumme";

        public void Execute(ScriptContext context)
        {
            List<PlanSetup> picked = new List<PlanSetup>();
            try { if (context.PlansInScope != null) picked.AddRange(context.PlansInScope); } catch (Exception) { }
            // Im reinen Kurs-/Patienten-Kontext wirft ScriptContext.PlanSetup statt null zu liefern (Runner, 19.11.2026).
            if (picked.Count == 0) { try { if (context.PlanSetup != null) picked.Add(context.PlanSetup); } catch (Exception) { } }

            string problem;
            List<PlanSetup> plans = Resolve(context.Patient, picked, out problem);
            Course course = null;
            if (problem == null) problem = Check(context.Patient, plans, out course);
            if (problem != null)
            {
                MessageBox.Show(problem + "\n\nEs wurde nichts geändert.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // Mit den Planobjekten genau dieses Kurses weiterarbeiten (Zuordnung über die UID).
            List<string> order = plans.Select(p => p.UID).ToList();
            plans = course.PlanSetups.Where(p => order.Contains(p.UID)).OrderBy(p => order.IndexOf(p.UID)).ToList();

            string question = "Plansumme anlegen?\n\nKurs: " + course.Id + "\nNeue Plansumme: " + SumId + "\nKomponenten (je + und Gewicht 1):\n"
                + string.Join("\n", plans.Select(p => "  · " + Describe(p)))
                + "\n\nSonst wird nichts geändert. Gespeichert wird erst, wenn du es nach dem Schließen bestätigst.";
            if (MessageBox.Show(question, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            try
            {
                context.Patient.BeginModifications();
                PlanSum sum = course.CreatePlanSum(plans.Cast<PlanningItem>(), plans[0].StructureSet.Image);
                sum.Id = SumId;
                foreach (PlanSetup plan in plans)
                {
                    sum.SetPlanSumOperation(plan, PlanSumOperation.Addition);
                    sum.SetPlanWeight(plan, 1.0);
                }

                // Gegenprobe: enthält die Summe genau die gewählten Pläne (über die UID, nicht die ID)?
                List<string> wanted = plans.Select(p => p.UID).OrderBy(u => u).ToList();
                List<string> got = sum.PlanSetups.Select(p => p.UID).OrderBy(u => u).ToList();
                if (!wanted.SequenceEqual(got))
                {
                    MessageBox.Show("Die angelegte Summe enthält nicht genau die gewählten Pläne (" + got.Count + " statt " + wanted.Count + ").\n\n"
                        + "Bitte ohne Speichern schließen.", Title, MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                MessageBox.Show("Angelegt: Plansumme " + sum.Id + " im Kurs " + course.Id + " mit " + got.Count + " Komponente(n).\n\n"
                    + "Speichern entscheidest du nach dem Schließen.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception exception)
            {
                MessageBox.Show("Anlegen fehlgeschlagen: " + exception.Message + "\n\nBitte ohne Speichern schließen.", Title,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Zu jedem gewählten Plan alle Pläne mit derselben Kurs- und Plan-ID suchen, über die UID unterscheiden
        /// und doppelt Gefundene zusammenfassen. Gibt es eine Plan-ID mehrfach, müssen es genau zwei eindeutig
        /// unterscheidbare Pläne sein (UID und Erstelldatum verschieden). Liest nur.
        /// </summary>
        internal static List<PlanSetup> Resolve(Patient patient, List<PlanSetup> picked, out string problem)
        {
            problem = null;
            var byUid = new Dictionary<string, PlanSetup>();
            foreach (PlanSetup plan in picked)
            {
                if (plan == null || plan.Course == null) continue;
                IEnumerable<PlanSetup> same = patient == null ? new[] { plan }
                    : patient.Courses.Where(c => c.Id == plan.Course.Id).SelectMany(c => c.PlanSetups).Where(p => p.Id == plan.Id);
                foreach (PlanSetup p in same.Concat(new[] { plan }))
                {
                    if (string.IsNullOrEmpty(p.UID)) { problem = "Ein Plan hat keine UID; die Auswahl ist nicht eindeutig."; return new List<PlanSetup>(); }
                    if (!byUid.ContainsKey(p.UID)) byUid.Add(p.UID, p);
                }
            }
            List<PlanSetup> plans = byUid.Values
                .OrderBy(p => p.CreationDateTime.HasValue ? p.CreationDateTime.Value : DateTime.MaxValue).ThenBy(p => p.Id).ToList();

            bool duplicateId = plans.GroupBy(p => p.Course.Id + "|" + p.Id).Any(g => g.Count() > 1);
            if (duplicateId)
            {
                if (plans.Count != 2)
                    problem = "Eine Plan-ID gibt es mehrfach. Dann müssen es genau zwei Pläne sein, gefunden: " + plans.Count + ".";
                else if (plans[0].Id != plans[1].Id)
                    problem = "Eine Plan-ID gibt es mehrfach, zusätzlich ist ein anderer Plan ausgewählt. Bitte nur die beiden gleichnamigen Pläne wählen.";
                else if (!plans[0].CreationDateTime.HasValue || !plans[1].CreationDateTime.HasValue)
                    problem = "Ein Plan hat kein Erstelldatum; die beiden gleichnamigen Pläne sind nicht eindeutig zu unterscheiden.";
                else if (plans[0].CreationDateTime.Value == plans[1].CreationDateTime.Value)
                    problem = "Die beiden gleichnamigen Pläne haben dasselbe Erstelldatum; sie sind nicht eindeutig zu unterscheiden.";
            }
            return plans;
        }

        /// <summary>
        /// Voraussetzungen; null = alles in Ordnung. Liest nur. Der Kurs wird über seine ID beim Patienten gesucht
        /// (genau einer) und muss alle gewählten Pläne über ihre UID enthalten. Kein Objektvergleich: ESAPI liefert
        /// für denselben Kurs je Plan ein eigenes Objekt (19.11.2026 nativ gesehen).
        /// </summary>
        internal static string Check(Patient patient, List<PlanSetup> plans, out Course course)
        {
            course = null;
            if (plans.Count == 0) return "Kein Plan ausgewählt.";
            if (plans.Count > 3) return "Höchstens drei Pläne auswählen.";
            if (plans.Select(p => p.UID).Distinct().Count() != plans.Count) return "Ein Plan ist doppelt ausgewählt.";
            if (patient == null) return "Kein Patient im Kontext.";
            string courseId = plans[0].Course.Id;
            if (plans.Any(p => p.Course.Id != courseId)) return "Alle Pläne müssen im selben Kurs liegen.";
            List<Course> courses = patient.Courses.Where(c => c.Id == courseId).ToList();
            if (courses.Count != 1) return "Kurs " + courseId + " ist beim Patienten nicht genau einmal vorhanden (" + courses.Count + ").";
            course = courses[0];
            var inCourse = new HashSet<string>(course.PlanSetups.Select(p => p.UID));
            if (plans.Any(p => !inCourse.Contains(p.UID))) return "Nicht alle gewählten Pläne liegen im Kurs " + courseId + ".";
            if (plans.Any(p => p.StructureSet == null || p.StructureSet.Image == null || p.StructureSet.Image.Series == null))
                return "Jeder Plan braucht einen Struktursatz mit Planungs-CT.";
            string series = plans[0].StructureSet.Image.Series.UID;
            if (plans.Any(p => p.StructureSet.Image.Series.UID != series)) return "Alle Pläne müssen auf demselben Planungs-CT liegen.";
            if (plans.Any(p => !p.IsDoseValid)) return "Jeder Plan braucht eine gültige Dosis.";
            if (course.PlanSums.Any(s => string.Equals(s.Id, SumId, StringComparison.OrdinalIgnoreCase)))
                return "Im Kurs " + course.Id + " gibt es schon eine Plansumme " + SumId + ".";
            return null;
        }

        /// <summary>Eine Zeile je Komponente: ID, Erstelldatum, Fraktionen (keine UID).</summary>
        internal static string Describe(PlanSetup plan)
        {
            return plan.Id + "  (erstellt " + (plan.CreationDateTime.HasValue ? plan.CreationDateTime.Value.ToString("yyyy-MM-dd HH:mm") : "?")
                + ", " + plan.NumberOfFractions + " Fx)";
        }
    }
}
