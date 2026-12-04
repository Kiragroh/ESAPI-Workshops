# Nachvollziehbarer Standalone-Build fuer 05_DataMiner.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File 05_DataMiner\build.ps1
#
# Baut die Standalone-EXE mit echter Programmidentitaet (Assembly-Attribute aus versionInfo.json),
# x64, .NET 4.8, app.config. Build in %LOCALAPPDATA%\ScriptingSummit\Build\<Zeit> (lokale Platte), Log dort.
# Ergebnis nach 05_DataMiner\App\ (Vorstand vorher nach release-backups\), mit build-manifest.json und SHA-256.
#
# Meldet der Virenschutz eine selbst gebaute EXE: nicht umgehen (nicht umbenennen, packen, selbst ausnehmen), sondern mit der IT klaeren.
# Die EXE wird hier NICHT gestartet. ESAPI-DLLs werden nicht mitkopiert (kommen zur Laufzeit aus Eclipse).

[CmdletBinding()]
param([string]$EsapiFolder)
$ErrorActionPreference = 'Stop'

$project = $PSScriptRoot
$root = Split-Path -Parent $project
# ESAPI-Bibliotheken: -EsapiFolder, sonst ..\_Assets neben dem Demo-Ordner, sonst die uebliche Eclipse-18-Installation.
function Find-EsapiFolder([string]$given, [string]$demoRoot) {
    $candidates = @($given, (Join-Path (Split-Path -Parent $demoRoot) '_Assets'),
        'C:\Program Files (x86)\Varian\RTM\18.0\esapi\API', 'C:\Program Files\Varian\RTM\18.0\esapi\API') | Where-Object { $_ }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $candidate 'VMS.TPS.Common.Model.API.dll')) { return $candidate }
    }
    throw 'ESAPI-Bibliotheken nicht gefunden. Bitte -EsapiFolder <Ordner mit VMS.TPS.Common.Model.API.dll> angeben.'
}
$assets = Find-EsapiFolder $EsapiFolder $root
$ver = Get-Content -LiteralPath (Join-Path $project 'versionInfo.json') -Raw | ConvertFrom-Json

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$buildRoot = Join-Path $env:LOCALAPPDATA ('ScriptingSummit\Build\' + $stamp)
New-Item -ItemType Directory -Path $buildRoot -Force | Out-Null
$log = Join-Path $buildRoot 'build.log'
# Schreibt eine Zeile gleichzeitig auf den Bildschirm und ins Build-Log (mit Uhrzeit davor).
function Log($m) { $line = (Get-Date -Format 'HH:mm:ss') + '  ' + $m; Write-Output $line; Add-Content -LiteralPath $log -Value $line }
Log ("Build " + $ver.product + " " + $ver.version + " in " + $buildRoot)

# UI-Kit in die Demo einbetten, damit die EXE aus genau einer Quelle entsteht wie im TPS.
& (Join-Path $root '_shared\Sync-SummitUi.ps1') -Root $root -Folders '05_DataMiner' | ForEach-Object { Log $_ }

# Programmidentitaet aus versionInfo.json erzeugen (einmalige Quelle fuer die Version).
$assemblyInfo = @"
using System.Reflection;
using System.Runtime.InteropServices;
[assembly: AssemblyTitle("$($ver.product)")]
[assembly: AssemblyProduct("$($ver.product)")]
[assembly: AssemblyCompany("$($ver.company)")]
[assembly: AssemblyDescription("$($ver.description)")]
[assembly: AssemblyVersion("$($ver.version).0")]
[assembly: AssemblyFileVersion("$($ver.version).0")]
[assembly: ComVisible(false)]
"@
$assemblyInfoPath = Join-Path $buildRoot 'AssemblyInfo.generated.cs'
Set-Content -LiteralPath $assemblyInfoPath -Value $assemblyInfo -Encoding UTF8

# Compiler ohne /noconfig-Sonderweg: die Standard-Referenzen bleiben, nur WPF/XAML und ESAPI kommen dazu.
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe nicht gefunden: $csc" }
$framework = Split-Path -Parent $csc
$wpf = Join-Path $framework 'WPF'
$references = @(
    (Join-Path $wpf 'PresentationFramework.dll'),
    (Join-Path $wpf 'PresentationCore.dll'),
    (Join-Path $wpf 'WindowsBase.dll'),
    (Join-Path $framework 'System.Xaml.dll'),
    (Join-Path $assets 'VMS.TPS.Common.Model.API.dll'),
    (Join-Path $assets 'VMS.TPS.Common.Model.Types.dll')
)
foreach ($reference in $references) { if (-not (Test-Path -LiteralPath $reference)) { throw "Referenz fehlt: $reference" } }

$exe = Join-Path $buildRoot 'SummitDataMiner.exe'
$cscArgs = @('/nologo', '/platform:x64', '/optimize', '/target:winexe', '/main:SummitDataMiner.Program',
    ('/out:' + $exe)) + ($references | ForEach-Object { '/reference:' + $_ }) +
    @((Join-Path $project 'DataMiner.cs'), $assemblyInfoPath)
Log ('csc ' + ($cscArgs -join ' '))
& $csc @cscArgs 2>&1 | ForEach-Object { Log $_ }
if ($LASTEXITCODE -ne 0) { throw 'csc-Build fehlgeschlagen.' }
if (-not (Test-Path -LiteralPath $exe)) { throw 'EXE fehlt nach dem Build.' }

# Meldet der Virenschutz eine selbst gebaute EXE: nicht umgehen (nicht umbenennen, packen, selbst ausnehmen), sondern mit der IT klaeren.
$localHash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
Log ('EXE lokal gebaut, SHA256 ' + $localHash)
Copy-Item -LiteralPath (Join-Path $project 'app.config') -Destination ($exe + '.config')

# Release-Ordner App\ (innerhalb des Projekts); Vorstand sichern.
$appDir = [IO.Path]::GetFullPath((Join-Path $project 'App'))
$allowed = [IO.Path]::GetFullPath($project).TrimEnd('\') + '\'
if (-not $appDir.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) { throw 'App-Ziel liegt ausserhalb des Projekts.' }
if (Test-Path -LiteralPath $appDir) {
    $backup = [IO.Path]::GetFullPath((Join-Path $project ('release-backups\App-' + $stamp)))
    if (-not $backup.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) { throw 'Backup-Ziel liegt ausserhalb des Projekts.' }
    New-Item -ItemType Directory -Path (Split-Path -Parent $backup) -Force | Out-Null
    Move-Item -LiteralPath $appDir -Destination $backup
    Log ('Vorheriges App\ gesichert nach ' + $backup)
}
New-Item -ItemType Directory -Path $appDir -Force | Out-Null
Copy-Item -LiteralPath $exe -Destination $appDir
Copy-Item -LiteralPath ($exe + '.config') -Destination $appDir
$releasedExe = Join-Path $appDir 'SummitDataMiner.exe'
$releasedHash = (Get-FileHash -LiteralPath $releasedExe -Algorithm SHA256).Hash.ToLowerInvariant()

# Manifest.
$manifest = Get-ChildItem -LiteralPath $appDir -File | ForEach-Object {
    [pscustomobject]@{ path = $_.Name; bytes = $_.Length
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() } }
$report = [ordered]@{
    timestamp = (Get-Date -Format 'o')
    product = $ver.product; version = $ver.version; company = $ver.company
    executable = 'App\SummitDataMiner.exe'
    build_dir = $buildRoot
    command = 'csc.exe /platform:x64 /target:winexe /main:SummitDataMiner.Program (siehe build.ps1)'
    compiler = (Get-Item -LiteralPath $csc).VersionInfo.ProductVersion
    references = ($references | ForEach-Object { [pscustomobject]@{ name = (Split-Path -Leaf $_)
        version = (Get-Item -LiteralPath $_).VersionInfo.FileVersion } })
    esapi_dlls_copied = $false
    esapi_note = 'ESAPI-Laufzeit kommt aus der Eclipse-Installation; VMS.TPS.*-DLLs werden nicht mitgeliefert.'
    credentials_embedded = $false
    files = @($manifest)
}
$report | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $project 'build-manifest.json') -Encoding UTF8

Log ('Release: ' + $releasedExe)
Log ('SHA256 (Release): ' + $releasedHash)
Write-Output ('OK  ' + $ver.product + ' ' + $ver.version + '  SHA256 ' + $releasedHash)
