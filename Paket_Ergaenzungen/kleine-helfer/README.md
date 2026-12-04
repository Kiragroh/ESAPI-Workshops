# Kleine Helfer: Tisch, Marker-Kreuz, HU-Struktur

Drei kurze, ausführlich kommentierte Single-file-Skripte für Eclipse. Sie stammen aus Werkzeugen, die in Leipzig seit Jahren laufen: Tisch und Marker aus dem *DosimetryHelper*, die HU-Struktur aus *AcurosStructure*. Für den Workshop wurden sie neu geschrieben, damit man sie in wenigen Minuten lesen kann.

| Datei | Was sie anlegt | Wichtigste ESAPI-Aufrufe |
|---|---|---|
| [TischEinfuegen.cs](TischEinfuegen.cs) | Tischmodell als Tischstrukturen (Typ SUPPORT). Danach misst das Skript, wie weit die Unterkante des Modells von der Unterkante des Tisches im CT entfernt ist. Wenn Sie einen Sollabstand eintragen, verschiebt es den Tisch auf diesen Abstand. | `CanAddCouchStructures`, `AddCouchStructures`, `GetVoxels`, `VoxelToDisplayValue`, `GetContoursOnImagePlane`, `AddContourOnImagePlane` |
| [MarkerKreuz.cs](MarkerKreuz.cs) | `zMarker3D`: die vier Hautstellen, an denen das Laserkreuz durch einen Marker auf die Haut trifft (links, rechts, vorn, hinten) | `AddContourOnImagePlane`, `Margin`, `Or`, `And`, `Sub`, `GetNumberOfSeparateParts` |
| [AcurosHuStruktur.cs](AcurosHuStruktur.cs) | `zAcuros`: alle Voxel im Körper ab einer HU-Schwelle (Voreinstellung 1600 HU), z. B. Metall für die Materialzuweisung in Acuros | `GetDefaultSearchBodyParameters`, `CreateAndSearchBody`, `SetAssignedHU`, `RemoveStructure` |

## Gemeinsamer Aufbau

Alle drei Skripte laufen gleich ab, damit man sie nebeneinander lesen kann.

1. **Einstellungen** stehen oben in der Klasse `Settings`, darunter Tischmodell, Marker-ID, Schwelle und Strukturnamen.
2. **Vorschau, nur lesend.** Das Skript zeigt, was es gefunden hat und was es tun würde. Bei einem Hindernis hört es hier auf.
3. **Rückfrage.** Erst nach *Ja* folgen `BeginModifications` und die Änderung.
4. **Ergebnis.** Das Skript nennt, was angelegt wurde, und prüft es: Das Marker-Kreuz sollte aus vier Teilen bestehen, die HU-Struktur muss Voxel enthalten, beim Tisch wird der Abstand gemessen.
5. **Gespeichert wird nur durch Sie.** Kein Skript ruft `SaveModifications` auf.

Neue Strukturen tragen das Präfix `z`. Nur die Tischstrukturen behalten die Namen, die Eclipse ihnen gibt. Verschiebt das Skript den Tisch, heißen die Kopien `…M`, zum Beispiel `CouchSurfaceM`.

Jede Datei hat außerdem eine Klasse `SelfTest`. Sie führt nur die Vorschau aus, ohne Fenster und ohne zu schreiben, und speichert den Befund als kleine Textdatei. Damit lassen sich die Skripte automatisch prüfen, zum Beispiel über den ESAPI-Runner-Hub.

## Starten

1. Patienten mit Struktursatz in Eclipse öffnen. Für das Marker-Kreuz braucht der Struktursatz einen Marker, also einen Punkt vom Typ MARKER oder ISOCENTER.
2. Unter *Tools > Scripts* die `.cs`-Datei wählen.
3. Die Vorschau lesen, mit *Ja* bestätigen und das Ergebnis im Bild prüfen.

Die Skripte schreiben. Dafür braucht Eclipse die im Haus übliche Freigabe für schreibende Skripte. Sie steht im Kopf jeder Datei als `[assembly: ESAPIScript(IsWriteable = true)]`.

## Was man wissen sollte

- **Tisch:** Welche Tischmodelle es gibt, hängt von Ihrer Eclipse-Konfiguration ab. Die Namen in der Datei sind Beispiele aus Leipzig. Ist das Bild zu klein für den Tisch, vergrößert Eclipse das Bild und das Skript meldet das. Den Sollabstand `ExpectedGapMm` misst man einmal an einem Fall, bei dem der Tisch gut sitzt. Er hängt vom CT-Tisch und vom Tischmodell ab. Mit der Voreinstellung 0 wird nur gemessen.
- **Marker-Kreuz:** Das Skript rechnet nur mit nicht gedrehten Bildern. Liegen die Flecken nicht bei vier Teilen, warnt es. Häufige Ursachen sind ein Marker außerhalb des Körpers oder eine offene Körperkontur.
- **HU-Struktur:** ESAPI hat keine eigene Schwellwert-Funktion. Das Skript nutzt deshalb die Körpersuche mit hoher Schwelle. Dafür entfernt es die Körperkontur kurz und stellt sie danach mit gleicher Kontur, ID und HU-Zuweisung wieder her. Technisch ist das eine neue Struktur. Prüfen Sie die Körperkontur vor dem Speichern, vor allem ihre Farbe und die Verknüpfungen im Plan. Welche Schwelle und welches Material für Acuros passen, entscheidet Ihre Physik.

## Stand

Stand 4. Dezember 2026:

- Mit C# 5 gegen ESAPI 18.0 kompiliert, ohne Fehler und Warnungen.
- Die lesende Vorschau (`SelfTest`) lief über den ESAPI-Runner-Hub unter Eclipse 18 am Varian-Testpatienten. Geprüft wurden ein Kopf-Hals-Fall und ein Prostatafall. Alle Läufe endeten mit Exit 0.

| Skript | Ergebnis der Vorschau |
|---|---|
| TischEinfuegen | Beide Fälle haben schon einen Halcyon-Tisch. Die Vorschau erkennt ihn und hält an. Die Meldung von Eclipse wird angezeigt. |
| AcurosHuStruktur | Kopf-Hals: höchster Wert 8172 HU, 1737 Voxel ab 1600 HU (etwa 7,0 cm³). Prostata: 54 Voxel (etwa 0,19 cm³). Die Vorschau dauert unter 1 s. |
| MarkerKreuz | Keiner der beiden Fälle hat einen Marker. Die Vorschau meldet das richtig. Der Weg mit Marker ist nicht nativ geprüft. |

**Nicht geprüft:** das Schreiben selbst, also Tisch einfügen und verschieben, Kreuz anlegen sowie Körpersuche und Wiederherstellen. Dafür braucht es einen Menschen am Bildschirm.

Demo-Code, keine klinische Freigabe.
