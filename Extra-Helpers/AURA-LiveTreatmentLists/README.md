# Same-day treatment lists from the AURA German DIN report

This is not an ESAPI script. It is a note for a question that came up after the Leipzig Workshop 2026: how do you get the German DIN treatment list (*Bestrahlungsliste*) as a PDF right after the last treatment of the day, and how do you fetch the lists of several machines at once?

The short answer has two parts:

1. In a copy of the report, point **one** dataset to its real-time model. The other datasets stay on the Data Warehouse.
2. Call each report by URL and run the calls in parallel with [Get-ReportsParallel.ps1](Get-ReportsParallel.ps1).

> **Demo and description, not clinically released.** Check every list against your own requirements before you use it. The Varian report itself is not part of this repository; this page only describes what to change in your own copy.

## The problem

The standard report *GermanDIN-Bestrahlungsliste* reads everything from the AURA Data Warehouse. The warehouse is loaded at intervals, so the most recent treatments are missing until the next load. If you want the list directly after the last patient, the treatment records have to come from the live database.

Switching every dataset to real time is not needed for that, and it sends more queries to the live database than the list needs.

## How the report is built

The table below describes the report as we exported it from a German ARIA 18 / AURA installation in December 2026. Dataset and model names are the German ones.

| Dataset | Shared dataset in the standard report | What the report uses it for |
|---|---|---|
| `Bestrahlungsprotokoll` | `dwBestrahlungsprotokollModell` | **The list itself.** The table is bound to this dataset: every row and nearly every column (time, patient, course, plan, field, energy, gantry, collimator, MLC, accessories, MU and more). |
| `Patient` | `dwPatientModell` | One lookup: the clinic address. The dataset is called without a patient filter. |
| `Referenzpunkt` | `dwReferenzpunktModell` | One lookup for the override mark (column *OR*). |
| `Bestrahlungsaktivität` | `dwBestrahlungsaktivitätModell` | One lookup (adjustment event number). |
| Subreport `GermanDIN-Bestrahlungsliste-SR` | `dwReferenzpunktModell` | Per plan: delivered and prescribed dose at the reference point. |

```mermaid
flowchart LR
    live[(Live database)] -->|real-time model| BP[Bestrahlungsprotokoll<br>all rows of the list]
    dwh[(Data Warehouse)] --> P[Patient<br>clinic address]
    dwh --> R[Referenzpunkt<br>override mark]
    dwh --> A[Bestrahlungsaktivität<br>adjustment number]
    dwh --> SR[Subreport<br>dose at reference point]
    BP --> list[Treatment list PDF]
    P --> list
    R --> list
    A --> list
    SR --> list
```

## The change: one dataset

1. **Copy the report** and give the copy its own name, for example `Linac1_BL_Live`. Leave the Varian standard report as it is.
2. Open the copy in Report Builder. In the dataset `Bestrahlungsprotokoll`, change the shared dataset from the warehouse model to the model with the same name in the real-time folder:

   | | Shared dataset |
   |---|---|
   | before | `/VarianTemplate/Models/dwBestrahlungsprotokollModell` |
   | after | `/VarianTemplate/Models/Models(RealTime)/BestrahlungsprotokollModell` |

   The paths are the ones on our report server. Yours may differ.
3. Leave `Patient`, `Referenzpunkt`, `Bestrahlungsaktivität` and the subreport on the warehouse models.
4. Check your filters. The two models do not always return the same values. On our system the inpatient/outpatient status is `In` / `Out` in the warehouse model and `Stationär` / `Ambulant` in the real-time model. A filter copied from the warehouse version then returns an empty list.
5. Run the copy for today and compare a past day with the warehouse version.

### Why one dataset is enough

The rows of the list come only from `Bestrahlungsprotokoll`. Once that dataset is live, a treatment shows up in the list a few minutes after it was delivered.

The other three datasets and the subreport only add single fields to rows that are already there. They keep the state of the last warehouse load. For something that was created after that load (a new patient, a new plan, a new override), these fields can be empty or older than the row they belong to. Decide for your clinic whether that is acceptable for the list you sign.

Two things that caused confusion on our side:

- The URL has no "live" parameter. What decides between warehouse and live is only the shared dataset that the report points to.
- The AURA report property `IsRealTime` is `false` in our live copies. They are live anyway, because of the dataset reference.

### What else differs in our copies

None of this is needed for the live data. It is listed so that you can compare with your own report.

- One report per machine and per patient class (inpatient, outpatient). Machine and class are fixed filters on the table, on `TatsächlicheGeräteID` and `StationärambulantStatusPatienten`. The URL then only needs the date.
- The standard filter on the primary referral (`MarkierungFürPrimäreÜberweisung = 1`) is not in our copies.
- The subreport gets the period from 1 January 1900 to the list date instead of the single day.
- The query is not optimised. The date goes into the query as a parameter (start and end are the same day). The machine filter is applied afterwards, so every list loads the treatments of all machines for that day. For a single day this is a small amount of data.

## Call a report by URL

An SSRS report can be rendered with a plain HTTP GET request:

```
https://<reportserver>:56300/ReportServer?%2fLinac1_BL_Live&rs:Command=Render&rs:Format=PDF&rs:ParameterLanguage=de-DE&StartDate=2026-12-09
```

| Part | Meaning |
|---|---|
| `%2fLinac1_BL_Live` | Path of the report. `%2f` is the URL-encoded slash. A report in a folder is `%2fFolder%2fReport`. |
| `rs:Command=Render` | Render the report instead of showing the viewer. |
| `rs:Format=PDF` | Return a PDF. |
| `rs:ParameterLanguage=de-DE` | Read the parameters in German format. |
| `StartDate=2026-12-09` | The report parameter. Use the name that your report defines. |

The request signs in with Windows authentication. The account needs the right to run the report.

## Fetch several lists in parallel

[Get-ReportsParallel.ps1](Get-ReportsParallel.ps1) sends one request per report and waits for all of them together:

```powershell
.\Get-ReportsParallel.ps1 -ReportServer "https://<reportserver>:56300/ReportServer" `
    -Reports "Linac1_BL_Live", "Linac2_BL_Live", "Linac3_BL_Live" -OutDir "C:\Lists"
```

How it works:

1. For each report the script builds the URL from report name and date.
2. For each URL it starts a background job with `Start-Job`. The job calls the URL with `Invoke-WebRequest` and saves the answer as a PDF.
3. `Start-Job` does not wait for the result. The loop goes on at once, so all requests reach the report server within a few seconds, and the server renders them at the same time.
4. Only then does the script wait with `Wait-Job`, collect the results with `Receive-Job` and remove the jobs with `Remove-Job`.

Good to know:

- A job is a separate PowerShell process. It does not see the variables of the script, so report name, URL and target file are passed with `-ArgumentList` and received with `param(...)`.
- `-UseDefaultCredentials` signs the job in with the Windows account that runs the script.
- Each job returns a small object with status and error text. The script prints one line per report and ends with exit code 1 if a report failed.
- The total time is about the time of the slowest report, not the sum of all reports. A single report does not get faster.
- If your report server uses a certificate that the PC does not trust, the request fails. Install the certificate chain on the PC instead of switching the check off.
- Called with `powershell.exe -File`, pass the report names as one text separated by commas: `-Reports "Linac1_BL_Live,Linac2_BL_Live"`.

In our department the two lists of one machine are on disk about 40 seconds after the script starts (Windows PowerShell 5.1, including the start of the jobs). The script we use in the clinic also uploads the PDFs to ARIA as documents. That part is not included here.

## Alternative: direct SQL

With read access to the live ARIA database you can also write your own SQL query for the treatments of a day. Such a query returns in about a second. You then build and maintain the layout of the list yourself; the report route keeps the layout of the Varian report.

## Kurzfassung (Deutsch)

- Der Standard-Report liest aus dem Data Warehouse, deshalb fehlen die letzten Bestrahlungen bis zum nächsten Abgleich.
- In einer Kopie des Reports nur das Dataset `Bestrahlungsprotokoll` auf das gleichnamige Modell im Ordner `Models(RealTime)` umstellen. `Patient`, `Referenzpunkt`, `Bestrahlungsaktivität` und der Subreport bleiben auf dem Data Warehouse.
- Das reicht, weil alle Zeilen der Liste aus diesem einen Dataset kommen. Die anderen liefern nur einzelne Zusatzfelder mit dem Stand des letzten Abgleichs.
- Filterwerte prüfen: stationär/ambulant heißt im Warehouse-Modell `In` / `Out`, im RealTime-Modell `Stationär` / `Ambulant`.
- Mehrere Listen gleichzeitig holen: [Get-ReportsParallel.ps1](Get-ReportsParallel.ps1) startet pro Report einen Hintergrundjob und wartet am Ende auf alle.

## Status

As of 10 December 2026:

- The description of the datasets comes from a comparison of the exported report definitions (Varian standard report, our warehouse copy, our live copies) on one ARIA 18 / AURA installation. Other versions may be built differently.
- `Get-ReportsParallel.ps1` was run under Windows PowerShell 5.1 and PowerShell 7 against a test web address, including the error case. The same job pattern runs daily in our clinic script. This file itself has not been run against a report server.

Demo code, not clinically released. © 2026 Maximilian Grohmann, MIT license.
