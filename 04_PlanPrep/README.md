# 04_PlanPrep – Stufe 4: Vorbereiten

**Was die Demo zeigt:** Das Skript legt ein Plan-Gerüst an – eigener Kurs, neuer Plan, Verschreibung, Isozentrum in der Target-Mitte, Felder – und übernimmt Gerät, Energie und Dosisleistung vom geöffneten Referenzplan.

| | |
|---|---|
| Zugriff | **schreibend** (`[assembly: ESAPIScript(IsWriteable = true)]`, `BeginModifications`) |
| Datei | `PlanPrep.cs` (Single-file, C# 5, UI-Kit eingebettet) |
| Kontext | geöffneter externer Photonenplan als Referenz (wird nur gelesen) |

Bewusst **nicht** enthalten: Optimierungsziele, Optimierung, Dosisberechnung – das ist Stufe 6 (`06_AutoPlan`).

## Sicherheit im Demo

- Der Referenzplan wird nur gelesen. Alles Neue liegt im Kurs `zSummit` als Plan `zPrep_n`.
- Vor dem Anlegen läuft eine Vorab-Prüfung; bei Rot bleibt die Schaltfläche gesperrt.
- Gespeichert wird erst, wenn der Mensch es nach dem Schließen bestätigt.

## Drei Beobachtungspunkte

1. **Nichts Hausspezifisches im Code:** `ExternalBeamMachineParameters` entsteht aus dem Referenzfeld (Gerät, Energie, Fluenzmodus, Dosisleistung).
2. **Schrittliste macht den Ablauf sichtbar:** Kurs → Plan → Verschreibung → Isozentrum → Felder → zurücklesen. Bricht ein Schritt ab, steht dort der Grund.
3. **Zurücklesen statt glauben:** Die Ergebnistabelle stammt aus `plan.Beams` nach dem Anlegen, nicht aus den Eingaben.

## Kerncode

```csharp
patient.BeginModifications();
Course course = patient.Courses.FirstOrDefault(c => c.Id == CourseId);
if (course == null) { course = patient.AddCourse(); course.Id = CourseId; }

ExternalPlanSetup plan = course.AddExternalPlanSetup(reference.StructureSet);
plan.Id = FreePlanId(course);
plan.SetPrescription(reference.NumberOfFractions.Value, reference.DosePerFraction, 1.0);
VVector isocenter = target.CenterPoint;   // DICOM-Koordinaten in mm

// Gerät, Energie und Dosisleistung vom Referenzfeld – "6X-FFF" -> Energie "6X", Fluenzmodus "FFF"
string[] parts = reference.EnergyModeDisplayName.Split('-');
var machine = new ExternalBeamMachineParameters(reference.TreatmentUnit.Id, parts[0], reference.DoseRate, "STATIC",
    parts.Length > 1 ? parts[1] : null);

Beam beam = plan.AddStaticBeam(machine, new VRect<double>(-50, -50, 50, 50), 0.0, gantry, 0.0, isocenter);
beam.FitCollimatorToStructure(new FitToStructureMargins(JawMarginMm), target, true, true, false);
```

## Was ein anonymisierter Demo-Fall mitbringen muss

- Ein **externer Photonenplan** als Referenz mit mindestens einem Behandlungsfeld auf einem Gerät, das im Demo-System konfiguriert ist (sonst scheitert Schritt 5 „Felder anlegen“ mit der Meldung von Eclipse).
- Im Referenzplan eine **Verschreibung** (Fraktionen × Einzeldosis); ohne sie bleibt die Schaltfläche gesperrt.
- Struktursatz mit Körperkontur und konturiertem Zielvolumen. Target ideal im Plan gesetzt, sonst nimmt das Skript das wahrscheinlichste PTV (Hilfsstrukturen wie Ring/Total ausgeschlossen, höhere Dosis im Namen zuerst) und markiert das gelb.
- Schreibrecht für den Fall; Dosis ist nicht nötig.

## Bekannte Grenzen

- Halcyon/Ethos und andere Geräte mit festen Blenden oder besonderem Feldaufbau sind nicht berücksichtigt.
- Die Bögen bekommen quadratische Blenden aus der Target-Ausdehnung, keine MLC-Form.
- Scheitert ein Schritt, bleiben die bis dahin angelegten Objekte im Speicher – deshalb dann ohne Speichern schließen.
