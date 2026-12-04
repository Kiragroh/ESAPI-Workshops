# AutoPlan – vom Struktursatz zum bewerteten VMAT-Plan

Demo aus dem Eclipse Scripting API Workshop (1.–2.12.2026). Lizenzhinweis in der README im Paketstamm. Demo-Code, **keine klinische Freigabe**: Das Skript ist nicht klinisch erprobt, alle Grenzwerte und Ziele in den Protokollen sind Beispielwerte.

## Zweck

Ein Single-file-Plug-in für Eclipse (ESAPI 18, C# 5) zeigt, wie sich ein Plan aus einem vorhandenen Struktursatz automatisch aufbauen und bewerten lässt:

- Fallwissen steht nicht im Code, sondern in einem **Protokoll** (JSON im Ordner `protocols`).
- Ein kleines **wissensbasiertes Modell ohne RapidPlan** (Ordner `kbp`) sagt DVHs der Risikoorgane vorher und kann daraus Optimierungsziele ableiten.
- Am Ende steht eine **Scorecard**: DVH-Kennzahlen gegen die Planziele des Protokolls, als Ampel.

## Dateien

| Datei | Inhalt |
|---|---|
| `AutoPlan.cs` | Das Plug-in. UI-Kit eingebettet, keine weiteren Abhängigkeiten außer ESAPI |
| `protocols\01_…json`, `protocols\02_…json` | Zwei Beispielprotokolle (Prostata-SIB auf Halcyon) |
| `kbp\model_prostata_sib_58_68.json` | Beispielmodell (siehe unten) |
| `kbp\model_…_loo.csv`, `…_loo.png` | Abweichungen des Beispielmodells im Leave-one-out-Test |
| `kbp\train_kbp.py` | Trainiert ein eigenes Modell aus selbst gesammelten Fällen |
| `_test\UiHarness.cs`, `_test\Test-Ui.ps1` | Oberflächentest ohne Eclipse mit erfundenen Zahlen; erzeugt nur eine DLL und PNGs |
| `_test\screenshots\*.png` | Bilder dieses Oberflächentests (erfundene Werte) |

`protocols` und `kbp` müssen neben `AutoPlan.cs` liegen.

## Erste Schritte

1. In beiden Protokollen unter `"machine"` **die eigene Maschinen-ID statt `MEIN_HALCYON` eintragen**, ebenso Energie, MLC und die Namen der Rechenmodelle (`"models"`), wie sie in der eigenen Eclipse-Konfiguration heißen.
2. Unter `"roles"` die Strukturnamen des eigenen Hauses ergänzen. Erkannt wird ohne Groß-/Kleinschreibung und ohne Sonderzeichen; `*` ist als Platzhalter erlaubt.
3. Zuerst an einem Testpatienten ausprobieren.

## Ablauf im Fenster

Das Skript wählt selbst das Protokoll, dessen Rollen im Struktursatz am vollständigsten zugeordnet werden. Dann, einzeln oder mit „Alle Schritte“:

1. **Eingangsprüfung** – Rollen zuordnen; fehlen Pflichtrollen, bricht es mit einer klaren Meldung ab. Optional KBP-Vorhersage.
2. **Hilfsstrukturen** – in einer *Kopie* des Struktursatzes aus den Regeln unter `"helpers"` ableiten.
3. **Plan und Felder** – neuer Kurs und neuer Plan, Verschreibung, Rechenmodelle, Bögen.
4. **Optimierungsziele** – aus `"objectives"`, auf dem wissensbasierten Weg zusätzlich aus der Vorhersage.
5. **Optimieren und Dosis rechnen**, danach normieren.
6. **Auswertung** gegen `"goals"`.

Danach beliebig oft: **Planziele nachschärfen** (verfehlte Ziele verschärfen und weiterrechnen), **Dosislöcher und Hotspots** (als `zCold…`/`zHot…` anlegen, mit Zielen belegen, weiterrechnen, danach wieder löschen) und **Neuer Plan**. Das Fenster „Optimierung …“ stellt Startart, Folgeläufe, NTO, Rechenraster und Modelloptionen ein.

## Protokollformat (Kurzfassung)

| Schlüssel | Bedeutung |
|---|---|
| `name`, `hinweis` | Anzeige |
| `prescription` | `fractions`, `dosePerFractionGy` |
| `roles` | Rolle → Liste möglicher Strukturnamen; `optional` listet Rollen, die fehlen dürfen |
| `helpers` | `id` (mit `z` beginnen), `from`, optional `marginMm`, `minus` + `minusMarginMm`, `within` |
| `machine`, `models`, `isocenter`, `arcs` | Gerät, Rechenmodelle und Rechenraster, Isozentrum (Rolle), Bögen mit Start, Stopp, Richtung, Kollimator |
| `objectives` | `role`, `type` (`lower`, `upper`, `mean`), `doseGy`, `volume` in %, `priority` |
| `nto`, `optimizer` | Normalgewebsziel und Vorgaben für das Fenster „Optimierung …“ |
| `normalization` | Rolle, Volumen in %, Dosis |
| `goals` | `role`, `metric` (z. B. `D98%`, `V40Gy`), `min` oder `max`, `warn` |
| `refine` | Faktor und Prioritätsschritt fürs Nachschärfen |
| `spots` | Regeln für Löcher und Hotspots je Dosislevel; `coldEdgeMm` (Standard 2): Löcher erst ab diesem Abstand innerhalb des Regionsrands |
| `kbp` | Modelldatei, Zielvolumina, betroffene Rollen, `doseFactor`, Dosisgrenzen; `"training": false` = Modell nur nutzen, keine Trainingsfälle liefern |

## Schreibregeln

AutoPlan ist eine **schreibende Demo**. Es legt ausschließlich Neues an: den Kurs `zSummit_AP`, eine Struktursatz-Kopie und darin Hilfsstrukturen mit Präfix `z`, sowie neue Pläne `zAutoPlan1`, `zAutoPlan2` … Vorhandene Pläne, Strukturen und Kurse werden nicht verändert. Es gibt kein automatisches Speichern, keine Plangenehmigung und keinen Export: Ob gespeichert wird, entscheidet der Mensch, wenn Eclipse beim Schließen danach fragt.

## Das Beispielmodell

`model_prostata_sib_58_68.json` ist ein **Beispiel**, gelernt aus 22 früheren Prostata-SIB-Plänen (58/68 Gy) eines Hauses. Es enthält nur zusammengefasste Häufigkeiten (Dosis je Abstandsklasse zum PTV), keine Patientendaten. Es ist **nicht klinisch erprobt**. Auf anderen Fällen, anderen Konturierungsgewohnheiten oder anderen Dosiskonzepten kann es deutlich danebenliegen. Seine Vorhersagen sind nur ein Anhaltspunkt.

**Eigenes Modell:** Der Einstieg `KbpExtract` in `AutoPlan.cs` liest geeignete Pläne nur lesend aus und schreibt je Fall eine Textdatei `summit-kbp-*.txt` (standardmäßig unter `%LOCALAPPDATA%\ScriptingSummit\selftest`). Diese Dateien enthalten keine Patientenkennung, wohl aber Strukturnamen; vor dem Weitergeben ansehen. Mit

```
python train_kbp.py --cases <Ordner mit summit-kbp-*.txt> --out model_eigenes.json
```

entsteht daraus ein eigenes Modell samt Leave-one-out-Tabelle. Den Dateinamen trägt man im Protokoll unter `kbp.model` ein.

## Einstiege

| Klasse | Zweck |
|---|---|
| `VMS.TPS.Script` | Das Fenster; so startet Eclipse das Plug-in |
| `VMS.TPS.SelfTest` | Schritte 1–6 ohne Fenster, verwirft alles (für eigene Testumgebungen) |
| `VMS.TPS.SelfTestKbp` | wie `SelfTest`, auf dem wissensbasierten Weg |
| `VMS.TPS.KbpExtract` | nur lesend: Trainingsdaten für ein eigenes Modell sammeln |
