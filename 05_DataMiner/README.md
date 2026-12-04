# 05_DataMiner – Stufe 5: Auswerten

**Was die Demo zeigt:** Dieselbe Datei wertet als Plug-in den geöffneten Patienten und als Standalone-Programm eine ganze Patientenliste aus – DVH-Kennzahlen je Plan und Struktur, als Tabelle und CSV mit Pseudonym.

| | |
|---|---|
| Zugriff | nur lesend |
| Datei | `DataMiner.cs` (Single-file, C# 5, UI-Kit eingebettet; enthält zusätzlich `SummitDataMiner.Program.Main` für den Standalone-Weg) |
| Kontext | Plug-in: geöffneter Patient · Standalone: Liste von Patienten-IDs |

## Standalone-EXE bauen

Die EXE entsteht über den mitgelieferten Build, nicht ad hoc per `csc` in der Shell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File 05_DataMiner\build.ps1 -EsapiFolder "<Ordner mit VMS.TPS.Common.Model.API.dll>"
```

Der Build läuft lokal in `%LOCALAPPDATA%\ScriptingSummit\Build\<Zeit>`, gibt der EXE eine echte Programmidentität (Produkt, Firma und Version aus `versionInfo.json` – tragt dort eure Einrichtung ein), x64/.NET 4.8, `app.config`, und legt das Ergebnis mit `build-manifest.json` und SHA-256 nach `App\`. Die ESAPI-DLLs werden nicht mitgeliefert; sie kommen zur Laufzeit aus der Eclipse-Installation.

- **Warum so umständlich?** Frisch kompilierte EXEs ohne Identität werden von manchem Endpoint-Schutz als verdächtig eingestuft. Ein nachvollziehbarer Build mit Versionsangaben und Manifest hilft – ersetzt aber keine Signatur. Meldet euer Virenschutz die EXE: nicht umgehen (nicht umbenennen, packen oder selbst ausnehmen), sondern mit der IT klären.
- Die Standalone-EXE braucht eine Arbeitsstation mit Eclipse/ESAPI-Laufzeit und eine Freigabe nach eurem hausinternen Prozess.

## Drei Beobachtungspunkte

1. **Plug-in gegen Standalone in einer Datei:** `Script.Execute` bekommt den Patienten von Eclipse; `Program.Main` ruft `Application.CreateApplication()`, `OpenPatientById`, `ClosePatient`.
2. **Vier Standalone-Regeln stehen als Kommentar an der Stelle, an der sie gelten:** ein STA-Thread, ein Patient gleichzeitig, `ClosePatient()` im `finally`, nur Texte verlassen die Methode.
3. **Datenschutz als Voreinstellung:** Ausgegeben wird ein Pseudonym aus Projektschlüssel und Patienten-ID. Das ist keine Anonymisierung – die CSV bleibt schutzbedürftig.

## Kerncode

```csharp
[STAThread]   // Regel 1: alle ESAPI-Aufrufe auf genau diesem einen Thread
private static void Main()
{
    using (var esapi = VMS.TPS.Common.Model.API.Application.CreateApplication())
    {
        var view = new DataMinerView(true,
            delegate(string patientId, MinerOptions options) { return MineById(esapi, patientId, options); });
        new System.Windows.Application().Run(view.Window);
    }
}

private static List<string[]> MineById(VMS.TPS.Common.Model.API.Application esapi, string patientId, MinerOptions options)
{
    Patient patient = null;
    try
    {
        patient = esapi.OpenPatientById(patientId);       // Regel 2: immer nur ein Patient offen
        if (patient == null) throw new InvalidOperationException("Patient nicht gefunden.");
        return DataMiner.MinePatient(patient, options);   // Regel 4: nur Texte verlassen diese Methode
    }
    finally
    {
        if (patient != null) esapi.ClosePatient();        // Regel 3: schließen, auch wenn etwas schiefging
    }
}
```

## Was ein anonymisierter Demo-Fall mitbringen muss

- Mindestens ein Plan **mit berechneter Dosis** und Struktursatz. Pläne ohne Dosis überspringt die Auswertung.
- Die Voreinstellung „Nur Pläne, die bestrahlt wurden“ passt zu echten Altfällen. Bei anonymisierten Fällen ohne Behandlungshistorie **den Haken entfernen**, sonst bleibt die Tabelle leer (das Fenster sagt dann, warum).
- Strukturen, die zum Muster passen (Voreinstellung `PTV*;CTV*`, im Fenster änderbar; leer = alle).
- Für den Standalone-Weg zwei bis drei solcher Fälle und deren IDs.
