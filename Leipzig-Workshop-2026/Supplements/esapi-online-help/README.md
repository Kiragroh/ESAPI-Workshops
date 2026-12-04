# ESAPI Online Help as Markdown and PDF

The online help for the Eclipse Scripting API is installed as a CHM file on every Eclipse workstation. A typical location is:

`C:\VMSOS\Docu\Scripting\VMS_Eclipse_Scripting_API.chm`

It explains every class, method and property of the installed version. The same texts are available as XML documentation next to the scripting DLLs `VMS.TPS.Common.Model.API.dll` and `VMS.TPS.Common.Model.Types.dll`. Visual Studio uses them for its IntelliSense suggestions.

## Convert

```
python -m pip install reportlab
python chm_zu_markdown.py "C:\VMSOS\Docu\Scripting\VMS_Eclipse_Scripting_API.chm" esapi-hilfe
```

- Requires Windows and Python 3 with ReportLab for the PDF output. The script unpacks the CHM with `hh.exe`, which is part of Windows.
- Result: `INHALT.md` (table of contents, same structure as the CHM), `seiten\*.md` (one file per page) and `ALLES.md` (everything in one file, useful for full-text search or as context for an AI).
- The PDF `ESAPI_Online_Help.pdf` starts with a clickable table of contents that includes page numbers.
- Tested on 22.11.2026 with the online help for ESAPI 18.0: 2,166 help topics and 2,539 PDF pages, including the table of contents.

## Look up the example from the IntelliSense clip

1. In `INHALT.md`, search for **ScriptContext Class**. Under **ScriptContext Properties**, open the **PlanSetup Property**.
2. The description explains that `null` is possible when no plan is open. The example reads the plan ID only after this check.
3. For a local AI, the Markdown page for this property plus the short code is enough. In the PDF, a search for **PlanSetup** leads to the same information.

## Note on redistribution

The contents are Varian documentation. Everyone runs the script on their own licensed installation. Use the converted result only within the terms of your own license.
