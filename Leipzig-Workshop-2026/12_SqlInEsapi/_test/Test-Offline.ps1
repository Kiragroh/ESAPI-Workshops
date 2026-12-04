# Offline-Test für 12_SqlInEsapi – ohne Eclipse, ohne ARIA-Datenbank, ohne Patient.
#
#   powershell -NoProfile -STA -File 12_SqlInEsapi\_test\Test-Offline.ps1 [-EsapiFolder "<Ordner mit VMS.TPS.Common.Model.API.dll>"]
#
# Kompiliert PlanAriaStatus.cs nur als BIBLIOTHEK (C# 5) lokal unter %LOCALAPPDATA% und prüft:
# Konfiguration (nur Windows-Anmeldung, Platzhalter, Zugangsdaten abgelehnt), SQL nur SELECT mit Parametern,
# Zusammenführung mit erfundenen Datenbankzeilen, Fehlermeldungen, Fensteraufbau und JSON.
[CmdletBinding()]
param([string]$EsapiFolder)
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Bitte mit powershell -STA starten (WPF).' }
$project = Split-Path -Parent $PSScriptRoot
if (-not $EsapiFolder) {
    foreach ($candidate in @((Join-Path $project '..\..\_Assets'), (Join-Path ${env:ProgramFiles(x86)} 'Varian\RTM\18.0\esapi\API'))) {
        if (Test-Path -LiteralPath (Join-Path $candidate 'VMS.TPS.Common.Model.API.dll')) { $EsapiFolder = (Resolve-Path -LiteralPath $candidate).Path; break }
    }
}
if (-not $EsapiFolder) { throw 'ESAPI nicht gefunden: -EsapiFolder angeben.' }
$out = Join-Path $env:LOCALAPPDATA ('ScriptingSummit\Build\check-12-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$dll = Join-Path $out 'PlanAriaStatus.dll'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF'
& $csc /nologo /langversion:5 /target:library /platform:x64 "/out:$dll" "/r:$wpf\PresentationFramework.dll" "/r:$wpf\PresentationCore.dll" `
    "/r:$wpf\WindowsBase.dll" /r:System.Xaml.dll /r:System.Data.dll /r:System.Xml.dll `
    "/r:$EsapiFolder\VMS.TPS.Common.Model.API.dll" "/r:$EsapiFolder\VMS.TPS.Common.Model.Types.dll" (Join-Path $project 'PlanAriaStatus.cs')
if ($LASTEXITCODE -ne 0) { throw 'Kompilieren fehlgeschlagen.' }
[AppDomain]::CurrentDomain.add_AssemblyResolve([ResolveEventHandler]{ param($s, $e)
    $n = (New-Object Reflection.AssemblyName($e.Name)).Name; $p = Join-Path $EsapiFolder ($n + '.dll')
    if (Test-Path -LiteralPath $p) { return [Reflection.Assembly]::LoadFrom($p) }; return $null })
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Data
$asm = [Reflection.Assembly]::LoadFrom($dll)
$all = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T([string]$name) { $asm.GetType($name, $true) }
function Call([string]$type, [string]$method, [object[]]$arguments) { (T $type).GetMethod($method, $all).Invoke($null, $arguments) }
$cfgT = T 'VMS.TPS.AriaSqlConfig'; $rowsT = T 'VMS.TPS.AriaPlanRows'; $planT = T 'VMS.TPS.PlanInfo'

$script:pass = 0; $script:fail = 0
function Check([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { $script:pass++; Write-Host ('ok    ' + $name) } else { $script:fail++; Write-Host ('FEHLT ' + $name + ' -> ' + $detail) }
}

# 1. Konfiguration
$template = Call 'VMS.TPS.AriaSqlConfig' 'Parse' @([IO.File]::ReadAllText((Join-Path $project 'aria-sql.example.ini')), 'example')
Check 'Vorlage mit Platzhaltern gilt als nicht eingerichtet' ((-not $template.IsReady) -and $template.Problem -like 'nicht eingerichtet*') $template.Problem
$withPassword = Call 'VMS.TPS.AriaSqlConfig' 'Parse' @("Server=db.example`nDatabase=ARIA`nPassword=geheim", 'x')
Check 'Konfiguration mit Passwort wird abgelehnt' ($withPassword.Problem -like 'abgelehnt*') $withPassword.Problem
$config = Call 'VMS.TPS.AriaSqlConfig' 'Parse' @("[AriaSql]`r`nServer=127.0.0.1,1`r`nDatabase=ARIA_TEST`r`n", 'test')
$cs = $config.ConnectionString
Check 'Verbindung nur mit Windows-Anmeldung, Absicht nur lesen' ($config.IsReady -and $cs -match 'Integrated Security=True' -and $cs -match 'ApplicationIntent=ReadOnly' -and $cs -notmatch '(?i)password|user id') $cs

# 2. SQL nur SELECT, nur mit Parametern
$queries = T 'VMS.TPS.AriaQueries'
$planSql = $queries.GetField('PlanSql', $all).GetValue($null); $historySql = $queries.GetField('HistorySql', $all).GetValue($null)
foreach ($pair in @(@('PlanSql', $planSql, '@planUid'), @('HistorySql', $historySql, '@planSetupSer'))) {
    Check ($pair[0] + ': nur SELECT mit Parameter ' + $pair[2]) ($pair[1] -match '^SELECT ' -and $pair[1].Contains($pair[2]) -and $pair[1] -notmatch '(?i)\b(insert|update|delete|merge|exec|drop|alter|truncate)\b|;') $pair[1]
}

# 3. Zusammenführung mit erfundenen Zeilen (der Lesezugriff ist eine Funktion und lässt sich ersetzen)
function New-Plan([string]$status) { $p = [Activator]::CreateInstance($planT, $true); $p.PlanId = 'P1'; $p.CourseId = 'C1'; $p.PlanUid = '1.2.3.4.5'; $p.ApprovalStatus = $status; $p }
$funcType = [Func`3].MakeGenericType($cfgT, [string], $rowsT)
$script:calls = 0
$fake = { param($c, $uid) $script:calls++; $r = [Activator]::CreateInstance($rowsT, $true); $r.CourseId = 'C1'; $r.PlanSetupId = 'P1'; $r.Status = 'PlanApproval'
          $r.StatusDate = [DateTime]'2026-11-19 10:15'
          $r.Approvals.Add((New-Object 'System.Collections.Generic.KeyValuePair[string,datetime]'('Reviewed', [DateTime]'2026-11-18 16:00')))
          $r.Approvals.Add((New-Object 'System.Collections.Generic.KeyValuePair[string,datetime]'('PlanApproval', [DateTime]'2026-11-19 10:15'))); $r } -as $funcType
$facts = Call 'VMS.TPS.PlanAriaStatus' 'Build' @((New-Plan 'PlanningApproved'), $config, $fake)
Check 'Gleicher Status in ESAPI und ARIA -> grün, Verlauf mit 2 Einträgen' ($facts.StatusMatches -and $facts.AriaLight.ToString() -eq 'Ok' -and $facts.History.Count -eq 2) ($facts.AriaMessage)
$facts = Call 'VMS.TPS.PlanAriaStatus' 'Build' @((New-Plan 'UnApproved'), $config, $fake)
Check 'Abweichender Status -> gelb mit Hinweis' ((-not $facts.StatusMatches) -and $facts.AriaLight.ToString() -eq 'Warn' -and $facts.AriaMessage -like '*verschiedene Status*') $facts.AriaMessage
$before = $script:calls
$facts = Call 'VMS.TPS.PlanAriaStatus' 'Build' @((New-Plan 'PlanningApproved'), $template, $fake)
Check 'Nicht eingerichtet -> keine Abfrage, ESAPI-Teil bleibt' ($script:calls -eq $before -and $facts.Plan.Count -eq 2 -and $facts.AriaMessage -like '*nicht eingerichtet*') $facts.AriaMessage
$notFound = { param($c, $uid) $null } -as $funcType
$facts = Call 'VMS.TPS.PlanAriaStatus' 'Build' @((New-Plan 'PlanningApproved'), $config, $notFound)
Check 'Plan-UID nicht in der Datenbank -> klare Meldung' ($facts.AriaMessage -like 'Plan-UID*nicht gefunden*') $facts.AriaMessage
$broken = { param($c, $uid) throw [InvalidOperationException]'Testfehler' } -as $funcType
$facts = Call 'VMS.TPS.PlanAriaStatus' 'Build' @((New-Plan 'PlanningApproved'), $config, $broken)
Check 'Fehler beim Lesen -> Meldung statt Absturz' ($facts.AriaLight.ToString() -eq 'Warn' -and $facts.AriaMessage -like '*Testfehler*') $facts.AriaMessage
Check 'Statusnamen von ESAPI und Datenbank auf einen Nenner' ((Call 'VMS.TPS.PlanAriaStatus' 'Normalize' @('TreatApproval')) -eq (Call 'VMS.TPS.PlanAriaStatus' 'Normalize' @('TreatmentApproved'))) ''

# 4. Echter SQL-Weg gegen eine Adresse ohne Server: sauber erklärt, kein Absturz
$readFn = [Delegate]::CreateDelegate($funcType, $queries.GetMethod('Read', $all))
$started = Get-Date
$facts = Call 'VMS.TPS.PlanAriaStatus' 'Build' @((New-Plan 'PlanningApproved'), $config, $readFn)
Check ('Kein Server erreichbar -> Klartext (' + [int]((Get-Date) - $started).TotalSeconds + ' s)') ($facts.AriaMessage -like '*nicht erreichbar*' -or $facts.AriaMessage -like '*Zeitüberschreitung*') $facts.AriaMessage
Check 'Andere Fehler werden mit Typ und Text erklärt' ((Call 'VMS.TPS.AriaQueries' 'Explain' @([InvalidOperationException]'x')) -eq 'InvalidOperationException: x') ''

# 5. Fenster und JSON
$facts = Call 'VMS.TPS.PlanAriaStatus' 'Build' @((New-Plan 'PlanningApproved'), $config, $fake)
$window = Call 'VMS.TPS.PlanAriaView' 'Build' @($facts)
$height = $window.GetType().GetMethod('ProbeLayout', $all).Invoke($window, @())
$window.Close()
$json = Call 'VMS.TPS.PlanAriaView' 'ToJson' @($facts)
$parsed = $json | ConvertFrom-Json
Check ('Fenster baut auf (Höhe ' + [int]$height + ' px), JSON mit 5 Karten') ($height -gt 200 -and @($parsed.cards).Count -eq 5) "cards=$(@($parsed.cards).Count)"
Check 'Keine Patientenkennung im Fenster-JSON' ($json -notmatch 'zz[A-Z]') ''

Write-Host ("Ergebnis: {0} ok, {1} fehlgeschlagen" -f $script:pass, $script:fail)
if ($script:fail) { exit 1 }
