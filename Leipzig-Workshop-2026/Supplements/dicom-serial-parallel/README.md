# Retrieve DICOM serially or in parallel

`dicom_abholen.py` ("retrieve DICOM") fetches a list of series by C-MOVE from the Varian DICOM daemon (DB service). It measures the time until the last file is stored in the target folder. It runs once serially (one connection) and once in parallel (several workers, adjustable).

Open a console in this folder. For the synthetic self-test you need Python 3.9 or newer and the DICOM library. Both DICOM services listen only on the loopback address `127.0.0.1` (ports 11112 and 11113).

```powershell
python -m pip install pynetdicom
python -B dicom_abholen.py --selbsttest --serien 2 --bilder 2 --worker 2
```

(`--selbsttest` = self-test, `--serien` = series, `--bilder` = images.)

The expected result is four stored objects each for serial and parallel, zero failed series and zero connection errors. The self-test creates a new subfolder in `Export`. Each further self-test gets its own folder.

For an agreed retrieval from your own test daemon, copy `daemon.beispiel.json` to `daemon.json` and `uids.beispiel.csv` to `uids.csv`. Enter the local configuration and the study and series of each test series you want. The series-level Study Root query needs the parent StudyInstanceUID. Use a protected target folder, because the received DICOM files contain the original metadata and images.

```powershell
python -B dicom_abholen.py --config daemon.json --liste uids.csv --modus vergleich --worker 4 --ziel "<geschützter Zielordner>"
```

(`--liste` = list, `--modus` = mode, `--ziel` = target; `<geschützter Zielordner>` = protected target folder.)

- `--modus seriell|parallel|vergleich` sets the order. In comparison mode (`vergleich`), the parallel run starts only after a complete serial run.
- `--worker N` sets the number of simultaneous connections. Each worker reads series from a shared queue.
- Each call gets a new directory. The data is stored under `<target>/<run>/<mode>/<SeriesInstanceUID>/<SOPInstanceUID>.dcm`. The measurements are in `<target>/<run>/messung.csv`.
- For each series, the successfully completed C-MOVE sub-operations must match the number of uniquely stored instances. The program ends with an error status on an empty result, a rejected connection, a missing completion message, a warning or a different count. The speed-up factor also assumes identical instance lists in both runs. Incomplete files and runs stay in the respective run folder for troubleshooting.

## What you need at the daemon

The script PC is client and receiver at the same time ("C-MOVE to itself"):

| | AE title | IP | Port |
|---|---|---|---|
| DB service on the DICOM services server | e.g. `SKRIPT_DB` | IP of the server | set in the DB service, e.g. `51402` |
| Script PC (client and receiver) | e.g. `SKRIPT_PC` | IP of the PC | own receiving port, e.g. `9999` |

1. In the DICOM Services Configuration, create a separate DB service for scripts (own AE title, own port). Do not change any clinical services.
2. In the DB service, enter the script PC as a trusted entity: AE title, IP, receiving port.
3. With the administration, restrict the firewall to the two configured IP addresses: from the PC to the server on the DB port, and from the server to the PC on the receiving port. C-MOVE delivers over a second connection opened by the server.
4. The receiver binds to the specifically configured local IPv4 address. It accepts C-STORE for the requested studies and series from the configured daemon with matching source IP and AE title. Check C-ECHO first, then a small test series, and the full list last.

Alternative, as on day 2: the target is a separate file service on the server that writes to a folder.

## Tools

The same calls work with any DICOM library:

- **Python (pynetdicom)**: this script.
- **DCMTK** (command line):
  `movescu -v -S -aet SKRIPT_PC -aec SKRIPT_DB -aem SKRIPT_PC --port 9999 -od Export -k "0008,0052=SERIES" -k "0020,000D=<StudyInstanceUID>" -k "0020,000E=<SeriesInstanceUID>" <Server-IP> 51402`
  (Syntax as on day 2. `--port` and `-od` are for your own receiving. Not tested against DCMTK here: only the pynetdicom tool of the same name is installed on this computer.)
- **EvilDICOM** (C#, NuGet), following chapter 4 of the Varian API Book:
  `var daemon = new Entity("SKRIPT_DB", "<Server-IP>", 51402); var local = Entity.CreateLocal("SKRIPT_PC", 9999);`
  `var mover = new DICOMSCU(local).GetCMover(daemon); mover.SendCMove(obj, local.AeTitle, ref msgId);` Receiving works through `DICOMSCP`.
  Experience from Leipzig (day 2): problems with German umlauts. DCMTK was more robust there.

## Where the UIDs come from

- **ESAPI**: helpful when the workflow starts from the plan. The plan gives you the CT series, structure set and dose without your own linking logic.
- **SQL**: the UIDs are also in the database and can be queried directly. This is often faster for large cohorts, but you must rebuild the plan ↔ image ↔ dose mapping yourself.

## Parallel: what to watch

- The gain depends on the server, the network and the limit on simultaneous connections. Start with 2 to 4 workers and measure.
- Do not test during the main clinical hours. Agree the load with the DICOM administration.
- Time is measured until the file is stored at the destination, not only until the daemon replies.

## Self-test (status 21.11.2026)

Local, 12 synthetic series × 40 objects, simulated daemon latency 0.02 s per object:

| Mode | Workers | Objects | Time until stored |
|---|---|---|---|
| serial | 1 | 480 | 14.4 s |
| parallel | 2 | 480 | 7.4 s |
| parallel | 4 | 480 | 3.8 s |
| parallel | 8 | 480 | 2.9 s |

This shows the mechanics, not the performance of a real daemon. Demo code, no clinical release.
