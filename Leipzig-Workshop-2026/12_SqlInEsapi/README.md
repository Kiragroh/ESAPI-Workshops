# 12 – SQL in an ESAPI script

ESAPI knows the open plan. The ARIA database knows its history. This single-file plug-in connects the two: It reads the plan from the `ScriptContext` and **additionally queries the ARIA database read-only with SQL**, linked through the **DICOM UID of the plan**. It shows the status and approval history from the database, compared with the approval status that ESAPI reports.

> Demo code, not cleared for clinical use. `SELECT` only, parameters only, Windows login only. The ARIA database is not documented. Check the tables and columns yourself first, in your site and your version.

| File | Content |
|---|---|
| `PlanAriaStatus.cs` | Single-file plug-in (C# 5, UI kit embedded): `Script` → `PlanAriaStatus.Build` → `PlanAriaView`, plus `SelfTest` without a window |
| `aria-sql.example.ini` | Template for the connection: server and database only, no credentials |
| `_test\Test-Offline.ps1` | Offline test without Eclipse and without a database (invented rows, a real connection attempt that goes nowhere) |

## Core piece

```csharp
// Find the plan by its DICOM UID – SELECT only, parameter only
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

The second query reads the approval history from `dbo.Approval` (`ApprovalType = 'PlanSetup'`, without user names). The read access is passed in as a function in `PlanAriaStatus.Build`. That is why the logic also runs in the test with invented rows.

## Setup

1. Copy `aria-sql.example.ini` to `aria-sql.ini` and enter `Server` and `Database`. The script searches in this order:
   1. Path in the environment variable `SUMMIT_ARIA_SQL_CONFIG`;
   2. `aria-sql.ini` in the working folder of the starting program (not automatically the script folder);
   3. `%APPDATA%\ScriptingSummit\aria-sql.ini`;
   4. `%LOCALAPPDATA%\ScriptingSummit\aria-sql.ini`.
2. Login is **always** the Windows account. The connection carries `Integrated Security=True` and `ApplicationIntent=ReadOnly`. An ini with a user or password is rejected.
3. The Windows account needs **read permissions** on `dbo.RTPlan`, `dbo.PlanSetup`, `dbo.Course` and `dbo.Approval`. This is a decision for your IT and your data protection office. Often there is a separate read role or reporting views for this.
4. In Eclipse: open a plan, then *Tools → Scripts → PlanAriaStatus.cs*. If the compiler reports a missing reference to `System.Data`, build the script as a binary plug-in. A Runner needs `System.Data.dll` as an additional reference.

## What the window shows

- **Plan from ESAPI:** approval status and plan UID.
- **ARIA database:** a traffic light with plain text.
  - Green: same status in ESAPI and database.
  - Yellow, when something is missing or differs: not set up, no read permission (error 229), login rejected (18456), server not reachable, plan UID not in this database, status differs.
  - The ESAPI part applies in every case.
- **Approval history:** each status change with its time.

## Limits

- Read only. Never write to the clinical database – not even "just one field".
- The database can change with every update. If you need more (appointments, treatment status), check the tables in your version and build the query on the same pattern: UID or Ser as a parameter, only the necessary columns, no person names.
- No patient reference in the queries (no `dbo.Patient`): The plan is enough as a key.
