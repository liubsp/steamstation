[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackageDirectory
)

$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$certificate = Get-ChildItem -LiteralPath $directory -Filter 'SteamStation-Development.cer' -File | Select-Object -First 1
$package = Get-ChildItem -LiteralPath $directory -Filter '*.msix' -File | Select-Object -First 1
if (-not $certificate -or -not $package) { throw 'The signed MSIX and public development certificate must be in the selected directory.' }

$answer = Read-Host 'Trust this SteamStation development certificate for your Windows account and install the package? Type YES to continue'
if ($answer -cne 'YES') { Write-Host 'Installation cancelled. No changes were made.'; return }

$store = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPeople', 'CurrentUser')
try {
    $store.Open('ReadWrite')
    $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificate.FullName)
    $store.Add($cert)
}
finally { $store.Dispose() }

$dependencies = @(Get-ChildItem -LiteralPath (Join-Path $directory 'Dependencies\x64') -Filter '*.msix' -File -ErrorAction SilentlyContinue)
Add-AppxPackage -Path $package.FullName -DependencyPath $dependencies.FullName
Write-Host 'SteamStation was installed for the current Windows user.'
