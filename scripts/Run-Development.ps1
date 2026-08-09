[CmdletBinding()]
param([switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'artifacts\unpackaged'
$executable = Join-Path $output 'SteamStation.exe'
if (-not $NoBuild) {
    $project = Join-Path $root 'src\SteamStation.App\SteamStation.App.csproj'
    & dotnet publish $project -c Debug -p:Platform=x64 -o $output
    if ($LASTEXITCODE -ne 0) { throw "Development publish failed with exit code $LASTEXITCODE." }
    $projectXml = [xml][IO.File]::ReadAllText($project)
    $targetFramework = [string]($projectXml.Project.PropertyGroup.TargetFramework | Select-Object -First 1)
    $runtimeIdentifier = [string]($projectXml.Project.PropertyGroup.RuntimeIdentifier | Select-Object -First 1)
    $xamlOutput = Join-Path (Split-Path $project) "bin\x64\Debug\$targetFramework\$runtimeIdentifier"
    foreach ($resourceName in @('App.xbf', 'MainPage.xbf', 'MainWindow.xbf', 'SteamStation.pri')) {
        Copy-Item -LiteralPath (Join-Path $xamlOutput $resourceName) -Destination $output -Force
    }
    Copy-Item -LiteralPath (Join-Path $xamlOutput 'Assets') -Destination $output -Recurse -Force
    foreach ($helperName in @('createdump.exe', 'RestartAgent.exe')) {
        $helper = Join-Path $output $helperName
        if (Test-Path -LiteralPath $helper) { Remove-Item -LiteralPath $helper -Force }
    }
}
if (-not (Test-Path -LiteralPath $executable)) { throw 'Development build is missing. Run without -NoBuild first.' }
Start-Process -FilePath $executable -WorkingDirectory $output
