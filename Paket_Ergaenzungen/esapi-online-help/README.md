# ESAPI Online Help als Markdown und PDF

Die Online Help zur Eclipse Scripting API liegt auf jeder Eclipse-Station als CHM-Datei, typisch:

`C:\VMSOS\Docu\Scripting\VMS_Eclipse_Scripting_API.chm`

Sie erklärt jede Klasse, Methode und Eigenschaft der installierten Version. Dieselben Texte stehen als XML-Dokumentation neben den Scripting-DLLs `VMS.TPS.Common.Model.API.dll` und `VMS.TPS.Common.Model.Types.dll` – daraus zeigt Visual Studio seine IntelliSense-Vorschläge.

## Umwandeln

```
python -m pip install reportlab
python chm_zu_markdown.py "C:\VMSOS\Docu\Scripting\VMS_Eclipse_Scripting_API.chm" esapi-hilfe
```

- Windows und Python 3 mit ReportLab für die PDF-Ausgabe; entpackt wird mit `hh.exe` (gehört zu Windows).
- Ergebnis: `INHALT.md` (Gliederung wie in der CHM), `seiten\*.md` (eine Datei je Seite) und `ALLES.md` (alles in einer Datei, gut für Volltextsuche oder als Kontext für eine KI).
- Das PDF `ESAPI_Online_Help.pdf` beginnt mit einem anklickbaren Inhaltsverzeichnis inklusive Seitenzahlen.
- Getestet am 22.11.2026 mit der Online Help zu ESAPI 18.0: 2.166 Hilfethemen und 2.539 PDF-Seiten einschließlich Inhaltsverzeichnis.

## Das Beispiel aus dem IntelliSense-Clip nachschlagen

1. In `INHALT.md` nach **ScriptContext Class** suchen und unter **ScriptContext Properties** die **PlanSetup Property** öffnen.
2. Die Beschreibung erklärt, dass ohne geöffneten Plan `null` möglich ist. Erst nach dieser Prüfung liest das Beispiel die Plan-ID.
3. Für eine lokale KI reicht die Markdown-Seite zu dieser Eigenschaft zusammen mit dem kurzen Code. Im PDF führt die Suche nach **PlanSetup** zur selben Information.

## Hinweis zur Weitergabe

Die Inhalte sind Varian-Dokumentation. Das Skript gibt jeder für die eigene, lizenzierte Installation weiter; das umgewandelte Ergebnis bitte nur im Rahmen der eigenen Lizenz nutzen.
