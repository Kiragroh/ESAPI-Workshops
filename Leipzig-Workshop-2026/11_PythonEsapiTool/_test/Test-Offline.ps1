# Offline-Test für 11_PythonEsapiTool – ohne Eclipse, ohne Patient, ohne EXE.
#
#   powershell -NoProfile -File 11_PythonEsapiTool\_test\Test-Offline.ps1 [-EsapiFolder "<Ordner mit VMS.TPS.Common.Model.API.dll>"]
#
# 1. Kompiliert PlanReportTool.cs nur als BIBLIOTHEK (C# 5) in einen lokalen Ordner unter %LOCALAPPDATA%.
# 2. Prüft den ESAPI-freien Teil: Auftrag lesen, DVH-Kennzahlen auf einer erfundenen Kurve, Ergebnisdatei schreiben.
# 3. Lässt den Python-Leser genau diese von C# geschriebene Ergebnisdatei lesen (gemeinsamer Datei-Vertrag).
# 4. Startet die Python-Tests gegen den Stellvertreter (python -B: keine __pycache__-Ordner).
[CmdletBinding()]
param([string]$EsapiFolder)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$project = Split-Path -Parent $here
if (-not $EsapiFolder) {
    foreach ($candidate in @((Join-Path $project '..\..\_Assets'), (Join-Path ${env:ProgramFiles(x86)} 'Varian\RTM\18.0\esapi\API'))) {
        if (Test-Path -LiteralPath (Join-Path $candidate 'VMS.TPS.Common.Model.API.dll')) { $EsapiFolder = (Resolve-Path -LiteralPath $candidate).Path; break }
    }
}
if (-not $EsapiFolder) { throw 'ESAPI nicht gefunden: -EsapiFolder angeben.' }

$out = Join-Path $env:LOCALAPPDATA ('ScriptingSummit\Build\check-11-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$dll = Join-Path $out 'PlanReportTool.dll'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /langversion:5 /target:library /platform:x64 "/out:$dll" /r:System.Web.Extensions.dll `
    "/r:$EsapiFolder\VMS.TPS.Common.Model.API.dll" "/r:$EsapiFolder\VMS.TPS.Common.Model.Types.dll" (Join-Path $project 'PlanReportTool.cs')
if ($LASTEXITCODE -ne 0) { throw 'Kompilieren fehlgeschlagen.' }
[AppDomain]::CurrentDomain.add_AssemblyResolve([ResolveEventHandler]{ param($s, $e)
    $n = (New-Object Reflection.AssemblyName($e.Name)).Name; $p = Join-Path $EsapiFolder ($n + '.dll')
    if (Test-Path -LiteralPath $p) { return [Reflection.Assembly]::LoadFrom($p) }; return $null })
Add-Type -AssemblyName System.Web.Extensions
[void][Reflection.Assembly]::LoadFrom($dll)

$script:pass = 0; $script:fail = 0
function Check([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { $script:pass++; Write-Host ('ok    ' + $name) } else { $script:fail++; Write-Host ('FEHLT ' + $name + ' -> ' + $detail) }
}

# Auftrag
$request = [PlanReportTool.ReportRequest]::Parse('{"RequestId":"r1","PatientId":"TEST-1","CourseId":"C1","PlanId":"P1","Metrics":[{"Structure":"PTV*","Metric":"D95%"},{"Structure":"Rectum","Metric":"V60Gy"}]}')
Check 'Auftrag mit Kontext und zwei Kennzahlen' ($request.PlanId -eq 'P1' -and $request.Metrics.Count -eq 2) ''
$refused = $null
try { [void][PlanReportTool.ReportRequest]::Parse('{"PatientId":"TEST-1","CourseId":"C1"}') } catch { $refused = $_.Exception.GetBaseException() }
Check 'Auftrag ohne PlanId wird abgelehnt' ($refused -is [PlanReportTool.RequestException]) "$refused"
$refused = $null
try { [void][PlanReportTool.ReportRequest]::Parse('{"PatientId":"T","CourseId":"C","PlanId":"P","Metrics":[{"Structure":"PTV","Metric":"D95"}]}') } catch { $refused = $_.Exception.GetBaseException() }
Check 'Unbekannte Kennzahl wird abgelehnt' ($refused -is [PlanReportTool.RequestException]) "$refused"
Check 'Bekannte Kennzahlen' ((@('Dmean', 'D95%', 'D2cc', 'V20Gy', 'D0.5%') | Where-Object { -not [PlanReportTool.DvhMetrics]::IsKnown($_) }).Count -eq 0) ''

# DVH-Kennzahlen auf einer erfundenen linearen Kurve: 0 Gy -> 100 %, 60 Gy -> 0 %
$curve = New-Object 'System.Collections.Generic.List[PlanReportTool.DvhPoint]'
for ($i = 0; $i -le 600; $i++) { $curve.Add((New-Object PlanReportTool.DvhPoint(($i / 10.0), (100.0 - $i / 6.0)))) }
$d50 = [PlanReportTool.DvhMetrics]::Evaluate('D50%', $curve, 30, 60, 0, 200)
$v30 = [PlanReportTool.DvhMetrics]::Evaluate('V30Gy', $curve, 30, 60, 0, 200)
$d20cc = [PlanReportTool.DvhMetrics]::Evaluate('D20cc', $curve, 30, 60, 0, 200)   # 20 cc von 200 cc = 10 %
Check 'D50% = 30 Gy auf der Testkurve' ([Math]::Abs($d50 - 30) -lt 0.01) "$d50"
Check 'V30Gy = 50 % auf der Testkurve' ([Math]::Abs($v30 - 50) -lt 0.01) "$v30"
Check 'D20cc = Dosis bei 10 % = 54 Gy' ([Math]::Abs($d20cc - 54) -lt 0.01) "$d20cc"

# Ergebnisdatei von C# schreiben, mit Python lesen
$result = New-Object PlanReportTool.ReportResult
$result.RequestId = 'r1'; $result.Status = 'completed'; $result.ExitCode = 0
$result.Plan['CourseId'] = 'C1'; $result.Plan['PlanId'] = 'P1'; $result.Plan['TotalDoseGy'] = 60.0; $result.Plan['Fractions'] = 30
$result.AddMetric($request.Metrics[0], 'PTV_A', [Nullable[double]]57.2, $null)
$result.AddMetric($request.Metrics[1], $null, $null, 'Struktur nicht gefunden oder leer')
$resultPath = Join-Path $out 'r1.result.json'
[PlanReportTool.ReportFiles]::Write($resultPath, $result)
Check 'Ergebnispfad nach Konvention' ([PlanReportTool.ReportFiles]::ResultPathFor((Join-Path $out 'r1.request.json')) -eq $resultPath) ''
Check 'Ergebnisdatei ohne Patienten-ID' (-not (Select-String -LiteralPath $resultPath -Pattern 'TEST-1' -Quiet)) ''
$env:PYTHONDONTWRITEBYTECODE = '1'
$ErrorActionPreference = 'Continue'   # Python schreibt Testfortschritt nach stderr; das ist kein Fehler
$pyCode = "import json,sys; sys.path.insert(0, r'$project'); import plan_report; print(plan_report.format_result(json.load(open(r'$resultPath', encoding='utf-8-sig'))))"
$pyOut = (& python -B -c $pyCode 2>&1 | Out-String)
Check 'Python liest die von C# geschriebene Ergebnisdatei' ($pyOut -match 'Status: completed' -and $pyOut -match 'PTV_A' -and $pyOut -match 'Struktur nicht gefunden') $pyOut.Trim()

# Ablehnung des echten C#-Einstiegs vor dem ersten ESAPI-Aufruf; danach derselbe Leser wie beim Prozessaufruf.
$invalidPath = Join-Path $out 'refused.request.json'
$refusedPath = Join-Path $out 'refused.result.json'
$invalidJson = '{"RequestId":"r-refused","PatientId":"TEST-1","CourseId":"C1","PlanId":"P1","Metrics":[{"Structure":"PTV","Metric":"D95"}]}'
[IO.File]::WriteAllText($invalidPath, $invalidJson)
$code = [PlanReportTool.Program]::Main([string[]]@($invalidPath, $refusedPath))
$pyCheck = "import sys; from pathlib import Path; sys.path.insert(0,sys.argv[1]); import plan_report; r=plan_report.read_tool_result('r-refused',Path(sys.argv[2]),int(sys.argv[3])); assert (r['RequestId'],r['Status'],r['ExitCode'],r['Plan'],r['Metrics'])==('r-refused','refused',2,{},[])"
$pyRun = (& python -B -c $pyCheck $project $refusedPath $code 2>&1 | Out-String)
Check 'Fachlich abgelehnter C#-Auftrag wird in Python der richtigen Kennung zugeordnet' (($code -eq 2) -and ($LASTEXITCODE -eq 0)) $pyRun

# Python-Tests gegen den Stellvertreter
$unit = (& python -B -m unittest discover -s $here -p 'test_*.py' 2>&1 | Out-String)
Check 'Python-Tests (Stellvertreter-Werkzeug)' ($unit -match '\nOK') ($unit.Trim() -split "`n" | Select-Object -Last 3 | Out-String)
Write-Host (($unit -split "`n" | Where-Object { $_ -match '^Ran ' }) -join '')

Write-Host ("Ergebnis: {0} ok, {1} fehlgeschlagen" -f $script:pass, $script:fail)
if ($script:fail) { exit 1 }
