# Locate the Roslyn C# compiler (csc.exe).
#
# Dot-source this file, then call Find-Csc. It is shared by build.ps1 and the
# test harnesses so CI and a developer machine take the same path.
#
# Why vswhere first: a GitHub Actions windows-latest runner installs Visual
# Studio under "C:\Program Files\Microsoft Visual Studio\2022\Enterprise",
# which is neither the BuildTools nor the Community layout. vswhere reports
# every edition, including future ones, so the workflow does not depend on a
# hard-coded edition name.
#
# NOTE: this file is intentionally pure ASCII. PowerShell 5.1 reads a BOM-less
# UTF-8 script as ANSI (cp936), which breaks on non-ASCII characters.

function Find-Csc {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $found = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild `
            -find 'MSBuild\**\Bin\Roslyn\csc.exe' 2>$null | Select-Object -First 1
        if ($found -and (Test-Path $found)) { return $found }
    }

    $candidates = @(
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe')
    )
    foreach ($c in $candidates) { if (Test-Path $c) { return $c } }

    foreach ($base in @(
        (Join-Path $env:ProgramFiles 'Microsoft Visual Studio'),
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio'))) {
        if (-not (Test-Path $base)) { continue }
        $found = Get-ChildItem -Path $base -Filter csc.exe -Recurse -ErrorAction SilentlyContinue |
                 Where-Object { $_.FullName -like '*\Roslyn\csc.exe' } | Select-Object -First 1
        if ($found) { return $found.FullName }
    }

    throw 'csc.exe not found. Install Visual Studio Build Tools (Roslyn) or the .NET SDK.'
}
