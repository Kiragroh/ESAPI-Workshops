# Bauen und Starten – für Einsteiger

Diese Seite erklärt von Grund auf, wie ESAPI-Code läuft und wie man die Summit-Demos startet. Du brauchst kein Vorwissen über Build-Systeme. Alles hier ist Demo-Material für den Eclipse Scripting API Workshop – keine klinische Freigabe.

## Die drei Formen, in denen ESAPI-Code läuft

ESAPI ist eine C#/.NET-Schnittstelle zu den Planungsdaten in Eclipse. Derselbe Code kann in drei Formen laufen. Du musst nur wissen, welche wann passt:

| Form | Was es ist | Wann nehme ich das |
|---|---|---|
| **1. Single-file-Plug-in** (`.cs`) | Eine einzige `.cs`-Datei, die Eclipse beim Start selbst kompiliert | Zum Zeigen, Lernen, schnell Ausprobieren. Alle fünf Summit-Demos sind so gebaut. |
| **2. Binary-Plug-in** (`.esapi.dll`) | Eine vorkompilierte DLL aus einem Projekt mit mehreren Dateien | Größere Werkzeuge, mehrere Quelldateien, eigene Abhängigkeiten, Schreib-Freigabe. |
| **3. Standalone-EXE** (`.exe`) | Ein eigenständiges Programm – ohne in Eclipse geöffneten Patienten, aber mit dessen ESAPI-Laufzeit (Eclipse-Installation) | Wenn kein Patient in Eclipse offen ist, viele Patienten nacheinander ausgewertet werden, oder das Programm außerhalb der Eclipse-Oberfläche läuft. |

Der Trick dieser Sammlung: Die Demos sind **Single-file** (Form 1) und tragen das gemeinsame UI-Kit als eingebetteten Textblock in sich. Dieselbe Datei kann aber auch als EXE (Form 3) gebaut werden – siehe `05_DataMiner`.

## Form 1 – Single-file-Plug-in direkt in Eclipse

So startest du jede der fünf Demos:

1. In Eclipse einen passenden Fall öffnen (welcher: steht in der README der Stufe, z. B. „Plan mit berechneter Dosis").
2. Menü **Tools → Scripts…**.
3. Die `.cs`-Datei der Stufe wählen (z. B. `01_HelloPlan\HelloPlan.cs`).
4. Eclipse kompiliert die Datei im Hintergrund und öffnet das Fenster.

Mehr ist nicht nötig – kein Projekt, kein Build-Schritt. Eclipse bringt den Compiler mit.

**Zwei Dinge, die bei Single-file oft schiefgehen:**

- **C#-5-Grenze.** Eclipse benutzen einen älteren Compiler. Moderne C#-Kürzel funktionieren hier **nicht**: kein `$"..."` (String-Interpolation), kein `?.`, kein `nameof`, keine `=>`-Member, kein `out var`. Schreib es ausführlich. Das merkt man sofort, weil die Kompilierung scheitert.
- **Umlaute.** Die Datei muss als UTF-8 **mit BOM** gespeichert sein, sonst werden ä/ö/ü zerstört. In dieser Sammlung erledigt das ein Hilfsskript (siehe unten) automatisch.

## Form 2 – Binary-Plug-in (`.esapi.dll`)

Ein größeres Werkzeug wird als Projekt gebaut (Visual Studio / MSBuild) und liegt als `.esapi.dll` vor. Eclipse lädt die DLL im Menü *Tools → Scripts* wie ein Skript. Schreibende DLLs tragen das Schreibkennzeichen `[assembly: ESAPIScript(IsWriteable = true)]` und brauchen die hausübliche Skript-Freigabe. Die Summit-Demos sind bewusst **keine** DLLs – sie bleiben als `.cs` lesbar.

## Form 3 – Standalone-EXE (am Beispiel `05_DataMiner`)

Eine EXE läuft ohne Eclipse. Sie öffnet die Patienten selbst (`Application.CreateApplication()`, `OpenPatientById`, `ClosePatient`) und braucht zur Laufzeit eine ESAPI-fähige Umgebung.

**Wichtig – immer über das Build-Skript bauen, nie ad hoc:**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File 05_DataMiner\build.ps1
```

Das Skript macht nacheinander, nachvollziehbar:

1. **Lokaler Build-Ordner.** Es baut nicht quer über das Netzlaufwerk, sondern in einem frischen Ordner auf der lokalen Platte (mit Zeitstempel) und legt dort ein Build-Log ab.
2. **Programmidentität.** Die EXE bekommt einen echten Namen und eine Version (Produktname, Firma, Versionsnummer aus `versionInfo.json`) – so wie jedes normale Programm. Das ist wichtig (siehe „Lektion" unten).
3. **Kompilieren.** x64, .NET Framework 4.8, mit den nötigen Referenzen (WPF für das Fenster, die beiden ESAPI-Assemblies).
4. **Release-Ordner.** Das Ergebnis wird in `05_DataMiner\App\` abgelegt; ein vorheriger Stand wandert vorher automatisch in `release-backups\`.
5. **Manifest.** Eine `build-manifest.json` hält fest: wann, womit, welche Referenzversionen, jede Datei mit Größe und SHA-256-Prüfsumme, und dass keine Zugangsdaten eingebacken sind. Die SHA-256 der EXE wird ausgegeben.

Die ESAPI-DLLs werden **nicht** mitkopiert – sie kommen zur Laufzeit aus der Eclipse-Installation.

## Typische Fehler (alle Formen)

- **Falsche Plattform.** ESAPI ist x64. Ein 32-bit-Build lädt die ESAPI-Assemblies nicht.
- **Falsches Framework.** .NET Framework 4.8. Nicht .NET 5/6/8.
- **C#-5-Grenze** bei Single-file (siehe oben).
- **Threading.** In Standalone-Programmen müssen **alle** ESAPI-Zugriffe auf **einem** STA-Thread laufen. Keine ESAPI-Objekte in `Task`, Hintergrund-Worker oder PLINQ.
- **Patient schließen.** In Standalone immer nur **einen** Patienten gleichzeitig offen halten und `ClosePatient()` im `finally` aufrufen. Nach dem Schließen kein ESAPI-Objekt mehr anfassen – darum geben die Auswertungen nur fertige Texte/Zahlen zurück.
- **Einheiten.** `DoseValue` trägt Wert *und* Einheit. Nie die nackte Zahl vergleichen; erst auf Gy/cGy festlegen.
- **Gemischte Auflösung.** Boolesche Strukturoperationen scheitern, wenn Ziel- und Quellstruktur unterschiedliche Auflösung haben – erst angleichen. Zwei Wege: (A) eine Hilfskopie der normal aufgelösten Struktur mit `ConvertToHighResolution()` hochrechnen – einfach, aber treppige Kanten möglich; (B) die Konturpunkte Schicht für Schicht in eine hochauflösende Struktur neu zeichnen (`GetContoursOnImagePlane` → `AddContourOnImagePlane`) – exaktere Kanten, mehr Code, Löcher beachten. In beiden Fällen nur eine neue Hilfsstruktur ändern, nie das Original. Beispiel und Code: `03_StructureBuilder\README.md`.

## Schreibzugriff und Freigabe

Nur ändern, wenn es wirklich sein muss. Ein schreibendes Skript trägt `[assembly: ESAPIScript(IsWriteable = true)]` und ruft `Patient.BeginModifications()`. In dieser Sammlung legen schreibende Demos **nur neue** Objekte mit Präfix `z` an, arbeiten standardmäßig in einer Kopie und zeigen vor der Änderung eine Vorschau. **Gespeichert wird nie automatisch** – das entscheidet der Mensch in Eclipse. Ein erfolgreicher Build ist keine klinische Freigabe; die ist ein eigener, dokumentierter Schritt.

## Lektion: wie man baut, ist nicht egal

Eine EXE, die schnell und formlos aus der Kommandozeile kompiliert wurde – ohne Programmnamen, ohne Version, ohne Manifest – wurde vom Endpoint-Schutz als allgemeine, unbekannte Datei eingestuft und gesperrt. **Derselbe Code**, über den nachvollziehbaren Build-Weg gebaut (mit echtem Produktnamen, Version und Manifest), wurde **nicht** beanstandet.

Die Lehre für Einsteiger:

- Programme von Anfang an über ein eingechecktes Build-Skript bauen, nicht per Einzeiler in die Shell.
- Dem Programm eine echte Identität geben (Name, Version). Das ist kein Trick, sondern normales Handwerk.
- Wird eine Datei trotzdem vom Schutzsystem gemeldet: **stoppen**, nicht starten, nicht umbenennen oder neu verpacken, und den nächsten Schritt mit der IT klären (Signatur oder Ausnahme). Nicht in einer Schleife immer wieder probieren.

## Das Hilfsskript (nur zur Orientierung)

- `_shared\Sync-SummitUi.ps1` kopiert das gemeinsame UI-Kit in jede Demo (zwischen die `<SummitUi-Embed>`-Marker) und speichert UTF-8 mit BOM. Den eingebetteten Block musst du nie von Hand anfassen.
- `_shared\Build-Summit.ps1` bettet das Kit ein und kompiliert alle Demos einmal **nur zur Prüfung** (als Bibliothek), damit man Tippfehler sofort sieht. Die Prüf-DLLs landen in einem **lokalen** Ordner (`%LOCALAPPDATA%\ScriptingSummit\Build`), nicht auf dem Netzlaufwerk; es baut keine EXE.
- `05_DataMiner\build.ps1` ist der oben beschriebene Standalone-Build.

## Für die Präsentation

**Kernaussagen (3–4 Sätze):**

1. Ein nützliches ESAPI-Skript ist klein – die erste Demo liest einen ganzen Plan in rund zwei Zeilen Kernlogik.
2. Derselbe Aufbau trägt von „nur lesen" bis „schreiben": lesen (ESAPI) → einfache Daten → anzeigen (WPF), plus ein kopfloser Selbsttest.
3. Sicherheit ist Teil des Codes, nicht nachträglich: Vorschau vor dem Schreiben, nur neue `z`-Objekte, Speichern entscheidet der Mensch, Pseudonym in der Auswertung.
4. Auch das Bauen gehört dazu: nachvollziehbarer Build mit Identität statt formlosem Einzeiler.

**Welche ~10–15 Zeilen man zeigt:**

- `01_HelloPlan` → `Script.Execute` (die zwei Kernzeilen lesen/zeigen) und die `foreach`-Schleife über `plan.Beams`.
- `02_PlanCheck` → eine einzelne Regel-Methode (z. B. `TargetCoverage`) als Muster „Ampel, Wert, Regel".
- `03_StructureBuilder` → `Compute` (die vier Geometrie-Rezepte je eine Zeile) und die `BeginModifications`-Zeile in `Apply`.
- `05_DataMiner` → `MineById` (die vier Standalone-Regeln: STA, ein Patient, `ClosePatient` im `finally`, nur Texte).

Die drei „zuerst anschauen"-Stellen stehen auch im Kopfkommentar jeder Demo.
