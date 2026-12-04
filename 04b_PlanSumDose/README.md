# 04b_PlanSumDose – Zwischenstufe 4b: Plansummen-Dosis als Auswerteplan

**Was die Demo zeigt:** Das Skript nimmt die Dosis einer Plansumme und legt sie als eigenen Auswerteplan ab: ein neuer Plan `zSum_…` im Kurs der Plansumme, technische Verschreibung „1 Fraktion = Summe der Komponenten-Verschreibungen“, Plan-Normierung 100 %. Die Dosis wird nicht berechnet, sondern Voxel für Voxel aus der Plansumme übertragen – über die **Lage im Raum**, nicht über Voxel-Indizes.

| | |
|---|---|
| Zugriff | **schreibend** (`[assembly: ESAPIScript(IsWriteable = true)]`, `BeginModifications` erst nach Auswahl und Bestätigung) |
| Dateien | `PlanSumDose.cs` (Single-file, C# 5, UI-Kit und DICOM-Aufträge aus 05b eingebettet) · `SetupPlanSum.cs` (Hilfsskript: legt die Übungs-Plansumme an, siehe unten) · `_test\Test-Offline.ps1` |
| Kontext | geöffneter Patient mit mindestens einer Plansumme (Plansumme und Komponenten werden nur gelesen) |

Einordnung: Stufe 4b von 7, zwischen „Vorbereiten“ (04) und „Auswerten“ (05). Passt zur Fallgeschichte „Geprüft wird der gespeicherte Zustand, nicht die Sitzung“.

## Was man lernt

1. **Plansummen lesen:** `PlanSum.PlanSetups`, `GetPlanWeight`, `GetPlanSumOperation`, Verschreibung je Komponente, `PlanSum.Dose`.
2. **Einen Plan mit fremder Dosis füllen:** `CopyEvaluationDose` legt ein Gitter in Größe und Auflösung der Plansumme an, `SetVoxels` belegt es Ebene für Ebene.
3. **Physikalische Koordinaten statt Indizes (die Lernstelle):** Eclipse übernimmt beim Kopieren Größe und Auflösung, speichert das Gitter aber **mittig zum CT** – mit anderem Ursprung. Wer die Voxel einfach kopiert, sieht in der Sitzung die richtige Maximaldosis; nach dem Speichern liegt die Dosis verschoben im Patienten. Das Skript sagt den Ursprung nach dem Speichern voraus und interpoliert jedes Ziel-Voxel trilinear an seiner Lage im Raum aus der Plansumme (`PlanSumDose.Resample`).
4. **Prüfen, was gespeichert ist:** In der Sitzung ist nur `DoseMax3D` aussagekräftig – der Wert hängt nicht vom Ort ab. Die PTV-Kennzahlen (Mittel, Maximum, D95) vergleicht der Selbsttest erst **nach dem Speichern in frischer Sitzung**. Er zeigt außerdem, ob die Vorhersage des Ursprungs getroffen hat.

## Ablauf im Fenster

1. **Plansumme wählen** – Tabelle der Komponenten: Kurs, Plan, Fraktionen, Gy/Fraktion, Gesamt, Rechenzeichen und Gewicht, Dosis gültig.
2. **Vorschau** – neuer Plan, technische Verschreibung, Gitter, Ursprung der Plansumme, vorhergesagter Ursprung nach dem Speichern, Versatz.
3. **Vorab-Prüfung** – Dosis lesbar, Struktursatz mit Bild, alle Komponenten verschrieben, Gewichte, Gerät für das Setup-Feld, alle PTV im gespeicherten Gitter enthalten, frühere Auswertepläne. Bei Rot bleibt „Auswerteplan anlegen“ gesperrt.
4. **Bestätigung** – Rückfrage mit Plansumme, neuem Plan und Verschreibung. Erst danach `BeginModifications`.
5. **Ablauf** – Schrittliste: Plan anlegen → Verschreibung → Gitter kopieren → Voxel neu belegen → Setup-Feld → `DoseMax3D` vergleichen. Scheitert ein Schritt, wird der halb fertige Plan wieder entfernt; dann ohne Speichern schließen.
6. **Gespeicherten Stand prüfen** – nach dem Speichern und erneutem Öffnen: PTV-Vergleich gegen die Plansumme. „Angelegte entfernen (n)“ räumt ungenehmigte `zSum_`-Pläne dieses Skripts wieder ab (zum Üben).
7. **Export (Trockenlauf)** – für den zuletzt **gespeicherten** `zSum_`-Plan die C-MOVE-Aufträge an den ARIA DICOM DB Daemon: Planungs-CT (Serie), RTSTRUCT, RTPLAN mit Setup-Feld, RTDOSE mit der Summendosis. Gelb, bis der PTV-Vergleich in dieser Sitzung ok war; dann grün. Die Checkbox „DICOM-Transfer ausführen“ ist ausgegraut: **Der Transfer ist nicht eingebaut**, das Muster mit C-MOVE zeigt Stufe 5b. AE-Titel kommen aus `dicom-export.ini` (wie 05b, Vorlage `05b_DicomExport\dicom-export.example.ini`), sonst stehen Platzhalter da. UIDs zeigt das Fenster nicht.

Warum erst nach dem Speichern: Der Daemon liefert nur, was in ARIA liegt; den Plan aus der laufenden Sitzung kennt er nicht. Und exportiert wird erst ein geprüfter Stand.

Speichern entscheidet der Mensch nach dem Schließen; Eclipse fragt dann.

## Kerncode

```csharp
plan.SetPrescription(1, new DoseValue(totalGy, DoseValue.DoseUnit.Gy), 1.0);   // technische Verschreibung
plan.PlanNormalizationValue = 100.0;
plan.DoseValuePresentation = DoseValuePresentation.Absolute;   // damit DoseValueToVoxel Gy annimmt

EvaluationDose target = plan.CopyEvaluationDose(sum.Dose);     // Größe und Auflösung der Plansumme
VVector savedOrigin = SavedOrigin(set.Image, sum.Dose);        // CT-Mitte minus halbe Gitter-Ausdehnung

// Ziel-Voxel (i, j, k) liegt bei savedOrigin + i·XRes·XDirection + …
// derselbe Punkt hat im Plansummen-Gitter den Komma-Index (Punkt − sum.Dose.Origin)·Richtung / Auflösung
Resample(sum.Dose, target, savedOrigin, progress);             // trilinear, Ebene für Ebene SetVoxels

plan.DoseValuePresentation = DoseValuePresentation.Absolute;
bool same = Matches(Gy(sum.Dose.DoseMax3D), Gy(plan.Dose.DoseMax3D));   // max(0,15 Gy; 2 %)
```

## Was ein anonymisierter Demo-Fall mitbringen muss

- Eine **Plansumme** mit berechneter Dosis, deren Komponenten jeweils eine **Verschreibung** haben.
- Struktursatz mit Bild und mindestens einem **PTV** (DICOM-Typ PTV oder Name beginnt mit „PTV“), das vollständig im gespeicherten Gitter liegt.
- Mindestens ein Behandlungsfeld in einer Komponente auf einem Gerät, das im Demo-System konfiguriert ist (für das Setup-Feld).
- Schreibrecht für den Fall.

## Übungs-Plansumme anlegen (`SetupPlanSum.cs`)

Hat der Testpatient keine Plansumme, legt dieses kleine Hilfsskript **genau eine** an: ID `zSummitSum`, im Kurs des geöffneten Plans, jede Komponente mit „+“ und Gewicht 1. Sonst ändert es nichts. Es bricht ab, wenn die Pläne nicht im selben Kurs und auf demselben Planungs-CT liegen, eine Dosis ungültig ist oder es `zSummitSum` im Kurs schon gibt. Vor dem Anlegen fragt es nach, danach prüft es über die UID, ob die Summe genau die gewählten Pläne enthält. Gespeichert wird erst nach Bestätigung durch den Menschen.

**Gleiche Plan-ID zweimal im Kurs:** Das kommt vor, etwa nach einem Import. Eine Auswahl über die ID ist dann nicht eindeutig. Das Skript sucht zu jedem gewählten Plan alle Pläne mit derselben Kurs- und Plan-ID und unterscheidet sie über die Plan-UID. In diesem Fall müssen es genau zwei Pläne sein, mit verschiedener UID und verschiedenem Erstelldatum; sonst bricht es ab. In der Rückfrage stehen beide mit Erstelldatum.

Nebenbefund (19.11.2026, nativ): ESAPI liefert für denselben Kurs je Plan ein eigenes `Course`-Objekt. Ein Vergleich mit `==` oder `ReferenceEquals` sagt dann „verschiedene Kurse“. Das Skript vergleicht deshalb die Kurs-ID, sucht den Kurs beim Patienten (genau einer) und prüft dort die Plan-UIDs.

## Grenzen

- Die Verschreibung ist eine **technische Darstellung** (1 Fraktion, Summe der Komponenten-Verschreibungen). Sie gibt die klinische Fraktionierung nicht wieder; Gewichte und Abzüge der Plansumme wirken nur auf die Dosis.
- **Keine Dosisberechnung**, kein DICOM-Transfer (Export nur als Trockenlauf), keine Genehmigung. Der Auswerteplan ist zum Ansehen und Auswerten gedacht.
- Die Lage des gespeicherten Gitters ist eine **Beobachtung in Eclipse 18** (mittig zum CT), keine dokumentierte Zusage. Ob sie zutrifft, zeigt der Selbsttest nach dem Speichern; weicht der PTV-Vergleich ab, den Plan nicht verwenden und mit „Angelegte entfernen“ wieder abräumen.
- Toleranzen (max(0,15 Gy; 2 %)) und die Mindestgröße der PTV (10 Dosis-Voxel) sind Beispielwerte.
- Gitter mit unterschiedlicher Ausrichtung werden nicht umgerechnet; das Skript bricht dann ab.
