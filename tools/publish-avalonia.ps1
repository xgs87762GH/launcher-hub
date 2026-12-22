# Publish the cross-platform Launcher Hub desktop app and CLI.
# Framework-dependent by default: the target machine needs the .NET 10 runtime.
# Pass -Runtime win-x64 / linux-x64 / osx-arm64 and -SelfContained for a standalone bundle.
param(
    [string]$Runtime = '',
    [switch]$SelfContained,
    [string]$DotNet = 'dotnet',
    [string]$Output = '',
    [switch]$NoRestore
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([IO.File]::ReadAllText((Join-Path $root 'src\Core\HubInfo.cs'))) -replace '(?s).*?Version\s*=\s*"([^"]+)".*', '$1'
if (-not $version) { throw 'cannot read version from HubInfo.cs' }
if (-not $Output) {
    $suffix = if ($Runtime) { $Runtime } else { 'portable' }
    $Output = Join-Path $root ("dist\launcher-hub-$version-avalonia-$suffix")
}
$appOut = Join-Path $Output 'app'
$cliOut = Join-Path $Output 'cli'
foreach ($dir in @($appOut, $cliOut)) {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}
$common = @('publish', '-c', 'Release', '-o')
$publishArgs = @('-p:DebugType=None', '-p:DebugSymbols=false')
if ($Runtime) { $publishArgs += @('-r', $Runtime) }
$publishArgs += @('--self-contained', $(if ($SelfContained) { 'true' } else { 'false' }))
if ($NoRestore) { $publishArgs += '--no-restore' }

& $DotNet @common $appOut (Join-Path $root 'src\LauncherHub.App\LauncherHub.App.csproj') @publishArgs
if ($LASTEXITCODE -ne 0) { throw "app publish failed ($LASTEXITCODE)" }
& $DotNet @common $cliOut (Join-Path $root 'src\LauncherHub.Cli\LauncherHub.Cli.csproj') @publishArgs
if ($LASTEXITCODE -ne 0) { throw "cli publish failed ($LASTEXITCODE)" }

# Native symbols shipped by SkiaSharp/HarfBuzzSharp are multi-megabyte package
# content and are not needed at runtime. Drop them so bundles stay lean.
foreach ($dir in @($appOut, $cliOut)) {
    if (Test-Path -LiteralPath $dir) {
        Get-ChildItem -LiteralPath $dir -Filter '*.pdb' -File | Remove-Item -Force
    }
}

$windowsTarget = if ($Runtime) { $Runtime -like 'win-*' } else { $env:OS -eq 'Windows_NT' }
$entry = if ($windowsTarget) { 'app\LauncherHub.exe' } else { 'app\LauncherHub' }
$cliEntry = if ($windowsTarget) { 'cli\launcher-hub.exe' } else { 'cli\launcher-hub' }
Write-Host "published $version to $Output"
Write-Host "app: $entry"
Write-Host "cli: $cliEntry"
