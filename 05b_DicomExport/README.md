# 05b_DicomExport – Zwischenstufe 5b: DICOM-RT-Export für eine Patientenliste (Vorführfassung ohne Transfer)

**Was die Demo zeigt:** ESAPI liefert die DICOM-UIDs, übertragen wird außerhalb von ESAPI. Für jeden Patienten sammelt das Skript die UIDs von Planungs-CT, RTSTRUCT, RTPLAN und RTDOSE, auf Wunsch auch von registrierten Bildern (MR, PET, weitere CT) samt REG-Datei, und plant daraus die C-MOVE-Aufträge an den ARIA DICOM DB Daemon (Trockenlauf). Die Auftragsliste lässt sich als Datei speichern. **Der Transfer selbst ist in dieser Fassung absichtlich nicht eingebaut**: Im Fenster steht dafür eine ausgegraute Checkbox „DICOM-Transfer ausführen“, im Code `DicomExport.TransferEnabled = false`.

| | |
|---|---|
| Zugriff | ESAPI **nur lesend** (kein `BeginModifications`); geschrieben wird nur die Auftragsliste, wenn man sie speichert |
| Dateien | `DicomExport.cs` (Single-file, C# 5; UI-Kit und Patientensuche eingebettet) · `dicom-export.example.ini` (Vorlage, nur Platzhalter) |
| Kontext | Plug-in: der geöffnete Patient · Standalone: Liste aus Excel/CSV oder über die Patientensuche |

Einordnung: Stufe 5b von 7, nach „Auswerten“ (05). Vorschlag für den Vortrag: Kapitel 3 „Data Mining“, direkt nach dem DataMiner. 05 zeigt den Schritt vom Einzelfall zur Kohorte, 05b den Weg der Daten aus ARIA hinaus.

## Was man lernt

1. **UIDs per ESAPI, Daten per DICOM.** ESAPI liefert `Image.Series.UID`, `StructureSet.UID`, `PlanSetup.UID`, `Dose.UID` und `Registration.UID`. Die Dateien selbst holt ein C-MOVE beim DICOM DB Daemon: Der eigene AE-Titel fragt an, der Daemon schickt die Objekte an den Empfänger (Move Destination), und der legt sie im Importordner ab.
2. **Die Reihenfolge der produktiven Exporter:** Erst werden alle UIDs seriell per ESAPI gesammelt und der Patient geschlossen. Danach kommen Trockenlauf, Rückfrage und Transfer. ESAPI läuft nie parallel.
3. **Registrierte Bilder:** Eine Registrierung verbindet zwei Frames of Reference. Liegt eine Seite auf dem Planungs-CT, gehören die Serien der anderen Seite dazu. Die REG-Datei kommt **immer** mit, sonst passen die Bilder beim Empfänger nicht übereinander.
4. **Ein Schalter, der wirklich abschaltet:** Der Transferteil (C-MOVE mit EvilDICOM, Zuordnung über die UID in der Datei, Kopieren aus dem Importordner) steht in `#if SUMMIT_TRANSFER`. Ohne das Symbol ist er nicht im Programm, auch nicht im Plug-in. Ein bloßes `if (false)` ließe den Netzwerkcode im Binary.
5. **Eine Datei, zwei Wege** (wie 05): Als Plug-in arbeitet sie mit dem geöffneten Patienten. Als EXE (`SummitDicomExport.Program.Main`) arbeitet sie eine Liste ab, mit `PatientSession.Use` für Öffnen, Arbeiten und Schließen.

## Ablauf im Fenster

1. **Patienten:** Im Plug-in ist es genau der geöffnete Patient. Standalone gibt es „Liste laden (Excel/CSV)“ (erste Tabelle, Spalte A, Kopfzeile wird erkannt) und „Patient suchen“ (`_shared\PatientSearch.cs`).
2. **Was exportieren?** Planungs-CT, RTSTRUCT, RTPLAN und RTDOSE einzeln abwählbar; „Nur bestrahlte Pläne“; „Registrierte Bilder“ mit MR, PET und weiteren CT. Die REG-Dateien kommen dabei automatisch mit.
3. **Ziel und DICOM-Verbindung:** Zielordner (frisch je Lauf) und, falls vorhanden, die Angaben aus `dicom-export.ini`. Ohne Datei stehen in den Aufträgen Platzhalter.
4. **Trockenlauf:** eine Tabelle je Patient (Pläne, CT, RS, RP, RD, registrierte Bilder, REG, C-MOVE-Aufträge), die Zahl der Aufträge und UIDs sowie die ersten Aufträge als Zeile ohne UID, z. B. `C-MOVE SERIES 0020,000E=<SeriesInstanceUID> → <AEM> (<AET> an <AEC> @ <HOST>:<PORT>)`.
5. **Auftragsliste speichern …:** eine CSV-Datei (Semikolon, UTF-8) mit je Auftrag Pseudonym, Art, Ebene, Schlüssel, UID, Zielordner und Beschreibung. **Patienten-ID und Name kommen nicht vor**: Der Zielordner beginnt mit „Patient 1“ statt der ID. Die UIDs stehen drin, weil ein Transfer genau sie braucht; die Datei deshalb wie Exportdaten behandeln.
6. **Transfer:** Die Checkbox „DICOM-Transfer ausführen“ ist ausgegraut, mit dem Hinweis „In dieser Vorführfassung deaktiviert“.

## Konfiguration

`dicom-export.example.ini` nach `%LOCALAPPDATA%\ScriptingSummit\dicom-export.ini` kopieren und mit den Werten der eigenen Daemon-Einrichtung füllen. Gesucht wird außerdem über die Umgebungsvariable `SUMMIT_DICOM_INI` und neben Programm bzw. Skript. Die Datei enthält AET, AEC, AEM, `DICOM_HOST`, `DICOM_PORT`, `IMPORT_ROOT` und `MAX_PARALLEL`. Bei C-MOVE gibt es keine Passwörter. Werte gehören nie in den Code. In der Vorführfassung füllt die Datei nur die Auftragszeilen.

## Transfer (nicht in dieser Fassung)

Der Code dafür liegt im selben File hinter `#if SUMMIT_TRANSFER` und ist offline getestet: Eine Attrappe ersetzt den Daemon. Dabei wurden ein CT in zwei Planordnern, ein Objekt ohne Lieferung, ein Fehler und eine fremde Datei im Import richtig gezählt, und es wurde nichts gelöscht. Gebaut würde er mit `/define:SUMMIT_TRANSFER` und einem Verweis auf EvilDICOM 2.0.5.5 (Red Ion LLC; Lizenz MIT laut Projektangabe, vor der Weitergabe gegen die Projektseite prüfen).

Eine Fassung mit Transfer erst nach Klärung mit der eigenen IT bauen: Virenschutz meldet selbst gebaute Programme mit Netzwerkzugriff manchmal, und eine nachvollziehbare Build-Identität reicht nicht immer. Signatur und Freigabe entscheidet die IT.

## Abgrenzung zu Stufe 7c

7c (`07_BeyondEclipse\03_dicom_kette.py`) sendet **erfundene** Objekte lokal per C-STORE an einen eigenen Empfänger und prüft die Verweiskette. Abfragen beim DICOM DB Daemon (C-FIND/C-MOVE) schließt 7c ausdrücklich aus. 05b ist genau dieser Teil: echte UIDs per ESAPI und geplante C-MOVE-Aufträge. Es gibt keinen gemeinsamen Code und keine Überschneidung bei den Folien. Ein Rückverweis lohnt sich: Die Verweiskette, die 7c prüft (RTDOSE → RTPLAN → RTSTRUCT → CT, gemeinsame FoR), ist genau das, was 05b exportieren würde.

## Grenzen

- Kein RTIMAGE, kein CBCT-Sonderweg, keine Plan-Unterauswahl im Fenster (alle bzw. nur bestrahlte Pläne).
- „Weitere CT“ umfasst auch CBCT, wenn sie auf das Planungs-CT registriert sind; das können viele sein, deshalb ist die Option standardmäßig aus.
- Der UID-Leser ist bewusst klein (Meta-Header und Elemente bis 0020,000E); er ersetzt keinen DICOM-Parser.
