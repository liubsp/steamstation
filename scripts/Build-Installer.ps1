[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\SteamStation.App\SteamStation.App.csproj'
$payload = Join-Path $root 'artifacts\installer-payload'
$output = Join-Path $root 'artifacts\installer\SteamStation-Setup.exe'
$toolProject = Join-Path $root 'installer\InstallerTools.csproj'
$definition = Join-Path $root 'installer\SteamStation.iss'
$projectXml = [xml][IO.File]::ReadAllText($project)
$version = [string]($projectXml.Project.PropertyGroup.Version | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($version)) { throw 'SteamStation.App.csproj must define Version.' }

& dotnet restore $toolProject
if ($LASTEXITCODE -ne 0) { throw "Installer tool restore failed with exit code $LASTEXITCODE." }
& dotnet publish $project -c Release -p:Platform=x64 -o $payload
if ($LASTEXITCODE -ne 0) { throw "Application publish failed with exit code $LASTEXITCODE." }
$targetFramework = [string]($projectXml.Project.PropertyGroup.TargetFramework | Select-Object -First 1)
$runtimeIdentifier = [string]($projectXml.Project.PropertyGroup.RuntimeIdentifier | Select-Object -First 1)
$xamlOutput = Join-Path (Split-Path $project) "bin\x64\Release\$targetFramework\$runtimeIdentifier"
foreach ($resourceName in @('App.xbf', 'MainPage.xbf', 'MainWindow.xbf', 'SteamStation.pri')) {
    Copy-Item -LiteralPath (Join-Path $xamlOutput $resourceName) -Destination $payload -Force
}
Copy-Item -LiteralPath (Join-Path $xamlOutput 'Assets') -Destination $payload -Recurse -Force

foreach ($helperName in @('createdump.exe', 'RestartAgent.exe')) {
    $helper = Join-Path $payload $helperName
    if (Test-Path -LiteralPath $helper) { Remove-Item -LiteralPath $helper -Force }
}
$payloadExecutables = @(Get-ChildItem $payload -Recurse -Filter '*.exe' -File)
if ($payloadExecutables.Count -ne 1 -or $payloadExecutables[0].Name -ne 'SteamStation.exe') {
    throw "Expected only SteamStation.exe in the installed payload; found: $($payloadExecutables.Name -join ', ')"
}

$compiler = Join-Path $env:USERPROFILE '.nuget\packages\tools.innosetup\7.0.2\tools\ISCC.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw "Inno Setup compiler not found at $compiler." }
& $compiler /Qp "/DSourceDir=$payload" "/DMyAppVersion=$version" $definition
if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed with exit code $LASTEXITCODE." }
if (-not (Test-Path -LiteralPath $output)) { throw "Installer was not created at $output." }
$installer = Get-Item -LiteralPath $output
$hash = Get-FileHash -Algorithm SHA256 -LiteralPath $installer.FullName
Write-Host ''
Write-Host 'Installer created successfully:'
Write-Host $installer.FullName
Write-Host "SHA256: $($hash.Hash)"
