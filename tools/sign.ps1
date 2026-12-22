<#
.SYNOPSIS
  Authenticode-sign Launcher Hub executables, or verify their signatures.

.DESCRIPTION
  Signing is optional. Nothing in the build requires a certificate; when one is
  available the release pipeline signs bin\hub.exe, bin\hub-cli.exe,
  bin\uninstall.exe and the final setup.exe. Signing bin\* before build.ps1
  packs the installer matters: the payload zip embeds those exact bytes, so
  signing only setup.exe would leave an unsigned hub.exe inside the installer.

  Certificate material can come from, in order:
    - -PfxPath / -Password
    - -PfxBase64 / -Password
    - -Thumbprint (certificate already in CurrentUser\My or LocalMachine\My)
    - LAUNCHER_HUB_SIGN_PFX / LAUNCHER_HUB_SIGN_PFX_BASE64 /
      LAUNCHER_HUB_SIGN_PASSWORD / LAUNCHER_HUB_SIGN_THUMBPRINT

  With no material the script fails unless -AllowUnsigned is given, so a
  misconfigured CI secret cannot silently publish unsigned binaries.

.EXAMPLE
  .\tools\sign.ps1 -CheckOnly -PfxPath cert.pfx -Password $env:SIGN_PASSWORD

.EXAMPLE
  .\tools\sign.ps1 -Path bin\hub.exe,bin\hub-cli.exe -PfxPath cert.pfx -Password $env:SIGN_PASSWORD

.EXAMPLE
  .\tools\sign.ps1 -Path dist -VerifyOnly -RequireSigned
#>
[CmdletBinding()]
param(
    [string[]]$Path = @('dist'),

    [string]$PfxPath,
    [string]$PfxBase64,
    [string]$Password,
    [string]$Thumbprint,

    [string]$Description = 'Launcher Hub',
    [string]$TimestampUrl = 'http://timestamp.digicert.com',

    [switch]$NoTimestamp,
    [switch]$VerifyOnly,
    [switch]$RequireSigned,
    [switch]$AllowUnsigned,
    [switch]$Force,
    [switch]$SkipZip,
    [switch]$CheckOnly,
    [switch]$StrictChain
)

$ErrorActionPreference = 'Stop'
$script:TempPfx = $null
$script:HadError = $false

function Remove-TempPfx {
    if ($script:TempPfx -and (Test-Path -LiteralPath $script:TempPfx)) {
        Remove-Item -LiteralPath $script:TempPfx -Force -ErrorAction SilentlyContinue
    }
    $script:TempPfx = $null
}

function Write-Info([string]$Text) { Write-Host $Text }
function Write-Warn([string]$Text) { Write-Warning $Text }

function Find-SignTool {
    $candidates = @()
    if (${env:ProgramFiles(x86)}) {
        $candidates += Get-ChildItem -Path (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin\*\x64\signtool.exe') -ErrorAction SilentlyContinue
    }
    if ($env:ProgramFiles) {
        $candidates += Get-ChildItem -Path (Join-Path $env:ProgramFiles 'Windows Kits\10\bin\*\x64\signtool.exe') -ErrorAction SilentlyContinue
    }
    if ($candidates.Count -gt 0) {
        return ($candidates | Sort-Object FullName -Descending | Select-Object -First 1).FullName
    }
    $cmd = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

function Get-CertificateInfo {
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)

    return [pscustomobject]@{
        Subject    = $Certificate.Subject
        Thumbprint = $Certificate.Thumbprint
        NotBefore  = $Certificate.NotBefore
        NotAfter   = $Certificate.NotAfter
        HasKey     = $Certificate.HasPrivateKey
    }
}

function Resolve-SigningCertificate {
    $pfx = $PfxPath
    $b64 = $PfxBase64
    $pass = $Password
    $thumb = $Thumbprint

    if (-not $pfx -and -not $b64 -and -not $thumb -and $env:LAUNCHER_HUB_SIGN_PFX) {
        $pfx = $env:LAUNCHER_HUB_SIGN_PFX
    }
    if (-not $pfx -and -not $b64 -and -not $thumb -and $env:LAUNCHER_HUB_SIGN_PFX_BASE64) {
        $b64 = $env:LAUNCHER_HUB_SIGN_PFX_BASE64
    }
    if (-not $pass -and $env:LAUNCHER_HUB_SIGN_PASSWORD) {
        $pass = $env:LAUNCHER_HUB_SIGN_PASSWORD
    }
    if (-not $thumb -and $env:LAUNCHER_HUB_SIGN_THUMBPRINT) {
        $thumb = $env:LAUNCHER_HUB_SIGN_THUMBPRINT
    }

    if ($thumb) {
        foreach ($store in @('Cert:\CurrentUser\My', 'Cert:\LocalMachine\My')) {
            $cert = Get-ChildItem -Path $store -ErrorAction SilentlyContinue |
                Where-Object { $_.Thumbprint -eq $thumb } |
                Select-Object -First 1
            if ($cert) {
                if (-not $cert.HasPrivateKey) {
                    throw "certificate $thumb in $store has no private key; import the PFX with its key or use -PfxPath"
                }
                return [pscustomobject]@{
                    Kind        = 'store'
                    Path        = $null
                    Password    = $null
                    Thumbprint  = $cert.Thumbprint
                    Machine     = $store -like '*LocalMachine*'
                    Certificate = $cert
                    Info        = (Get-CertificateInfo $cert)
                }
            }
        }
        throw "code-signing certificate $thumb was not found in CurrentUser\My or LocalMachine\My"
    }

    if ($b64) {
        $bytes = [Convert]::FromBase64String($b64)
        $temp = Join-Path ([IO.Path]::GetTempPath()) ('launcher-hub-sign-' + [guid]::NewGuid().ToString('N') + '.pfx')
        [IO.File]::WriteAllBytes($temp, $bytes)
        $script:TempPfx = $temp
        $pfx = $temp
    }

    if ($pfx) {
        if (-not (Test-Path -LiteralPath $pfx)) { throw "PFX not found: $pfx" }
        if (-not $pass) { throw 'a PFX password is required; pass -Password or set LAUNCHER_HUB_SIGN_PASSWORD' }
        $resolvedPfx = (Resolve-Path -LiteralPath $pfx).Path
        $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
        $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList @($resolvedPfx, $pass, $flags)
        if (-not $cert.HasPrivateKey) { throw "PFX $pfx does not contain a private key" }
        return [pscustomobject]@{
            Kind        = 'pfx'
            Path        = (Resolve-Path -LiteralPath $pfx).Path
            Password    = $pass
            Thumbprint  = $cert.Thumbprint
            Machine     = $false
            Certificate = $cert
            Info        = (Get-CertificateInfo $cert)
        }
    }

    return $null
}

function Test-SignaturePresent {
    param([string]$FilePath)
    try {
        $sig = Get-AuthenticodeSignature -LiteralPath $FilePath -ErrorAction Stop
        return ($null -ne $sig.SignerCertificate -and $sig.Status -ne [System.Management.Automation.SignatureStatus]::NotSigned)
    }
    catch {
        return $false
    }
}

function Get-SignatureSummary {
    param([string]$FilePath)
    try {
        $sig = Get-AuthenticodeSignature -LiteralPath $FilePath -ErrorAction Stop
        if (-not $sig.SignerCertificate) {
            return [pscustomobject]@{ Status = 'NotSigned'; Subject = ''; Thumbprint = ''; Chain = '' }
        }
        return [pscustomobject]@{
            Status     = [string]$sig.Status
            Subject    = $sig.SignerCertificate.Subject
            Thumbprint = $sig.SignerCertificate.Thumbprint
            Chain      = $sig.Status
        }
    }
    catch {
        return [pscustomobject]@{ Status = 'Error'; Subject = ''; Thumbprint = ''; Chain = $_.Exception.Message }
    }
}

function Invoke-SignOne {
    param(
        [string]$SignTool,
        [string]$FilePath,
        [object]$Material
    )

    if (-not $Force -and (Test-SignaturePresent -FilePath $FilePath)) {
        Write-Info ("  signed already: " + $FilePath)
        return
    }

    $arguments = @('sign', '/fd', 'SHA256', '/d', $Description)
    if (-not $NoTimestamp) {
        $arguments += @('/td', 'SHA256', '/tr', $TimestampUrl)
    }
    if ($Material.Kind -eq 'pfx') {
        $arguments += @('/f', $Material.Path, '/p', $Material.Password)
    }
    else {
        $arguments += @('/sha1', $Material.Thumbprint, '/s', 'My')
        if ($Material.Machine) { $arguments += '/sm' }
    }
    $arguments += $FilePath

    Write-Info ("  sign  " + $FilePath)
    $ok = $false
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        $output = & $SignTool @arguments 2>&1
        if ($output) { $output | ForEach-Object { Write-Info ("    " + $_) } }
        if ($LASTEXITCODE -eq 0) { $ok = $true; break }
        Write-Warn ("  attempt $attempt failed for $FilePath; retrying")
        Start-Sleep -Seconds $attempt
    }
    if (-not $ok) { throw "failed to sign $FilePath" }

    if (-not (Test-SignaturePresent -FilePath $FilePath)) {
        throw "signtool reported success but no signature is present on $FilePath"
    }
}

function Invoke-SignZip {
    param(
        [string]$SignTool,
        [string]$ZipPath,
        [object]$Material
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('launcher-hub-sign-zip-' + [guid]::NewGuid().ToString('N'))
    $tmpZip = $tmp + '.zip'
    try {
        New-Item -ItemType Directory -Path $tmp -Force | Out-Null
        Write-Info ("  zip   " + $ZipPath)
        [IO.Compression.ZipFile]::ExtractToDirectory($ZipPath, $tmp)

        $files = @(Get-ChildItem -Path $tmp -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in @('.exe', '.dll', '.sys') })
        foreach ($file in $files) { Invoke-SignOne -SignTool $SignTool -FilePath $file.FullName -Material $Material }

        if (Test-Path -LiteralPath $tmpZip) { Remove-Item -LiteralPath $tmpZip -Force }
        [IO.Compression.ZipFile]::CreateFromDirectory(
            $tmp, $tmpZip,
            [IO.Compression.CompressionLevel]::Optimal,
            $false)
        Move-Item -LiteralPath $tmpZip -Destination $ZipPath -Force
    }
    finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $tmpZip -Force -ErrorAction SilentlyContinue
    }
}

function Get-TargetFiles {
    $result = New-Object System.Collections.ArrayList
    foreach ($p in $Path) {
        if (-not (Test-Path -LiteralPath $p)) {
            Write-Warn ("path not found, skip: " + $p)
            continue
        }
        $item = Get-Item -LiteralPath $p
        if ($item.PSIsContainer) {
            Get-ChildItem -LiteralPath $item.FullName -Recurse -File -ErrorAction SilentlyContinue |
                Where-Object {
                    $_.Extension -in @('.exe', '.dll', '.sys', '.msi', '.msix', '.appx') -or
                    ($_.Extension -eq '.zip' -and -not $SkipZip -and -not $VerifyOnly)
                } |
                ForEach-Object { [void]$result.Add($_) }
        }
        else {
            [void]$result.Add($item)
        }
    }
    return $result
}

$signTool = Find-SignTool
$material = Resolve-SigningCertificate

if ($CheckOnly) {
    if (-not $material) {
        if ($AllowUnsigned) {
            Write-Warn 'no signing certificate configured; builds will be unsigned'
            Remove-TempPfx
exit 0
        }
        throw 'no signing certificate configured. Pass -PfxPath/-Password or -Thumbprint, or set LAUNCHER_HUB_SIGN_PFX + LAUNCHER_HUB_SIGN_PASSWORD.'
    }
    $info = $material.Info
    Write-Info ("certificate: " + $info.Subject)
    Write-Info ("thumbprint : " + $info.Thumbprint)
    Write-Info ("valid      : " + $info.NotBefore.ToString('yyyy-MM-dd') + ' -> ' + $info.NotAfter.ToString('yyyy-MM-dd'))
    if (-not $signTool) {
        throw 'signtool.exe not found. Install the Windows SDK (Signing Tools) or run on a GitHub windows runner.'
    }
    if ($info.NotBefore -gt (Get-Date)) { throw "signing certificate is not valid before $($info.NotBefore)" }
    if ($info.NotAfter -lt (Get-Date)) { throw "signing certificate expired on $($info.NotAfter)" }
    Remove-TempPfx
exit 0
}

if (-not $signTool) {
    if ($VerifyOnly) { Write-Warn 'signtool.exe not found; falling back to Get-AuthenticodeSignature only' }
    elseif ($material) { throw 'signtool.exe not found. Install the Windows SDK (Signing Tools) or run on a GitHub windows runner.' }
}

try {
    if ($VerifyOnly) {
        $files = @(Get-TargetFiles)
        if ($files.Count -eq 0) { Write-Warn 'no files matched the verification paths'; Remove-TempPfx
exit 0 }
        $bad = 0
        foreach ($file in $files) {
            $summary = Get-SignatureSummary -FilePath $file.FullName
            $signed = ($summary.Status -ne 'NotSigned' -and $summary.Status -ne 'Error' -and $summary.Subject)
            if (-not $signed) { $bad++ }
            $line = '{0,-45} {1,-12} {2}' -f $file.Name, $summary.Status, $summary.Subject
            Write-Info $line
            if ($StrictChain -and $signTool) {
                & $signTool verify /pa /q $file.FullName 2>&1 | ForEach-Object { Write-Info ("    " + $_) }
                if ($LASTEXITCODE -ne 0) {
                    Write-Warn ("  chain verification failed: " + $file.FullName)
                    $bad++
                }
            }
        }
        if ($RequireSigned -and $bad -gt 0) {
            throw "$bad file(s) are not Authenticode-signed"
        }
        Write-Info 'signature verification finished'
        Remove-TempPfx
exit 0
    }

    if (-not $material) {
        if ($AllowUnsigned) {
            Write-Warn 'no signing certificate configured; skipping Authenticode signing'
            Remove-TempPfx
exit 0
        }
        throw 'no signing certificate configured. Pass -PfxPath/-Password or -Thumbprint, or set LAUNCHER_HUB_SIGN_PFX + LAUNCHER_HUB_SIGN_PASSWORD. Use -AllowUnsigned for an explicit unsigned build.'
    }

    $info = $material.Info
    Write-Info ("certificate: " + $info.Subject)
    Write-Info ("thumbprint : " + $info.Thumbprint)
    Write-Info ("valid      : " + $info.NotBefore.ToString('yyyy-MM-dd') + ' -> ' + $info.NotAfter.ToString('yyyy-MM-dd'))
    if ($info.NotAfter -lt (Get-Date)) { throw "signing certificate expired on $($info.NotAfter)" }

    $targets = @(Get-TargetFiles)
    if ($targets.Count -eq 0) { throw "no signable files matched: $($Path -join ', ')" }

    foreach ($target in $targets) {
        if ($target.Extension -eq '.zip' -and -not $SkipZip) {
            Invoke-SignZip -SignTool $signTool -ZipPath $target.FullName -Material $material
        }
        else {
            Invoke-SignOne -SignTool $signTool -FilePath $target.FullName -Material $material
        }
    }

    Write-Info ''
    Write-Info 'signature summary:'
    foreach ($target in $targets) {
        $summary = Get-SignatureSummary -FilePath $target.FullName
        Write-Info ('  {0,-45} {1,-12} {2}' -f $target.Name, $summary.Status, $summary.Thumbprint)
    }
    Write-Info 'Authenticode signing finished.'
    Remove-TempPfx
exit 0
}
finally {
    if ($script:TempPfx -and (Test-Path -LiteralPath $script:TempPfx)) {
        Remove-Item -LiteralPath $script:TempPfx -Force -ErrorAction SilentlyContinue
    }
}
