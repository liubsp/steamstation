[CmdletBinding()]
param([switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'artifacts\unpackaged'
$executable = Join-Path $output 'SteamStation.exe'
if (-not $NoBuild) {
    & dotnet publish (Join-Path $root 'src\SteamStation.App\SteamStation.App.csproj') -c Debug -p:Platform=x64 -o $output
    if ($LASTEXITCODE -ne 0) { throw "Development publish failed with exit code $LASTEXITCODE." }
    foreach ($helperName in @('createdump.exe', 'RestartAgent.exe')) {
        $helper = Join-Path $output $helperName
        if (Test-Path -LiteralPath $helper) { Remove-Item -LiteralPath $helper -Force }
    }
}
if (-not (Test-Path -LiteralPath $executable)) { throw 'Development build is missing. Run without -NoBuild first.' }
Start-Process -FilePath $executable