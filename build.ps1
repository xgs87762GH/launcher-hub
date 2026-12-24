# Launcher Hub build script.
# No .NET SDK required: uses the Roslyn csc shipped with Visual Studio Build Tools
# plus .NET Framework 4.8, which is part of Windows.
#
#   .\build.ps1              build hub-cli.exe and hub.exe
#   .\build.ps1 -Target cli
#   .\build.ps1 -Target app
#
# NOTE: this file is intentionally pure ASCII. PowerShell 5.1 reads a BOM-less
# UTF-8 script as ANSI (cp936), which breaks on non-ASCII characters.
param(
    [ValidateSet('all', 'cli', 'app', 'setup')]
    [string]$Target = 'all',

    # Authenticode signing is opt-in. When -Sign is given, tools\sign.ps1 must
    # find a certificate (parameters, environment, or the user's certificate
    # store); a misconfigured signing setup fails the build instead of quietly
    # producing unsigned binaries.
    [switch]$Sign,
    [string]$SignPfx,
    [string]$SignPfxBase64,
    [string]$SignPassword,
    [string]$SignThumbprint,
    [string]$SignTimestampUrl,
    [switch]$NoTimestamp,
    [switch]$AllowUnsigned,

    # Optional Avalonia payload zip containing app\ and cli\. When supplied it is
    # embedded as avalonia.zip and installed as the default UI beside the classic
    # bin\hub.exe fallback.
    [string]$AvaloniaZip = ''
)

$doSetup = $Target -eq 'setup'
if ($doSetup) { $Target = 'all' }

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root 'bin'

. (Join-Path $root 'tools\find-csc.ps1')

$csc = Find-Csc
Write-Host "csc       : $csc"
Write-Host "framework : $framework"

$refs = @(
    (Join-Path $framework 'System.dll'),
    (Join-Path $framework 'System.Core.dll'),
    (Join-Path $framework 'System.Web.Extensions.dll'),
    (Join-Path $framework 'System.Net.Http.dll'),
    (Join-Path $framework 'System.Management.dll'),
    (Join-Path $framework 'System.IO.Compression.dll'),
    (Join-Path $framework 'System.Security.dll'),
    (Join-Path $framework 'Microsoft.CSharp.dll')
)

$coreSources = Get-ChildItem (Join-Path $root 'src\Core') -Filter *.cs -Recurse | Select-Object -ExpandProperty FullName
if (-not (Test-Path $out)) { New-Item -ItemType Directory -Path $out | Out-Null }

function Invoke-Csc {
    param([string]$OutFile, [string]$TargetKind, [string[]]$Sources, [string[]]$ExtraRefs, [string]$IconPath, [string[]]$ExtraArgs)

    # Every concatenation must be parenthesised: inside an array literal PowerShell's
    # comma operator binds tighter than '+', so '/target:' + $x would be split apart.
    $arguments = @(
        '/nologo',
        ('/target:' + $TargetKind),
        ('/out:' + $OutFile),
        '/langversion:latest',
        '/codepage:65001',
        '/optimize+'
    )
    foreach ($r in ($refs + $ExtraRefs)) { $arguments += ('/r:' + $r) }
    if ($IconPath -and (Test-Path $IconPath)) { $arguments += ('/win32icon:' + $IconPath) }
    foreach ($a in $ExtraArgs) { $arguments += $a }
    $arguments += $Sources

    Write-Host ""
    Write-Host ("> csc {0} {1}" -f $TargetKind, (Split-Path -Leaf $OutFile))

    # csc writes diagnostics to stderr; capture both streams without letting
    # ErrorActionPreference=Stop turn them into a terminating error.
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & $csc $arguments 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $prev

    if ($output) { $output | ForEach-Object { Write-Host ("  " + $_) } }
    if ($code -ne 0) { throw ("compile failed: {0} (exit {1})" -f $OutFile, $code) }
    Write-Host ("  ok  {0}" -f $OutFile)
}

function Get-SignArguments {
    $arguments = @{}
    if ($SignPfx) { $arguments['PfxPath'] = $SignPfx }
    if ($SignPfxBase64) { $arguments['PfxBase64'] = $SignPfxBase64 }
    if ($SignPassword) { $arguments['Password'] = $SignPassword }
    if ($SignThumbprint) { $arguments['Thumbprint'] = $SignThumbprint }
    if ($SignTimestampUrl) { $arguments['TimestampUrl'] = $SignTimestampUrl }
    if ($NoTimestamp) { $arguments['NoTimestamp'] = $true }
    if ($AllowUnsigned) { $arguments['AllowUnsigned'] = $true }
    return $arguments
}

function Invoke-SignArtifacts {
    param([string[]]$Files)

    if (-not $Sign) { return }
    $existing = @($Files | Where-Object { Test-Path -LiteralPath $_ })
    if ($existing.Count -eq 0) { return }

    $signArgs = Get-SignArguments
    $signArgs['Path'] = $existing
    $signArgs['Description'] = 'Launcher Hub'
    Write-Host ""
    Write-Host '> Authenticode sign'
    & (Join-Path $root 'tools\sign.ps1') @signArgs
    if ($LASTEXITCODE -ne 0) { throw 'Authenticode signing failed' }
}

if ($Sign) {
    $checkArgs = Get-SignArguments
    $checkArgs['CheckOnly'] = $true
    & (Join-Path $root 'tools\sign.ps1') @checkArgs
    if ($LASTEXITCODE -ne 0) { throw 'signing certificate preflight failed' }
}

if ($Target -eq 'all' -or $Target -eq 'cli') {
    $cliSources = $coreSources + (Get-ChildItem (Join-Path $root 'src\Cli') -Filter *.cs | Select-Object -ExpandProperty FullName)
    Invoke-Csc -OutFile (Join-Path $out 'hub-cli.exe') -TargetKind 'exe' -Sources $cliSources -ExtraRefs @() -IconPath (Join-Path $root 'assets\hub.ico')
}

if ($Target -eq 'all' -or $Target -eq 'app') {
    $appDir = Join-Path $root 'src\App'
    if (-not (Test-Path $appDir)) {
        Write-Host "skip GUI: src\App does not exist yet"
    } else {
        $appSources = $coreSources + (Get-ChildItem $appDir -Filter *.cs | Select-Object -ExpandProperty FullName)
        $appRefs = @(
            (Join-Path $framework 'System.Windows.Forms.dll'),
            (Join-Path $framework 'System.Drawing.dll')
        )
        $appExtra = @()
        $manifestPath = Join-Path $root 'assets\app.manifest'
        if (Test-Path $manifestPath) { $appExtra += ('/win32manifest:' + $manifestPath) }
        Invoke-Csc -OutFile (Join-Path $out 'hub.exe') -TargetKind 'winexe' -Sources $appSources -ExtraRefs $appRefs -IconPath (Join-Path $root 'assets\hub.ico') -ExtraArgs $appExtra
    }
}

# ship the icon next to the exe so tray/taskbar can load it at runtime
$iconSrc = Join-Path $root "assets\hub.ico"
if (Test-Path $iconSrc) { Copy-Item $iconSrc (Join-Path $out "hub.ico") -Force }

if (-not $doSetup) {
    # A plain build signs the two programs it just produced. The installer path
    # below signs its own three payload executables before staging, and the
    # setup.exe itself after it has been compiled.
    Invoke-SignArtifacts @((Join-Path $out 'hub-cli.exe'), (Join-Path $out 'hub.exe'))
}

if ($doSetup) {
    # The installer and uninstaller share one small source tree; the payload is a
    # zip embedded into setup.exe, so the result is a single self-contained file.
    $setupSources = @(Get-ChildItem (Join-Path $root 'src\Setup') -Filter *.cs | Select-Object -ExpandProperty FullName)
    $setupSources += (Join-Path $root 'src\Core\HubInfo.cs')
    $setupRefs = @(
        (Join-Path $framework 'System.Windows.Forms.dll'),
        (Join-Path $framework 'System.Drawing.dll')
    )

    $uninstallExe = Join-Path $out 'uninstall.exe'
    Invoke-Csc -OutFile $uninstallExe -TargetKind 'winexe' -Sources $setupSources -ExtraRefs $setupRefs `
        -IconPath $iconSrc -ExtraArgs @('/main:LauncherHub.Setup.UninstallProgram')

    # Sign the payload executables before the zip is created. setup.exe embeds
    # these exact bytes, so signing only the outer installer would leave an
    # unsigned hub.exe inside the payload.
    Invoke-SignArtifacts @((Join-Path $out 'hub.exe'), (Join-Path $out 'hub-cli.exe'), $uninstallExe)

    $versionText = Get-Content (Join-Path $root 'src\Core\HubInfo.cs') -Raw
    $version = [regex]::Match($versionText, 'Version\s*=\s*"([^"]+)"').Groups[1].Value
    if (-not $version) { throw 'cannot read version from src\Core\HubInfo.cs' }

    $stage = Join-Path $root 'build\payload'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Path $stage | Out-Null
    $stageBin = Join-Path $stage 'bin'
    New-Item -ItemType Directory -Path $stageBin | Out-Null
    foreach ($name in @('hub.exe', 'hub-cli.exe', 'uninstall.exe', 'hub.ico')) {
        Copy-Item (Join-Path $out $name) (Join-Path $stageBin $name) -Force
    }
    foreach ($name in @('assets', 'docs', 'schema', 'src', 'tests', 'tools')) {
        $source = Join-Path $root $name
        if (Test-Path $source) {
            Copy-Item $source (Join-Path $stage $name) -Recurse -Force
        }
    }
    # The .NET projects under src\ and tests\ produce large bin\obj trees (native
    # runtimes, PDBs, NuGet outputs). They are build artifacts, never payload.
    foreach ($tree in @('src', 'tests')) {
        $treePath = Join-Path $stage $tree
        if (-not (Test-Path $treePath)) { continue }
        Get-ChildItem -LiteralPath $treePath -Recurse -Directory -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq 'bin' -or $_.Name -eq 'obj' } |
            Sort-Object FullName -Descending |
            Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    }
    # Runtime leftovers under tests\ are gitignored. Drop them so a local build
    # produces the same payload as a clean CI checkout.
    foreach ($junk in @('tests\fixture\logs', 'tests\fixture\state')) {
        $path = Join-Path $stage $junk
        if (Test-Path $path) { Remove-Item $path -Recurse -Force }
    }
    Get-ChildItem (Join-Path $stage 'tests') -Recurse -File -Include *.pid, *.out, *.err -ErrorAction SilentlyContinue |
        Remove-Item -Force
    $stageApps = Join-Path $stage 'apps'
    New-Item -ItemType Directory -Path $stageApps | Out-Null
    Copy-Item (Join-Path $root 'apps\_template.json') (Join-Path $stageApps '_template.json') -Force
    foreach ($name in @('build.ps1', 'README.md', 'hub-cli.cmd', '.gitignore')) {
        $source = Join-Path $root $name
        if (Test-Path $source) { Copy-Item $source (Join-Path $stage $name) -Force }
    }

    $zip = Join-Path $root 'build\payload.zip'
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

    $dist = Join-Path $root 'dist'
    if (-not (Test-Path $dist)) { New-Item -ItemType Directory -Path $dist | Out-Null }
    $setupExe = Join-Path $dist ("launcher-hub-$version-setup.exe")
    $setupArgs = @('/main:LauncherHub.Setup.SetupProgram', ('/resource:' + $zip + ',payload.zip'))
    if ($AvaloniaZip) {
        $avaloniaPath = if ([IO.Path]::IsPathRooted($AvaloniaZip)) { $AvaloniaZip } else { Join-Path $root $AvaloniaZip }
        if (-not (Test-Path -LiteralPath $avaloniaPath)) { throw ('Avalonia payload not found: ' + $avaloniaPath) }
        $setupArgs += ('/resource:' + (Resolve-Path -LiteralPath $avaloniaPath).Path + ',avalonia.zip')
        Write-Host ('avalonia payload: ' + $avaloniaPath)
    }
    Invoke-Csc -OutFile $setupExe -TargetKind 'winexe' -Sources $setupSources -ExtraRefs $setupRefs `
        -IconPath $iconSrc -ExtraArgs $setupArgs

    Invoke-SignArtifacts @($setupExe)

    Remove-Item $stage -Recurse -Force
    Remove-Item $zip -Force
    Write-Host ("setup: " + $setupExe + " (" + [math]::Round((Get-Item $setupExe).Length / 1MB, 2) + " MB)")
}

Write-Host ""
Write-Host ("output: " + $out)
