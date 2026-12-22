<#
.SYNOPSIS
  Package Launcher Hub as a portable zip, and optionally sync it into an existing
  portable folder without touching that folder's data (apps/*.json, state/).

.DESCRIPTION
  Program, docs, sources and tests are replaced; the user's project list and
  settings are kept. That is the difference between "upgrade in place" and
  "drop a fresh unzip over your data".

  A running bin\hub.exe cannot be deleted, but Windows does allow renaming a
  running image. So the old exe is renamed aside first; the new build lands in
  bin\ and takes effect the next time the user starts the hub.

.EXAMPLE
  .\tools\make-portable.ps1

.EXAMPLE
  .\tools\make-portable.ps1 -TargetDir 'C:\Apps\launcher-hub'
#>
param(
    [string]$TargetDir = '',
    [switch]$SkipBuild,
    [switch]$Sign,
    [string]$SignPfx,
    [string]$SignPassword,
    [string]$SignThumbprint
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Get-HubVersion {
    $hubInfo = Join-Path $root 'src\Core\HubInfo.cs'
    $text = [IO.File]::ReadAllText($hubInfo, [Text.Encoding]::UTF8)
    if ($text -match 'Version\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"') { return $Matches[1] }
    throw "cannot read the version from $hubInfo"
}

$version = Get-HubVersion
Write-Host ("Launcher Hub " + $version)

if (-not $SkipBuild) {
    Write-Host '> build'
    $buildArgs = @{ Target = 'all' }
    if ($Sign) {
        $buildArgs['Sign'] = $true
        if ($SignPfx) { $buildArgs['SignPfx'] = $SignPfx }
        if ($SignPassword) { $buildArgs['SignPassword'] = $SignPassword }
        if ($SignThumbprint) { $buildArgs['SignThumbprint'] = $SignThumbprint }
    }
    & (Join-Path $root 'build.ps1') @buildArgs | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
}

# Everything the program needs. apps\ is filtered: user manifests are data.
# assets\ carries the app icon: bin\hub.ico is what the exe embeds, assets\hub.ico
# is the source of truth the smoke test compares against, so both ship.
$items = @(
    'bin', 'assets', 'docs', 'src', 'schema', 'tests', 'tools',
    'build.ps1', 'README.md', 'hub-cli.cmd', '.gitignore'
)

function Copy-Payload {
    param([string]$Destination, [switch]$KeepData)

    if (-not (Test-Path -LiteralPath $Destination)) {
        New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    }

    $dstBin = Join-Path $Destination 'bin'
    if (Test-Path -LiteralPath $dstBin) {
        # Leftover images from an earlier in-place upgrade become deletable once the
        # hub that owned them has exited; sweep them before doing anything else.
        Get-ChildItem -LiteralPath $dstBin -Filter 'hub.exe.running-*' -Force -ErrorAction SilentlyContinue |
            Remove-Item -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath (Join-Path $dstBin 'hub.exe')) {
        $running = @(Get-Process hub -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq (Join-Path $dstBin 'hub.exe') })
        if ($running.Count -gt 0) {
            $aside = Join-Path $dstBin ('hub.exe.running-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
            Rename-Item -LiteralPath (Join-Path $dstBin 'hub.exe') -NewName (Split-Path -Leaf $aside) -Force
            Write-Host ("  note: hub.exe was running; the old image is now " + (Split-Path -Leaf $aside))
            Write-Host ("        the new build takes effect the next time you start the hub")
        }
    }

    foreach ($item in $items) {
        $from = Join-Path $root $item
        $to = Join-Path $Destination $item
        if (-not (Test-Path -LiteralPath $from)) { continue }

        if (Test-Path -LiteralPath $from -PathType Container) {
            if ($item -eq 'bin') {
                # Only ship the programs. Test probes, logs and leftover images
                # also live in bin\ during development and must not leak into a
                # portable download.
                $null = New-Item -ItemType Directory -Path $to -Force
                $programs = @('hub.exe', 'hub-cli.exe', 'hub.ico')
                Get-ChildItem -LiteralPath $to -Force -ErrorAction SilentlyContinue |
                    Where-Object { $programs -notcontains $_.Name -and $_.Name -notlike 'hub.exe.running-*' } |
                    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
                foreach ($program in $programs) {
                    $source = Join-Path $from $program
                    if (Test-Path -LiteralPath $source) {
                        Copy-Item -LiteralPath $source -Destination (Join-Path $to $program) -Force
                    }
                }
                continue
            }
            if (Test-Path -LiteralPath $to) {
                Remove-Item -LiteralPath $to -Recurse -Force
            }
            # robocopy instead of Copy-Item "dir\*": PS 5.1 refuses to copy a single
            # directory onto a non-existent leaf and the error message is cryptic.
            $null = New-Item -ItemType Directory -Path $to -Force
            robocopy $from $to /E /NFL /NDL /NJH /NJS /NP /XF 'hub.exe.running-*' | Out-Null
            if ($LASTEXITCODE -ge 8) { throw ("robocopy failed for " + $item + " (exit " + $LASTEXITCODE + ")") }
        }
        else {
            Copy-Item -LiteralPath $from -Destination $to -Force
        }
    }

    # .NET build outputs under src\ and tests\ are not part of a portable folder.
    foreach ($tree in @('src', 'tests')) {
        $treePath = Join-Path $Destination $tree
        if (-not (Test-Path -LiteralPath $treePath)) { continue }
        Get-ChildItem -LiteralPath $treePath -Recurse -Directory -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq 'bin' -or $_.Name -eq 'obj' } |
            Sort-Object FullName -Descending |
            Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    }

    # Runtime leftovers under tests\ are gitignored; a portable folder should not
    # accumulate them either.
    foreach ($junk in @('tests\fixture\logs', 'tests\fixture\state')) {
        $path = Join-Path $Destination $junk
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
    $fixture = Join-Path $Destination 'tests\fixture'
    if (Test-Path -LiteralPath $fixture) {
        Get-ChildItem -LiteralPath $fixture -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in '.pid', '.out', '.err' } |
            Remove-Item -Force -ErrorAction SilentlyContinue
    }

    $appsTo = Join-Path $Destination 'apps'
    if (-not (Test-Path -LiteralPath $appsTo)) { New-Item -ItemType Directory -Path $appsTo -Force | Out-Null }
    # _template.json ships with the program (schema/docs drift would be confusing);
    # every other <id>.json is user data and survives an in-place upgrade.
    Copy-Item -LiteralPath (Join-Path $root 'apps\_template.json') -Destination $appsTo -Force
    if (-not $KeepData) {
        Get-ChildItem (Join-Path $root 'apps') -Filter *.json |
            Where-Object { $_.Name -ne '_template.json' } |
            ForEach-Object { Copy-Item $_.FullName $appsTo -Force }
        $stateTo = Join-Path $Destination 'state'
        if (-not (Test-Path -LiteralPath $stateTo)) { New-Item -ItemType Directory -Path $stateTo -Force | Out-Null }
        Copy-Item -LiteralPath (Join-Path $root 'state\settings.json') -Destination $stateTo -Force -ErrorAction SilentlyContinue
    }
}

# 1) portable zip (rebuilt from scratch so no stale file survives)
$dist = Join-Path $root 'dist'
if (-not (Test-Path -LiteralPath $dist)) { New-Item -ItemType Directory -Path $dist -Force | Out-Null }
$stage = Join-Path $env:TEMP ('lh-portable-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$zip = Join-Path $dist ("launcher-hub-" + $version + "-portable.zip")
try {
    Copy-Payload -Destination $stage
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
    Write-Host ("  zip  " + $zip)

    # -Sign covers the portable payload too: signing the zip extracts its PE
    # files, signs them and rebuilds the archive. Files already signed by the
    # build are skipped, so this is cheap when -Sign was used above.
    if ($Sign) {
        $signArgs = @{ Path = $zip; Description = 'Launcher Hub' }
        if ($SignPfx) { $signArgs['PfxPath'] = $SignPfx }
        if ($SignPassword) { $signArgs['Password'] = $SignPassword }
        if ($SignThumbprint) { $signArgs['Thumbprint'] = $SignThumbprint }
        Write-Host '> Authenticode sign portable payload'
        & (Join-Path $root 'tools\sign.ps1') @signArgs
        if ($LASTEXITCODE -ne 0) { throw 'portable signing failed' }
    }
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}

# 2) in-place upgrade of an existing portable folder: program yes, data no
if ($TargetDir) {
    if (-not (Test-Path -LiteralPath $TargetDir)) { throw "target not found: $TargetDir" }
    Write-Host ("> sync into " + $TargetDir + ' (apps + state kept)')
    Copy-Payload -Destination $TargetDir -KeepData
    $vi = (Get-Item (Join-Path $TargetDir 'bin\hub.exe')).VersionInfo
    Write-Host ("  exe  " + (Join-Path $TargetDir 'bin\hub.exe') + "  " + $vi.FileVersion)
}

Write-Host 'done'
# robocopy reports 1 for "files copied"; without this the CI step (which
# propagates $LASTEXITCODE) would fail even though the zip is complete.
exit 0
