[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$excludedDirectories = @('bin', 'obj', '.git', '.vs', 'artifacts', 'TestResults')
$textExtensions = @(
    '.cs', '.csproj', '.editorconfig', '.gitignore', '.json', '.md', '.props',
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

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Error $_ }
    throw "Repository verification found $($failures.Count) whitespace issue(s)."
}

Write-Host "Repository verification passed for $($files.Count) text files, including untracked files."
