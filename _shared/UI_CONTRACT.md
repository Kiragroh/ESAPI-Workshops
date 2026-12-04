# UI-Vertrag der Summit-Demos

Gilt für alle Skripte unter `ScriptingSummit\` (auch `06_AutoPlan`, `07_BeyondEclipse`). Quelle: `_shared\SummitUi.cs`, Kit-Version 1.0.
Vorbild für Aufbau und Bedienlogik waren öffentlich gezeigte ESAPI-Oberflächen (Karten mit Kopfband, Schrittliste, Ampeltabellen); Code, Farben und Texte sind eigene.

## Fensteraufbau (immer gleich)

```text
┌──────────────────────────── blaue Fläche ────────────────────────────┐
│                  TITEL IN VERSALIEN (22, fett, weiß)                 │
│         Kontextzeile (12, weiß): Plan / Struktursatz, ohne Namen     │
│                        ── violetter Akzent ──                        │
│  ┌ Kartenkopf (dunkel, 13 halbfett, weiß) ─────────────────────────┐ │
│  │ Karteninhalt auf heller Fläche: Felder, Tabelle, Schrittliste   │ │
│  └─────────────────────────────────────────────────────────────────┘ │
│  … weitere Karten, gemeinsam scrollbar …                             │
│  Statuszeile (12, weiß)                    [Nebenaktion] [Hauptaktion]│
└──────────────────────────────────────────────────────────────────────┘
```

Reihenfolge der Karten: **Eingabe → Vorschau/Schritte → Ergebnis**. Genau eine violette Hauptaktion; „Schließen“ steht immer ganz rechts außen bzw. als einzige Aktion bei reinen Anzeigen.

## Farben und Schrift

| Rolle | Wert | Verwendung |
|---|---|---|
| `Ui.Blue` | `#008AC9` | Fensterfläche, Ampel „Info/läuft“ |
| `Ui.Violet` | `#7B4C9D` | Akzentstrich, Hauptaktion, Fortschrittsbalken |
| `Ui.Ink` | `#243357` | Kartenkopf, Text |
| `Ui.Muted` | `#607181` | Nebentext, offene Schritte |
| `Ui.Panel` / `Ui.Line` | `#EEF3F7` / `#DBE3E9` | Kartenfläche / Linien |
| `Ui.Ok` / `Ui.Warn` / `Ui.Fail` | `#2E9E5B` / `#E6A100` / `#D0393E` | Ampel |

Schrift Segoe UI. Größen: Titel 22, Auswahltitel 14, Text und Kartenkopf 13, Tabelle 12,5, Hinweise und Status 12.

**3D-Ansicht (bisher nur 03b, `SpotScene` in der Demo-Datei, nicht im Kit):** dunkle Bühne `#162032`. Das Target ist hellblau `#A0C8F5` mit 16 % Deckkraft (nur Vorderseiten), Löcher sind kräftig grün `#00C846`, Hotspots kräftig magenta `#E600C8`, beide undurchsichtig mit leichtem Eigenleuchten. Unter der Ansicht stehen eine Legende mit Farbe, Name und Volumen sowie der Knopf „Ansicht zurücksetzen“. Die Kamera blickt von vorn, oben ist kranial. Ziehen mit der linken Maustaste dreht, das Mausrad zoomt. Hotspots sind bewusst magenta wie in der Schichtansicht von 06. Löcher sind dort hellblau, hier grün, weil Hellblau im durchsichtigen Target untergeht.

## Bausteine

| Baustein | Aufruf | Zweck |
|---|---|---|
| Fenster | `new SummitWindow(titel, kontext, breite, hoehe)` | Rahmen; `AddCard`, `AddButton`, `SetStatus`, `Pump` |
| Karte | `window.AddCard("Kopf", inhalt)` | ein Thema je Karte |
| Werteliste | `Ui.KeyValues(paare)` | Bezeichnung – Wert |
| Tabelle | `Ui.Table(koepfe, zeilen, ampeln)` | Liste mit Ampelpunkt je Zeile (`ampeln` darf `null` sein) |
| Hinweis | `Ui.Notice(Light.Warn, text)` | eine Aussage, farbiger Balken links |
| Schrittliste | `new StepList("…", "…")`, `Set(i, Light.Info/Ok/Fail, detail)` | ○ offen · ► läuft · ✓ fertig · ✗ Fehler |
| Auswahlkarte | `Ui.Box(Ui.Option(gruppe, titel, erklaerung, gewaehlt))` | Entscheidung zwischen Wegen |
| Formular | `Ui.Field(label, Ui.Combo/Input/Check)` | Eingaben; Zahlen mit `Ui.Number(box, ersatz)` lesen |
| Fortschritt | `Ui.Progress()` | Balken 0–100 |
| Befund ohne Fenster | `new Report("01_HelloPlan")`, `Add`, `Save` | kopfloser Selbsttest |

## Ampel (`Light`)

`Ok` erfüllt · `Warn` prüfen · `Fail` nicht erfüllt/Fehler · `Info` neutral bzw. läuft gerade · `None` offen. Farbe nie allein: jede Ampelzeile hat einen Text.

## Regeln

1. Kontextzeile und Befunde ohne Patientennamen, -nummer, Geburtsdatum.
2. Schreibende Skripte zeigen **vor** der Änderung eine Vorschau (geplante Namen, Ziel) und danach, was tatsächlich angelegt wurde. Speichern entscheidet der Mensch.
3. ESAPI bleibt auf dem Fenster-Thread; bei längeren Abläufen zwischen den Schritten `window.SetStatus(...)` bzw. `window.Pump()` aufrufen statt Hintergrund-Threads.
4. Texte deutsch, Fachbegriffe wie im TPS (Plan, Course, Structure Set, MU).
5. Kit-Typen sind `internal`; öffentlich sind nur die Einstiegsklassen `VMS.TPS.Script` (Fenster) und `VMS.TPS.SelfTest` (ohne Fenster).
6. Ein WPF-Element hat genau ein Eltern-Element. Wird ein Inhalt neu gebaut (z. B. `holder.Child = Ui.Stack(…, knopf)`) und ein Element dabei wiederverwendet, lösen `Ui.Stack`, `Ui.Field` und `Ui.Card` es seit 19.11.2026 selbst aus dem alten Eltern-Element (`Ui.Detach`). Vorher warf WPF „already the logical child of another element“ (Absturz 04b nach „Auswerteplan anlegen“). Wer eigene Panels füllt, ruft `Ui.Detach` selbst oder baut neue Elemente.
7. `Ui.Table`: Die vorderen Spalten sind „Auto“ breit, aber höchstens `Ui.TableCellMaxWidth` (360 px), dann bricht der Text um. Sonst kann ein sehr langer Wert die letzte Spalte auf fast null drücken (08a, 19.11.2026: Fenster 6611 px hoch).
8. `Report.Fail` schreibt zusätzlich `exception_at`: Klassen- und Methodennamen der obersten vier Aufruf-Ebenen, keine Werte.

## Benutzung in 20 Zeilen

```csharp
using System.Collections.Generic;
using Summit;
using VMS.TPS.Common.Model.API;

namespace VMS.TPS
{
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            var window = new SummitWindow("Hello Plan", "Plan " + context.PlanSetup.Id, 640, 420);
            window.AddCard("Plan", Ui.KeyValues(new[]
            {
                new KeyValuePair<string, string>("Fraktionen", context.PlanSetup.NumberOfFractions.ToString()),
                new KeyValuePair<string, string>("Felder", "siehe Tabelle")
            }));
            window.AddCard("Hinweis", Ui.Notice(Light.Info, "Nur gelesen, nichts geändert."));
            window.AddButton("Schließen", true, window.Close);
            window.ShowDialog();
        }
    }
}
// <SummitUi-Embed>  … wird von _shared\Sync-SummitUi.ps1 gefüllt …
// </SummitUi-Embed>
```

## Einbinden

- **Single-file-Skript:** am Dateiende die beiden Markerzeilen `// <SummitUi-Embed>` und `// </SummitUi-Embed>` setzen, dann `powershell -File _shared\Sync-SummitUi.ps1` ausführen. Das Skript kopiert den Kit-Block hinein und speichert als UTF-8 mit BOM (nötig für Umlaute im Single-file-Compiler). Den eingebetteten Block nie von Hand ändern.
- **Binary-Projekt:** `_shared\SummitUi.cs` als verlinkte Datei aufnehmen; Referenzen `PresentationFramework`, `PresentationCore`, `WindowsBase`, `System.Xaml`.
- **Sprachstand C# 5** in Single-file-Skripten (kein `$"…"`, `?.`, `nameof`, `=>`-Member), sonst kompiliert der eingebaute Compiler nicht.
