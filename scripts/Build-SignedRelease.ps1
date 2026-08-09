[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Fa-f0-9]{40}$')]
    [string]$CertificateThumbprint
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\SteamStation.App\SteamStation.App.csproj'
$appPackages = Join-Path $root 'src\SteamStation.App\AppPackages'
$manifest = [xml][IO.File]::ReadAllText((Join-Path $root 'src\SteamStation.App\Package.appxmanifest'))
$version = $manifest.Package.Identity.Version
$expectedName = "SteamStation.App_${version}_x64.msix"
$certificate = Get-Item "Cert:\CurrentUser\My\$CertificateThumbprint"
if (-not $certificate.HasPrivateKey) { throw 'The selected certificate has no private key.' }

$buildStarted = [DateTime]::UtcNow.AddSeconds(-2)
& dotnet publish $project -c Release -p:Platform=x64 --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
$packages = @(Get-ChildItem $appPackages -Recurse -Filter $expectedName -File | Where-Object { $_.LastWriteTimeUtc -ge $buildStarted })
if ($packages.Count -ne 1) { throw "Expected one freshly published $expectedName; found $($packages.Count)." }
$package = $packages[0].FullName
$packageDirectory = $packages[0].DirectoryName

$signTool = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Recurse -Filter signtool.exe |
    Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
    Sort-Object FullName -Descending |
    Select-Object -First 1
if ($null -eq $signTool) { throw 'The x64 Windows SDK signtool was not found.' }

& $signTool.FullName sign /fd SHA256 /sha1 $certificate.Thumbprint /s My $package
if ($LASTEXITCODE -ne 0) { throw "Package signing failed with exit code $LASTEXITCODE." }
$publicCertificate = Join-Path $packageDirectory 'SteamStation-Development.cer'
Export-Certificate -Cert $certificate -FilePath $publicCertificate -Force | Out-Null

$temporaryTrust = [Collections.Generic.List[string]]::new()
try {
    foreach ($store in @('Cert:\CurrentUser\TrustedPeople', 'Cert:\CurrentUser\Root')) {
        $trustedPath = Join-Path $store $certificate.Thumbprint
        if (-not (Test-Path -LiteralPath $trustedPath)) {
            Import-Certificate -FilePath $publicCertificate -CertStoreLocation $store | Out-Null
            $temporaryTrust.Add($trustedPath)
        }
    }
    & $signTool.FullName verify /pa /all $package
    if ($LASTEXITCODE -ne 0) { throw "Package signature verification failed with exit code $LASTEXITCODE." }
    $signature = Get-AuthenticodeSignature -LiteralPath $package
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $certificate.Thumbprint) {
        throw "Package signature status is $($signature.Status), or its signer does not match."
    }
}
finally {
    foreach ($trustedPath in $temporaryTrust) { Remove-Item -LiteralPath $trustedPath -Force -ErrorAction SilentlyContinue }
}

$executables = @(tar -tf $package | Where-Object { $_ -match '(?i)\.exe$' })
if ($executables.Count -ne 1 -or $executables[0] -ne 'SteamStation.exe') {
    throw "Expected only SteamStation.exe in the package; found: $($executables -join ', ')"
}
Get-FileHash -Algorithm SHA256 -LiteralPath $package