# 01_HelloPlan – Stufe 1: Lesen

**Was die Demo zeigt:** Das kleinste sinnvolle ESAPI-Skript liest den geöffneten Plan (Verschreibung, Felder, MU, Dosis) und zeigt ihn in einem Fenster.

| | |
|---|---|
| Zugriff | nur lesend |
| Datei | `HelloPlan.cs` (Single-file, C# 5, UI-Kit eingebettet) |
| Kontext | geöffneter Plan |

## Drei Beobachtungspunkte

1. **`ScriptContext` ist der Einstieg** – und vieles darin kann `null` sein (kein Plan geöffnet → freundliche Meldung statt Absturz).
2. **`DoseValue` trägt Wert und Einheit.** Die Dosis erscheint je nach System in Gy, cGy oder %, deshalb wird die Einheit immer mit ausgegeben.
3. **Drei Teile, die in jeder Stufe wiederkehren:** lesen (`HelloPlan.Read`) → Daten (`PlanFacts`) → anzeigen (`HelloPlanView.Build`).

## Kerncode

```csharp
public void Execute(ScriptContext context)
{
    if (context.PlanSetup == null)
    {
        System.Windows.MessageBox.Show("Bitte zuerst einen Plan öffnen.", "Hello Plan");
        return;
    }
    PlanFacts facts = HelloPlan.Read(context.PlanSetup);   // 1. lesen  (ESAPI)
    HelloPlanView.Build(facts).ShowDialog();               // 2. zeigen (WPF)
}

foreach (Beam beam in plan.Beams)
{
    ControlPoint first = beam.ControlPoints.First();
    double mu = beam.IsSetupField || double.IsNaN(beam.Meterset.Value) ? 0.0 : beam.Meterset.Value;
    facts.TotalMu += mu;
    // Feld, Technik, Gerät, Energie, Gantry, Kollimator, Tisch, MU -> eine Tabellenzeile
}
```

## Was ein anonymisierter Demo-Fall mitbringen muss

- Ein Plan mit mindestens einem Behandlungsfeld. Schöner mit Setup-Feld und berechneter Dosis, beides ist aber nicht nötig – fehlende Dosis und fehlende Verschreibung zeigt das Fenster als solche an.
- Keine bestimmten Namen: Plan-, Feld- und Strukturnamen werden nur angezeigt.
