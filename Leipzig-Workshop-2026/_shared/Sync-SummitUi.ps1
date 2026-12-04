# Bettet das UI-Kit (_shared\SummitUi.cs) in alle Single-file-Demos ein und erzeugt Hilfsdateien unter _build.
#
#   powershell -NoProfile -File _shared\Sync-SummitUi.ps1
#
# 1. In jeder *.cs der gewaehlten Demo-Ordner wird der Bereich zwischen "// <SummitUi-Embed>" und "// </SummitUi-Embed>" ersetzt.
# 2. Alle Demos werden als UTF-8 mit BOM und CRLF gespeichert (der Single-file-Compiler braucht das BOM fuer Umlaute).
# 3. Fuer schreibende Demos entsteht unter _build\readonly eine Kopie ohne Schreibkennzeichen. Sie dient nur
#    dem kopflosen Selbsttest (Einstieg VMS.TPS.SelfTest); ohne Kennzeichen lehnt ESAPI jede Aenderung ab.

[CmdletBinding()]
param(
    [string]$Root,
    # Standard: die Stufen 01-05 samt Zwischenstufe 03b. Andere Demos binden sich mit -Folders 06_AutoPlan (o. ae.) selbst ein.
    [string[]]$Folders = @('01_HelloPlan', '02_PlanCheck', '03_StructureBuilder', '03b_HotColdSpots', '04_PlanPrep', '04b_PlanSumDose', '05_DataMiner', '05b_DicomExport', '08a_PreApproval', '08b_AfterApproval')
)

$ErrorActionPreference = 'Stop'
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }
$utf8Bom = New-Object System.Text.UTF8Encoding($true)

$kitPath = Join-Path $Root '_shared\SummitUi.cs'
$kit = [System.IO.File]::ReadAllText($kitPath)
$kitMatch = [regex]::Match($kit, '(?s)// <SummitUi>\r?\n(.*?)// </SummitUi>')
if (-not $kitMatch.Success) { throw "Marker <SummitUi> fehlt in $kitPath" }
$kitBody = $kitMatch.Groups[1].Value.TrimEnd()
[System.IO.File]::WriteAllText($kitPath, [regex]::Replace($kit, "\r?\n", "`r`n"), $utf8Bom)

# Patientensuche fuer Standalone-Demos: Block zwischen <PatientSearch> und </PatientSearch> aus _shared\PatientSearch.cs.
# Eingebettet nur in Dateien mit dem Marker <PatientSearch-Embed>.
$searchPath = Join-Path $Root '_shared\PatientSearch.cs'
$searchBody = $null
if (Test-Path -LiteralPath $searchPath) {
    $search = [System.IO.File]::ReadAllText($searchPath)
    $searchMatch = [regex]::Match($search, '(?s)// <PatientSearch>\r?\n(.*?)// </PatientSearch>')
    if (-not $searchMatch.Success) { throw "Marker <PatientSearch> fehlt in $searchPath" }
    $searchBody = $searchMatch.Groups[1].Value.TrimEnd()
    [System.IO.File]::WriteAllText($searchPath, [regex]::Replace($search, "\r?\n", "`r`n"), $utf8Bom)
}

# Pruefregeln aus Stufe 2: Block zwischen <PlanRules> und </PlanRules> aus 02_PlanCheck\PlanCheck.cs (Finding, PlanCheck).
# Eingebettet nur in Dateien mit dem Marker <PlanRules-Embed> (z. B. 08a_PreApproval). Quelle bleibt 02.
$rulesPath = Join-Path $Root '02_PlanCheck\PlanCheck.cs'
$rulesBody = $null
if (Test-Path -LiteralPath $rulesPath) {
    $rulesMatch = [regex]::Match([System.IO.File]::ReadAllText($rulesPath), '(?s)    // <PlanRules>[^\r\n]*\r?\n(.*?)    // </PlanRules>')
    if ($rulesMatch.Success) { $rulesBody = $rulesMatch.Groups[1].Value.TrimEnd() }
}

# DICOM-Auftraege aus Stufe 5b: Block zwischen <DicomMove> und </DicomMove> aus 05b_DicomExport\DicomExport.cs
# (MoveJob, DicomConfig mit Describe). Eingebettet nur in Dateien mit dem Marker <DicomMove-Embed> (z. B. 04b_PlanSumDose).
$movePath = Join-Path $Root '05b_DicomExport\DicomExport.cs'
$moveBody = $null
if (Test-Path -LiteralPath $movePath) {
    $moveMatch = [regex]::Match([System.IO.File]::ReadAllText($movePath), '(?s)    // <DicomMove>[^\r\n]*\r?\n(.*?)    // </DicomMove>')
    if ($moveMatch.Success) { $moveBody = $moveMatch.Groups[1].Value.TrimEnd() }
}

$readOnlyFolder = Join-Path $Root '_build\readonly'
New-Item -ItemType Directory -Path $readOnlyFolder -Force | Out-Null

$demos = Get-ChildItem -LiteralPath $Root -Directory |
    Where-Object { $Folders -contains $_.Name } |
    ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Filter *.cs -File }

foreach ($demo in $demos) {
    $text = [System.IO.File]::ReadAllText($demo.FullName)
    $pattern = '(?s)(// <SummitUi-Embed>[^\r\n]*)\r?\n.*?(// </SummitUi-Embed>)'
    if ($text -notmatch $pattern) {
        Write-Host ("uebersprungen (kein Embed-Marker): " + $demo.Name)
        continue
    }
    $embedded = "// <SummitUi-Embed>  Eingebettetes UI-Kit - musst du nicht lesen; nicht hier aendern (Quelle: _shared/SummitUi.cs)`r`n" + $kitBody + "`r`n// </SummitUi-Embed>"
    $text = [regex]::Replace($text, $pattern, { param($m) $embedded })
    $searchPattern = '(?s)(// <PatientSearch-Embed>[^\r\n]*)\r?\n.*?(// </PatientSearch-Embed>)'
    if ($searchBody -and $text -match $searchPattern) {
        $searchEmbedded = "// <PatientSearch-Embed>  Eingebettete Patientensuche - nicht hier aendern (Quelle: _shared/PatientSearch.cs)`r`n" + $searchBody + "`r`n// </PatientSearch-Embed>"
        $text = [regex]::Replace($text, $searchPattern, { param($m) $searchEmbedded })
    }
    $rulesPattern = '(?s)(    // <PlanRules-Embed>[^\r\n]*)\r?\n.*?(    // </PlanRules-Embed>)'
    if ($text -match $rulesPattern) {
        if (-not $rulesBody) { throw "Marker <PlanRules> fehlt in $rulesPath, gebraucht von $($demo.Name)" }
        $rulesEmbedded = "    // <PlanRules-Embed>  Pruefregeln aus Stufe 2 - nicht hier aendern (Quelle: 02_PlanCheck/PlanCheck.cs)`r`n" + $rulesBody + "`r`n    // </PlanRules-Embed>"
        $text = [regex]::Replace($text, $rulesPattern, { param($m) $rulesEmbedded })
    }
    $movePattern = '(?s)(    // <DicomMove-Embed>[^\r\n]*)\r?\n.*?(    // </DicomMove-Embed>)'
    if ($text -match $movePattern) {
        if (-not $moveBody) { throw "Marker <DicomMove> fehlt in $movePath, gebraucht von $($demo.Name)" }
        $moveEmbedded = "    // <DicomMove-Embed>  DICOM-Auftraege aus Stufe 5b - nicht hier aendern (Quelle: 05b_DicomExport/DicomExport.cs)`r`n" + $moveBody + "`r`n    // </DicomMove-Embed>"
        $text = [regex]::Replace($text, $movePattern, { param($m) $moveEmbedded })
    }
    $text = [regex]::Replace($text, "\r?\n", "`r`n")
    [System.IO.File]::WriteAllText($demo.FullName, $text, $utf8Bom)
    Write-Host ("eingebettet: " + $demo.Directory.Name + '\' + $demo.Name)

    if ($text -match 'ESAPIScript\(IsWriteable = true\)') {
        $readOnly = [regex]::Replace($text, '(?m)^\[assembly: ESAPIScript\(IsWriteable = true\)\]',
            '// GENERIERT fuer den kopflosen Selbsttest: Schreibkennzeichen entfernt, Aenderungen sind hier nicht moeglich.')
        $target = Join-Path $readOnlyFolder ($demo.BaseName + '.ReadOnly.cs')
        [System.IO.File]::WriteAllText($target, $readOnly, $utf8Bom)
        Write-Host ("  Selbsttest-Kopie: _build\readonly\" + (Split-Path -Leaf $target))
    }
}
