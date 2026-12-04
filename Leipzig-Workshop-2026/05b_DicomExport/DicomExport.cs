// ============================================================================================
// 05b_DicomExport – Zwischenstufe 5b: DICOM-RT-Export für eine Patientenliste – VORFÜHRFASSUNG OHNE TRANSFER.
//
// Lernziele
//   - ESAPI liefert die DICOM-UIDs (Planungs-CT, RTSTRUCT, RTPLAN, RTDOSE, registrierte Bilder, REG) –
//     übertragen wird außerhalb von ESAPI: ein C-MOVE an den ARIA DICOM DB Daemon
//   - Reihenfolge wie in den produktiven Exportern: erst alle UIDs seriell per ESAPI sammeln, Patient schließen,
//     dann Trockenlauf, Rückfrage, Transfer (ESAPI nie parallel, nie im Hintergrund-Thread)
//   - Registrierte Bilder gehören mit ihrer Registrierung (REG) zusammen
//   - Trockenlauf mit Auftragsliste: Patient → Objekte → geplante C-MOVE-Aufträge, als Datei speicherbar
//   - Dieselbe Datei als Plug-in (ein Patient) und als Standalone-Programm (Liste aus Excel/CSV + Patientensuche)
//
// DER TRANSFER FEHLT IN DIESER FASSUNG ABSICHTLICH (DicomExport.TransferEnabled = false).
//   Der Transferteil (C-MOVE mit EvilDICOM, Kopieren aus dem Importordner) steht unten in #if SUMMIT_TRANSFER und
//   wird ohne dieses Symbol gar nicht einkompiliert – weder im Plug-in noch in der Vorführ-EXE. build.ps1 setzt das
//   Symbol NICHT und verweist nicht auf EvilDICOM. Hintergrund: Virenschutz kann selbst gebaute Programme mit
//   Netzwerkzugriff melden. Eine Fassung mit Transfer erst nach Klärung mit der eigenen IT bauen.
//   Im Fenster steht dafür die ausgegraute Checkbox „DICOM-Transfer ausführen“.
//
// Abgrenzung zu Stufe 7c: 7c sendet ERFUNDENE Objekte lokal per C-STORE und prüft die Verweiskette. Hier geht es um
// den echten Weg aus ARIA: UIDs per ESAPI, Abruf per C-MOVE über den DICOM DB Daemon.
//
// Sicherheit im Demo: ESAPI wird nur gelesen (kein BeginModifications). Ohne Transfer schreibt das Programm nur die
// Auftragsliste, wenn man sie speichert – ohne Patienten-ID und ohne Namen („Patient 1“ …).
//
// Start Plug-in: Patienten öffnen, Tools > Scripts > DicomExport.cs (Trockenlauf für genau diesen Patienten)
// Start Standalone: über build.ps1 gebaute EXE, optional mit Pfad zur Liste: SummitDicomExport.exe liste.xlsx
// Demo-Code für den Eclipse Scripting API Workshop. Keine klinische Freigabe.
//
// Lesereihenfolge – zuerst diese drei Stellen anschauen:
//   1) DicomExport.Collect   – sammelt je Patient die UIDs und plant die C-MOVE-Aufträge (nur lesend, nur Texte)
//   2) DicomExport.OrderList – die Auftragsliste als Datei (ohne Patientendaten)
//   3) SummitDicomExport.Program.Main – der Standalone-Weg: CreateApplication, Liste, PatientSession.Use
// Die eingebetteten Blöcke ganz unten (Patientensuche, UI-Kit) musst du NICHT lesen.
// ============================================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Summit;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

namespace VMS.TPS
{
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            if (context.Patient == null)
            {
                System.Windows.MessageBox.Show("Bitte zuerst einen Patienten öffnen.", "DICOM Export");
                return;
            }
            Patient patient = context.Patient;
            var view = new DicomExportView(null, null, delegate(ExportOptions options, Action<string> status)
            {
                // Plug-in: genau der geöffnete Patient. Sammeln liest nur; das Ergebnis enthält nur Texte.
                return new List<PatientWork> { DicomExport.Collect(patient, options, "Patient 1") };
            });
            view.Window.ShowDialog();
        }
    }

    /// <summary>Was exportiert wird – die Häkchen im Fenster.</summary>
    internal sealed class ExportOptions
    {
        public bool Ct = true, Rs = true, Rp = true, Rd = true;
        public bool TreatedOnly;              // nur Pläne mit Bestrahlung
        public bool Registered;               // registrierte Bilder (auf das Planungs-CT registriert)
        public bool RegMr = true, RegPt = true, RegCt;
        public string TargetRoot = DefaultTarget();

        public bool AnyRegistered { get { return Registered && (RegMr || RegPt || RegCt); } }

        /// <summary>Immer ein frischer Ordner je Lauf – so wird nie etwas überschrieben.</summary>
        public static string DefaultTarget()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ScriptingSummit-Export",
                DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        }
    }

    // <DicomMove>  (MoveJob und DicomConfig – auch in 04b_PlanSumDose eingebettet)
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
    // </DicomMove>

    /// <summary>Alles, was ein Transfer je Patient bräuchte – nur Texte, gültig auch nach ClosePatient.</summary>
    internal sealed class PatientWork
    {
        public string PatientId = string.Empty;   // nur für Ordnernamen, nie in Befund, Log oder Auftragsliste
        public string Label = string.Empty;       // "Patient 1" – das steht in Befund, JSON und Auftragsliste
        public string Folder = string.Empty;
        public string Error = null;               // nur Standalone: Patient nicht zu öffnen
        public int Plans, Registrations;
        public List<MoveJob> Jobs = new List<MoveJob>();

        public int Count(string kind) { return Jobs.Count(j => j.Kind == kind); }
    }

    internal static class DicomExport
    {
#if SUMMIT_TRANSFER
        public const bool TransferEnabled = true;
#else
        /// <summary>
        /// VORFÜHRFASSUNG: Der Transfer ist nicht einkompiliert. Hier im Vortrag zeigen: ein Schalter, der nicht nur die
        /// Checkbox ausgraut, sondern den Netzwerkcode gar nicht erst ins Programm lässt (#if SUMMIT_TRANSFER unten).
        /// </summary>
        public const bool TransferEnabled = false;
#endif
        public static readonly string[] Kinds = { "CT", "RS", "RP", "RD", "MR", "PT", "REG" };

        // ---- Sammeln: liest nur -----------------------------------------------------------------

        /// <summary>
        /// Sammelt die UIDs eines geöffneten Patienten und plant die C-MOVE-Aufträge. Gleiche UIDs werden nur
        /// einmal angefragt und an alle Zielordner verteilt (ein CT für mehrere Pläne).
        /// </summary>
        public static PatientWork Collect(Patient patient, ExportOptions o, string label)
        {
            var work = new PatientWork();
            work.PatientId = patient.Id;
            work.Label = label;
            work.Folder = Path.Combine(o.TargetRoot, Safe(patient.Id));
            var jobs = new Dictionary<string, MoveJob>(StringComparer.OrdinalIgnoreCase);

            List<PlanSetup> plans = patient.Courses.SelectMany(c => c.PlanSetups)
                .Where(p => !o.TreatedOnly || p.IsTreated).OrderBy(p => p.Course.Id).ThenBy(p => p.Id).ToList();
            work.Plans = plans.Count;
            foreach (PlanSetup plan in plans)
            {
                string name = plan.Course.Id + "/" + plan.Id;
                string dir = Path.Combine(work.Folder, Safe(plan.Course.Id) + "_" + Safe(plan.Id));
                StructureSet set = plan.StructureSet;
                if (o.Ct && set != null && set.Image != null && set.Image.Series != null)
                    Add(jobs, "CT", "SERIES", "0020,000E", set.Image.Series.UID, name + " · Planungs-CT", Path.Combine(dir, "CT"));
                if (o.Rs && set != null) Add(jobs, "RS", "IMAGE", "0008,0018", set.UID, name + " · RTSTRUCT", dir);
                if (o.Rp) Add(jobs, "RP", "IMAGE", "0008,0018", plan.UID, name + " · RTPLAN", dir);
                if (o.Rd && plan.Dose != null) Add(jobs, "RD", "IMAGE", "0008,0018", plan.Dose.UID, name + " · RTDOSE", dir);
            }

            if (o.AnyRegistered) work.Registrations = AddRegistered(patient, plans, o, work.Folder, jobs);
            work.Jobs = jobs.Values.OrderBy(j => Array.IndexOf(Kinds, j.Kind)).ThenBy(j => j.Label).ToList();
            return work;
        }

        /// <summary>
        /// Registrierte Bilder: Eine Registrierung verbindet zwei Frames of Reference (SourceFOR, RegisteredFOR).
        /// Liegt eine Seite auf dem Planungs-CT, gehören die Serien der anderen Seite dazu (MR, PET, weitere CT) –
        /// und die REG-Datei selbst immer mit, sonst passen die Bilder beim Empfänger nicht übereinander.
        /// </summary>
        private static int AddRegistered(Patient patient, List<PlanSetup> plans, ExportOptions o, string folder, Dictionary<string, MoveJob> jobs)
        {
            var planFors = new HashSet<string>(plans.Where(p => p.StructureSet != null && p.StructureSet.Image != null)
                .Select(p => p.StructureSet.Image.FOR).Where(f => !string.IsNullOrEmpty(f)));
            var planSeries = new HashSet<string>(plans.Where(p => p.StructureSet != null && p.StructureSet.Image != null && p.StructureSet.Image.Series != null)
                .Select(p => p.StructureSet.Image.Series.UID));
            List<Series> allSeries = patient.Studies.SelectMany(s => s.Series).ToList();
            int used = 0;
            foreach (Registration reg in patient.Registrations)
            {
                string other = planFors.Contains(reg.SourceFOR ?? string.Empty) ? reg.RegisteredFOR
                    : planFors.Contains(reg.RegisteredFOR ?? string.Empty) ? reg.SourceFOR : null;
                if (string.IsNullOrEmpty(other) || planFors.Contains(other)) continue;   // nichts mit dem Planungs-CT zu tun

                List<Series> series = allSeries.Where(s => s.FOR == other && !planSeries.Contains(s.UID) && Wanted(s.Modality, o)).ToList();
                if (series.Count == 0) continue;
                foreach (Series s in series)
                {
                    string kind = s.Modality.ToString();
                    Add(jobs, kind, "SERIES", "0020,000E", s.UID, "Registriert · " + kind + " " + s.Id,
                        Path.Combine(folder, "Registriert", kind + "_" + Safe(s.Id)));
                }
                Add(jobs, "REG", "IMAGE", "0008,0018", reg.UID, "Registrierung " + reg.Id, Path.Combine(folder, "Registriert", "REG"));
                used++;
            }
            return used;
        }

        private static bool Wanted(SeriesModality modality, ExportOptions o)
        {
            return (modality == SeriesModality.MR && o.RegMr) || (modality == SeriesModality.PT && o.RegPt) || (modality == SeriesModality.CT && o.RegCt);
        }

        private static void Add(Dictionary<string, MoveJob> jobs, string kind, string level, string tag, string uid, string label, string target)
        {
            if (string.IsNullOrWhiteSpace(uid)) return;
            string key = level + "|" + tag + "|" + uid;
            MoveJob job;
            if (!jobs.TryGetValue(key, out job))
            {
                job = new MoveJob { Kind = kind, Level = level, Tag = tag, Uid = uid, Label = label };
                jobs.Add(key, job);
            }
            if (!job.Targets.Contains(target, StringComparer.OrdinalIgnoreCase)) job.Targets.Add(target);
        }

        /// <summary>Ein C-MOVE-Auftrag als Zeile (steht in DicomConfig, damit 04b ihn mit einbetten kann).</summary>
        public static string Describe(MoveJob job, DicomConfig c, bool withUid)
        {
            return DicomConfig.Describe(job, c, withUid);
        }

        /// <summary>
        /// Die Auftragsliste als CSV (Semikolon, UTF-8): je Auftrag Patient-Pseudonym, Art, Ebene, Schlüssel, UID, Zielordner
        /// und Beschreibung. Patienten-ID und Name kommen NICHT vor: Der Zielordner beginnt mit „Patient n“ statt der ID.
        /// Die UIDs stehen drin, weil ein Transfer genau sie braucht – deshalb die Datei wie Exportdaten behandeln.
        /// </summary>
        public static string OrderList(IEnumerable<PatientWork> works)
        {
            var csv = new StringBuilder("Patient;Art;Ebene;Schluessel;UID;Zielordner;Beschreibung\r\n");
            foreach (PatientWork w in works.Where(x => x.Error == null))
                foreach (MoveJob job in w.Jobs)
                {
                    string targets = string.Join(" | ", job.Targets.Select(t => w.Label + Relative(t, w.Folder)));
                    csv.Append(string.Join(";", new[] { w.Label, job.Kind, job.Level, job.Tag, job.Uid, targets, job.Label }.Select(Cell))).Append("\r\n");
                }
            return csv.ToString();
        }

        private static string Relative(string path, string folder)
        {
            return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? path.Substring(folder.Length) : "\\" + Path.GetFileName(path);
        }

        private static string Cell(string value)
        {
            string v = value ?? string.Empty;
            return v.IndexOfAny(new[] { ';', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        internal static string Safe(string value)
        {
            string result = string.IsNullOrWhiteSpace(value) ? "unbenannt" : value.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars()) result = result.Replace(invalid, '_');
            return result;
        }

        private static string Or(string value, string fallback) { return string.IsNullOrWhiteSpace(value) ? fallback : value; }
    }

#if SUMMIT_TRANSFER
    // ==== TRANSFER – nur mit Symbol SUMMIT_TRANSFER und Verweis auf EvilDICOM.dll ===================================
    // In der Vorführfassung NICHT einkompiliert (build.ps1 setzt das Symbol nicht). Erst nach Klärung mit der eigenen IT
    // bauen: Virenschutz kann eine EXE mit Netzwerkzugriff melden.

    internal sealed class TransferResult
    {
        public Dictionary<string, int> Files = new Dictionary<string, int>();   // je Art: in Zielordner kopierte Dateien
        public int Remaining;        // neue Dateien, die im Importordner liegen bleiben (es wird nichts gelöscht)
        public int Unmatched;        // davon ohne passenden Auftrag
        public int MissingObjects;   // Einzelobjekte (IMAGE), für die keine Datei kam
        public List<string> Failures = new List<string>();
        public int Total { get { return Files.Values.Sum(); } }
    }

    /// <summary>Ein C-MOVE für einen Auftrag. Wirft bei Fehlern. Echt: EvilDicomMover; im Offline-Test: eine Attrappe.</summary>
    internal interface IMover
    {
        void Move(MoveJob job, DicomConfig c);
    }

    /// <summary>Der Transfer: läuft ohne ESAPI, darf deshalb im Hintergrund laufen. Kopiert nur, löscht nichts.</summary>
    internal static class Transfer
    {
        public static TransferResult Run(PatientWork work, DicomConfig c, IMover mover, Action<string> report)
        {
            string import = Path.Combine(c.ImportRoot, work.PatientId);   // dort legt der Empfänger die Dateien ab
            Dictionary<string, DateTime> before = Snapshot(import);
            var result = new TransferResult();
            int done = 0;
            object sync = new object();

            Parallel.ForEach(work.Jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, c.MaxParallel) }, job =>
            {
                try { mover.Move(job, c); }
                catch (Exception exception) { lock (sync) result.Failures.Add(job.Label + ": " + exception.Message); }
                finally { report(work.Label + ": C-MOVE " + Interlocked.Increment(ref done) + " von " + work.Jobs.Count); }
            });

            // Der Empfänger schreibt die letzten Dateien eventuell kurz nach der C-MOVE-Antwort: zweimal zuordnen.
            var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int pass = 0; pass < 2; pass++)
            {
                Thread.Sleep(1500);
                report(work.Label + ": Dateien zuordnen …");
                Route(work, import, before, copied, result);
            }
            result.MissingObjects = work.Jobs.Count(j => j.Level == "IMAGE" && j.Routed == 0);
            List<string> fresh = Snapshot(import).Where(f => IsNew(f.Key, f.Value, before)).Select(f => f.Key).ToList();
            result.Remaining = fresh.Count;
            result.Unmatched = fresh.Count(f => !copied.Contains(f));
            return result;
        }

        /// <summary>Zuordnung über die UIDs IN der Datei; zugeordnete Dateien werden in alle Zielordner KOPIERT.</summary>
        private static void Route(PatientWork work, string import, Dictionary<string, DateTime> before, HashSet<string> copied, TransferResult result)
        {
            if (!Directory.Exists(import)) return;
            var bySop = work.Jobs.Where(j => j.Level == "IMAGE").GroupBy(j => j.Uid).ToDictionary(g => g.Key, g => g.First());
            var bySeries = work.Jobs.Where(j => j.Level == "SERIES").GroupBy(j => j.Uid).ToDictionary(g => g.Key, g => g.First());
            foreach (string file in Directory.GetFiles(import))
            {
                if (copied.Contains(file)) continue;
                DateTime stamp;
                try { stamp = File.GetLastWriteTimeUtc(file); } catch (Exception) { continue; }
                if (!IsNew(file, stamp, before)) continue;
                string sop, series;
                if (!DicomUids.TryRead(file, out sop, out series)) continue;
                MoveJob job;
                if (!(sop != null && bySop.TryGetValue(sop, out job)) && !(series != null && bySeries.TryGetValue(series, out job))) continue;
                foreach (string target in job.Targets)
                {
                    Directory.CreateDirectory(target);
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
                }
                copied.Add(file);
                job.Routed++;
                int count;
                result.Files.TryGetValue(job.Kind, out count);
                result.Files[job.Kind] = count + job.Targets.Count;
            }
        }

        private static Dictionary<string, DateTime> Snapshot(string folder)
        {
            var snapshot = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(folder)) return snapshot;
            foreach (string file in Directory.GetFiles(folder))
                try { snapshot[file] = File.GetLastWriteTimeUtc(file); } catch (Exception) { }
            return snapshot;
        }

        private static bool IsNew(string file, DateTime stamp, Dictionary<string, DateTime> before)
        {
            DateTime old;
            return !before.TryGetValue(file, out old) || old != stamp;
        }
    }

    /// <summary>C-MOVE mit EvilDICOM, im eigenen Prozess: AET fragt AEC @ Host:Port, der Daemon schickt an AEM.</summary>
    internal sealed class EvilDicomMover : IMover
    {
        public void Move(MoveJob job, DicomConfig c)
        {
            var local = EvilDICOM.Network.Entity.CreateLocal(c.Aet, 0);
            var daemon = new EvilDICOM.Network.Entity(c.Aec, c.Host, c.Port);
            var scu = new EvilDICOM.Network.DICOMSCU(local);
            scu.ConnectionTimeout = 10000;
            scu.IdleTimeout = 5 * 60 * 1000;
            var iod = new EvilDICOM.Network.DIMSE.IOD.CMoveIOD();
            if (job.Level == "SERIES") { iod.QueryLevel = EvilDICOM.Network.Enums.QueryLevel.SERIES; iod.SeriesInstanceUID = job.Uid; }
            else { iod.QueryLevel = EvilDICOM.Network.Enums.QueryLevel.IMAGE; iod.SOPInstanceUID = job.Uid; }
            ushort messageId = 1;
            EvilDICOM.Network.SCUOps.CMover mover = scu.GetCMover(daemon);
            try
            {
                EvilDICOM.Network.DIMSE.CMoveResponse response = mover.SendCMove(iod, c.Aem, ref messageId);
                if (response == null) throw new InvalidOperationException("keine Antwort vom Daemon");
                if (response.Status != 0)
                    throw new InvalidOperationException("Status 0x" + response.Status.ToString("X4", CultureInfo.InvariantCulture)
                        + ", fehlgeschlagen " + response.NumberOfFailedOps);
            }
            finally
            {
                mover.Dispose();
            }
        }
    }
    // ==== Ende TRANSFER ==============================================================================================
#endif

    /// <summary>
    /// Liest SOPInstanceUID (Meta-Header 0002,0003) und SeriesInstanceUID (0020,000E) aus einer DICOM-Datei –
    /// ohne Bibliothek, nur das erste Megabyte. Braucht der Transfer für die Zuordnung; hier auch zum Zeigen und Testen.
    /// </summary>
    internal static class DicomUids
    {
        public static bool TryRead(string path, out string sop, out string series)
        {
            sop = null;
            series = null;
            try
            {
                byte[] b;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    b = new byte[(int)Math.Min(stream.Length, 1 << 20)];
                    int read = 0, n;
                    while (read < b.Length && (n = stream.Read(b, read, b.Length - read)) > 0) read += n;
                }
                if (b.Length < 132 || b[128] != 'D' || b[129] != 'I' || b[130] != 'C' || b[131] != 'M') return false;

                int pos = 132;
                string syntax = null;
                while (pos + 8 <= b.Length && U16(b, pos) == 0x0002)   // Meta-Header: immer explizit, Little Endian
                {
                    int element = U16(b, pos + 2);
                    int length;
                    pos = Header(b, pos, false, out length);
                    if (pos < 0 || pos + length > b.Length) return false;
                    if (element == 0x0003) sop = Text(b, pos, length);
                    if (element == 0x0010) syntax = Text(b, pos, length);
                    pos += length;
                }
                bool implicitVr = syntax == "1.2.840.10008.1.2";
                while (pos + 8 <= b.Length)
                {
                    int group = U16(b, pos), element = U16(b, pos + 2);
                    if (group > 0x0020 || (group == 0x0020 && element > 0x000E)) break;   // Elemente sind sortiert
                    int length;
                    pos = Header(b, pos, implicitVr, out length);
                    if (pos < 0 || length < 0 || pos + length > b.Length) break;      // undefinierte Länge: hier nicht nötig
                    if (group == 0x0020 && element == 0x000E) { series = Text(b, pos, length); break; }
                    pos += length;
                }
                return sop != null || series != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Liest Tag-Kopf ab pos, gibt Position des Werts zurück und dessen Länge (-1 = undefiniert).</summary>
        private static int Header(byte[] b, int pos, bool implicitVr, out int length)
        {
            pos += 4;
            if (implicitVr)
            {
                uint value = U32(b, pos);
                length = value == 0xFFFFFFFF ? -1 : (int)value;
                return pos + 4;
            }
            string vr = Encoding.ASCII.GetString(b, pos, 2);
            if (vr == "OB" || vr == "OW" || vr == "OF" || vr == "OD" || vr == "OL" || vr == "SQ" || vr == "UT" || vr == "UN" || vr == "UC" || vr == "UR")
            {
                uint value = U32(b, pos + 4);
                length = value == 0xFFFFFFFF ? -1 : (int)value;
                return pos + 8;
            }
            length = U16(b, pos + 2);
            return pos + 4;
        }

        private static int U16(byte[] b, int pos) { return b[pos] | (b[pos + 1] << 8); }
        private static uint U32(byte[] b, int pos) { return (uint)(b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24)); }
        private static string Text(byte[] b, int pos, int length) { return Encoding.ASCII.GetString(b, pos, length).Trim().TrimEnd('\0').Trim(); }
    }

    /// <summary>
    /// Patientenliste aus Excel (.xlsx, erste Tabelle, Spalte A) oder CSV/Text (erste Spalte). Ohne Fremdbibliothek:
    /// eine .xlsx-Datei ist ein ZIP-Paket mit XML – System.IO.Packaging (WindowsBase) reicht zum Lesen.
    /// Kopfzeile wird übersprungen, wenn sie wie eine Überschrift aussieht; doppelte IDs fallen weg.
    /// </summary>
    internal static class PatientList
    {
        public static List<string> Load(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            List<string> cells = ext == ".xlsx" || ext == ".xlsm" ? FirstColumnXlsx(path) : FirstColumnText(path);
            var ids = new List<string>();
            for (int i = 0; i < cells.Count; i++)
            {
                string id = (cells[i] ?? string.Empty).Trim().Trim('"').Trim();
                if (id.Length == 0) continue;
                if (i == 0 && LooksLikeHeader(id)) continue;
                if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
            }
            return ids;
        }

        public static bool LooksLikeHeader(string value)
        {
            string v = value.ToLowerInvariant();
            return v.Contains("patient") || v == "id" || v.Contains(" id") || v.Contains("kennung") || v.Contains(' ');
        }

        private static List<string> FirstColumnText(string path)
        {
            var cells = new List<string>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
            {
                string line;
                while ((line = reader.ReadLine()) != null) cells.Add(line.Split(';', ',', '\t')[0]);
            }
            return cells;
        }

        private static List<string> FirstColumnXlsx(string path)
        {
            const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            var cells = new List<string>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (System.IO.Packaging.Package package = System.IO.Packaging.Package.Open(stream, FileMode.Open, FileAccess.Read))
            {
                // 1) Texte stehen meist in einer gemeinsamen Liste (sharedStrings), die Zellen verweisen per Nummer darauf.
                var shared = new List<string>();
                System.Xml.XmlDocument strings = Xml(package, "/xl/sharedStrings.xml");
                if (strings != null)
                    foreach (System.Xml.XmlNode si in strings.GetElementsByTagName("si", main)) shared.Add(si.InnerText);

                // 2) Erste Tabelle: workbook.xml nennt sie, die Beziehungsdatei sagt, wo sie liegt.
                System.Xml.XmlDocument book = Xml(package, "/xl/workbook.xml");
                if (book == null) throw new InvalidDataException("Keine Excel-Arbeitsmappe.");
                var firstSheet = (System.Xml.XmlElement)book.GetElementsByTagName("sheet", main)[0];
                string relId = firstSheet.GetAttribute("id", rel);
                System.IO.Packaging.PackagePart bookPart = package.GetPart(new Uri("/xl/workbook.xml", UriKind.Relative));
                System.IO.Packaging.PackageRelationship link = bookPart.GetRelationship(relId);
                Uri sheetUri = System.IO.Packaging.PackUriHelper.ResolvePartUri(bookPart.Uri, link.TargetUri);
                System.Xml.XmlDocument sheet = Xml(package, sheetUri.OriginalString);

                // 3) Je Zeile die Zelle in Spalte A.
                foreach (System.Xml.XmlElement row in sheet.GetElementsByTagName("row", main))
                {
                    string value = null;
                    foreach (System.Xml.XmlElement c in row.GetElementsByTagName("c", main))
                    {
                        string reference = c.GetAttribute("r");
                        if (reference.Length < 2 || reference[0] != 'A' || !char.IsDigit(reference[1])) continue;
                        string type = c.GetAttribute("t");
                        System.Xml.XmlNode v = c.GetElementsByTagName("v", main).Cast<System.Xml.XmlNode>().FirstOrDefault();
                        int index;
                        if (type == "s" && v != null && int.TryParse(v.InnerText, out index) && index < shared.Count) value = shared[index];
                        else if (type == "inlineStr") value = c.InnerText;
                        else if (v != null) value = v.InnerText;
                        break;
                    }
                    if (value != null) cells.Add(value);
                }
            }
            return cells;
        }

        private static System.Xml.XmlDocument Xml(System.IO.Packaging.Package package, string partName)
        {
            var uri = new Uri(partName, UriKind.Relative);
            if (!package.PartExists(uri)) return null;
            var document = new System.Xml.XmlDocument();
            using (Stream part = package.GetPart(uri).GetStream(FileMode.Open, FileAccess.Read)) document.Load(part);
            return document;
        }
    }

    /// <summary>Fenster: Patienten -> Auswahl -> Ziel und Verbindung -> Trockenlauf mit Auftragsliste -> Transfer (ausgegraut).</summary>
    internal sealed class DicomExportView
    {
        public readonly SummitWindow Window;
        private readonly VMS.TPS.Common.Model.API.Application app;   // nur Standalone (Patientensuche); im Plug-in null
        private readonly List<string> ids;                            // nur Standalone: die Liste
        private readonly Func<ExportOptions, Action<string>, List<PatientWork>> collect;
        private readonly DicomConfig config;

        private readonly System.Windows.Controls.CheckBox ct = Ui.Check("Planungs-CT (Serie)", true);
        private readonly System.Windows.Controls.CheckBox rs = Ui.Check("RTSTRUCT", true);
        private readonly System.Windows.Controls.CheckBox rp = Ui.Check("RTPLAN", true);
        private readonly System.Windows.Controls.CheckBox rd = Ui.Check("RTDOSE", true);
        private readonly System.Windows.Controls.CheckBox treated = Ui.Check("Nur bestrahlte Pläne", false);
        private readonly System.Windows.Controls.CheckBox registered = Ui.Check("Registrierte Bilder (auf das Planungs-CT registriert)", false);
        private readonly System.Windows.Controls.CheckBox regMr = Ui.Check("MR", true);
        private readonly System.Windows.Controls.CheckBox regPt = Ui.Check("PET", true);
        private readonly System.Windows.Controls.CheckBox regCt = Ui.Check("weitere CT (auch CBCT)", false);
        private readonly System.Windows.Controls.CheckBox transferBox = Ui.Check("DICOM-Transfer ausführen", false);
        private readonly System.Windows.Controls.TextBox target = Ui.Input(ExportOptions.DefaultTarget(), 520);
        private readonly System.Windows.Controls.Border patientsHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border planHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Border transferHolder = new System.Windows.Controls.Border();
        private readonly System.Windows.Controls.Button dryButton;
        private readonly System.Windows.Controls.Button saveButton;
        private List<PatientWork> planned;
        private bool busy;

        public static readonly string[] PlanHeaders = { "Patient", "Pläne", "CT", "RS", "RP", "RD", "Reg. Bilder", "REG", "C-MOVE" };
        public const string StatusStart = "Stufe 5b von 7  ·  liest ESAPI, plant C-MOVE-Aufträge  ·  Vorführfassung ohne Transfer";
        public const string StatusPlanned = "Trockenlauf fertig – nichts übertragen. Die Auftragsliste lässt sich speichern.";
        public const string NoPlan = "Noch kein Trockenlauf.";
        public const string TransferOff = "In dieser Vorführfassung deaktiviert: Der Transfer ist nicht ins Programm eingebaut "
            + "(DicomExport.TransferEnabled = false). Gezeigt werden Trockenlauf und Auftragsliste.";

        public DicomExportView(VMS.TPS.Common.Model.API.Application app, List<string> ids,
            Func<ExportOptions, Action<string>, List<PatientWork>> collect)
        {
            this.app = app;
            this.ids = ids;
            this.collect = collect;
            config = DicomConfig.Load(ScriptFolder());
            bool standalone = ids != null;
            Window = new SummitWindow("DICOM Export", standalone ? "Standalone  ·  Patientenliste" : "Plug-in  ·  geöffneter Patient", 980, 920);

            Window.AddCard("1 · Patienten", patientsHolder);
            System.Windows.UIElement registeredBox = Ui.Stack(registered,
                new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new System.Windows.Thickness(24, 0, 0, 0),
                    Children = { regMr, regPt, regCt } },
                Ui.Hint("Die Registrierungen (REG) kommen automatisch mit, sobald registrierte Bilder exportiert werden."));
            Window.AddCard("2 · Was exportieren?", Ui.Stack(
                new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Children = { ct, rs, rp, rd } },
                treated, registeredBox));
            foreach (System.Windows.Controls.CheckBox box in new[] { ct, rs, rp, rd, regMr, regPt, regCt }) box.Margin = new System.Windows.Thickness(0, 3, 18, 3);
            Window.AddCard("3 · Ziel und DICOM-Verbindung", Ui.Stack(Ui.Field("Zielordner (frisch je Lauf)", target), Ui.KeyValues(ConfigRows(config))));
            Window.AddCard("4 · Trockenlauf: Patient → Objekte → C-MOVE", planHolder);
            Window.AddCard("5 · Transfer", transferHolder);
            planHolder.Child = Ui.Notice(Light.Info, NoPlan);
            transferBox.IsEnabled = DicomExport.TransferEnabled;   // Vorführfassung: immer ausgegraut
            transferHolder.Child = Ui.Stack(transferBox, Ui.Notice(Light.Info, TransferOff));

            dryButton = Window.AddButton("Trockenlauf", true, DryRun);
            saveButton = Window.AddButton("Auftragsliste speichern …", false, SaveOrderList);
            saveButton.IsEnabled = false;
            Window.AddButton("Schließen", false, delegate { if (!busy) Window.Close(); });
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { if (busy) e.Cancel = true; };
            ShowPatients();
            Window.SetStatus(StatusStart);
        }

        internal ExportOptions Options()
        {
            var o = new ExportOptions();
            o.Ct = ct.IsChecked == true; o.Rs = rs.IsChecked == true; o.Rp = rp.IsChecked == true; o.Rd = rd.IsChecked == true;
            o.TreatedOnly = treated.IsChecked == true;
            o.Registered = registered.IsChecked == true;
            o.RegMr = regMr.IsChecked == true; o.RegPt = regPt.IsChecked == true; o.RegCt = regCt.IsChecked == true;
            o.TargetRoot = target.Text.Trim();
            return o;
        }

        internal static List<KeyValuePair<string, string>> ConfigRows(DicomConfig c)
        {
            var rows = new List<KeyValuePair<string, string>>();
            if (c == null)
            {
                rows.Add(Pair("Konfiguration", "keine dicom-export.ini gefunden – Aufträge zeigen Platzhalter"));
                return rows;
            }
            rows.Add(Pair("Konfiguration", c.Source));
            rows.Add(Pair("Anfrage", Or(c.Aet) + " → " + Or(c.Aec) + " @ " + Or(c.Host) + ":" + (c.Port > 0 ? c.Port.ToString(CultureInfo.InvariantCulture) : "?")));
            rows.Add(Pair("Empfänger (AEM) / Import", Or(c.Aem) + " / " + Or(c.ImportRoot)));
            rows.Add(Pair("Vollständig", c.Complete ? "ja" : "nein – Angaben fehlen"));
            return rows;
        }

        private void ShowPatients()
        {
            if (ids == null)
            {
                patientsHolder.Child = Ui.Notice(Light.Info, "Plug-in: genau der geöffnete Patient. Für Listen das Standalone-Programm verwenden.");
                return;
            }
            var load = Ui.FlatButton("Liste laden (Excel/CSV) …", false);
            var search = Ui.FlatButton("Patient suchen …", false);
            var clear = Ui.FlatButton("Liste leeren", false);
            load.Click += delegate { LoadList(); };
            search.Click += delegate { SearchPatient(); };
            clear.Click += delegate { ids.Clear(); planned = null; ShowPatients(); };
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            foreach (var b in new[] { load, search, clear }) { b.Margin = new System.Windows.Thickness(0, 0, 8, 0); row.Children.Add(b); }
            var list = new System.Windows.Controls.ListBox { MaxHeight = 120, Margin = new System.Windows.Thickness(0, 6, 0, 0) };
            foreach (string id in ids) list.Items.Add(id);
            patientsHolder.Child = Ui.Stack(row, list, Ui.Hint(ids.Count + " Patient(en) in der Liste. IDs stehen nur hier im Fenster, nicht im Befund und nicht in der Auftragsliste."));
            if (saveButton != null) saveButton.IsEnabled = false;
        }

        private void LoadList()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Patientenliste (*.xlsx;*.csv;*.txt)|*.xlsx;*.csv;*.txt" };
            if (dialog.ShowDialog(Window) != true) return;
            try
            {
                foreach (string id in PatientList.Load(dialog.FileName))
                    if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
            }
            catch (Exception exception)
            {
                Window.SetStatus("Liste nicht lesbar: " + exception.Message);
            }
            planned = null;
            ShowPatients();
        }

        private void SearchPatient()
        {
            // Die Suche liest nur die Patienten-Zusammenfassungen – kein Patient wird dafür geöffnet.
            foreach (PatientHit hit in PatientSearchDialog.Pick(app.PatientSummaries, Window))
                if (!ids.Contains(hit.Id, StringComparer.OrdinalIgnoreCase)) ids.Add(hit.Id);
            planned = null;
            ShowPatients();
        }

        public void DryRun()
        {
            if (busy) return;
            ExportOptions o = Options();
            if (!o.Ct && !o.Rs && !o.Rp && !o.Rd && !o.AnyRegistered) { Window.SetStatus("Bitte mindestens eine Art auswählen."); return; }
            if (ids != null && ids.Count == 0) { Window.SetStatus("Die Liste ist leer."); return; }
            busy = true;
            dryButton.IsEnabled = saveButton.IsEnabled = false;
            try
            {
                planned = collect(o, delegate(string text) { Window.SetStatus(text); });
                planHolder.Child = PlanView(planned, config);
                Window.SetStatus(StatusPlanned);
            }
            catch (Exception exception)
            {
                planned = null;
                planHolder.Child = Ui.Notice(Light.Fail, "Trockenlauf fehlgeschlagen: " + exception.Message);
                Window.SetStatus("Fehler im Trockenlauf.");
            }
            busy = false;
            dryButton.IsEnabled = true;
            saveButton.IsEnabled = planned != null && planned.Any(w => w.Jobs.Count > 0);
        }

        /// <summary>Auftragsliste als CSV speichern – Ort wählt der Mensch; die Datei enthält keine Patienten-ID.</summary>
        private void SaveOrderList()
        {
            if (planned == null) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Auftragsliste (*.csv)|*.csv",
                FileName = "auftragsliste-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv"
            };
            if (dialog.ShowDialog(Window) != true) return;
            try
            {
                File.WriteAllText(dialog.FileName, DicomExport.OrderList(planned), new UTF8Encoding(true));
                Window.SetStatus("Auftragsliste gespeichert: " + planned.Sum(w => w.Jobs.Count) + " Aufträge.");
            }
            catch (Exception exception)
            {
                Window.SetStatus("Speichern fehlgeschlagen: " + exception.Message);
            }
        }

        /// <summary>Tabelle je Patient plus die ersten geplanten C-MOVE-Aufträge (ohne UIDs, nur deren Anzahl).</summary>
        internal static System.Windows.UIElement PlanView(List<PatientWork> works, DicomConfig c)
        {
            List<Light> lights;
            List<string[]> rows = PlanRows(works, out lights);
            var commands = new StringBuilder();
            foreach (PatientWork w in works.Where(x => x.Error == null).Take(1))
                foreach (MoveJob job in w.Jobs.Take(10)) commands.AppendLine(job.Label + "\n    " + DicomExport.Describe(job, c, false));
            var box = new System.Windows.Controls.TextBox
            {
                Text = commands.Length == 0 ? "(keine Aufträge)" : commands.ToString(), IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11, MaxHeight = 200, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto, Margin = new System.Windows.Thickness(0, 6, 0, 0)
            };
            return Ui.Stack(Ui.Notice(Light.Ok, Summary(works)), Ui.Table(PlanHeaders, rows, lights),
                Ui.Hint("Erste Aufträge des ersten Patienten (UIDs nicht angezeigt; die Auftragsliste enthält sie):"), box);
        }

        internal static string Summary(List<PatientWork> works)
        {
            int jobs = works.Sum(w => w.Jobs.Count);
            int uids = works.SelectMany(w => w.Jobs).Select(j => j.Uid).Distinct().Count();
            return jobs + " C-MOVE-Aufträge geplant (" + uids + " UIDs), nichts übertragen.";
        }

        internal static List<string[]> PlanRows(List<PatientWork> works, out List<Light> lights)
        {
            var rows = new List<string[]>();
            lights = new List<Light>();
            foreach (PatientWork w in works)
            {
                if (w.Error != null)
                {
                    rows.Add(new[] { w.Label, "–", "–", "–", "–", "–", "–", "–", w.Error });
                    lights.Add(Light.Fail);
                    continue;
                }
                int images = w.Count("MR") + w.Count("PT") + w.Jobs.Count(j => j.Kind == "CT" && j.Label.StartsWith("Registriert"));
                rows.Add(new[]
                {
                    w.Label, w.Plans.ToString(), w.Jobs.Count(j => j.Kind == "CT" && !j.Label.StartsWith("Registriert")).ToString(),
                    w.Count("RS").ToString(), w.Count("RP").ToString(), w.Count("RD").ToString(), images.ToString(), w.Count("REG").ToString(), w.Jobs.Count.ToString()
                });
                lights.Add(w.Jobs.Count > 0 ? Light.Ok : Light.Warn);
            }
            return rows;
        }

        /// <summary>Fensterinhalt als JSON für die Folien – nur Zahlen und Bezeichnungen, keine IDs, keine UIDs.</summary>
        public static string ToJson(bool standalone, int patientCount, ExportOptions o, DicomConfig c, List<PatientWork> works)
        {
            var choice = new List<KeyValuePair<string, string>>
            {
                Pair("DICOM-RT", string.Join(" · ", new[] { o.Ct ? "Planungs-CT" : null, o.Rs ? "RTSTRUCT" : null, o.Rp ? "RTPLAN" : null, o.Rd ? "RTDOSE" : null }.Where(x => x != null))),
                Pair("Pläne", o.TreatedOnly ? "nur bestrahlte" : "alle"),
                Pair("Registrierte Bilder", o.AnyRegistered ? string.Join(" · ", new[] { o.RegMr ? "MR" : null, o.RegPt ? "PET" : null, o.RegCt ? "weitere CT" : null }.Where(x => x != null)) + " + REG" : "nein")
            };
            var connection = new List<KeyValuePair<string, string>>
            {
                Pair("Zielordner", "frisch je Lauf"),
                Pair("Konfiguration", c == null ? "keine – Aufträge mit Platzhaltern" : c.Complete ? "vollständig" : "unvollständig")
            };
            List<Light> lights = null;
            List<string[]> rows = works == null ? null : PlanRows(works, out lights);
            return Json.View("05b_DicomExport", "DICOM Export", standalone ? "Standalone  ·  Patientenliste" : "Plug-in  ·  geöffneter Patient", new[]
                {
                    Json.NoticeCard("1 · Patienten", Light.Info, standalone ? patientCount + " Patient(en) in der Liste" : "Plug-in: genau der geöffnete Patient"),
                    Json.ValuesCard("2 · Was exportieren?", choice),
                    Json.ValuesCard("3 · Ziel und DICOM-Verbindung", connection),
                    rows == null ? Json.NoticeCard("4 · Trockenlauf: Patient → Objekte → C-MOVE", Light.Info, NoPlan)
                        : Json.TableCard("4 · Trockenlauf: Patient → Objekte → C-MOVE", PlanHeaders, rows, lights, Json.Notice(Light.Ok, Summary(works))),
                    Json.NoticeCard("5 · Transfer", Light.Info, "☐ DICOM-Transfer ausführen (ausgegraut) – " + TransferOff)
                }, rows == null ? StatusStart : StatusPlanned, "Trockenlauf", "Auftragsliste speichern …", "Schließen");
        }

        private static string ScriptFolder()
        {
            try { return Environment.CurrentDirectory; } catch (Exception) { return null; }
        }

        private static string Or(string value) { return string.IsNullOrWhiteSpace(value) ? "?" : value; }

        internal static KeyValuePair<string, string> Pair(string key, string value) { return new KeyValuePair<string, string>(key, value); }
    }

    /// <summary>
    /// Einstieg ohne Fenster, liest nur: Trockenlauf für den geöffneten Patienten (alle Arten, mit registrierten
    /// Bildern), Auftragsliste, Konfiguration, Fensteraufbau. Überträgt nie. Im Befund nur Zahlen – keine IDs, keine UIDs.
    /// </summary>
    public class SelfTest
    {
        public void Execute(ScriptContext context)
        {
            var report = new Report("05b_DicomExport");
            try
            {
                if (context.Patient == null)
                {
                    report.Add(Light.Fail, "context", "kein Patient im Kontext");
                }
                else
                {
                    var o = new ExportOptions();
                    o.Registered = true;
                    o.RegCt = true;
                    var watch = Stopwatch.StartNew();
                    PatientWork work = DicomExport.Collect(context.Patient, o, "Patient 1");
                    report.Add(Light.Ok, "collect_seconds", Math.Round(watch.Elapsed.TotalSeconds, 1));
                    report.Add(work.Plans > 0 ? Light.Ok : Light.Warn, "plans", work.Plans);
                    foreach (string kind in DicomExport.Kinds) report.Add("jobs " + kind, work.Count(kind));
                    report.Add("registrations_used", work.Registrations);
                    report.Add(work.Jobs.Count > 0 ? Light.Ok : Light.Warn, "jobs_total", work.Jobs.Count);
                    report.Add("uids_distinct", work.Jobs.Select(j => j.Uid).Distinct().Count());
                    report.Add("targets_total", work.Jobs.Sum(j => j.Targets.Count));
                    report.Add(work.Jobs.All(j => j.Uid.Length > 0 && j.Targets.Count > 0) ? Light.Ok : Light.Fail, "jobs_complete", "alle mit UID und Zielordner");
                    int registeredImages = work.Count("MR") + work.Count("PT") + work.Jobs.Count(j => j.Kind == "CT" && j.Label.StartsWith("Registriert"));
                    report.Add("registered_series", registeredImages);
                    // Regel: REG nur zusammen mit registrierten Bildern – und umgekehrt.
                    report.Add((work.Count("REG") > 0) == (registeredImages > 0) ? Light.Ok : Light.Fail, "reg_matches_images",
                        work.Count("REG") + " REG zu " + registeredImages + " Serien");

                    var treatedOnly = new ExportOptions();
                    treatedOnly.TreatedOnly = true;
                    PatientWork treated = DicomExport.Collect(context.Patient, treatedOnly, "Patient 1");
                    report.Add("treated_only plans / jobs", treated.Plans + " / " + treated.Jobs.Count);

                    // Auftragsliste: Zeilenzahl und – wichtig – keine Patienten-ID darin. Die Datei wird hier nicht gespeichert.
                    var works = new List<PatientWork> { work };
                    string list = DicomExport.OrderList(works);
                    int lines = list.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Length - 1;
                    report.Add(lines == work.Jobs.Count ? Light.Ok : Light.Fail, "order_list_lines", lines);
                    report.Add(list.IndexOf(context.Patient.Id, StringComparison.OrdinalIgnoreCase) < 0 ? Light.Ok : Light.Fail,
                        "order_list_without_patient_id", list.IndexOf(context.Patient.Id, StringComparison.OrdinalIgnoreCase) < 0);

                    DicomConfig c = DicomConfig.Load(Environment.CurrentDirectory);
                    report.Add(Light.Info, "config", c == null ? "keine (Aufträge mit Platzhaltern)" : c.Complete ? "vollständig" : "unvollständig");
                    report.Add(DicomExport.TransferEnabled ? Light.Warn : Light.Ok, "transfer_compiled", DicomExport.TransferEnabled);

                    var view = new DicomExportView(null, null, delegate(ExportOptions x, Action<string> s) { return works; });
                    view.Window.ClearCards();
                    view.Window.AddCard("Trockenlauf", DicomExportView.PlanView(works, c));
                    report.Add(Light.Ok, "window_layout_height", Math.Round(view.Window.ProbeLayout()));
                    view.Window.Close();
                    report.SetView(DicomExportView.ToJson(false, 1, o, c, works));
                }
            }
            catch (Exception exception)
            {
                report.Fail(exception);
            }
            report.Save();
        }
    }
}

namespace SummitDicomExport
{
    using Summit;
    using VMS.TPS;

    /// <summary>
    /// Standalone-Weg (nur über build.ps1 gebaut). Regeln: ein STA-Thread für alles, immer nur ein Patient offen,
    /// nach ClosePatient nur noch mit den gesammelten Texten arbeiten (PatientSession.Use).
    /// Vorführfassung: Liste, Suche, Trockenlauf und Auftragsliste – kein Transfer (siehe DicomExport.TransferEnabled).
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                using (VMS.TPS.Common.Model.API.Application esapi = VMS.TPS.Common.Model.API.Application.CreateApplication())
                {
                    var ids = new List<string>();
                    if (args.Length > 0) ids.AddRange(PatientList.Load(args[0]));
                    var view = new DicomExportView(esapi, ids, delegate(ExportOptions options, Action<string> status)
                    {
                        var works = new List<PatientWork>();
                        for (int i = 0; i < ids.Count; i++)
                        {
                            string label = "Patient " + (i + 1);
                            status(label + " von " + ids.Count + ": UIDs sammeln …");
                            try { works.Add(PatientSession.Use(esapi, ids[i], p => DicomExport.Collect(p, options, label))); }
                            catch (Exception exception) { works.Add(new PatientWork { Label = label, Error = exception.Message }); }
                        }
                        return works;
                    });
                    view.Window.ShowDialog();
                }
            }
            catch (Exception exception)
            {
                System.Windows.MessageBox.Show(exception.Message, "DICOM Export");
            }
        }
    }
}

// <PatientSearch-Embed>  Eingebettete Patientensuche - nicht hier aendern (Quelle: _shared/PatientSearch.cs)
namespace Summit
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using VMS.TPS.Common.Model.API;

    /// <summary>Ein Treffer: nur die Felder, die das Fenster zeigt, plus die Zusammenfassung zum Öffnen.</summary>
    internal sealed class PatientHit
    {
        public string Id;
        public string LastName;
        public string FirstName;
        public int Rank;              // 0 = ID genau, 1 = ID beginnt so, 2 = Nachname, 3 = Vorname
        public PatientSummary Summary;

        public override string ToString()
        {
            string name = (LastName ?? string.Empty) + (string.IsNullOrEmpty(FirstName) ? string.Empty : ", " + FirstName);
            return Id + "   ·   " + name;
        }
    }

    internal static class PatientSearch
    {
        public const int MinLength = 2;
        public const int DefaultLimit = 20;

        /// <summary>
        /// Sucht in den Patienten-Zusammenfassungen (ohne einen Patienten zu öffnen). Jedes Wort des Suchtexts muss
        /// am ANFANG von ID, Nachname oder Vorname stehen; Groß/Klein egal. "mus eri" findet "Mustermann, Erika".
        /// Sortiert nach Rang (ID vor Name), dann ID; höchstens limit Treffer.
        /// </summary>
        public static List<PatientHit> Find(IEnumerable<PatientSummary> summaries, string text, int limit)
        {
            string[] words = Words(text);
            var hits = new List<PatientHit>();
            if (words.Length == 0 || limit < 1 || summaries == null) return hits;
            foreach (PatientSummary s in summaries)
            {
                int rank = Rank(s.Id, s.LastName, s.FirstName, words);
                if (rank < 0) continue;
                hits.Add(new PatientHit { Id = s.Id, LastName = s.LastName, FirstName = s.FirstName, Rank = rank, Summary = s });
            }
            return hits.OrderBy(h => h.Rank).ThenBy(h => h.Id, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
        }

        /// <summary>Suchtext in Wörter zerlegen (Leerzeichen, Komma, Semikolon); unter MinLength Zeichen gesamt: keine Suche.</summary>
        public static string[] Words(string text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Replace(" ", string.Empty).Length < MinLength) return new string[0];
            return trimmed.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Rang eines Patienten für die Wörter, oder -1 wenn ein Wort nirgends am Anfang steht. Ohne ESAPI testbar.</summary>
        public static int Rank(string id, string lastName, string firstName, string[] words)
        {
            foreach (string word in words)
                if (!Starts(id, word) && !Starts(lastName, word) && !Starts(firstName, word)) return -1;
            string first = words[0];
            if (string.Equals(id, first, StringComparison.OrdinalIgnoreCase)) return 0;
            if (Starts(id, first)) return 1;
            if (Starts(lastName, first)) return 2;
            return 3;
        }

        private static bool Starts(string value, string word)
        {
            return !string.IsNullOrEmpty(value) && value.StartsWith(word, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Öffnen – arbeiten – schließen, auch bei Fehlern. Gibt nur das Ergebnis der Arbeit zurück.</summary>
    internal static class PatientSession
    {
        public static T Use<T>(VMS.TPS.Common.Model.API.Application app, string patientId, Func<Patient, T> work)
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("ESAPI braucht einen STA-Thread: Main mit [STAThread] markieren und alles dort ausführen.");
            Patient patient = null;
            try
            {
                patient = app.OpenPatientById(patientId);
                if (patient == null) throw new InvalidOperationException("Patient nicht gefunden.");   // ohne ID: kein Patientenbezug in Meldungen
                return work(patient);
            }
            finally
            {
                if (patient != null) app.ClosePatient();   // danach keine Objekte dieses Patienten mehr verwenden
            }
        }
    }

    /// <summary>Kleines Suchfenster in schlichtem WPF. Enter sucht, Doppelklick oder OK übernimmt die Auswahl.</summary>
    internal sealed class PatientSearchDialog : Window
    {
        private readonly IEnumerable<PatientSummary> summaries;
        private readonly TextBox query = new TextBox { Padding = new Thickness(4, 3, 4, 3), FontSize = 14 };
        private readonly ListBox results = new ListBox { SelectionMode = SelectionMode.Extended, MinHeight = 220 };
        private readonly TextBlock info = new TextBlock { Margin = new Thickness(0, 6, 0, 6), Foreground = System.Windows.Media.Brushes.DimGray };
        private readonly int limit;

        /// <summary>Die ausgewählten Treffer nach OK (leer bei Abbrechen).</summary>
        public List<PatientHit> Selected = new List<PatientHit>();

        public PatientSearchDialog(IEnumerable<PatientSummary> summaries, int limit)
        {
            this.summaries = summaries;
            this.limit = limit;
            Title = "Patient suchen";
            Width = 560;
            Height = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");

            var search = new Button { Content = "Suchen", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(8, 0, 0, 0) };
            search.Click += delegate { Run(); };
            query.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { Run(); e.Handled = true; } };
            results.MouseDoubleClick += delegate { Accept(); };

            var line = new DockPanel();
            DockPanel.SetDock(search, Dock.Right);
            line.Children.Add(search);
            line.Children.Add(query);

            var ok = new Button { Content = "Übernehmen", IsDefault = false, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += delegate { Accept(); };
            var cancel = new Button { Content = "Abbrechen", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            var hint = new TextBlock
            {
                Text = "ID, Nachname oder Vorname – Wortanfang reicht, Groß/Klein egal. Mehrere Wörter grenzen ein (z. B. „mus eri“).",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
            };
            var root = new DockPanel { Margin = new Thickness(14) };
            foreach (UIElement top in new UIElement[] { hint, line, info })
            {
                DockPanel.SetDock(top, Dock.Top);
                root.Children.Add(top);
            }
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            root.Children.Add(results);
            Content = root;
            info.Text = "Mindestens " + PatientSearch.MinLength + " Zeichen eingeben.";
            Loaded += delegate { query.Focus(); };
        }

        /// <summary>Zeigt das Fenster und gibt die Auswahl zurück (leer bei Abbrechen).</summary>
        public static List<PatientHit> Pick(IEnumerable<PatientSummary> summaries, Window owner)
        {
            var dialog = new PatientSearchDialog(summaries, PatientSearch.DefaultLimit);
            if (owner != null && owner.IsVisible) dialog.Owner = owner;
            return dialog.ShowDialog() == true ? dialog.Selected : new List<PatientHit>();
        }

        private void Run()
        {
            results.Items.Clear();
            if (PatientSearch.Words(query.Text).Length == 0)
            {
                info.Text = "Mindestens " + PatientSearch.MinLength + " Zeichen eingeben.";
                return;
            }
            Cursor = Cursors.Wait;
            try
            {
                List<PatientHit> hits = PatientSearch.Find(summaries, query.Text, limit + 1);   // +1: zeigt, ob es mehr gäbe
                foreach (PatientHit hit in hits.Take(limit)) results.Items.Add(hit);
                info.Text = hits.Count == 0 ? "Keine Treffer."
                    : hits.Count > limit ? "Mehr als " + limit + " Treffer – bitte genauer suchen." : hits.Count + " Treffer.";
                if (results.Items.Count > 0) results.SelectedIndex = 0;
            }
            finally
            {
                Cursor = null;
            }
        }

        private void Accept()
        {
            Selected = results.SelectedItems.Cast<PatientHit>().ToList();
            if (Selected.Count == 0) return;
            DialogResult = true;
        }
    }
}
// </PatientSearch-Embed>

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
