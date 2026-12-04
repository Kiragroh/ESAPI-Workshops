# Scripting Summit – ESAPI-Demos zum Mitnehmen

Demo-Skripte aus dem Eclipse Scripting API Workshop „Automatisierung und Innovation in der Strahlentherapie“ (Dezember 2026). Sie steigen von sehr einfach zu anspruchsvoll an, sehen alle gleich aus und sind zum Lesen, Ausprobieren und Weiterbauen gedacht.

> **Demo-Code, keine klinische Freigabe.** Grenzwerte sind Beispielwerte. Ein Lauf ohne Fehler belegt weder Anatomie noch Dosisqualität. Schreibende Skripte nur auf einem Test- oder Forschungssystem mit einem Testpatienten der eigenen Klinik ausprobieren und nach eurem hausinternen Freigabeprozess behandeln.

## Der erste Versuch

**Mit Eclipse:** Öffnet einen freigegebenen Testplan mit Feldern. Wählt unter *Tools → Scripts* die Datei `01_HelloPlan/HelloPlan.cs`. Vergleicht Plan und Feldliste im Fenster mit dem geöffneten Plan. [Anleitung zu HelloPlan](01_HelloPlan/README.md).

**Nur mit Python 3:** Entpackt das ZIP, öffnet im Paketstamm eine Konsole und führt die synthetischen Tests aus. Sie prüfen den Austausch von Auftrag und Ergebnis mit einem Ersatzprogramm.

```text
python -B -m unittest discover -s 11_PythonEsapiTool/_test -v
```

Die Ausgabe endet nach zwölf Tests mit `OK`. Einer davon gibt absichtlich eine fremde Auftragskennung zurück: Konsole und JSON enthalten dann eine Fehlermeldung und keine Planwerte. Für den späteren Lauf mit ESAPI gelten die Voraussetzungen der [Python-Kopplung](11_PythonEsapiTool/README.md). Für die lesende SQL-Ergänzung geht es bei [Demo 12](12_SqlInEsapi/README.md) weiter. Runner Light (09) und Portal Dosimetry (10) werden in den Workshopfolien behandelt und sind separat vom Quelltextpaket.

## Was ihr braucht

- Eclipse mit ESAPI **18.0** (andere Versionen: Referenzen und einzelne Aufrufe prüfen).
- Für die Single-file-Skripte nichts weiter: `.cs`-Datei in Eclipse über *Tools → Scripts* starten.
- Für den Prüf-Build: Windows mit .NET Framework 4.8 (`csc.exe` ist dabei) und die beiden ESAPI-Bibliotheken `VMS.TPS.Common.Model.API.dll` und `VMS.TPS.Common.Model.Types.dll` aus eurer Eclipse-Installation.
- Für schreibende Skripte (03, 03b, 04, 04b) die in eurem Haus übliche Skript-Freigabe.
- Für 11 Python 3 (nur Standardbibliothek) und für die EXE den Build mit `build.ps1`; für 12 Leserechte eures Windows-Kontos auf die ARIA-Datenbank (Entscheidung eurer IT).
- 08a/08b laufen als Plug-in-Fenster zum Vorführen. Als echte Approval Extension im Freigabe-Assistenten brauchen sie Signatur, Ablage und Registrierung nach eurem Hausprozess (siehe 08a-README).

## Reihenfolge

Erst lesen, dann prüfen, dann schreiben:

| Stufe | Ordner | Zugriff | Worum es geht |
|---|---|---|---|
| 1 Lesen | `01_HelloPlan` | lesend | `ScriptContext`, Plan, Felder, `DoseValue` mit Einheit |
| 2 Prüfen | `02_PlanCheck` | lesend | DVH-Abfragen, eine Regel = eine kleine Methode, Ampel |
| 3 Konturieren | `03_StructureBuilder` | **schreibend** | `BeginModifications`, `SegmentVolume` (Margin/Sub/And), Vorschau vor Änderung, gemischte Auflösung |
| 3b Löcher & Hotspots | `03b_HotColdSpots` | **schreibend** | Isodose → Struktur, Löcher und Hotspots als Strukturen, optional Optimierungsziele, 3D-Ansicht |
| 4 Vorbereiten | `04_PlanPrep` | **schreibend** | Kurs, Plan, Verschreibung, Felder; Gerät vom Referenzplan übernehmen |
| 4b Plansummen-Dosis | `04b_PlanSumDose` | **schreibend** | Dosis einer Plansumme als Auswerteplan: `CopyEvaluationDose` + `SetVoxels`, Übertragung über physikalische Koordinaten, Prüfung nach dem Speichern, Export als Trockenlauf |
| 5 Auswerten | `05_DataMiner` | lesend | Plug-in gegen Standalone in einer Datei, viele Patienten, CSV mit Pseudonym |
| 5b Exportieren | `05b_DicomExport` | lesend | UIDs per ESAPI, C-MOVE-Aufträge an den DICOM DB Daemon als Trockenlauf; Transfer nicht eingebaut |
| 8a Vor der Freigabe | `08a_PreApproval` | lesend | Approval Extension `PrePromote`: Planparameter-Checks mit festen Codes plus Prüfbericht |
| 8b Nach der Freigabe | `08b_AfterApproval` | lesend | Approval Extension `PostPromote`: Kaskade nach der Freigabe als Trockenlauf mit idempotenten Schlüsseln |
| 11 Koppeln: Python | `11_PythonEsapiTool` | lesend | Python nutzt ein ESAPI-Standalone als Werkzeug: Auftragsdatei rein, Ergebnisdatei raus (Status, Exit-Code, DVH-Kennzahlen); Python nur mit Standardbibliothek, die EXE baut ihr selbst |
| 12 Koppeln: SQL | `12_SqlInEsapi` | lesend | Plug-in fragt zusätzlich die ARIA-Datenbank per `SELECT` über die Plan-UID ab (Status, Freigabe-Verlauf); nur Windows-Anmeldung, Konfiguration mit Platzhaltern |

Jede Stufe hat eine eigene README mit Lernzielen, Kerncode und dem, was ein Testfall mitbringen muss.

## Aufbau jeder Demo

```text
Script.Execute      Einstieg, den Eclipse aufruft: Kontext prüfen, lesen, Fenster zeigen
<Kernklasse>        alles mit ESAPI – gibt einfache Daten zurück (Texte, Zahlen, Ampeln)
<…View>             baut aus diesen Daten das Fenster (WPF über das UI-Kit, kein ESAPI)
SelfTest.Execute    dieselbe Kernlogik ohne Fenster, Befund als Textdatei
// <SummitUi-Embed> eingebettetes UI-Kit (nicht bearbeiten, Quelle _shared\SummitUi.cs)
```

Die Trennung ist selbst Lehrinhalt: Die Logik lässt sich ohne Klick testen, das Fenster lässt sich austauschen.

## Starten

- **In Eclipse:** Testfall öffnen, *Tools → Scripts*, die `.cs`-Datei der Stufe wählen. Dieser Startweg gilt für die Single-file-Plug-ins. Für Python oder ein Standalone-Programm gilt die README des jeweiligen Ordners.
- **Ohne Fenster (Selbsttest):** Die dafür vorgesehenen Plug-in-Demos haben eine Klasse `VMS.TPS.SelfTest`. Wer eine Möglichkeit hat, Skripte automatisiert mit einer anderen Einstiegsklasse zu starten, bekommt damit einen Befund als Textdatei unter `%LOCALAPPDATA%\ScriptingSummit\selftest` – ohne Patientenkennung. Bei schreibenden Demos braucht der Selbsttest eine Kopie ohne Schreibkennzeichen; die erzeugt `_shared\Sync-SummitUi.ps1` unter `_build\readonly`.

## Bauen und prüfen

```powershell
powershell -NoProfile -File _shared\Build-Summit.ps1 -EsapiFolder "<Ordner mit VMS.TPS.Common.Model.API.dll>"
```

Bettet das UI-Kit ein und kompiliert standardmäßig 01, 02, 03/03b, 04/04b, 05/05b, 08a/08b sowie Hilfs- und lesende Testquellen **zur Prüfung** als Bibliotheken – mit C# 5, wie der Single-file-Compiler in Eclipse. Ohne `-EsapiFolder` sucht das Skript in `..\_Assets` und in der üblichen Eclipse-18-Installation. Die Standalone-EXE von 05 entsteht getrennt über `05_DataMiner\build.ps1` mit Programmidentität und Manifest. Mehr dazu in [BUILD.md](BUILD.md).

## UI-Sprache

Alle Fenster sehen gleich aus: blaue Fläche, Karten mit dunklem Kopfband, Ampeln immer mit Text, genau eine violette Hauptaktion. Bausteine und Farben: [_shared/UI_CONTRACT.md](_shared/UI_CONTRACT.md).

## Stufe 6: AutoPlan (schreibend)

`06_AutoPlan` führt vom Struktursatz zum bewerteten VMAT-Plan: Rollen zuordnen, Hilfsstrukturen, Plan und Felder, Optimierungsziele, Optimierung und Dosis, Auswertung gegen Planziele – gesteuert über ein Protokoll als JSON-Datei. Vor dem ersten Lauf in den Protokollen eure Maschinen-ID statt `MEIN_HALCYON` und eure Rechenmodell-Namen eintragen. Das mitgelieferte wissensbasierte Beispielmodell stammt aus Plänen einer Klinik, enthält nur aggregierte Häufigkeiten und ist nicht klinisch erprobt; mit `kbp\train_kbp.py` trainiert ihr ein eigenes. Details in `06_AutoPlan/README.md`.

## Stufe 7: Über Eclipse hinaus (Python, lesend)

`07_BeyondEclipse` zeigt Wege außerhalb von ESAPI: ARIA-FHIR-Abfragen (nur lesend) und eine DICOM-Kette über `127.0.0.1` mit erfundenen Objekten. Standard sind erfundene Daten; für echte Abfragen braucht ihr einen eigenen ARIA-API-Client eurer Klinik. Zugangsdaten gehören in eine geschützte `.env` außerhalb des Pakets – Vorlage `config.example.env`. Details in `07_BeyondEclipse/README.md`.

## Für KI-Assistenten

Unter `skill/esapi-workshop/` liegt ein Skill für Claude, Codex und andere Assistenten: ESAPI-18-Grundlagen, die drei Bauformen, sicheres Schreiben, Aufbau wie in diesen Demos, Testen. In den Skill-Ordner eures Assistenten kopieren (z. B. `~/.claude/skills/` oder `~/.agents/skills/`).

## Ergänzungen

Im Ordner `Paket_Ergaenzungen` liegen die Zusatzbeispiele aus den Vorträgen: `00_Parameteransicht`, `dicom-seriell-parallel`, `esapi-online-help`, `pd-esapi-gemeinsam` und `rapidarc-qa`. Nach dem Workshop kam `kleine-helfer` dazu: Tisch einfügen, Lasermarkierungen eines Markers und eine HU-Schwellen-Struktur für Acuros. Jeder Ordner hat eine eigene README.

## Lizenz

Die Beispielskripte stehen unter der MIT-Lizenz (© 2026 Maximilian Grohmann), siehe [LICENSE](LICENSE).
