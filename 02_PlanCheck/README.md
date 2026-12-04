# 02_PlanCheck – Stufe 2: Prüfen

**Was die Demo zeigt:** Zehn kleine Regeln und eine DVH-Tabelle bewerten den geöffneten Plan als Ampelliste – jede Regel ist eine eigene, kurze Methode.

| | |
|---|---|
| Zugriff | nur lesend |
| Datei | `PlanCheck.cs` (Single-file, C# 5, UI-Kit eingebettet) |
| Kontext | geöffneter Plan; aussagekräftig mit berechneter Dosis |

Die Grenzwerte (`MinCoveragePercent = 95`, `MaxHotspotPercent = 107`, `MaxDoseGridMm = 2.5`, `MinFieldMu = 5`) sind **Demo-Werte**, keine klinischen Vorgaben.

## Drei Beobachtungspunkte

1. **Eine Prüfung = ein Befund** (`Finding`: Ampel, Wert, Regel). Eine eigene Regel ist eine Methode mit fünf Zeilen plus eine Zeile in `Run`.
2. **Einheiten ausdrücklich:** DVH-Abfragen nennen Dosis- und Volumendarstellung; `Gy(...)` rechnet cGy um und lehnt Prozentwerte ab.
3. **Fehlende Voraussetzungen sind selbst ein Befund:** keine Dosis, kein Target, keine Verschreibung → rote bzw. gelbe Zeile statt Absturz.

## Kerncode

```csharp
private static Finding TargetCoverage(PlanSetup plan, Structure target)
{
    // Dosis, die 95 % des Target-Volumens mindestens erhalten – absolut abfragen, dann selbst normieren.
    DoseValue d95 = plan.GetDoseAtVolume(target, 95.0, VolumePresentation.Relative, DoseValuePresentation.Absolute);
    double percent = 100.0 * Gy(d95) / Gy(plan.TotalDose);
    Light light = percent >= MinCoveragePercent ? Light.Ok : percent >= MinCoveragePercent - 5.0 ? Light.Warn : Light.Fail;
    return new Finding(light, "Target-Abdeckung D95%", Ui.N(Gy(d95), 2) + " Gy = " + Ui.N(percent, 1) + " %",
        "≥ " + Ui.N(MinCoveragePercent, 0) + " % der Verschreibung");
}

private static double Gy(DoseValue dose)
{
    if (dose.Unit == DoseValue.DoseUnit.Gy) return dose.Dose;
    if (dose.Unit == DoseValue.DoseUnit.cGy) return dose.Dose / 100.0;
    throw new InvalidOperationException("Erwartet war eine absolute Dosis, bekommen: " + dose.UnitAsString);
}
```

## Was ein anonymisierter Demo-Fall mitbringen muss

- Ein Plan **mit berechneter Dosis** und Verschreibung (Fraktionen × Einzeldosis). Ohne Dosis zeigt die Demo nur den Negativpfad.
- Struktursatz mit Körperkontur (DICOM-Typ `EXTERNAL` oder Name `BODY`/`External`/…) und einem konturierten Zielvolumen.
- Target: ideal im Plan gesetzt. Ist es nicht gesetzt (häufig nach Import/anonymisiert), nimmt das Skript ersatzweise das wahrscheinlichste PTV – Hilfs-/Optimierungsstrukturen (Ring, Total, opt, Rest, Differenzen, `z…`) ausgeschlossen, höhere Dosis im Namen zuerst (PTV_68 vor PTV_56) – und markiert das gelb.
- Für die DVH-Tabelle einige Organe; Typ und Name sind egal.

## Weiterverwendet

Die Klassen `Finding` und `PlanCheck` stehen zwischen den Kommentar-Markern `// <PlanRules>` und `// </PlanRules>`. `08a_PreApproval` bettet genau diesen Block beim Build ein (`Sync-SummitUi.ps1`); eine neue Regel hier gilt dort nach dem nächsten Build mit.
