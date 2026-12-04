# 12 – SQL in einem ESAPI-Skript

ESAPI kennt den geöffneten Plan, die ARIA-Datenbank kennt seinen Verlauf. Dieses Single-File-Plug-in verbindet beides: Es liest den Plan aus dem `ScriptContext` und fragt **zusätzlich lesend per SQL** in der ARIA-Datenbank nach, verknüpft über die **DICOM-UID des Plans**. Gezeigt werden Status und Freigabe-Verlauf aus der Datenbank, verglichen mit dem Freigabestatus, den ESAPI meldet.

> Demo-Code, keine klinische Freigabe. Nur `SELECT`, nur mit Parametern, nur Windows-Anmeldung. Die ARIA-Datenbank ist nicht dokumentiert: Tabellen und Spalten in eurem Haus und eurer Version vorher selbst prüfen.

| Datei | Inhalt |
|---|---|
| `PlanAriaStatus.cs` | Single-File-Plug-in (C# 5, UI-Kit eingebettet): `Script` → `PlanAriaStatus.Build` → `PlanAriaView`, dazu `SelfTest` ohne Fenster |
| `aria-sql.example.ini` | Vorlage für die Verbindung: nur Server und Datenbank, keine Zugangsdaten |
| `_test\Test-Offline.ps1` | Offline-Test ohne Eclipse und ohne Datenbank (erfundene Zeilen, echter Verbindungsversuch ins Leere) |

## Kernstück

```csharp
// Plan über seine DICOM-UID finden – nur SELECT, nur mit Parameter
const string PlanSql =
    "SELECT TOP (2) c.CourseId, ps.PlanSetupId, ps.Status, ps.StatusDate, ps.PlanSetupSer " +
    "FROM dbo.RTPlan rp JOIN dbo.PlanSetup ps ON ps.PlanSetupSer = rp.PlanSetupSer " +
    "JOIN dbo.Course c ON c.CourseSer = ps.CourseSer WHERE rp.PlanUID = @planUid";

using (var connection = new SqlConnection(config.ConnectionString))   // Integrated Security, ReadOnly
using (var command = new SqlCommand(PlanSql, connection))
{
    connection.Open();
    command.Parameters.Add("@planUid", SqlDbType.VarChar, 64).Value = context.PlanSetup.UID;
    using (SqlDataReader reader = command.ExecuteReader())
        if (reader.Read()) status = Convert.ToString(reader["Status"]);
}
```

Die zweite Abfrage liest den Freigabe-Verlauf aus `dbo.Approval` (`ApprovalType = 'PlanSetup'`, ohne Benutzernamen). Der Lesezugriff kommt als Funktion in `PlanAriaStatus.Build`. Deshalb läuft die Logik im Test auch mit erfundenen Zeilen.

## Einrichtung

1. `aria-sql.example.ini` nach `aria-sql.ini` kopieren, `Server` und `Database` eintragen. Das Skript sucht in dieser Reihenfolge:
   1. Pfad in der Umgebungsvariable `SUMMIT_ARIA_SQL_CONFIG`;
   2. `aria-sql.ini` im Arbeitsordner des startenden Programms (nicht automatisch der Skriptordner);
   3. `%APPDATA%\ScriptingSummit\aria-sql.ini`;
   4. `%LOCALAPPDATA%\ScriptingSummit\aria-sql.ini`.
2. Anmeldung ist **immer** das Windows-Konto. Die Verbindung trägt `Integrated Security=True` und `ApplicationIntent=ReadOnly`. Eine ini mit Benutzer oder Passwort wird abgelehnt.
3. Das Windows-Konto braucht **Leserechte** auf `dbo.RTPlan`, `dbo.PlanSetup`, `dbo.Course` und `dbo.Approval`. Das ist eine Entscheidung eurer IT und eures Datenschutzes; häufig gibt es dafür eine eigene Lese-Rolle oder Berichts-Views.
4. In Eclipse: Plan öffnen, *Tools → Scripts → PlanAriaStatus.cs*. Meldet der Compiler einen fehlenden Verweis auf `System.Data`, das Skript als Binary-Plug-in bauen. Ein Runner braucht `System.Data.dll` als zusätzliche Referenz.

## Was das Fenster zeigt

- **Plan aus ESAPI:** Freigabestatus und Plan-UID.
- **ARIA-Datenbank:** eine Ampel mit Klartext.
  - Grün: gleicher Status in ESAPI und Datenbank.
  - Gelb, wenn etwas fehlt oder abweicht: nicht eingerichtet, kein Leserecht (Fehler 229), Anmeldung abgelehnt (18456), Server nicht erreichbar, Plan-UID nicht in dieser Datenbank, Status verschieden.
  - Der ESAPI-Teil gilt in jedem Fall.
- **Freigabe-Verlauf:** jeder Statuswechsel mit Zeitpunkt.

## Grenzen

- Nur lesen. Nie in die klinische Datenbank schreiben – auch nicht „nur ein Feld“.
- Die Datenbank kann sich mit jedem Update ändern. Wer mehr braucht (Termine, Behandlungsstatus), prüft die Tabellen in seiner Version und baut die Abfrage nach demselben Muster: UID oder Ser als Parameter, nur die nötigen Spalten, keine Personennamen.
- Kein Patientenbezug in den Abfragen (kein `dbo.Patient`): Der Plan reicht als Schlüssel.
