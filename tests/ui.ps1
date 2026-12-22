# UI regression test: drives the real drop-down field with posted mouse messages.
#
#   .\tests\ui.ps1
#
# Compiles bin\ui-probe.exe from the same sources as hub.exe plus tests\ui\DropdownProbe.cs,
# runs it in a real window and fails when any check fails.
#
# Input is posted straight to the controls, so the probe never moves the cursor, never takes
# the foreground and can run while the machine is in use.
#
# NOTE: this file is intentionally pure ASCII; PowerShell 5.1 reads a BOM-less UTF-8 script
# as ANSI (cp936).
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'

. (Join-Path $root 'tools\find-csc.ps1')

$csc = Find-Csc
$out = Join-Path $root 'bin'
if (-not (Test-Path $out)) { New-Item -ItemType Directory -Path $out | Out-Null }

$sources = @()
$sources += Get-ChildItem (Join-Path $root 'src\Core') -Filter *.cs -Recurse | Select-Object -ExpandProperty FullName
$sources += Get-ChildItem (Join-Path $root 'src\App') -Filter *.cs | Select-Object -ExpandProperty FullName
$sources += (Join-Path $root 'tests\ui\DropdownProbe.cs')

$refs = @(
    (Join-Path $framework 'System.dll'),
    (Join-Path $framework 'System.Core.dll'),
    (Join-Path $framework 'System.Web.Extensions.dll'),
    (Join-Path $framework 'System.Net.Http.dll'),
    (Join-Path $framework 'System.Management.dll'),
    (Join-Path $framework 'System.IO.Compression.dll'),
    (Join-Path $framework 'System.Security.dll'),
    (Join-Path $framework 'Microsoft.CSharp.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $framework 'System.Drawing.dll')
)

$exe = Join-Path $out 'ui-probe.exe'
$cscArgs = @(
    '/nologo',
    '/target:exe',
    ('/out:' + $exe),
    '/langversion:latest',
    '/codepage:65001',
    '/optimize+',
    '/main:LauncherHub.UiProbe.ProbeProgram'
)
foreach ($r in $refs) { $cscArgs += ('/r:' + $r) }
$cscArgs += $sources

Write-Host '> csc ui-probe.exe'
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$compile = & $csc $cscArgs 2>&1
$compileCode = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($compile) { $compile | ForEach-Object { Write-Host ('  ' + $_) } }
if ($compileCode -ne 0) { Write-Host 'ui: compile failed'; exit 1 }

$log = Join-Path $out 'ui-probe.log'
$err = Join-Path $out 'ui-probe.err'
Remove-Item $log, $err -ErrorAction SilentlyContinue

$process = Start-Process -FilePath $exe -PassThru -NoNewWindow -RedirectStandardOutput $log -RedirectStandardError $err
if (-not $process.WaitForExit(120000))
{
    $process.Kill()
    Write-Host 'ui: probe timed out'
    exit 1
}

$text = ''
if (Test-Path $log) { $text = [IO.File]::ReadAllText($log); Write-Host $text.TrimEnd() }
if ((Test-Path $err) -and (Get-Item $err).Length -gt 0)
{
    Write-Host '--- stderr ---'
    Get-Content $err
}

# The probe prints its own verdict line; that is more reliable than ExitCode here because a
# Start-Process child with redirected streams can report ExitCode as null after WaitForExit.
if ($text -notmatch '(?m)^RESULT ok')
{
    Write-Host 'ui: FAILED'
    exit 1
}

# Second probe: the settings page must reuse its controls when nothing changed.
$settingsSources = $sources + (Join-Path $root 'tests\ui\SettingsProbe.cs')
$settingsExe = Join-Path $out 'ui-settings-probe.exe'
$settingsLog = Join-Path $out 'ui-settings-probe.log'
$settingsErr = Join-Path $out 'ui-settings-probe.err'
Remove-Item $settingsLog, $settingsErr -ErrorAction SilentlyContinue
$cscArgs2 = @(
    '/nologo',
    '/target:exe',
    ('/out:' + $settingsExe),
    '/langversion:latest',
    '/codepage:65001',
    '/optimize+',
    '/main:LauncherHub.SettingsProbe.ProbeProgram'
)
foreach ($r in $refs) { $cscArgs2 += ('/r:' + $r) }
$cscArgs2 += $settingsSources

Write-Host '> csc ui-settings-probe.exe'
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$compile2 = & $csc $cscArgs2 2>&1
$compileCode2 = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($compile2) { $compile2 | ForEach-Object { Write-Host ('  ' + $_) } }
if ($compileCode2 -ne 0) { Write-Host 'ui: settings probe compile failed'; exit 1 }

$process2 = Start-Process -FilePath $settingsExe -PassThru -NoNewWindow -RedirectStandardOutput $settingsLog -RedirectStandardError $settingsErr
if (-not $process2.WaitForExit(120000))
{
    $process2.Kill()
    Write-Host 'ui: settings probe timed out'
    exit 1
}

$text2 = ''
if (Test-Path $settingsLog) { $text2 = [IO.File]::ReadAllText($settingsLog); Write-Host $text2.TrimEnd() }
if ((Test-Path $settingsErr) -and (Get-Item $settingsErr).Length -gt 0)
{
    Write-Host '--- settings probe stderr ---'
    Get-Content $settingsErr
}
if ($text2 -match '(?m)^RESULT ok')
{
    Write-Host 'ui: ok'
    exit 0
}

Write-Host 'ui: FAILED'
exit 1
