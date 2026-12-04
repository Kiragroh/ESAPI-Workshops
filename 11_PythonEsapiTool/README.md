# 11 – Python nutzt ein ESAPI-Standalone als Werkzeug

Ein Python-Skript braucht Plan-Kennzahlen aus Eclipse, etwa für eine Auswertung, eine Statistik oder einen Bericht. ESAPI gibt es aber nur in .NET. Die Lösung hier: Eine kleine **ESAPI-Standalone-EXE** wird zum Werkzeug mit einem festen Datei-Vertrag. **Python schreibt einen Auftrag, startet die EXE und liest das Ergebnis.** Das ist dasselbe Prinzip wie beim Runner: Auftragsdatei rein, Ergebnisdatei raus, mit Status und Exit-Code.

> Demo-Code, keine klinische Freigabe. Nur lesend. Nur im Test- oder Forschungssystem mit einem Testpatienten eures Hauses.

## Ablauf

```text
plan_report.py ──schreibt──► py-<Zeit>-<id>.request.json  (Patient, Kurs, Plan, Kennzahlen)
       │
       └──startet──► PlanReportTool.exe <request> <result>   (eigene ESAPI-Sitzung, nur lesen)
                          │
plan_report.py ◄──liest── py-<Zeit>-<id>.result.json   (Status, ExitCode, Plan-Kennzahlen, DVH-Werte – ohne Patienten-ID)
```

| Datei | Inhalt |
|---|---|
| `PlanReportTool.cs` | Standalone (C# 5): Auftrag lesen, Plan öffnen, DVH-Kennzahlen rechnen, Ergebnis atomar schreiben |
| `plan_report.py` | Aufrufer in Python, **nur Standardbibliothek**: Auftrag bauen, EXE mit Zeitlimit starten, Ergebnis lesen |
| `beispiel.request.json` | Auftrag zum Anschauen und für eigene Tests (Platzhalter ersetzen) |
| `build.ps1`, `versionInfo.json`, `app.config` | nachvollziehbarer Build der EXE (Programmidentität, lokaler Build-Ordner, Manifest) |
| `_test\Test-Offline.ps1` | Offline-Test ohne Eclipse; Python-Tests gegen einen Stellvertreter (`_test\fake_plan_report_tool.py`) |

## Kennzahlen

`Struktur:Kennzahl`, die Struktur als ID oder als Anfang mit `*` (z. B. `PTV*` = erste nicht leere Struktur, die so beginnt):

| Kennzahl | Bedeutung |
|---|---|
| `Dmean`, `Dmax`, `Dmin` | mittlere, maximale, minimale Dosis in Gy |
| `D95%`, `D2%` | Dosis, die mindestens 95 % bzw. 2 % des Volumens erhalten (Gy) |
| `D2cc` | Dosis an den heißesten 2 cm³ (Gy) |
| `V20Gy` | Volumenanteil mit mindestens 20 Gy (%) |

Die Werte kommen aus der kumulativen DVH-Kurve (`GetDVHCumulativeData`, absolute Dosis, relatives Volumen) und sind linear interpoliert. Dosis wird unabhängig von der Systemeinstellung (cGy oder Gy) in Gy ausgegeben.

## Kernstück

```python
request = build_request("<Testpatient>", "C1", "Plan1", ["PTV*:D95%", "Rectum:V60Gy"])
result = run_tool(r"App\PlanReportTool.exe", request, timeout_s=300)
if result["Status"] == "completed":
    for row in result["Metrics"]:
        print(row["StructureId"], row["Metric"], row["Value"], row["Unit"])
else:
    print("Fehler:", result["ExitCode"], result["Message"])
```

`run_tool` liefert immer dieselbe Form zurück, auch bei Zeitüberschreitung oder fehlender Ergebnisdatei. Die Ergebnisdatei muss zum aktuellen Auftrag gehören. Bei einer fremden Kennung oder einem widersprüchlichen Exit-Code meldet Python einen Fehler und gibt weder Plan noch Messwerte aus. Ein zweiter Aufruf mit derselben Kennung im selben Arbeitsordner lässt das erste Ergebnis unangetastet.

## Einstieg nur mit Python 3

Öffnet eine Konsole im entpackten Workshopordner neben START_HERE.html. Wechselt in den Quelltextordner und startet die Tests:

```text
cd ScriptingSummit_1.3.2
python -B -m unittest discover -s 11_PythonEsapiTool/_test -v
```

Wer die README des Quelltextpakets bereits im Paketstamm geöffnet hat, beginnt mit der zweiten Zeile. Erwartet werden zwölf Tests und die Ausgabe OK. Ein Ersatzprogramm übernimmt die Rolle von ESAPI. Der weiter unten genannte PowerShell-Prüflauf umfasst zusätzlich Prüfungen mit den ESAPI-Bibliotheken.

### Eine Antwort selbst ansehen

Im Quelltextordner startet dieser Aufruf das mitgelieferte Ersatzprogramm. Alle Kennungen und Werte sind erfunden.

```text
python 11_PythonEsapiTool/plan_report.py --tool 11_PythonEsapiTool/_test/fake_plan_report_tool.py --patient TEST-1 --course C1 --plan Plan1 --metric PTV*:D95% --json
```

Bei Erfolg stehen `Status: completed` und die synthetische Kennzahl in der Ausgabe. Ersetzt nur `TEST-1` durch `FAKE-OTHERID`: Nun stehen dort `Status: failed`, eine Meldung und leere Datenfelder. An diesem Fehlerfall lässt sich die Zuordnung zum konkreten Auftrag prüfen.

## Ausprobieren

1. **Bauen** (Rechner mit .NET 4.8 und den ESAPI-Bibliotheken eurer Eclipse-Installation):

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File 11_PythonEsapiTool\build.ps1 -EsapiFolder "C:\Program Files (x86)\Varian\RTM\18.0\esapi\API"
   ```

   Ergebnis: `11_PythonEsapiTool\App\PlanReportTool.exe` mit `build-manifest.json`. Vorher in `versionInfo.json` die Firma auf euer Haus setzen. Meldet der Virenschutz die EXE: nicht umgehen, mit der IT klären.
2. **Freigabe:** Ob Eclipse selbst gebaute Standalone-Programme freigeben muss, klärt ihr mit eurem Eclipse-Administrator.
3. **Aufruf** auf einem Rechner mit Eclipse/ESAPI:

   ```powershell
   python 11_PythonEsapiTool\plan_report.py --tool 11_PythonEsapiTool\App\PlanReportTool.exe --patient <Testpatient> --course <Kurs> --plan <Plan> --metric "PTV*:D95%" --metric "PTV*:D2%"
   ```

   `--json` gibt das komplette Ergebnis aus, `--work-dir` legt Auftrag und Ergebnis in einen festen Ordner.
4. **Ohne Eclipse prüfen:** `powershell -NoProfile -File 11_PythonEsapiTool\_test\Test-Offline.ps1` (erwartet: 12 Prüfschritte erfolgreich, darin 12 Python-Tests).

Der C#-Quellstand 1.0.2 gibt bei einer ungültigen Kennzahl die gelesene Auftragskennung mit dem Status `refused` zurück. Diesen Übergang prüft der Offline-Test mit der Prüf-Bibliothek und dem Python-Leser.

## Exit-Codes

| Code | Status | Bedeutung |
|---|---|---|
| 0 | `completed` | Kennzahlen gelesen |
| 2 | `refused` | Auftrag ungültig (Pflichtfeld fehlt, Kennzahl unbekannt) |
| 3 | `failed` | Patient, Kurs, Plan oder Dosis nicht gefunden |
| 10 | `failed` | anderer Fehler (Typ und erste Zeile der Meldung im Ergebnis) |

Strukturen, die fehlen oder leer sind, brechen nicht ab: Die Kennzahl steht dann mit `Value: null` und einer Notiz im Ergebnis.

## Grenzen

- Ein Auftrag = ein Plan. Für viele Pläne ruft Python das Werkzeug mehrfach auf; jede EXE öffnet ihre eigene ESAPI-Sitzung.
- Die Auftragsdatei enthält die Patienten-ID. Legt sie nur in einen geschützten Ordner und löscht sie nach Gebrauch; die Ergebnisdatei enthält keine.
- Schreiben ist hier bewusst nicht vorgesehen (`IsWriteable = false`).
