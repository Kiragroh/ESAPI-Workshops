# Changelog – Scripting Summit Demo-Paket

## 1.4.0 – Öffentliches Repository (4. Dezember 2026)

- Das Paket liegt jetzt öffentlich auf GitHub, mit Lizenzdatei (MIT), Vorlagen für Fragen, Fehler und Beiträge sowie dem Ordner `beitraege` für Skripte aus der Community.
- Die README des Pakets heißt jetzt `DEMOS.md`. `README.md` ist die Startseite des Repositorys.
- Neu: `Paket_Ergaenzungen/kleine-helfer` mit drei kommentierten Skripten: `TischEinfuegen.cs`, `MarkerKreuz.cs`, `AcurosHuStruktur.cs`. Grundlage sind DosimetryHelper und AcurosStructure von Maximilian Grohmann.
- `SHA256SUMS` und `SHARE-MANIFEST.json` entfallen, weil Git den Stand nachweist.

## Versandrevision 22. November 2026

- Das mitgelieferte FHIR-Beispiel verwendet HTTPS und prüft die Herkunft von Folgeseiten. Die Fehlerausgabe nennt nur den Fehlerstatus.

- Demo 03b überspringt bereits belegte Struktur-IDs. Die Sammellöschung wurde entfernt.

## 1.3.3 – Lizenzhinweis

- Die Lizenzdatei liegt nicht mehr im Paket. Die README nennt Rechteinhaber, MIT-Lizenz und die Quelle des Lizenztexts.
- Die Zusatzbeispiele aus den Vorträgen liegen jetzt als Ordner `Paket_Ergaenzungen` im Paket statt daneben.
- Quelltext unverändert gegenüber 1.3.2.

## 1.3.2 – Dateiübergabe und Wiederholung

- Demo 11 ordnet Ausgaben dem aktuellen Auftrag zu. Bei fremder Kennung, widersprüchlichem Exit-Code oder unlesbarem Ergebnis bleiben die Datenfelder leer.
- Der C#-Quellstand 1.0.2 gibt bei einer unbekannten Kennzahl die gelesene Auftragskennung zurück. Der Offline-Test verfolgt diese Ablehnung bis zum Python-Leser.
- Beim erneuten Start mit derselben Kennung im selben Arbeitsordner bleibt das vorhandene Ergebnis erhalten.
- Zwölf synthetische Python-Tests prüfen unter anderem die Konsolen- und JSON-Ausgabe. Der Workshop-Skill greift diese Beispiele sowie das Schreibziel bei der Kopieroption auf.

## 1.3.1 – Teilnehmerunterlagen

- Zwei Einstiege mit erwarteter Ausgabe, mit Eclipse oder mit Python.
- Workshop-Skill mit Beispielauswahl, Prüfstufen und eindeutigem Nachweis für die Rücknahme eigener Objekte.
- Der Prüfbuild verwendet die eingebettete Patientensuche im Teilnehmerpaket.

## 1.3.0 – Kopplungsbeispiele (Dezember 2026)

- **11 PythonEsapiTool:** Python ruft ein ESAPI-Standalone als Werkzeug auf. Datei-Vertrag wie beim Runner: `<id>.request.json` mit Patient, Kurs, Plan und DVH-Kennzahlen (`Dmean`, `D95%`, `D2cc`, `V20Gy` …), `<id>.result.json` mit Status, Exit-Code und Werten, ohne Patienten-ID. Python nur mit Standardbibliothek; die EXE entsteht über `build.ps1`. Offline-Test mit Stellvertreter-Werkzeug.
- **12 SqlInEsapi:** Single-File-Plug-in liest zusätzlich zum ESAPI-Kontext per `SELECT` aus der ARIA-Datenbank (Status und Freigabe-Verlauf über die Plan-UID) und vergleicht mit ESAPI. Nur Windows-Anmeldung, `ApplicationIntent=ReadOnly`, Konfiguration ohne Zugangsdaten; fehlende Rechte oder Verbindung werden im Klartext gemeldet.
## 1.1.0 – Zwischenstufen und Freigabe-Demos (Dezember 2026)

- **04b PlanSumDose:** Dosis einer Plansumme als Auswerteplan, über physikalische Koordinaten neu abgetastet; Prüfung des gespeicherten Stands in frischer Sitzung (DVH und Punktdosen); Export der Objekte als Trockenlauf. Hilfsskript `SetupPlanSum.cs` für eine Übungs-Plansumme.
- **05b DicomExport:** UIDs per ESAPI, C-MOVE-Aufträge als Trockenlauf, Auftragsliste ohne Patientenkennung; der Transfer ist nicht einkompiliert. Vorlage `dicom-export.example.ini`.
- **08a PreApproval / 08b AfterApproval:** Approval Extension `PrePromote` (Checks mit festen Codes, Prüfbericht) und `PostPromote` (Kaskade als Trockenlauf). 08b mit `approved_plans.sql` als Watcher-Alternative.
- **UI-Kit:** wiederverwendete Elemente werden beim Neuaufbau aus dem alten Eltern-Element gelöst (`Ui.Detach`); vordere Tabellenspalten brechen ab 360 px um; Selbsttest-Befund nennt bei Fehlern die Methodennamen.

## 1.0.0 – Workshop-Fassung (Dezember 2026)

Erste geteilte Fassung. Demo-Code, keine klinische Freigabe.

- **UI-Kit** `_shared/SummitUi.cs` (Kit-Version 1.0): Fenster, Karten, Tabellen mit Ampel, Schrittliste, Selbsttest-Befund, JSON-Export des Fensterinhalts. Knöpfe bleiben auch ausgegraut lesbar.
- **01 HelloPlan:** Plan und Felder lesen, `DoseValue` immer mit Einheit.
- **02 PlanCheck:** zehn kleine Prüfungen als Ampelliste, DVH-Kennzahlen; ist im Plan kein Target gesetzt, wählt eine Namenslogik ersatzweise eines (ohne Hilfsstrukturen, höhere Dosis im Namen zuerst) und zeigt das gelb an.
- **03 StructureBuilder:** Ring, Optimierungs- und Abzugsstrukturen in einer Kopie des Struktursatzes; Vorschau vor dem Schreiben; Strukturen mit unterschiedlicher Auflösung werden über hochauflösende Hilfskopien angeglichen statt übersprungen.
- **03b HotColdSpots:** Isodose → Struktur; Löcher (mit Randabstand) und Hotspots im und außerhalb des Targets; optional Optimierungsziele; Vorschau aus dem DVH; 3D-Ansicht; Abbrechen, Zurücksetzen und „Angelegte entfernen“.
- **04 PlanPrep:** Kurs, Plan, Verschreibung, statische Felder oder zwei Bögen; Gerät und Energie vom Referenzplan.
- **05 DataMiner:** dieselbe Datei als Plug-in (ein Patient) und als Standalone-Programm (Liste), CSV mit Pseudonym; nachvollziehbarer EXE-Build über `build.ps1`.
- **06 AutoPlan** (wenn enthalten): vom Struktursatz zum bewerteten VMAT-Plan über ein JSON-Protokoll; Beispielmodell (aggregiert, nicht klinisch erprobt) und Trainingsskript.
- **07 BeyondEclipse** (wenn enthalten): ARIA-FHIR lesend und eine DICOM-Kette auf `127.0.0.1`, mit erfundenen Daten als Standard.
- **Skill** `skill/esapi-workshop/` für KI-Assistenten.
