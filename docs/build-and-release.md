# Build and release

## Automated gate

From the SteamStation directory:

```powershell
dotnet restore .\SteamStation.sln
dotnet format .\SteamStation.sln --no-restore --verify-no-changes
dotnet test .\SteamStation.sln -c Release --no-restore
.\scripts\Verify-Repository.ps1
```

The repository verifier checks whitespace, exactly one executable project, and absence of prototype PowerShell references in runtime source.

## CI artifacts

GitHub Actions publishes two artifacts:

- `SteamStation-windows-x64-unsigned-ci`: an unsigned MSIX plus checksums. It is intentionally not presented as an installable release.
- `SteamStation-windows-x64-symbols`: PDB files from the Release publish directory.

The repository and CI contain no signing private key.

## Signed local release

Create or obtain a CurrentUser code-signing certificate whose subject matches the manifest publisher, `CN=SteamStation Development`, then run:

```powershell
.\scripts\Build-SignedRelease.ps1 -CertificateThumbprint <40-hex-thumbprint>
```

The script:

1. reads the expected package version from `Package.appxmanifest`;
2. publishes Release x64 and selects only the freshly written matching MSIX;
3. signs it with the supplied CurrentUser private key;
4. exports the public certificate next to the package;
5. temporarily trusts that certificate only while `signtool` and Authenticode require a `Valid` result, then removes the temporary trust it added;
6. verifies that the archive contains only `SteamStation.exe` as an executable; and
7. prints the package SHA-256 hash.

The output is under `src/SteamStation.App/AppPackages/SteamStation.App_<version>_x64_Test/`. Keep the `.msix` and `.cer` together. Do not distribute the private key.

## Installation lifecycle

Private packages require explicit certificate trust before installation. Upgrade or same-version repair preserves package-managed user data; uninstall removes the package and its package-managed data. See [Installation and recovery](installation-and-recovery.md).