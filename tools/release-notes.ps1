<#
.SYNOPSIS
  Build the Markdown body for a Launcher Hub GitHub release.

.DESCRIPTION
  Reads the version from src\Core\HubInfo.cs, hashes the files that actually
  exist under dist\, describes whether the installer is Authenticode-signed,
  and renders docs\RELEASE_NOTES.md. Missing files are skipped rather than
  rendered as broken links, so the same script serves a full release and a
  draft build that only produced some assets.

  Chinese user-facing strings live in docs\release-notes.strings.json. This
  script stays ASCII-only because Windows PowerShell 5.1 reads a UTF-8 file
  without a BOM as ANSI, which would corrupt every literal here.

.EXAMPLE
  .\tools\release-notes.ps1 -Version 0.15.0 -Tag v0.15.0 -Output dist\release-notes.md

.EXAMPLE
  .\tools\release-notes.ps1 -Draft -Output release-notes.md
#>
param(
    [string]$Version = '',
    [string]$Tag = '',
    [string]$Repository = '',
    [string]$Output = '',
    [string]$Range = '',
    [switch]$Draft,
    [switch]$NoChanges
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Get-HubVersion {
    $hubInfo = Join-Path $root 'src\Core\HubInfo.cs'
    $text = [IO.File]::ReadAllText($hubInfo, [Text.Encoding]::UTF8)
    if ($text -match 'Version\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"') { return $Matches[1] }
    throw "cannot read the version from $hubInfo"
}

function Get-RepositorySlug {
    if ($Repository) { return $Repository }
    $remote = (& git -C $root config --get remote.origin.url 2>$null | Out-String).Trim()
    if ($remote -match 'github\.com[:/](?<owner>[^/]+)/(?<repo>[^/.]+?)(?:\.git)?$') {
        return ($Matches['owner'] + '/' + $Matches['repo'])
    }
    return 'xgs87762GH/launcher-hub'
}

function Get-Sha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-SizeText {
    param([long]$Length)
    if ($Length -ge 1GB) { return ('{0:N2} GB' -f ($Length / 1GB)) }
    if ($Length -ge 1MB) { return ('{0:N2} MB' -f ($Length / 1MB)) }
    return ('{0:N1} KB' -f ($Length / 1KB))
}

function Get-SignatureInfo {
    param([string]$Path)
    $result = [pscustomobject]@{
        Signed  = $false
        Subject = ''
        Status  = 'NotSigned'
    }
    if (-not (Test-Path -LiteralPath $Path)) { return $result }
    try {
        $signature = Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop
        if ($signature.SignerCertificate) {
            $result.Signed = $true
            $result.Subject = $signature.SignerCertificate.Subject
            $result.Status = [string]$signature.Status
        }
    }
    catch {
        $result.Status = 'Error'
    }
    return $result
}

function Read-Strings {
    $path = Join-Path $root 'docs\release-notes.strings.json'
    if (Test-Path -LiteralPath $path) {
        return ([IO.File]::ReadAllText($path, [Text.Encoding]::UTF8) | ConvertFrom-Json)
    }
    return [pscustomobject]@{
        tableHeader = "| File | Description | Size | SHA-256 |`n|---|---|---|---|"
        assets = [pscustomobject]@{ setup = 'Installer'; portable = 'Portable'; avaloniaWin = 'Avalonia preview (Windows x64)'; avaloniaLinux = 'Avalonia preview (Linux x64)'; avaloniaMac = 'Avalonia preview (macOS arm64)'; checksums = 'Checksums' }
        assetNotes = [pscustomobject]@{ setup = 'Recommended.'; portable = 'Unzip and run.'; avaloniaWin = 'Avalonia preview, requires .NET 10 runtime.'; avaloniaLinux = 'Avalonia preview, requires .NET 10 runtime.'; avaloniaMac = 'Avalonia preview, requires .NET 10 runtime.'; checksums = 'SHA-256 list.' }
        signing = [pscustomobject]@{
            signed = 'The installer is Authenticode-signed ({subject}).'
            unsigned = 'The installer is not Authenticode-signed.'
            portableSigned = 'The executables inside the portable zip are signed.'
            portableUnsigned = 'The executables inside the portable zip are unsigned.'
        }
        noChanges = '- No changes recorded.'
        noChangesSkipped = '- Change list was not generated.'
    }
}

if (-not $Version) { $Version = Get-HubVersion }
$repo = Get-RepositorySlug
if (-not $Tag) { $Tag = if ($Draft) { 'draft' } else { 'v' + $Version } }
if (-not $Output) { $Output = Join-Path $root 'dist\release-notes.md' }
$strings = Read-Strings

$dist = Join-Path $root 'dist'
$setupName = 'launcher-hub-' + $Version + '-setup.exe'
$portableName = 'launcher-hub-' + $Version + '-portable.zip'
$checksumsName = 'SHA256SUMS.txt'

$assets = New-Object System.Collections.ArrayList
$specs = @(
    @{ Name = $setupName; Label = $strings.assets.setup; Note = $strings.assetNotes.setup },
    @{ Name = $portableName; Label = $strings.assets.portable; Note = $strings.assetNotes.portable }
)
foreach ($rid in @(
    @{ Rid = 'win-x64'; Key = 'avaloniaWin' },
    @{ Rid = 'linux-x64'; Key = 'avaloniaLinux' },
    @{ Rid = 'osx-arm64'; Key = 'avaloniaMac' }
)) {
    $name = 'launcher-hub-' + $Version + '-avalonia-' + $rid.Rid + '.zip'
    $label = [string]$strings.assets.PSObject.Properties[$rid.Key].Value
    $note = [string]$strings.assetNotes.PSObject.Properties[$rid.Key].Value
    if (-not $label) { $label = 'Avalonia preview (' + $rid.Rid + ')' }
    if (-not $note) { $note = 'Requires .NET 10 runtime.' }
    $specs += @{ Name = $name; Label = $label; Note = $note }
}
$specs += @{ Name = $checksumsName; Label = $strings.assets.checksums; Note = $strings.assetNotes.checksums }
foreach ($spec in $specs) {
    $file = Join-Path $dist $spec.Name
    if (-not (Test-Path -LiteralPath $file)) {
        Write-Warning ('asset missing, skipped: ' + $spec.Name)
        continue
    }
    $item = Get-Item -LiteralPath $file
    [void]$assets.Add([pscustomobject]@{
        Name   = $spec.Name
        Label  = $spec.Label
        Note   = $spec.Note
        Path   = $item.FullName
        Size   = $item.Length
        Sha256 = Get-Sha256 -Path $item.FullName
    })
}

if ($assets.Count -eq 0) { throw "no release assets found under $dist" }

$rows = New-Object System.Collections.ArrayList
foreach ($asset in $assets) {
    $link = '[' + $asset.Name + '](https://github.com/' + $repo + '/releases/download/' + $Tag + '/' + $asset.Name + ')'
    [void]$rows.Add('| ' + $link + ' | ' + $asset.Note + ' | ' + (Get-SizeText -Length $asset.Size) + ' | `' + $asset.Sha256 + '` |')
}
$assetTable = $strings.tableHeader + "`n" + ($rows -join "`n")

$setupPath = Join-Path $dist $setupName
$setupSignature = Get-SignatureInfo -Path $setupPath
$portableSignature = Get-SignatureInfo -Path (Join-Path $root 'bin\hub.exe')
if ($setupSignature.Signed) {
    $signingNote = $strings.signing.signed.Replace('{subject}', $setupSignature.Subject).Replace('{status}', $setupSignature.Status)
}
else {
    $signingNote = $strings.signing.unsigned
}
if ($portableSignature.Signed) {
    $signingNote = $signingNote + ' ' + $strings.signing.portableSigned
}
else {
    $signingNote = $signingNote + ' ' + $strings.signing.portableUnsigned
}

$changes = ''
$compare = 'https://github.com/' + $repo + '/commits/' + $Tag
if (-not $NoChanges) {
    if (-not $Range) {
        # Prefer the parent of the tag being documented, so a release built
        # after the tag exists still lists only what changed since the previous
        # release.ps1 renders the notes before it creates the tag, so never
        # ask git to describe a tag that does not exist yet.
        $previous = ''
        $tagExists = (& git -C $root tag --list $Tag | Out-String).Trim()
        if ($tagExists) {
            $previous = (& git -C $root describe --tags --abbrev=0 --match 'v[0-9]*' ($Tag + '^') 2>$null | Out-String).Trim()
        }
        if (-not $previous) {
            $previous = (& git -C $root tag --list 'v[0-9]*' --sort=-v:refname |
                Where-Object { $_ -ne $Tag } |
                Select-Object -First 1)
            if ($previous) { $previous = ([string]$previous).Trim() }
        }
        if ($previous -and $previous -ne $Tag) {
            $Range = $previous + '..HEAD'
            $compare = 'https://github.com/' + $repo + '/compare/' + $previous + '...' + $Tag
        }
        else {
            $Range = 'HEAD'
        }
    }
    $changes = (& git -C $root log $Range --no-merges --pretty=format:'- %s' 2>$null | Out-String).Trim()
    if (-not $changes) { $changes = $strings.noChanges }
}
else {
    $changes = $strings.noChangesSkipped
}

$templatePath = Join-Path $root 'docs\RELEASE_NOTES.md'
$text = [IO.File]::ReadAllText($templatePath, [Text.Encoding]::UTF8)
$text = $text.Replace('{{VERSION}}', $Version)
$text = $text.Replace('{{ASSETS}}', $assetTable)
$text = $text.Replace('{{SIGNING}}', $signingNote)
$text = $text.Replace('{{CHANGES}}', $changes)
$text = $text.Replace('{{COMPARE}}', $compare)

$outputPath = [IO.Path]::GetFullPath($Output)
$outputDir = [IO.Path]::GetDirectoryName($outputPath)
if ($outputDir -and -not (Test-Path -LiteralPath $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}
[IO.File]::WriteAllText($outputPath, $text + "`n", (New-Object System.Text.UTF8Encoding($false)))

Write-Host ('release notes: ' + $outputPath)
Write-Host ('version      : ' + $Version)
Write-Host ('tag          : ' + $Tag)
Write-Host ('assets       : ' + $assets.Count)
Write-Host ('signed       : ' + $setupSignature.Signed)
