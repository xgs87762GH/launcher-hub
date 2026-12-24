<#
.SYNOPSIS
  Cut a Launcher Hub release: bump the version, build, test, tag and push.

.DESCRIPTION
  One command replaces the manual sequence that used to be easy to get wrong:

    1. optionally bump the patch/minor/major component
    2. write the new version into HubInfo.cs, both AssemblyInfo.cs files and Directory.Build.props
    3. build the installer and the portable zip (Authenticode-signing them when
       a certificate is configured)
    4. run the smoke, dashboard, UI and installer regressions
    5. write SHA256SUMS.txt and a GitHub release-notes.md
    6. commit, create the annotated vX.Y.Z tag and push both to origin

  The GitHub Actions workflow publishes the release when the tag arrives. This
  script never talks to the GitHub API itself, so it works the same with or
  without gh installed.

  A release starts from a clean tree unless -Force is given. That keeps an
  accidental "release my half-finished work" out of the history.

.EXAMPLE
  .\tools\release.ps1 -Bump patch

.EXAMPLE
  .\tools\release.ps1 -Version 0.15.0 -Sign -SignThumbprint ABC123

.EXAMPLE
  .\tools\release.ps1 -Version 0.15.0 -NoPush
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [ValidateSet('', 'patch', 'minor', 'major')]
    [string]$Bump = '',

    [switch]$SkipTests,
    [switch]$NoBuild,
    [switch]$NoPush,
    [switch]$Force,

    [switch]$Sign,
    [string]$SignPfx,
    [string]$SignPassword,
    [string]$SignThumbprint
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$versionFiles = @(
    'src\Core\HubInfo.cs',
    'src\App\AssemblyInfo.cs',
    'src\Cli\AssemblyInfo.cs',
    'Directory.Build.props'
)

function Get-HubVersion {
    $hubInfo = Join-Path $root 'src\Core\HubInfo.cs'
    $text = [IO.File]::ReadAllText($hubInfo, [Text.Encoding]::UTF8)
    if ($text -match 'Version\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"') { return $Matches[1] }
    throw "cannot read the version from $hubInfo"
}

function Get-NextVersion {
    param([string]$Current, [string]$Part)
    $pieces = $Current.Split('.')
    $major = [int]$pieces[0]
    $minor = [int]$pieces[1]
    $patch = [int]$pieces[2]
    switch ($Part) {
        'major' { $major++; $minor = 0; $patch = 0 }
        'minor' { $minor++; $patch = 0 }
        'patch' { $patch++ }
    }
    return ('{0}.{1}.{2}' -f $major, $minor, $patch)
}

function Set-HubVersion {
    param([string]$NewVersion)

    foreach ($relative in $versionFiles) {
        $path = Join-Path $root $relative
        $text = [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8)
        $updated = [regex]::Replace($text, 'AssemblyVersion\("v?[0-9]+\.[0-9]+\.[0-9]+\.0"\)', ('AssemblyVersion("' + $NewVersion + '.0")'))
        $updated = [regex]::Replace($updated, 'AssemblyFileVersion\("v?[0-9]+\.[0-9]+\.[0-9]+\.0"\)', ('AssemblyFileVersion("' + $NewVersion + '.0")'))
        $updated = [regex]::Replace($updated, 'AssemblyInformationalVersion\("v?[0-9]+\.[0-9]+\.[0-9]+"\)', ('AssemblyInformationalVersion("' + $NewVersion + '")'))
        $updated = [regex]::Replace($updated, 'Version\s*=\s*"[0-9]+\.[0-9]+\.[0-9]+"', ('Version = "' + $NewVersion + '"'))
        $updated = [regex]::Replace($updated, '<VersionPrefix>[0-9]+\.[0-9]+\.[0-9]+</VersionPrefix>', ('<VersionPrefix>' + $NewVersion + '</VersionPrefix>'))
        if ($updated -eq $text) {
            Write-Warning ('version pattern not found, left unchanged: ' + $relative)
            continue
        }
        [IO.File]::WriteAllText($path, $updated, (New-Object System.Text.UTF8Encoding($false)))
        Write-Host ('  version ' + $relative + ' -> ' + $NewVersion)
    }

    $current = Get-HubVersion
    if ($current -ne $NewVersion) {
        throw ('version bump did not stick: HubInfo.cs still reports ' + $current)
    }
}

function Invoke-Native {
    param([string]$Label, [scriptblock]$Action)
    Write-Host ''
    Write-Host ('> ' + $Label)
    & $Action
    if ($LASTEXITCODE -ne 0) { throw ($Label + ' failed with exit code ' + $LASTEXITCODE) }
}

function Invoke-Git {
    param([string[]]$Arguments, [string]$Label)

    # Git writes progress and line-ending warnings to stderr. Under
    # $ErrorActionPreference='Stop' Windows PowerShell turns those warnings into
    # terminating NativeCommandError records even when the command succeeds, so
    # capture both streams and decide by exit code instead.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & git -C $root @Arguments 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($output) { $output | ForEach-Object { Write-Host ('  ' + $_) } }
    if ($code -ne 0) { throw ($Label + ' failed with exit code ' + $code) }
}

function Get-GitOutput {
    param([string[]]$Arguments, [string]$Label)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & git -C $root @Arguments 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($code -ne 0) {
        $text = (($output | Out-String).Trim())
        throw ($Label + ' failed with exit code ' + $code + ': ' + $text)
    }
    return (($output | Out-String).Trim())
}

function Invoke-Git {
    param([string[]]$Arguments, [string]$Label)

    # Git writes progress and line-ending warnings to stderr even on success.
    # Windows PowerShell turns that stderr into an ErrorRecord, and the script's
    # $ErrorActionPreference = 'Stop' would abort the release after the work is
    # already done. Capture both streams, then decide from the exit code alone.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & git -C $root @Arguments 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($output) { $output | ForEach-Object { Write-Host ('  ' + $_) } }
    if ($code -ne 0) { throw ($Label + ' failed with exit code ' + $code) }
}

function Get-GitOutput {
    param([string[]]$Arguments, [string]$Label)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & git -C $root @Arguments 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($code -ne 0) {
        $detail = ($output | Out-String).Trim()
        throw ($Label + ' failed with exit code ' + $code + ': ' + $detail)
    }
    return (($output | Out-String).Trim())
}

function Write-Checksums {
    param([string]$Version)
    $dist = Join-Path $root 'dist'
    $files = @(
        (Join-Path $dist ('launcher-hub-' + $Version + '-setup.exe')),
        (Join-Path $dist ('launcher-hub-' + $Version + '-portable.zip'))
    )
    foreach ($file in $files) {
        if (-not (Test-Path -LiteralPath $file)) { throw ('missing release asset: ' + $file) }
    }
    $lines = foreach ($file in $files) {
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        $hash + '  ' + (Split-Path -Leaf $file)
    }
    $target = Join-Path $dist 'SHA256SUMS.txt'
    [IO.File]::WriteAllLines($target, $lines, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ('  sums  ' + $target)
}

$current = Get-HubVersion
if ($Bump) {
    $Version = Get-NextVersion -Current $current -Part $Bump
}
if (-not $Version) { $Version = $current }
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') {
    throw ('invalid version: ' + $Version + ' (expected x.y.z)')
}
if ($Version -eq $current -and -not $Force) {
    throw ('version is already ' + $current + '; pass -Bump or -Version to cut a new release')
}

$status = Get-GitOutput -Arguments @('status', '--porcelain') -Label 'git status'
if ($status -and -not $Force) {
    Write-Host $status
    throw 'working tree is not clean; commit your changes first, or pass -Force to include them in the release commit'
}

if ($Version -ne $current) {
    Write-Host ('> bump ' + $current + ' -> ' + $Version)
    Set-HubVersion -NewVersion $Version
}

$doSign = $Sign -or $env:LAUNCHER_HUB_SIGN_PFX -or $env:LAUNCHER_HUB_SIGN_PFX_BASE64 -or $env:LAUNCHER_HUB_SIGN_THUMBPRINT
if (-not $NoBuild) {
    # The installer tests expect the self-contained Avalonia payload, matching CI.
    $payloadDir = Join-Path $root 'build\avalonia-installer-payload'
    $payloadZip = Join-Path $root 'build\avalonia-installer.zip'
    if (Test-Path -LiteralPath $payloadDir) { Remove-Item -LiteralPath $payloadDir -Recurse -Force }
    Invoke-Native -Label 'publish Avalonia installer payload' -Action {
        & (Join-Path $root 'tools\publish-avalonia.ps1') -Runtime 'win-x64' -SelfContained -DotNet 'dotnet' -Output $payloadDir | Out-Host
    }
    if (Test-Path -LiteralPath $payloadZip) { Remove-Item -LiteralPath $payloadZip -Force }
    Compress-Archive -Path (Join-Path $payloadDir '*') -DestinationPath $payloadZip -CompressionLevel Optimal

    $buildArgs = @{ Target = 'setup'; AvaloniaZip = $payloadZip }
    if ($doSign) {
        $buildArgs['Sign'] = $true
        if ($SignPfx) { $buildArgs['SignPfx'] = $SignPfx }
        if ($SignPassword) { $buildArgs['SignPassword'] = $SignPassword }
        if ($SignThumbprint) { $buildArgs['SignThumbprint'] = $SignThumbprint }
    }
    Invoke-Native -Label 'build installer' -Action { & (Join-Path $root 'build.ps1') @buildArgs | Out-Host }

    Invoke-Native -Label 'build portable zip' -Action {
        & (Join-Path $root 'tools\make-portable.ps1') -SkipBuild | Out-Host
    }
}

$setup = Join-Path $root ('dist\launcher-hub-' + $Version + '-setup.exe')
$portable = Join-Path $root ('dist\launcher-hub-' + $Version + '-portable.zip')
foreach ($file in @($setup, $portable)) {
    if (-not (Test-Path -LiteralPath $file)) { throw ('missing release asset: ' + $file) }
}

if (-not $SkipTests) {
    foreach ($test in @('tests\smoke.ps1', 'tests\dashboard.ps1', 'tests\ui.ps1', 'tests\installer.ps1', 'tests\release.ps1')) {
        $path = Join-Path $root $test
        if (-not (Test-Path -LiteralPath $path)) { throw ('missing test: ' + $path) }
        Invoke-Native -Label $test -Action { & $path | Out-Host }
    }
}

Write-Host ''
Write-Host '> checksums and release notes'
Write-Checksums -Version $Version
& (Join-Path $root 'tools\release-notes.ps1') -Version $Version -Tag ('v' + $Version) -Output (Join-Path $root 'dist\release-notes.md')
if ($LASTEXITCODE -ne 0) { throw 'release notes generation failed' }

$tag = 'v' + $Version
$message = 'release: Launcher Hub ' + $Version

Write-Host ''
Write-Host '> commit and tag'
Invoke-Git -Arguments @('add', '-A') -Label 'git add'
$staged = Get-GitOutput -Arguments @('diff', '--cached', '--name-only') -Label 'git diff --cached'
if ($staged) {
    Invoke-Git -Arguments @('commit', '-m', $message) -Label 'git commit'
}
else {
    Write-Host '  nothing staged; reusing the current commit'
}

$existingTag = Get-GitOutput -Arguments @('tag', '--list', $tag) -Label 'git tag --list'
if ($existingTag) {
    if (-not $Force) { throw ('tag ' + $tag + ' already exists; pass -Force to move it') }
    Invoke-Git -Arguments @('tag', '-d', $tag) -Label ('git tag -d ' + $tag)
}
Invoke-Git -Arguments @('tag', '-a', $tag, '-m', ('Launcher Hub ' + $Version)) -Label ('git tag ' + $tag)

if (-not $NoPush) {
    Write-Host ''
    Write-Host '> push'
    Invoke-Git -Arguments @('push', 'origin', 'HEAD') -Label 'git push of the branch'
    Invoke-Git -Arguments @('push', 'origin', $tag) -Label ('git push of ' + $tag)
}

$slug = 'xgs87762GH/launcher-hub'
$remote = Get-GitOutput -Arguments @('config', '--get', 'remote.origin.url') -Label 'git config remote.origin.url'
if ($remote -match 'github\.com[:/](?<owner>[^/]+)/(?<repo>[^/.]+?)(?:\.git)?$') {
    $slug = $Matches['owner'] + '/' + $Matches['repo']
}

Write-Host ''
Write-Host ('Launcher Hub ' + $Version + ' is tagged ' + $tag)
Write-Host ('  notes   : ' + (Join-Path $root 'dist\release-notes.md'))
Write-Host ('  release : https://github.com/' + $slug + '/releases/tag/' + $tag)
Write-Host ('  actions : https://github.com/' + $slug + '/actions')
if ($NoPush) { Write-Host '  pushed  : no (-NoPush)' }
