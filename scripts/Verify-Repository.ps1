[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$excludedDirectories = @('bin', 'obj', '.git', '.vs', 'artifacts', 'TestResults', 'AppPackages')
$textExtensions = @(
    '.cs', '.csproj', '.editorconfig', '.manifest', '.gitignore', '.json', '.md', '.props',
    '.ps1', '.sln', '.targets', '.xml', '.xaml', '.yaml', '.yml'
)

$files = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | Where-Object {
    $relative = $_.FullName.Substring($root.Length).TrimStart('\')
    $segments = $relative -split '\\'
    -not ($segments | Where-Object { $_ -in $excludedDirectories }) -and
    ($_.Name -in @('.editorconfig', '.gitignore') -or $_.Extension -in $textExtensions)
})

$failures = [Collections.Generic.List[string]]::new()
foreach ($file in $files) {
    $lineNumber = 0
    foreach ($line in [IO.File]::ReadLines($file.FullName)) {
        $lineNumber++
        if ($line -match '[ \t]+$') {
            $relative = $file.FullName.Substring($root.Length).TrimStart('\')
            $failures.Add("$relative`:$lineNumber has trailing whitespace")
        }
    }
}

$executableProjects = @(Get-ChildItem -LiteralPath $root -Recurse -Filter '*.csproj' -File | Where-Object {
    $_.FullName -notmatch '\\(bin|obj)\\' -and
    ([xml]([IO.File]::ReadAllText($_.FullName))).Project.PropertyGroup.OutputType -match '^(Exe|WinExe)$'
})
if ($executableProjects.Count -ne 1 -or $executableProjects[0].Name -ne 'SteamStation.App.csproj') {
    $failures.Add("Expected exactly one executable project, SteamStation.App; found $($executableProjects.FullName -join ', ')")
}

$runtimeFiles = @(
    Get-ChildItem -LiteralPath (Join-Path $root 'src') -Recurse -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.Extension -in @('.cs', '.csproj', '.xaml', '.xml') }
)
foreach ($file in $runtimeFiles) {
    $text = [IO.File]::ReadAllText($file.FullName)
    if ($text -match '(?i)(powershell(?:\.exe)?|tv-mode|\.ps1)') {
        $relative = $file.FullName.Substring($root.Length).TrimStart('\')
        $failures.Add("$relative contains a prohibited prototype PowerShell reference")
    }
}
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Error $_ }
    throw "Repository verification found $($failures.Count) whitespace issue(s)."
}

Write-Host "Repository verification passed for $($files.Count) text files, including untracked files."
