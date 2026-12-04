# 03b_HotColdSpots – Zwischenstufe: Löcher und Hotspots als Strukturen

**Was die Demo zeigt:** Aus der gerechneten Dosis werden kleine Dosislöcher im Target und Hotspots (im Target und daneben) mit wenigen Zeilen zu Strukturen. Optional bekommt jede ein Optimierungsziel, und man geht mit wenig Aufwand noch eine Runde in die Optimierung. Stufe 6 (AutoPlan) macht genau das automatisch in mehreren Runden.

| | |
|---|---|
| Zugriff | **schreibend** – nur neue Strukturen mit Präfix `z` im Struktursatz des Plans; Ziele nur mit Haken |
| Datei | `HotColdSpots.cs` (Single-file, C# 5, UI-Kit eingebettet) |
| Kontext | Plan mit gerechneter Dosis |
| Stufe | Vertiefung von Stufe 3, keine eigene Nummer; Statuszeile „Stufe 3b von 7“ |

## Die Idee in vier Zeilen

```csharp
Structure iso = set.AddStructure("CONTROL", "zIso0");
iso.ConvertDoseLevelToStructure(plan.Dose, Dose(plan, level * 0.985));   // alles ≥ 98,5 % des Levels
cold.SegmentVolume = target.SegmentVolume.Margin(-2).Sub(iso.SegmentVolume); // Loch = (Target − 2 mm) − Isodose
hot.SegmentVolume  = target.SegmentVolume.And(hotIso.SegmentVolume);      // Hotspot = Target ∩ Isodose
plan.OptimizationSetup.AddPointObjective(cold, OptimizationObjectiveOperator.Lower, Dose(plan, level), 100, 150);
```

Danach sind es dieselben Mengenoperationen wie in Stufe 3 – die Dosis ist nur eine weitere „Struktur“.

## Ablauf im Fenster

1. **Eingabe:** Target (PTV vor CTV vor GTV, ohne Hilfsstrukturen), Dosislevel (aus dem Namen, z. B. `PTV_68` → 68 Gy, sonst die Verschreibung), Schwellen in % des Levels, Mindestgröße, Haken „Optimierungsziele im geöffneten Plan ergänzen“ (standardmäßig aus, weil er den Plan ändert).
2. **Vorschau – aus dem DVH, schreibt nichts:** `GetVolumeAtDose` liefert die Volumina schon vorher. Loch = Targetvolumen − Volumen über der Schwelle, Hotspot = Volumen über der Schwelle, außerhalb = Body − Target.
3. **Anlegen:** `zCold_<Target>`, `zHot_<Target>`, `zHotOut_<Target>`. Die Isodosen-Hilfen `zIso…` und hochauflösenden Kopien `zTmp…` werden sofort wieder gelöscht. Kleinstteile unter der Mindestgröße werden nicht angelegt. Gemischte Auflösung wird wie in Stufe 3 angeglichen.
4. **3D-Ansicht (rechts neben der Eingabe, Fenster quer), nur Anzeige:** Das Target ist durchsichtig hellblau, Löcher kräftig grün, Hotspots kräftig magenta, dazu eine Legende mit Volumen. Ziehen mit der linken Maustaste dreht, das Mausrad zoomt, „Ansicht zurücksetzen“ stellt die Startansicht wieder her. Quelle ist `Structure.MeshGeometry`, als eingefrorene Kopie in einem WPF-`Viewport3D`, ohne Verfeinern. Weil die Vorschau nichts schreibt, zeigt sie nur das Target. Löcher und Hotspots haben erst nach „anlegen“ ein Netz.
5. **Weitere Schwellen ausprobieren:** Mit einem eigenen fiktiven Testfall beginnen, dessen bisherige Änderungen gespeichert sind. Für einen neuen Versuch den Schulungsfall ohne Speichern schließen und wieder öffnen. Bereits belegte Ausgabe-IDs meldet die Vorschau und überspringt sie beim Anlegen.
6. **Weiter in Eclipse:** Die neu angelegten Strukturen und gegebenenfalls ergänzten Ziele vor einer weiteren Optimierungsrunde prüfen.

**Randabstand (wie in Stufe 6):** Löcher werden erst 2 mm innerhalb des Target-Rands gesucht, denn direkt am Rand darf die Dosis abfallen. Der Abstand ist im Fenster einstellbar, 0 schaltet ihn aus. Hotspots betrifft er nicht. Die Vorschau kann den Rand nicht abziehen, ohne zu schreiben, denn das DVH gilt fürs ganze Target. Sie zeigt deshalb „höchstens ≈ … cm³“, der genaue Wert steht nach „anlegen“.

Beispielwerte: Loch unter 98,5 % ab 2 mm Randabstand, Hotspot im Target über 105 %, außerhalb über 102 %, Mindestgröße 0,1 cm³. Die Ziele: Loch Lower 100 % ≥ Level, Hotspot Upper 0 % ≤ Schwelle × 0,985, Priorität 150. **Beispielwerte, keine klinische Empfehlung.**

## Was der Demo-Fall mitbringen muss

Plan mit gerechneter Dosis, Körperkontur, ein Zielvolumen (Typ oder Name PTV/CTV/GTV), nicht gesperrter Struktursatz. Für die Ziele ein Plan mit Optimierungs-Setup (IMRT/VMAT).
