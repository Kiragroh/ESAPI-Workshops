# Offline-Test 04b (ohne ESAPI, Windows PowerShell 5.1, STA):
#  1. UI-Kit: dasselbe Element zweimal in Ui.Stack / Ui.Field / Ui.Card – vor dem Fix vom 19.11.2026 warf WPF
#     "Specified element is already the logical child of another element" (Absturz nach "Auswerteplan anlegen").
#  2. Export-Trockenlauf: DicomConfig.Describe zeigt ohne Konfiguration Platzhalter, mit Konfiguration die AE-Titel,
#     und nie die UID, wenn withUid = false.
#
#   powershell -NoProfile -STA -File 04b_PlanSumDose\_test\Test-Offline.ps1
[CmdletBinding()]
param([string]$BuildRoot = (Join-Path $env:LOCALAPPDATA 'ScriptingSummit\Build'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
$check = Get-ChildItem -LiteralPath $BuildRoot -Directory -Filter 'check-*' | Sort-Object Name | Select-Object -Last 1
if (-not $check) { throw "Kein Build unter $BuildRoot – zuerst _shared\Build-Summit.ps1" }
$dll = Join-Path $check.FullName 'PlanSumDose.dll'
$assembly = [System.Reflection.Assembly]::LoadFrom($dll)
$flags = [System.Reflection.BindingFlags]'Public, NonPublic, Static'

$passed = 0; $failed = 0
function Test-Case([string]$Name, [scriptblock]$Body) {
    try {
        $ok = & $Body
        if ($ok) { $script:passed++; Write-Host ("OK    " + $Name) } else { $script:failed++; Write-Host ("FEHL  " + $Name) }
    } catch {
        $script:failed++; Write-Host ("FEHL  " + $Name + ": " + $_.Exception.GetBaseException().Message)
    }
}

$ui = $assembly.GetType('Summit.Ui', $true)
$stack = $ui.GetMethod('Stack', $flags)
$field = $ui.GetMethod('Field', $flags)
$card = $ui.GetMethod('Card', $flags)
function New-Args([object[]]$Items) { $array = [System.Windows.UIElement[]]$Items; return ,$array }

Test-Case 'Ui.Stack: derselbe Knopf in zwei neu gebauten Stapeln (wie RefreshSaved)' {
    $button = New-Object System.Windows.Controls.Button
    $first = $stack.Invoke($null, @(,(New-Args @($button))))
    $second = $stack.Invoke($null, @(,(New-Args @((New-Object System.Windows.Controls.TextBlock), $button))))
    ($second.Children.Contains($button)) -and (-not $first.Children.Contains($button))
}
Test-Case 'Ui.Stack: Element aus einem Border-Halter übernehmen' {
    $text = New-Object System.Windows.Controls.TextBlock
    $holder = New-Object System.Windows.Controls.Border
    $holder.Child = $text
    $panel = $stack.Invoke($null, @(,(New-Args @($text))))
    $panel.Children.Contains($text) -and ($holder.Child -eq $null)
}
Test-Case 'Ui.Field: dieselbe Auswahlliste zweimal' {
    $combo = New-Object System.Windows.Controls.ComboBox
    $null = $field.Invoke($null, [object[]]@('A', $combo.PSObject.BaseObject))
    $row = $field.Invoke($null, [object[]]@('B', $combo.PSObject.BaseObject))
    $row.Children.Contains($combo)
}
Test-Case 'Ui.Card: derselbe Inhalt in einer neuen Karte' {
    $content = New-Object System.Windows.Controls.TextBlock
    $null = $card.Invoke($null, [object[]]@('1', $content.PSObject.BaseObject))
    $null = $card.Invoke($null, [object[]]@('2', $content.PSObject.BaseObject))
    $true
}

$config = $assembly.GetType('VMS.TPS.DicomConfig', $true)
$job = [System.Activator]::CreateInstance($assembly.GetType('VMS.TPS.MoveJob', $true))
$job.Kind = 'RD'; $job.Level = 'IMAGE'; $job.Tag = '0008,0018'; $job.Uid = '1.2.3.4.5'; $job.Label = 'Kurs/zSum_x · RTDOSE'
$describe = $config.GetMethod('Describe', $flags)
Test-Case 'Describe ohne Konfiguration: Platzhalter, keine UID' {
    $line = $describe.Invoke($null, @($job, $null, $false))
    ($line -like '*<SOPInstanceUID>*') -and ($line -like '*<AEM>*') -and ($line -like '*<HOST>:<PORT>*') -and ($line -notlike '*1.2.3.4.5*')
}
Test-Case 'Describe mit Konfiguration: AE-Titel und Port, UID nur auf Wunsch' {
    $parse = $config.GetMethod('Parse', $flags)
    $c = $parse.Invoke($null, @('test', [string[]]@('AET=SCU', 'AEC=DAEMON', 'AEM=RECV', 'DICOM_HOST=host.example', 'DICOM_PORT=104', 'IMPORT_ROOT=importordner')))
    $plain = $describe.Invoke($null, @($job, $c, $false))
    $withUid = $describe.Invoke($null, @($job, $c, $true))
    ($plain -like '*RECV*SCU an DAEMON @ host.example:104*') -and ($plain -notlike '*1.2.3.4.5*') -and ($withUid -like '*=1.2.3.4.5 *') -and $c.Complete
}
Test-Case 'Export: Transfer aus' {
    $export = $assembly.GetType('VMS.TPS.PlanSumExport', $true)
    -not [bool]$export.GetField('TransferEnabled', $flags).GetValue($null)
}

Write-Host ("{0} von {1} bestanden ({2})" -f $passed, ($passed + $failed), $check.Name)
if ($failed -gt 0) { exit 1 }
