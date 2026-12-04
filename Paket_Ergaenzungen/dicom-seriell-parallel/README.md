# DICOM seriell oder parallel abholen

`dicom_abholen.py` holt eine Liste von Serien per C-MOVE vom Varian DICOM-Daemon (DB-Service) und misst die Zeit, bis die letzte Datei im Zielordner gespeichert ist – einmal seriell (eine Verbindung), einmal parallel (mehrere Worker, einstellbar).

Öffnen Sie eine Konsole in diesem Ordner. Für den synthetischen Selbsttest brauchen Sie Python 3.9 oder neuer und die DICOM-Bibliothek. Beide DICOM-Dienste lauschen ausschließlich auf der Loopback-Adresse `127.0.0.1` (Ports 11112 und 11113).

```powershell
python -m pip install pynetdicom
python -B dicom_abholen.py --selbsttest --serien 2 --bilder 2 --worker 2
```

Erwartet werden je vier gespeicherte Objekte für seriell und parallel, null fehlerhafte Serien und null Verbindungsfehler. Der Selbsttest legt einen neuen Unterordner in `Export` an. Weitere Selbsttests erhalten jeweils eigene Ordner.

Für einen vereinbarten Abruf vom eigenen Test-Daemon kopieren Sie `daemon.beispiel.json` nach `daemon.json` und `uids.beispiel.csv` nach `uids.csv`. Tragen Sie die lokale Konfiguration und die Studie und Serie jeder gewünschten Testserie ein. Die Study-Root-Abfrage auf Serienebene braucht die übergeordnete StudyInstanceUID. Verwenden Sie einen geschützten Zielordner, denn die empfangenen DICOM-Dateien enthalten die ursprünglichen Metadaten und Bilder.

```powershell
python -B dicom_abholen.py --config daemon.json --liste uids.csv --modus vergleich --worker 4 --ziel "<geschützter Zielordner>"
```

- `--modus seriell|parallel|vergleich` bestimmt die Reihenfolge. Im Vergleich startet der parallele Lauf erst nach einem vollständigen seriellen Lauf.
- `--worker N` bestimmt die Zahl gleichzeitiger Verbindungen. Jeder Worker liest Serien aus einer gemeinsamen Warteschlange.
- Jeder Aufruf erhält ein neues Verzeichnis. Die Daten stehen unter `<Ziel>/<Lauf>/<Modus>/<SeriesInstanceUID>/<SOPInstanceUID>.dcm`, die Messwerte in `<Ziel>/<Lauf>/messung.csv`.
- Pro Serie müssen die erfolgreich abgeschlossenen C-MOVE-Teilaufträge mit der Zahl der eindeutig gespeicherten Instanzen übereinstimmen. Bei einem leeren Ergebnis, einer abgelehnten Verbindung, fehlender Abschlussmeldung, Warnung oder abweichender Zahl endet das Programm mit Fehlerstatus. Der Faktor setzt außerdem identische Instanzlisten in beiden Läufen voraus. Unvollständige Dateien und Läufe bleiben zur Fehlersuche im jeweiligen Laufordner.

## Was man am Daemon braucht

Der Skript-PC ist Client und Empfänger zugleich („C-MOVE an sich selbst“):

| | AE-Titel | IP | Port |
|---|---|---|---|
| DB-Service auf dem DICOM-Services-Server | z. B. `SKRIPT_DB` | IP des Servers | im DB-Service festgelegt, z. B. `51402` |
| Skript-PC (Client und Empfänger) | z. B. `SKRIPT_PC` | IP des PCs | eigener Empfangsport, z. B. `9999` |

1. In der DICOM Services Configuration einen eigenen DB-Service für Skripte anlegen (eigener AE-Titel, eigener Port; keine klinischen Dienste verändern).
2. Im DB-Service den Skript-PC als Trusted Entity eintragen: AE-Titel, IP, Empfangsport.
3. Firewall mit der Administration auf die beiden eingerichteten IP-Adressen einschränken, vom PC zum Server auf den DB-Port und vom Server zum PC auf den Empfangsport – C-MOVE liefert über eine zweite, vom Server geöffnete Verbindung.
4. Der Empfänger bindet an die konkret konfigurierte lokale IPv4-Adresse. Er akzeptiert C-STORE für die angeforderten Studien und Serien vom konfigurierten Daemon mit passender Quell-IP und passendem AE-Titel. Erst C-ECHO, dann eine kleine Testserie und zuletzt die Liste prüfen.

Alternative wie an Tag 2: Ziel ist ein eigener File-Service auf dem Server, der in einen Ordner schreibt.

## Werkzeuge

Dieselben Aufrufe gehen mit jeder DICOM-Bibliothek:

- **Python (pynetdicom)** – dieses Skript.
- **DCMTK** (Kommandozeile):
  `movescu -v -S -aet SKRIPT_PC -aec SKRIPT_DB -aem SKRIPT_PC --port 9999 -od Export -k "0008,0052=SERIES" -k "0020,000D=<StudyInstanceUID>" -k "0020,000E=<SeriesInstanceUID>" <Server-IP> 51402`
  (Schreibweise wie an Tag 2; `--port` und `-od` für den eigenen Empfang. Hier nicht gegen DCMTK getestet – auf diesem Rechner ist nur das gleichnamige pynetdicom-Werkzeug installiert.)
- **EvilDICOM** (C#, NuGet), nach dem Varian API Book, Kapitel 4:
  `var daemon = new Entity("SKRIPT_DB", "<Server-IP>", 51402); var local = Entity.CreateLocal("SKRIPT_PC", 9999);`
  `var mover = new DICOMSCU(local).GetCMover(daemon); mover.SendCMove(obj, local.AeTitle, ref msgId);` – Empfang über `DICOMSCP`.
  Erfahrung aus Leipzig (Tag 2): Probleme mit deutschen Umlauten, DCMTK war dort robuster.

## Woher die UIDs kommen

- **ESAPI**: hilfreich, wenn der Workflow am Plan hängt – zum Plan gehören CT-Serie, Struktursatz und Dosis, ohne eigene Verknüpfungslogik.
- **SQL**: Die UIDs stehen auch in der Datenbank und lassen sich direkt abfragen – für große Kohorten oft schneller, aber die Zuordnung Plan ↔ Bild ↔ Dosis muss man selbst nachbauen.

## Parallel: worauf achten

- Der Gewinn hängt von Server, Netz und der Grenze gleichzeitiger Verbindungen ab; mit 2–4 Workern beginnen und messen.
- Nicht während der klinischen Hauptzeiten testen; Last mit der DICOM-Administration absprechen.
- Gemessen wird bis zur gespeicherten Datei am Endort, nicht nur bis zur Antwort des Daemons.

## Selbsttest (Stand 21.11.2026)

Lokal, 12 synthetische Serien × 40 Objekte, simulierte Daemon-Latenz 0,02 s je Objekt:

| Modus | Worker | Objekte | bis gespeichert |
|---|---|---|---|
| seriell | 1 | 480 | 14,4 s |
| parallel | 2 | 480 | 7,4 s |
| parallel | 4 | 480 | 3,8 s |
| parallel | 8 | 480 | 2,9 s |

Das zeigt die Mechanik, keine Leistung eines echten Daemons. Demo-Code, keine klinische Freigabe.
