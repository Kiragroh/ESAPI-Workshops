# Prueft, dass alle Demos kompilieren - mit demselben Sprachstand (C# 5) und denselben Referenzen,
# die ein Single-file-Compiler im TPS bzw. im Runner verwendet. Erzeugt nur Bibliotheken zur Pruefung, keine EXE.
#
#   powershell -NoProfile -File _shared\Build-Summit.ps1 [-EsapiFolder <Ordner mit VMS.TPS.Common.Model.API.dll>]
#
# WICHTIG: Es landet nichts Kompiliertes auf dem Netzlaufwerk. Gebaut wird in einem frischen lokalen Ordner
# %LOCALAPPDATA%\ScriptingSummit\Build\check-<Zeit> (mit Build-Log dort); die letzten drei check-Ordner bleiben.
# Auf dem Share bleiben unter _build nur erzeugte Quelltexte (_build\readonly), die der Runner braucht.
# Ein erfolgreicher Build ist kein nativer Test und keine klinische Freigabe.

[CmdletBinding()]
param(
    [string]$Root,
    [string]$EsapiFolder,
    [string[]]$Folders = @('01_HelloPlan', '02_PlanCheck', '03_StructureBuilder', '03b_HotColdSpots', '04_PlanPrep', '04b_PlanSumDose', '05_DataMiner', '05b_DicomExport', '08a_PreApproval', '08b_AfterApproval')
)

$ErrorActionPreference = 'Stop'
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }

# ESAPI-Bibliotheken: -EsapiFolder, sonst ..\_Assets neben dem Demo-Ordner, sonst die uebliche Eclipse-18-Installation.
function Find-EsapiFolder([string]$given, [string]$demoRoot) {
    $candidates = @($given, (Join-Path (Split-Path -Parent $demoRoot) '_Assets'),
        'C:\Program Files (x86)\Varian\RTM\18.0\esapi\API', 'C:\Program Files\Varian\RTM\18.0\esapi\API') | Where-Object { $_ }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $candidate 'VMS.TPS.Common.Model.API.dll')) { return $candidate }
    }
    throw 'ESAPI-Bibliotheken nicht gefunden. Bitte -EsapiFolder <Ordner mit VMS.TPS.Common.Model.API.dll> angeben.'
}
$EsapiFolder = Find-EsapiFolder $EsapiFolder $Root

& (Join-Path $PSScriptRoot 'Sync-SummitUi.ps1') -Root $Root -Folders $Folders

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe nicht gefunden: $csc" }
$framework = Split-Path -Parent $csc
$wpf = Join-Path $framework 'WPF'
$references = @(
    (Join-Path $framework 'System.dll'),
    (Join-Path $framework 'System.Core.dll'),
    (Join-Path $framework 'System.Xml.dll'),
    (Join-Path $framework 'System.Xaml.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $wpf 'PresentationFramework.dll'),
    (Join-Path $wpf 'PresentationCore.dll'),
    (Join-Path $wpf 'WindowsBase.dll'),
    (Join-Path $EsapiFolder 'VMS.TPS.Common.Model.API.dll'),
    (Join-Path $EsapiFolder 'VMS.TPS.Common.Model.Types.dll')
)
foreach ($reference in $references) {
    if (-not (Test-Path -LiteralPath $reference)) { throw "Referenz fehlt: $reference" }
}
$referenceArguments = $references | ForEach-Object { '/reference:"' + $_ + '"' }

# Lokaler Build-Ordner mit Zeitstempel - NICHT auf dem Netzlaufwerk, damit dort nichts Kompiliertes liegt.
$buildBase = Join-Path $env:LOCALAPPDATA 'ScriptingSummit\Build'
$checkFolder = Join-Path $buildBase ('check-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $checkFolder -Force | Out-Null
$log = Join-Path $checkFolder 'build.log'

# Aufraeumen: nur die letzten drei check-Ordner behalten. Die Pfadpruefung stellt sicher, dass wir
# wirklich nur innerhalb von SummitBuild loeschen und nie woanders.
$allowedBase = [IO.Path]::GetFullPath($buildBase).TrimEnd('\') + '\'
Get-ChildItem -LiteralPath $buildBase -Directory -Filter 'check-*' -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | Select-Object -Skip 3 | ForEach-Object {
        $full = [IO.Path]::GetFullPath($_.FullName)
        if ($full.StartsWith($allowedBase, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

# Altlast entfernen: frueher lagen die Pruef-DLLs unter _build\obj auf dem Share. Dort soll nichts
# Kompiliertes mehr liegen; _build\readonly (erzeugte Quelltexte fuer den Runner) bleibt erhalten.
$obsoleteObj = Join-Path $Root '_build\obj'
if (Test-Path -LiteralPath $obsoleteObj) { Remove-Item -LiteralPath $obsoleteObj -Recurse -Force -ErrorAction SilentlyContinue }

# Kompiliert eine Quelldatei mit denselben Referenzen und Sprachgrenzen (C# 5) wie der Script-Runner
# und meldet OK/FEHLER plus die Compiler-Ausgabe. Baut eine Bibliothek, keine EXE.
function Invoke-Csc([string]$Source, [string]$Output, [string]$Target) {
    $arguments = @('/nologo', '/platform:x64', '/optimize', '/warn:4', "/target:$Target",
        ('/out:"' + $Output + '"')) + $referenceArguments + @('"' + $Source + '"')
    $responseFile = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllLines($responseFile, $arguments)
        $messages = & $csc /noconfig "@$responseFile" 2>&1
        $ok = $LASTEXITCODE -eq 0
    }
    finally { Remove-Item -LiteralPath $responseFile -Force -ErrorAction SilentlyContinue }
    $label = if ($ok) { 'OK    ' } else { 'FEHLER' }
    $head = "$label " + (Split-Path -Leaf $Source) + " -> " + (Split-Path -Leaf $Output)
    Write-Host $head; Add-Content -LiteralPath $log -Value $head
    $messages | ForEach-Object { $line = "       " + ($_ -replace [regex]::Escape($Root), '.'); Write-Host $line; Add-Content -LiteralPath $log -Value $line }
    return $ok
}

$allOk = $true
$sources = @(Get-ChildItem -LiteralPath $Root -Directory | Where-Object { $Folders -contains $_.Name } |
    ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Filter *.cs -File })
$sources += @(Get-ChildItem -LiteralPath (Join-Path $Root '_build\readonly') -Filter *.cs -File -ErrorAction SilentlyContinue)
$sources += Get-Item -LiteralPath (Join-Path $Root '_shared\SummitUi.cs')
$searchSource = Join-Path $Root '_shared\PatientSearch.cs'
if (Test-Path -LiteralPath $searchSource -PathType Leaf) {
    $sources += Get-Item -LiteralPath $searchSource
}

foreach ($source in $sources) {
    $output = Join-Path $checkFolder ($source.BaseName + '.dll')
    if (-not (Invoke-Csc $source.FullName $output 'library')) { $allOk = $false }
}

# Hinweis: Dieses Skript baut nur Bibliotheken zur Pruefung, KEINE EXE. Die Standalone-EXE von 05_DataMiner
# wird separat ueber den eingecheckten 05_DataMiner\build.ps1 erzeugt (mit Programmidentitaet und Manifest).
# Meldet der Virenschutz eine selbst gebaute EXE: nicht umgehen (nicht umbenennen, packen, selbst ausnehmen), sondern mit der IT klaeren.

if (-not $allOk) { Write-Host ('Build mit Fehlern beendet. Log: ' + $log); exit 1 }
Write-Host 'Alle Quellen kompilieren.'
Write-Host ('Ausgabe (lokal, nicht auf dem Share): ' + $checkFolder)
Write-Host 'Auf dem Share unter _build bleiben nur Quelltexte (_build\readonly).'
