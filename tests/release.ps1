<#
.SYNOPSIS
  Regression tests for the signing and release tooling.

.DESCRIPTION
  These tests stay offline: the certificate is generated locally, signing uses
  -NoTimestamp, and the release-notes renderer reads the artifacts already in
  dist\. Nothing here pushes a tag or talks to GitHub.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$passed = 0
$failed = 0

function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) {
        $script:passed++
        Write-Host ('  PASS  ' + $Name)
    }
    else {
        $script:failed++
        Write-Host ('  FAIL  ' + $Name + $(if ($Detail) { '  ' + $Detail } else { '' }))
    }
}

function Test-Parse {
    param([string]$Path)
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    return ($errors.Count -eq 0)
}

Write-Host 'release tooling'

$sign = Join-Path $root 'tools\sign.ps1'
$notes = Join-Path $root 'tools\release-notes.ps1'
$release = Join-Path $root 'tools\release.ps1'
$workflow = Join-Path $root '.github\workflows\release.yml'

Check 'sign.ps1 exists' (Test-Path $sign) $sign
Check 'release-notes.ps1 exists' (Test-Path $notes) $notes
Check 'release.ps1 exists' (Test-Path $release) $release
Check 'release workflow exists' (Test-Path $workflow) $workflow
Check 'sign.ps1 parses' (Test-Parse $sign)
Check 'release-notes.ps1 parses' (Test-Parse $notes)
Check 'release.ps1 parses' (Test-Parse $release)
Check 'make-portable.ps1 parses' (Test-Parse (Join-Path $root 'tools\make-portable.ps1'))
Check 'build.ps1 exposes -Sign' ((Get-Content (Join-Path $root 'build.ps1') -Raw) -match '\[switch\]\$Sign')

$text = Get-Content $workflow -Raw
Check 'workflow fires on v tags' ($text -match "tags:\s*\[`"v\*`"\]")
Check 'workflow accepts signing secrets' ($text -match 'SIGN_PFX_BASE64')
Check 'workflow falls back to hiddify secret names' ($text -match 'WINDOWS_SIGNING_KEY')
Check 'workflow verifies signatures' ($text -match 'VerifyOnly -RequireSigned')
Check 'workflow refreshes a draft release' ($text -match 'Publish draft build' -and $text -match '--prerelease')
Check 'workflow runs release tests' ($text -match 'tests\\release.ps1')
Check 'workflow builds the Avalonia solution' ($text -match 'Build Avalonia solution' -and $text -match 'LauncherHub\.slnx')
Check 'workflow tests the Avalonia projects' ($text -match 'Avalonia Core tests' -and $text -match 'Avalonia App tests')
Check 'workflow publishes Avalonia bundles' ($text -match 'Publish Avalonia preview bundles' -and $text -match 'launcher-hub-\*-avalonia-\*\.zip')

$temp = Join-Path ([IO.Path]::GetTempPath()) ('lh-release-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp -Force | Out-Null
$cert = $null
try {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert `
        -Subject 'CN=Launcher Hub Release Test' `
        -CertStoreLocation Cert:\CurrentUser\My `
        -KeyExportPolicy Exportable `
        -NotAfter (Get-Date).AddDays(2)
    Check 'test certificate created' ($null -ne $cert)

    $password = 'release-test-' + [guid]::NewGuid().ToString('N')
    $pfx = Join-Path $temp 'test.pfx'
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $secure | Out-Null
    Check 'test pfx exported' (Test-Path $pfx)

    & $sign -CheckOnly -PfxPath $pfx -Password $password -NoTimestamp | Out-Null
    Check 'signing preflight accepts pfx' ($LASTEXITCODE -eq 0)

    $copy = Join-Path $temp 'hub-cli.exe'
    Copy-Item -LiteralPath (Join-Path $root 'bin\hub-cli.exe') -Destination $copy -Force
    & $sign -Path $copy -PfxPath $pfx -Password $password -Description 'Launcher Hub Test' -NoTimestamp -Force | Out-Null
    Check 'signs a copy' ($LASTEXITCODE -eq 0)
    $signature = Get-AuthenticodeSignature -LiteralPath $copy
    Check 'signature has a signer' ($null -ne $signature.SignerCertificate)
    Check 'signature thumbprint matches' ($signature.SignerCertificate.Thumbprint -eq $cert.Thumbprint)

    # -AllowUnsigned is the explicit escape hatch for a build that intentionally
    # ships without a certificate. It must not require a PFX or a signature.
    $plain = Join-Path $temp 'plain.exe'
    Copy-Item -LiteralPath (Join-Path $root 'bin\hub-cli.exe') -Destination $plain -Force
    & $sign -Path $plain -AllowUnsigned 2>$null | Out-Null
    Check 'allow-unsigned accepts an unsigned binary' ($LASTEXITCODE -eq 0)

    & $sign -Path $copy -VerifyOnly -RequireSigned | Out-Null
    Check 'verify-only accepts a signed file' ($LASTEXITCODE -eq 0)

    $unsigned = Join-Path $temp 'unsigned.exe'
    [IO.File]::WriteAllText($unsigned, 'not a portable executable')
    $unsignedRejected = $false
    try {
        & $sign -Path $unsigned -VerifyOnly -RequireSigned 2>$null | Out-Null
    }
    catch {
        $unsignedRejected = $true
    }
    Check 'verify-only detects an unsigned file' $unsignedRejected
}
finally {
    if ($cert) {
        Remove-Item -LiteralPath ('Cert:\CurrentUser\My\' + $cert.Thumbprint) -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

$version = $null
$hubInfo = Get-Content (Join-Path $root 'src\Core\HubInfo.cs') -Raw
if ($hubInfo -match 'Version\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"') { $version = $Matches[1] }
Check 'version can be read' ($null -ne $version) $version
$releaseText = Get-Content $release -Raw
Check 'release.ps1 bumps Avalonia VersionPrefix' ($releaseText -match 'Directory\.Build\.props' -and $releaseText -match 'VersionPrefix')
Check 'release.ps1 builds the Avalonia installer payload' ($releaseText -match 'publish-avalonia\.ps1' -and $releaseText -match 'AvaloniaZip')
$props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
Check 'Avalonia VersionPrefix matches HubInfo' ($null -ne $version -and $props -match ('<VersionPrefix>' + [regex]::Escape($version) + '</VersionPrefix>'))

if ($version) {
    $notesPath = Join-Path ([IO.Path]::GetTempPath()) ('lh-notes-' + [guid]::NewGuid().ToString('N') + '.md')
    try {
        # No -NoChanges: release.ps1 renders the notes before the tag exists, so
        # this exercises the "tag not created yet" path that used to abort on
        # `git describe vX.Y.Z^`.
        & $notes -Version $version -Tag ('v' + $version) -Output $notesPath | Out-Null
        Check 'release notes render' ($LASTEXITCODE -eq 0 -and (Test-Path $notesPath))
        $rendered = Get-Content $notesPath -Raw -Encoding UTF8
        Check 'notes contain the version' ($rendered -match ('# Launcher Hub ' + [regex]::Escape($version)))
        Check 'notes contain a download table' ($rendered -match 'SHA-256' -and $rendered -match '\|\s*---')
        Check 'notes contain a SHA-256 value' ($rendered -match '[0-9a-f]{64}')
        Check 'notes name the installer' ($rendered -match 'launcher-hub-.*-setup\.exe')
        Check 'notes explain the signature state' ($rendered -match 'Authenticode')
        Check 'notes resolve changes without the tag' ($rendered -match '(?m)^- ' -and $rendered -notmatch 'fatal:')
    }
    finally {
        Remove-Item -LiteralPath $notesPath -Force -ErrorAction SilentlyContinue
    }

    # release.ps1 calls the renderer before it creates the tag, so this path must
    # not run `git describe <tag>^` for a tag that does not exist yet.
    $changesPath = Join-Path ([IO.Path]::GetTempPath()) ('lh-notes-changes-' + [guid]::NewGuid().ToString('N') + '.md')
    try {
        & $notes -Version $version -Tag 'v0.0.0-test-missing' -Output $changesPath | Out-Null
        Check 'release notes render before the tag exists' ($LASTEXITCODE -eq 0 -and (Test-Path $changesPath))
        if (Test-Path $changesPath) {
            $withChanges = Get-Content $changesPath -Raw -Encoding UTF8
            Check 'notes contain a change list' ($withChanges -match '(?m)^- ')
            Check 'notes contain no git error' ($withChanges -notmatch 'fatal:')
        }
    }
    finally {
        Remove-Item -LiteralPath $changesPath -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ('result: {0} passed, {1} failed' -f $passed, $failed)
if ($failed -gt 0) { exit 1 }
Write-Host 'RESULT ok'
exit 0
