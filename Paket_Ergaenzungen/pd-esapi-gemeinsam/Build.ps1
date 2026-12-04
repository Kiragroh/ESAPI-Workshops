# Windows PowerShell 5.1+; .NET Framework 4.8, x64
[CmdletBinding()]
param([string]$EsapiOrdner, [string]$PdOrdner)

$ErrorActionPreference = 'Stop'
if ([bool]$EsapiOrdner -ne [bool]$PdOrdner) {
    throw 'Beide SDK-Ordner angeben oder beide auslassen (Offline-Build).'
}
$startzeit = Get-Date
$ziel = Join-Path $env:LOCALAPPDATA ('ScriptingSummit\PlanUndMessung\' + $startzeit.ToString('yyyyMMdd-HHmmss-ffff'))
New-Item -ItemType Directory -Path $ziel | Out-Null
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$quelle = Join-Path $PSScriptRoot 'PlanUndMessung.cs'
$exe = Join-Path $ziel 'PlanUndMessung.exe'
$log = Join-Path $ziel 'build.log'
$compilerArgs = @('/nologo', '/langversion:5', '/platform:x64', '/target:exe', '/optimize',
    '/reference:System.Xml.Linq.dll', ('/out:' + $exe))
[xml]$config = '<configuration><appSettings/><startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/></startup></configuration>'
$referenzen = @()
if ($EsapiOrdner) {
    $EsapiOrdner = (Resolve-Path -LiteralPath $EsapiOrdner).ProviderPath
    $PdOrdner = (Resolve-Path -LiteralPath $PdOrdner).ProviderPath
    $referenzen = @(
        (Join-Path $EsapiOrdner 'VMS.TPS.Common.Model.API.dll'),
        (Join-Path $EsapiOrdner 'VMS.TPS.Common.Model.Types.dll'),
        (Join-Path $PdOrdner 'VMS.DV.PD.Scripting.dll'),
        (Join-Path $PdOrdner 'VMS.CA.Scripting.dll')
    )
    foreach ($datei in $referenzen) {
        if ((Get-Item -LiteralPath $datei).VersionInfo.FileVersion -notlike '18.0.*') {
            throw ('Fuer Version 18.0 fehlt die passende Referenz: ' + (Split-Path $datei -Leaf))
        }
        $compilerArgs += '/reference:' + $datei
    }
    $compilerArgs += '/reference:' + (Join-Path $framework 'WPF\WindowsBase.dll')
    $compilerArgs += '/define:VARIAN'
    $setting = $config.CreateElement('add')
    $setting.SetAttribute('key', 'AssemblyPath')
    $setting.SetAttribute('value', ($PdOrdner.TrimEnd('\') + '\'))
    $null = $config.SelectSingleNode('/configuration/appSettings').AppendChild($setting)
}

$compilerArgs += $quelle
Set-Content -LiteralPath $log -Value ($compiler + ' ' + ($compilerArgs -join ' ')) -Encoding UTF8
& $compiler @compilerArgs 2>&1 | Tee-Object -FilePath $log -Append | Out-Host
if ($LASTEXITCODE -ne 0) { throw ('Compilerfehler. Protokoll: ' + $log) }

# Auf gemeldete Dateien nicht zugreifen.
Start-Sleep -Seconds 8
$alarme = Get-WinEvent -FilterHashtable @{LogName='Application'; Id=42; StartTime=$startzeit} -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like 'Sophos*' -and $_.Message -like ('*' + $exe + '*') }
if ($alarme) { throw 'Endpoint-Schutz meldet das Kompilat. Build abgebrochen.' }

$config.Save($exe + '.config')
foreach ($datei in $referenzen | Where-Object { (Split-Path $_ -Leaf) -in @('VMS.CA.Scripting.dll','VMS.DV.PD.Scripting.dll') }) {
    Copy-Item -LiteralPath $datei -Destination $ziel
}
$manifest = [ordered]@{
    erstellt = $startzeit.ToString('o')
    compiler = (Get-Item -LiteralPath $compiler).VersionInfo.FileVersion
    aufruf = @($compiler) + $compilerArgs
    quelltext_sha256 = (Get-FileHash -LiteralPath $quelle).Hash
    credentials_embedded = $false
    referenzen = @($referenzen | ForEach-Object { [ordered]@{name=(Split-Path $_ -Leaf); version=(Get-Item -LiteralPath $_).VersionInfo.FileVersion} })
    dateien = @(Get-ChildItem -File -LiteralPath $ziel | ForEach-Object { [ordered]@{name=$_.Name; bytes=$_.Length; sha256=(Get-FileHash -LiteralPath $_.FullName).Hash} })
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $ziel 'build-manifest.json') -Encoding UTF8
Write-Output $exe
