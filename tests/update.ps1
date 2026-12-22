# Version reminder regression: compiles the Core sources plus tests\ui\UpdateProbe.cs and
# exercises feed parsing, version ordering, cache throttling and DPAPI token storage offline.
#
#   .\tests\update.ps1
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
$sources += (Join-Path $root 'tests\ui\UpdateProbe.cs')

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

$exe = Join-Path $out 'update-probe.exe'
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

Write-Host '> csc update-probe.exe'
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$compile = & $csc $cscArgs 2>&1
$compileCode = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($compile) { $compile | ForEach-Object { Write-Host ('  ' + $_) } }
if ($compileCode -ne 0) { Write-Host 'update: compile failed'; exit 1 }

$log = Join-Path $out 'update-probe.log'
$err = Join-Path $out 'update-probe.err'
Remove-Item $log, $err -ErrorAction SilentlyContinue

$process = Start-Process -FilePath $exe -PassThru -NoNewWindow -RedirectStandardOutput $log -RedirectStandardError $err
if (-not $process.WaitForExit(60000))
{
    $process.Kill()
    Write-Host 'update: probe timed out'
    exit 1
}

$text = ''
if (Test-Path $log) { $text = [IO.File]::ReadAllText($log); Write-Host $text.TrimEnd() }
if ((Test-Path $err) -and (Get-Item $err).Length -gt 0)
{
    Write-Host '--- stderr ---'
    Get-Content $err
}

if ($text -match '(?m)^RESULT ok')
{
    Write-Host 'update: ok'
    exit 0
}

Write-Host 'update: FAILED'
exit 1
