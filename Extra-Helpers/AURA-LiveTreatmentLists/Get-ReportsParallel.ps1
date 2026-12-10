<#
.SYNOPSIS
    Renders several SSRS reports as PDF at the same time.

.DESCRIPTION
    One background job per report. Each job calls the report by URL on the
    report server and saves the answer as a PDF. The script waits until all
    jobs are done and then prints one line per report.

    Written for the AURA report server and the German DIN treatment list, but it
    works for any SSRS report that takes a date parameter.

    Demo code, not clinically released. Check every list before you use it.

.EXAMPLE
    .\Get-ReportsParallel.ps1 -ReportServer "https://myaura:56300/ReportServer" `
        -Reports "Linac1_BL_Live", "Linac2_BL_Live" -OutDir "C:\Lists"

.EXAMPLE
    .\Get-ReportsParallel.ps1 -ReportServer "https://myaura:56300/ReportServer" `
        -Reports "Linac1_BL_Live" -OutDir "C:\Lists" -Date "2026-12-09"

.EXAMPLE
    From cmd.exe or the Task Scheduler:
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File Get-ReportsParallel.ps1 -ReportServer "https://myaura:56300/ReportServer" -Reports "Linac1_BL_Live,Linac2_BL_Live" -OutDir "C:\Lists"
#>
param(
    # Address of the report server, without a slash at the end.
    [Parameter(Mandatory = $true)] [string]   $ReportServer,

    # Report names as they appear on the report server. A report in a folder is "Folder/Report".
    [Parameter(Mandatory = $true)] [string[]] $Reports,

    # Folder for the PDF files. It is created if it does not exist.
    [Parameter(Mandatory = $true)] [string]   $OutDir,

    # Treatment date, yyyy-MM-dd. Default: today.
    [string] $Date = (Get-Date -Format "yyyy-MM-dd"),

    # Name of the date parameter in the report.
    [string] $DateParameter = "StartDate"
)

# Called with "powershell.exe -File", a list like A,B arrives as one text. Split it here.
$Reports = $Reports | ForEach-Object { $_ -split "," } | ForEach-Object { $_.Trim() } | Where-Object { $_ }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$watch = [System.Diagnostics.Stopwatch]::StartNew()

# 1) Send all requests. Start-Job returns at once, so the loop does not wait for a PDF.
$jobs = foreach ($report in $Reports) {

    # "/Folder/Report" must be URL-encoded: every slash becomes %2f.
    $path    = "%2f" + ($report.Trim("/") -replace "/", "%2f")
    $url     = "${ReportServer}?${path}&rs:Command=Render&rs:Format=PDF&rs:ParameterLanguage=de-DE&${DateParameter}=${Date}"
    $outFile = Join-Path $OutDir (($report -replace "[\/]", "_") + ".pdf")

    # A job is a separate PowerShell process. It does not see the variables of this
    # script, so everything it needs is passed with -ArgumentList.
    Start-Job -ArgumentList $report, $url, $outFile -ScriptBlock {
        param($report, $url, $outFile)
        try {
            # -UseDefaultCredentials signs in with the Windows account that runs the script.
            Invoke-WebRequest -Uri $url -OutFile $outFile -UseDefaultCredentials -UseBasicParsing -ErrorAction Stop
            [pscustomobject]@{ Report = $report; Status = "OK"; Bytes = (Get-Item $outFile).Length; Error = "" }
        }
        catch {
            [pscustomobject]@{ Report = $report; Status = "ERROR"; Bytes = 0; Error = $_.Exception.Message }
        }
    }
}

Write-Host ("{0} requests sent after {1:n1} s. Waiting for the report server ..." -f @($jobs).Count, $watch.Elapsed.TotalSeconds)

# 2) Wait for all jobs, collect the results, clean up.
Wait-Job -Job $jobs | Out-Null
$results = Receive-Job -Job $jobs
Remove-Job -Job $jobs

$results | Sort-Object Report | Format-Table Report, Status, Bytes, Error -AutoSize
Write-Host ("Done after {0:n1} s." -f $watch.Elapsed.TotalSeconds)

if ($results | Where-Object { $_.Status -ne "OK" }) { exit 1 }
