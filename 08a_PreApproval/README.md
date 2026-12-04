# 08a_PreApproval – Tag 2, Freigabe als Auslöser (1/2): vor der Planungsfreigabe prüfen und dokumentieren

**Was die Demo zeigt:** Eclipse/ESAPI 18 hat einen echten Einstieg vor der Freigabe: die **Approval Extension** mit `PrePromote(newStatus, plans)`. Der Freigabe-Assistent ruft sie auf, bevor er öffnet. Sie liefert ein `PlanValidationResult`; ein `ValidationError` blockiert die Freigabe, Warnungen und Infos zeigt der Assistent nur an.

08a füllt diesen Einstieg mit Planparameter-Checks: den Freigabe-Vorbedingungen, Eclipses eigener Freigabeprüfung und den Regeln aus Stufe 2. Jeder Befund hat einen festen Code (`PC001` …). Dieselben Befunde gehen als HTML-Bericht in die Doku: **Prüfen und Dokumentieren in einem Schritt.** Das Skript gibt nie frei und ändert keinen Status.

| | |
|---|---|
| Zugriff | ESAPI **nur lesend**; geschrieben wird nur der Bericht, lokal unter `Dokumente\ScriptingSummit-Berichte` |
| Datei | `PreApproval.cs` (Single-file, C# 5; UI-Kit und die Regeln aus 02 eingebettet) · `_test\Test-Offline.ps1` |
| Einstiege | `ApprovalExtension.PrePromote` (Freigabe-Assistent, Eclipse 18) · `Script.Execute` (Plug-in-Fenster zum Vorführen) · `SelfTest` |

Einordnung: Tag 2, Block „Freigabe als Auslöser“. 08a ist das **Vorher** (`PrePromote`), [08b](../08b_AfterApproval/README.md) das **Nachher** (`PostPromote`).

## Was man lernt

1. **Der richtige Einstieg:** keine selbstgebaute Überwachung, sondern `PrePromote`. Eclipse übergibt den Zielstatus und **mehrere** Pläne, etwa bei Plansummen. 08a prüft nur auf dem Weg zu `PlanningApproved` (und `Reviewed`) und gibt sonst `null` zurück. Mit Fehlern geht es so um:
   - Ein Fehler im Prüfskript wird eine Warnung `PC900` und blockiert nie.
   - Blockieren dürfen nur im Haus vereinbarte Regeln. In der Demo sind das `PC002` Fraktionierung, `PC004` Gerät und `PC010` Dosis berechnet (`PreApproval.Blocking`). Alles andere Rote wird eine Warnung, denn Blockieren hält auch Notfall- und QA-Pläne auf.
2. **Feste Codes:** `PreApproval.Codes` ordnet jeder Prüfung einen Code zu. Damit ist sie im Assistenten, im Audit und im Test wiedererkennbar; eine unbekannte Prüfung bekommt `PC099`. Grüne Befunde erscheinen im Assistenten nicht einzeln, sie stehen im Bericht. Die Zusammenfassung mit dem Dateinamen des Berichts kommt als Info `PC000`.
3. **Eclipses eigene Prüfung einbeziehen:** `PlanSetup.IsValidForPlanApproval(out List<PlanValidationResultEsapiDetail>)` wird zum Befund `PC008`. Die Hausregeln ergänzen sie, statt sie zu wiederholen.
4. **Wiederverwenden statt kopieren:** `Finding` und `PlanCheck` stehen nur in `02_PlanCheck\PlanCheck.cs`, zwischen `// <PlanRules>` und `// </PlanRules>`. `Sync-SummitUi.ps1` bettet den Block hier ein.
5. **Ein Ergebnis, vier Ausgaben:** `PreApprovalResult` wird einmal gelesen. Daraus entstehen die Meldungen für den Assistenten, das Fenster, JSON (für die Folien) und der HTML-Bericht.

## Codes

| Code | Prüfung | Rot bedeutet |
|---|---|---|
| PC000 | Zusammenfassung, Bericht gespeichert | Info |
| PC001 | Freigabestatus noch offen | – |
| PC002 | Fraktionen × Einzeldosis = Gesamtdosis | **Fehler, blockiert** |
| PC003 | Verschreibung verknüpft, Fraktionen passen | Warnung |
| PC004 | alle Behandlungsfelder auf einem Gerät | **Fehler, blockiert** |
| PC005 | Lagerung Plan = Planungs-CT | Warnung |
| PC006 | Plan-Normierung 95–105 % | Warnung |
| PC007 | Rechenmodell (für die Doku) | Info |
| PC008 | Eclipse-Prüfung `IsValidForPlanApproval` | Warnung |
| PC010–PC019 | Regeln aus Stufe 2 (Dosis, Target, Body, D95, Maximum, Ort, Raster, MU, Isozentren, Setup-Felder) | Warnung; **PC010 Dosis berechnet blockiert** |
| PC099 | Prüfung ohne Code | Warnung |
| PC900 | Prüfskript abgebrochen | Warnung |

## Kerncode

```csharp
public PlanValidationResult PrePromote(PlanSetupApprovalStatus newStatus, IEnumerable<PlanSetup> plans)
{
    if (newStatus != PlanSetupApprovalStatus.PlanningApproved && newStatus != PlanSetupApprovalStatus.Reviewed) return null;
    var result = new PlanValidationResult();
    foreach (PlanSetup plan in plans)
    {
        var r = new PreApprovalResult(plan);                       // Vorbedingungen + Regeln aus 02
        foreach (var detail in PreApproval.ToValidation(plan.Id, r.Gates.Concat(r.Checks))) result.Add(detail);
        // + Bericht speichern, Zusammenfassung als Info PC000
    }
    return result;
}

// Befund → Eintrag: (Plan, Meldung, Art, Code)
new PlanValidationResultDetail(planId, f.Check + ": " + f.Value + " (Regel: " + f.Rule + ")",
    f.Light == Light.Fail && Blocking.Contains(code) ? ResultClassification.ValidationError : …, code);
```

Die Schnittstelle (`PlanValidationResult.Add`, `PlanValidationResultDetail(plan, messageForUser, classification, code)`, `ResultClassification` als Aufzählung in `PlanValidationResultDetail`, `IsValidForPlanApproval`) ist gegen die ESAPI-18-Assemblies kompiliert. Quellen: ESAPI 18.0 Reference Guide und die Notiz `Skills\esapi-scripting\references\approval-extensions-v18.md`.

## Vom Quelltext zur Erweiterung (nicht Teil dieser Demo)

Eine Approval Extension läuft nicht als Plug-in-Skript, sondern als **Binär-Erweiterung**. Dazu gehören:
- als Bibliothek bauen (Eclipse Script Wizard, Typ „Approval Extension“), mit Strong-Name-Schlüssel (`.snk`; keine Authenticode-Signatur) und eigener `AssemblyVersion` je Build;
- unter `System Scripts\Extensions\<Name><Version>\` ablegen;
- in der Script-Administration freigeben (oder zur Evaluierung);
- in RT Administration unter *Tools > Approval Extensions* registrieren.

**Diese Schritte macht die Demo nicht:** kein `.snk`, keine Ablage, keine Registrierung, kein Test im Assistenten. Das entscheidet ihr mit eurer IT; ein Test im Freigabe-Assistenten erst nach Rücksprache. Bis dahin zeigt das Plug-in-Fenster in der Karte „So meldet es PrePromote im Freigabe-Assistenten“ dieselben Meldungen.

## Der Bericht

Eine eigenständige HTML-Datei mit Kopf (Kurs, Plan, Status beim Prüfen, Zeitpunkt), Ergebnis, Vorbedingungen, Plan-Prüfungen, Feldern und DVH-Kennzahlen; als PDF über den Browser. **Patientenname und -ID stehen nicht darin.** Die Zuordnung zum Patienten übernimmt die Ablage, also der Schritt „Bericht in ARIA ablegen“ in 08b.

## Grenzen

- Regeln und Grenzwerte sind Beispiele, ebenso die Auswahl der blockierenden Codes. Was im Haus blockieren darf, ist eine Entscheidung mit Validierung und Inbetriebnahme, keine Programmierfrage.
- Keine Unterschrift, keine Freigabe, kein Statuswechsel, keine dosimetrische Änderung.
- `PrePromote` legt den Bericht lokal ab. Der Selbsttest ruft `PrePromote` deshalb nicht auf; er prüft die Meldungen über denselben Kern.
