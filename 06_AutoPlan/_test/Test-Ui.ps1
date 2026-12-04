# Lokaler Oberflächentest der AutoPlan-Demo – ohne Eclipse und ohne Patient.
#
# Was passiert:
#   1. Das UI-Kit wird in AutoPlan.cs eingebettet (Sync-SummitUi.ps1, wie beim normalen Build).
#   2. AutoPlan.cs und _test\UiHarness.cs werden zu EINER Bibliothek (DLL, keine EXE) kompiliert.
#      Der Prüfstand UiHarness ersetzt die Rechen-Engine durch eine Attrappe mit erfundenen Zahlen.
#   3. Die DLL wird in diese PowerShell geladen; sie öffnet das echte AutoPlan-Fenster, klickt die Schritte
#      durch und speichert Bilder (PNG) in den Ausgabeordner.
#
# Wohin gebaut wird:
#   %LOCALAPPDATA%\ScriptingSummit\Build\ui-<Datum-Uhrzeit>\  mit AutoPlanUi.dll und build.log.
#   Ein fester lokaler Build-Ordner statt %TEMP% – nachvollziehbar, und es sammeln sich keine Dateien an:
#   Es bleiben nur die letzten 3 ui-Ordner stehen, ältere räumt das Skript selbst auf.
#
# Aufruf (Windows PowerShell 5.1, STA – nötig für WPF):
#   powershell.exe -NoProfile -STA -File _test\Test-Ui.ps1 [-Output <Ordner für die PNGs>]
# Bilder nur bei entsperrtem Bildschirm rendern – bei gesperrtem Bildschirm zeichnet WPF leere Bilder.
# Für Folienbilder in einen Testordner rendern und erst nach Sichtprüfung nach _test\screenshots übernehmen.
param([string]$Output = (Join-Path $PSScriptRoot 'screenshots'))
$ErrorActionPreference = 'Stop'

# ---- Pfade ----
$folder = Split-Path -Parent $PSScriptRoot             # ...\06_AutoPlan
$root = Split-Path -Parent $folder                     # ...\ScriptingSummit
$assets = Join-Path (Split-Path -Parent $root) '_Assets'   # ESAPI-Bibliotheken zum Kompilieren
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$buildRoot = Join-Path $env:LOCALAPPDATA 'ScriptingSummit\Build'
$work = Join-Path $buildRoot ('ui-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $work, $Output -Force | Out-Null
$log = Join-Path $work 'build.log'

function Write-Log([string]$text) {
    Add-Content -LiteralPath $log -Value ((Get-Date -Format 'HH:mm:ss') + '  ' + $text) -Encoding UTF8
}

# ---- Aufräumen: nur die letzten 3 ui-Ordner behalten ----
# Sicherheitsprüfung: Gelöscht wird nur, was wirklich unter %LOCALAPPDATA%\ScriptingSummit\Build liegt und "ui-" heißt.
$buildFull = [IO.Path]::GetFullPath($buildRoot).TrimEnd('\') + '\'
$old = Get-ChildItem -LiteralPath $buildRoot -Directory -Filter 'ui-*' | Sort-Object Name -Descending | Select-Object -Skip 3
foreach ($dir in $old) {
    $full = [IO.Path]::GetFullPath($dir.FullName)
    if (-not $full.StartsWith($buildFull, [StringComparison]::OrdinalIgnoreCase) -or $dir.Name -notlike 'ui-*') {
        Write-Log "nicht gelöscht (außerhalb von SummitBuild): $full"
        continue
    }
    try {
        Remove-Item -LiteralPath $full -Recurse -Force
        Write-Log "alter Build-Ordner entfernt: $($dir.Name)"
    } catch {
        # Eine DLL, die noch in einer offenen PowerShell geladen ist, lässt sich nicht löschen – dann beim nächsten Mal.
        Write-Log "alter Build-Ordner noch in Benutzung, bleibt: $($dir.Name)"
    }
}

# ---- 1. UI-Kit einbetten ----
Write-Log 'Sync-SummitUi.ps1 -Folders 06_AutoPlan'
& powershell.exe -NoProfile -File (Join-Path $root '_shared\Sync-SummitUi.ps1') -Folders 06_AutoPlan | Out-Null

# ---- 2. Kompilieren: eine Bibliothek (DLL), C# 5 wie im Runner ----
Copy-Item -LiteralPath (Join-Path $assets 'VMS.TPS.Common.Model.API.dll'), (Join-Path $assets 'VMS.TPS.Common.Model.Types.dll') -Destination $work -Force
$dll = Join-Path $work 'AutoPlanUi.dll'
$arguments = @('/nologo', '/target:library', '/platform:x64', "/out:$dll",
    "/r:$work\VMS.TPS.Common.Model.API.dll", "/r:$work\VMS.TPS.Common.Model.Types.dll", '/r:System.Core.dll', '/r:System.Xaml.dll',
    "/r:$framework\WPF\PresentationFramework.dll", "/r:$framework\WPF\PresentationCore.dll", "/r:$framework\WPF\WindowsBase.dll",
    (Join-Path $folder 'AutoPlan.cs'), (Join-Path $PSScriptRoot 'UiHarness.cs'))
Write-Log ('csc.exe ' + ($arguments -join ' '))
$messages = & (Join-Path $framework 'csc.exe') @arguments 2>&1
$messages | ForEach-Object { Write-Log ([string]$_) }
Write-Log "csc Exit $LASTEXITCODE"
if ($LASTEXITCODE -ne 0) { $messages | Select-Object -First 20; throw "Der Oberflächentest kompiliert nicht. Log: $log" }

# ---- 3. Laden und Prüfstand ausführen ----
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml
[void][Reflection.Assembly]::LoadFrom((Join-Path $work 'VMS.TPS.Common.Model.Types.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $work 'VMS.TPS.Common.Model.API.dll'))
$assembly = [Reflection.Assembly]::LoadFrom($dll)
$harness = $assembly.GetType('UiHarness')
$code = $harness.GetMethod('Run').Invoke($null, @($Output))                  # Fenster, Schritte, Iterationen, Einstellungen
$code += $harness.GetMethod('RunSlices').Invoke($null, @($Output))           # Schichtansicht mit erfundenem Phantom
$code += $harness.GetMethod('RunThreaded').Invoke($null, @())                # Fenster auf eigenem Thread, wie im echten Lauf
Write-Log "Prüfstand Ergebnis $code (0 = alles bestanden), Bilder in $Output"

# Leere Bilder erkennen (gesperrter Bildschirm): ein leeres Fensterbild ist nur wenige KB groß.
$images = Get-ChildItem -LiteralPath $Output -Filter 'autoplan_ui_*.png'
$images | Select-Object Name, Length
if ($images | Where-Object { $_.Length -lt 20000 }) {
    Write-Warning 'Mindestens ein Bild ist fast leer – war der Bildschirm gesperrt? Bilder nicht übernehmen.'
    Write-Log 'Warnung: fast leere Bilder'
}
Write-Host "Build-Ordner: $work"
exit $code
