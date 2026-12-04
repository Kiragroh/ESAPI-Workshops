# Offline-Test 08a (ohne Eclipse): Befund -> Eintrag fuer den Freigabe-Assistenten (Codes, Fehler/Warnung/Info).
# Laedt die Pruef-DLL aus dem letzten lokalen Build (Build-Summit) und ruft PreApproval.ToValidation per Reflection auf.
# Windows PowerShell 5.1:  powershell -NoProfile -File 08a_PreApproval\_test\Test-Offline.ps1
param([string]$Dll)
$ErrorActionPreference = 'Stop'
$assets = Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))) '_Assets'
if (-not $Dll) {
    $Dll = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'ScriptingSummit\Build') -Directory -Filter 'check-*' | Sort-Object Name |
        Select-Object -Last 1 | ForEach-Object { Join-Path $_.FullName 'PreApproval.dll' }
}
[void][Reflection.Assembly]::LoadFrom((Join-Path $assets 'VMS.TPS.Common.Model.Types.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $assets 'VMS.TPS.Common.Model.API.dll'))
$asm = [Reflection.Assembly]::LoadFrom($Dll)
$finding = $asm.GetType('VMS.TPS.Finding'); $light = $asm.GetType('Summit.Light'); $core = $asm.GetType('VMS.TPS.PreApproval')
$toValidation = $core.GetMethod('ToValidation', [Reflection.BindingFlags]'Public,Static')

function New-Finding($l, $check) { $finding.GetConstructors()[0].Invoke(@([Enum]::Parse($light, $l), $check, 'Wert', 'Regel')) }
$list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($finding))
foreach ($f in @(@('Fail','Fraktionierung'), @('Fail','Target'), @('Ok','Gerät'), @('Info','Rechenmodell'), @('Warn','Plan-Normierung'), @('Fail','Unbekannte Regel'), @('Fail','Dosis berechnet'))) {
    $list.Add((New-Finding $f[0] $f[1]))
}
$details = $toValidation.Invoke($null, @('zPlan', $list))
$got = @($details | ForEach-Object { $_.Code + '=' + $_.Classification })
$expected = @('PC002=ValidationError', 'PC011=ValidationWarning', 'PC007=ValidationInfo', 'PC006=ValidationWarning', 'PC099=ValidationWarning', 'PC010=ValidationError')
$pass = 0; $fail = 0
function Check($name, $ok) { if ($ok) { $script:pass++; "ok    $name" } else { $script:fail++; "FEHL  $name" } }
Check 'gruene Befunde erscheinen nicht einzeln' ($got.Count -eq 6)
for ($i = 0; $i -lt $expected.Count; $i++) { Check ("Eintrag " + $expected[$i]) ($got[$i] -eq $expected[$i]) }
Check 'nur vereinbarte Codes blockieren (PC002, PC004, PC010)' ((@($details | Where-Object { [string]$_.Classification -eq 'ValidationError' } | ForEach-Object Code) -join ',') -eq 'PC002,PC010')
Check 'Plan-ID im Eintrag' (@($details | Where-Object { $_.Plan -ne 'zPlan' }).Count -eq 0)
Check 'Meldung enthaelt Wert und Regel' (($details[0].MessageForUser) -eq 'Fraktionierung: Wert (Regel: Regel)')
"$pass von $($pass + $fail) bestanden"
if ($fail -gt 0) { exit 1 }
