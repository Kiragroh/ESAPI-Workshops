# 03_StructureBuilder – Stufe 3: Konturieren

**Was die Demo zeigt:** Aus einem gewählten Zielvolumen entstehen per Skript Hilfs- und Optimierungsstrukturen (Ring, Target unter der Haut, Normalgewebe, Organ minus Target) – erst als Vorschau, dann wirklich.

| | |
|---|---|
| Zugriff | **schreibend** (`[assembly: ESAPIScript(IsWriteable = true)]`, `BeginModifications`) |
| Datei | `StructureBuilder.cs` (Single-file, C# 5, UI-Kit eingebettet) |
| Kontext | geöffneter Struktursatz oder Plan |

## Sicherheit im Demo

- Es entstehen nur **neue** Strukturen mit Präfix `z`; vorhandene werden nie geändert, vorhandene Namen werden übersprungen.
- Standard: Arbeit in einer **Kopie des Struktursatzes** (`StructureSet.Copy()`), das Original bleibt unberührt.
- Gespeichert wird erst, wenn der Mensch es nach dem Schließen bestätigt.

## Drei Beobachtungspunkte

1. **Vorschau liest nur, Anlegen schreibt** – dieselbe Liste erscheint zweimal: „das würde entstehen“ und „das ist entstanden“ (mit Volumen).
2. **Geometrie in einer Zeile:** `Margin`, `Sub` (ohne), `And` (Schnitt) auf `SegmentVolume`.
3. **Typische Fallen sind als Status sichtbar:** Name schon vergeben, fehlende Körperkontur. **Gemischte Auflösung** (hoch/normal) wird nicht übersprungen, sondern blau als „Auflösung wird angeglichen" markiert und beim Anlegen gelöst (siehe unten). (Zu lange Namen kürzt das Skript automatisch auf 16 Zeichen und zählt bei Dopplung durch – das ist keine Fehlermeldung.)

## Kerncode

```csharp
patient.BeginModifications();   // ab hier darf das Skript ändern; gespeichert wird später durch den Menschen
StructureSet work = options.WorkInCopy ? source.Copy() : source;

// Gleiche Auflösung nötig: ist eine Eingabe hochauflösend, rechnen wir alles hochauflösend.
bool high = target.IsHighResolution || other.IsHighResolution;
Structure created = work.AddStructure("CONTROL", item.Id);
if (high && created.CanConvertToHighResolution()) created.ConvertToHighResolution();
created.SegmentVolume = Compute(item, work, target, body, options, s => Segment(work, s, high, temps));

// Compute: vier Rezepte; seg(...) liefert jedes Segment in der passenden Auflösung
SegmentVolume t = seg(target);
case Recipe.Ring:             return t.Margin(outer).Sub(t.Margin(options.RingGapMm)).And(seg(body));
case Recipe.TargetInsideBody: return t.And(seg(body).Margin(-options.CropMm));
case Recipe.NormalTissue:     return seg(body).Sub(t.Margin(outer));
default:                      return seg(organ).Sub(t.Margin(options.CropMm));
```

(Im Skript selbst steht `delegate(Structure s) { … }` statt `s => …`, weil Single-file-Skripte nur C# 5 können.)

## Praxisfalle: gemischte Auflösung – zwei Lösungswege

Boolesche Operationen (`Margin`, `Sub`, `And`) gehen nur zwischen Segmenten **gleicher Auflösung**. Ein hochauflösendes PTV und ein normal aufgelöstes Organ lassen sich nicht direkt verrechnen.

**Weg A – Hilfskopie hochrechnen** (so macht es diese Demo, ebenso `06_AutoPlan`): Von der normal aufgelösten Struktur entsteht eine neue Hilfskopie `zTmp…`, die per `ConvertToHighResolution()` umgewandelt wird. Damit wird gerechnet, danach wird die Kopie wieder entfernt. Die Originalstruktur bleibt unverändert.

```csharp
Structure temp = work.AddStructure("CONTROL", "zTmp0");
temp.SegmentVolume = organ.SegmentVolume;
temp.ConvertToHighResolution();          // nur die Kopie, nie das Original
// … mit temp.SegmentVolume rechnen, danach work.RemoveStructure(temp)
```

Vorteil: eine Zeile, schnell. Nachteil: Das grobe Voxelmuster wird nur hochgerechnet; Kanten können treppig wirken.

**Weg B – Konturpunkte neu zeichnen:** Eine leere Struktur wird hochauflösend gemacht und Schicht für Schicht mit den Polygonpunkten der Quelle gefüllt.

```csharp
Structure temp = work.AddStructure("CONTROL", "zTmp0");
temp.ConvertToHighResolution();          // leere Struktur hochauflösend machen
for (int z = 0; z < work.Image.ZSize; z++)
    foreach (VVector[] contour in organ.GetContoursOnImagePlane(z))
        temp.AddContourOnImagePlane(contour, z);
```

Vorteil: Die Kanten folgen den ursprünglichen Konturpunkten, nicht dem groben Raster. Nachteil: mehr Code, eine Schleife über alle Schichten (langsamer), und bei Strukturen mit **Löchern** (z. B. Ringen) müssen innere Konturen gesondert behandelt werden. Weg B ist in dieser Demo **nicht** eingebaut; vor dem Einsatz am eigenen System prüfen.

## Was ein anonymisierter Demo-Fall mitbringen muss

- Bild mit Struktursatz, der **nicht gesperrt** ist, sowie Schreibrecht für den Fall.
- Körperkontur (Typ `EXTERNAL` oder Name `BODY`/`External`/…).
- Mindestens ein konturiertes Zielvolumen: Typ `PTV`/`CTV`/`GTV` oder ein Name, der so beginnt. Welches verwendet wird, wählt man im Fenster.
- Zwei bis drei Organe (Typ `ORGAN`; ohne gepflegten Typ bietet das Skript alle übrigen Strukturen an).
- Ein Plan ist nicht nötig.
- Schön für den Vortrag: Zielvolumen und ein Organ in **unterschiedlicher** Auflösung – dann sieht man die Falle „gemischte Auflösung“ live.
