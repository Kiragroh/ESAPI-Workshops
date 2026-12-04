using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
#if VARIAN
using Eclipse = VMS.TPS.Common.Model.API;
using PD = VMS.DV.PD.Scripting;
#endif

[assembly: AssemblyTitle("Plan und Messung")]
[assembly: AssemblyProduct("Scripting Summit Workshop")]
[assembly: AssemblyCompany("Scripting Summit")]
[assembly: AssemblyDescription("Lesendes Workshop-Beispiel fuer ESAPI und Portal Dosimetry")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

internal static class PlanUndMessung
{
    // Ein Aufruf startet zwei getrennte STA-Prozesse dieses einen Programms.
    // Der ESAPI-Prozess endet, bevor der PD-Prozess die Messungen liest.
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && (args[0] == "esapi" || args[0] == "pd"))
            {
                XElement request = XElement.Load(Console.OpenStandardInput());
                RunWorker(args[0], args[1], request).Save(Console.OpenStandardOutput());
                return 0;
            }

            string mode = args.Length == 0 ? "--demo" : args[0];
            if (args.Length > 1 || (mode != "--demo" && mode != "--schulung"))
                throw new WorkshopError("Aufruf mit --demo oder --schulung.");
#if !VARIAN
            if (mode == "--schulung")
                throw new WorkshopError("Der Schulungsmodus braucht den Build mit beiden SDKs.");
#endif
            XElement key = mode == "--demo"
                ? Key("WORKSHOP-SYNTHETISCH", "2.25.10101", "B01")
                : Key(Ask("Kennung des Schulungspatienten"), Ask("DICOM-UID des Plans"), Ask("Feld-ID"));

            XElement plan = RunPhase("esapi", mode, key);
            XElement measurement = RunPhase("pd", mode, plan.Element("key"));
            if (mode == "--demo") Console.WriteLine("Synthetisches Beispiel");
            Console.WriteLine("Feld {0} | {1} Fraktionen | {2} MU | {3} Portalbilder | {4} gespeicherte Analysen",
                (string)plan.Element("key").Attribute("field"), (string)plan.Attribute("fractions"),
                (string)plan.Attribute("mu"), (int)measurement.Attribute("images"),
                (int)measurement.Attribute("analyses"));
            return 0;
        }
        catch (WorkshopError e) { Console.Error.WriteLine(e.Message); }
        catch (Exception e) { Console.Error.WriteLine("Abbruch: " + e.GetType().Name); }
        return 1;
    }

    private static XElement RunPhase(string phase, string mode, XElement key)
    {
        var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, phase + " " + mode) {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8
        };
        using (var child = Process.Start(start))
        {
            // Nur im Speicher: Kenndaten gehen durch eine Pipe, niemals in die Argumentliste.
            key.Save(child.StandardInput.BaseStream);
            child.StandardInput.BaseStream.Close();
            string output = child.StandardOutput.ReadToEnd();
            child.WaitForExit();
            if (child.ExitCode != 0) throw new WorkshopError("Teilschritt abgebrochen: " + phase);
            return XElement.Parse(output);
        }
    }

    private static XElement RunWorker(string phase, string mode, XElement key)
    {
        if (mode == "--demo") return Synthetic(phase, key);
#if VARIAN
        if (mode == "--schulung")
            return phase == "esapi" ? ReadEclipse(key) : ReadPortalDosimetry(key);
#endif
        throw new WorkshopError("Unbekannter Modus.");
    }

#if VARIAN
    private static XElement ReadEclipse(XElement key)
    {
        using (var app = Eclipse.Application.CreateApplication())
        {
            var patient = app.OpenPatientById((string)key.Attribute("patient"));
            try
            {
                CheckPatient(patient == null ? null : patient.Id, key);
                var plan = One(patient.Courses.SelectMany(c => c.ExternalPlanSetups)
                    .Where(p => p.UID == (string)key.Attribute("uid")), "ESAPI-Plan");
                var beam = One(plan.Beams.Where(b => !b.IsSetupField &&
                    b.Id == (string)key.Attribute("field")), "ESAPI-Feld");
                return Plan(Key(patient.Id, plan.UID, beam.Id), beam.BeamNumber,
                    plan.NumberOfFractions, beam.Meterset.Value);
            }
            finally { if (patient != null) app.ClosePatient(); }
        }
    }

    private static XElement ReadPortalDosimetry(XElement key)
    {
        using (var app = PD.Application.CreateApplication())
        {
            var patient = app.OpenPatientById((string)key.Attribute("patient"));
            try
            {
                CheckPatient(patient == null ? null : patient.Id, key);
                var plan = One(patient.PDPlanSetups.Where(p => p.PlanSetup != null &&
                    p.PlanSetup.UID == (string)key.Attribute("uid")), "PD-Plan");
                var field = One(plan.Beams.Where(f => f.Beam != null &&
                    f.Beam.BeamNumber == (int)key.Attribute("number") &&
                    f.Beam.Id == (string)key.Attribute("field")), "PD-Feld");
                // Ein Bild kann keine, eine oder mehrere gespeicherte Analysen haben.
                // Direkte Feldzuordnung: zusammengesetzte Bilder separat betrachten.
                return Measurement(field.PortalDoseImages.Where(i => !i.IsCompositeImage)
                    .Select(i => i.Analyses.Count()));
            }
            finally { if (patient != null) app.ClosePatient(); }
        }
    }
#endif

    private static XElement Synthetic(string phase, XElement key)
    {
        CheckPatient("WORKSHOP-SYNTHETISCH", key);
        // B01 kommt unter mehreren Plan-UIDs vor. Der dritte Fall enthält ein Duplikat.
        var plans = new[] { "2.25.10101", "2.25.20202", "2.25.30303" };
        string uid = One(plans.Where(p => p == (string)key.Attribute("uid")), "Demo-Plan");
        var fields = new[] { new { Id = "B01", Number = 1 }, new { Id = "B02", Number = 2 } };
        if (phase == "esapi")
        {
            var beam = One(fields.Where(b => b.Id == (string)key.Attribute("field")), "Demo-Feld");
            return Plan(Key("WORKSHOP-SYNTHETISCH", uid, beam.Id), beam.Number, 30, 215.4);
        }
        var pdFields = uid == plans[2] ? fields.Concat(fields.Take(1)) : fields;
        var pdBeam = One(pdFields.Where(b => b.Id == (string)key.Attribute("field") &&
            b.Number == (int)key.Attribute("number")), "Demo-PD-Feld");
        return Measurement(uid == plans[0] && pdBeam.Number == 1 ? new[] { 0, 2 } : new int[0]);
    }

    private static XElement Measurement(IEnumerable<int> analysisCounts)
    {
        int[] counts = analysisCounts.ToArray();
        return new XElement("measurement", new XAttribute("images", counts.Length),
            new XAttribute("analyses", counts.Sum()));
    }

    private static XElement Plan(XElement key, int number, int? fractions, double mu)
    {
        key.SetAttributeValue("number", number);
        return new XElement("plan", key, new XAttribute("fractions",
            fractions.HasValue ? fractions.Value.ToString() : "unbekannt"), new XAttribute("mu", mu));
    }

    private static T One<T>(IEnumerable<T> candidates, string label)
    {
        var matches = candidates.Take(2).ToList();
        if (matches.Count == 0) throw new WorkshopError(label + " fehlt.");
        if (matches.Count != 1) throw new WorkshopError(label + " ist mehrdeutig.");
        return matches[0];
    }

    private static XElement Key(string patient, string uid, string field)
    {
        if (new[] { patient, uid, field }.Any(String.IsNullOrWhiteSpace))
            throw new WorkshopError("Patientenkennung, Plan-UID und Feld-ID sind erforderlich.");
        return new XElement("key", new XAttribute("patient", patient),
            new XAttribute("uid", uid), new XAttribute("field", field));
    }

    private static void CheckPatient(string actual, XElement key)
    {
        if (String.IsNullOrEmpty(actual) || actual != (string)key.Attribute("patient"))
            throw new WorkshopError("Der angeforderte Schulungspatient wurde nicht eindeutig geöffnet.");
    }

    private static string Ask(string prompt)
    {
        Console.Write(prompt + ": ");
        return (Console.ReadLine() ?? "").Trim();
    }

    private sealed class WorkshopError : Exception
    {
        public WorkshopError(string message) : base(message) { }
    }
}
