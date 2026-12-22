# Dashboard layout regression: compiles the real App sources plus tests\ui\DashboardProbe.cs and
# asserts the page geometry (no window, no theme, no I/O).
#
#   .\tests\dashboard.ps1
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
$sources += (Join-Path $root 'tests\ui\DashboardProbe.cs')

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

$exe = Join-Path $out 'dashboard-probe.exe'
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

Write-Host '> csc dashboard-probe.exe'
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$compile = & $csc $cscArgs 2>&1
$compileCode = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($compile) { $compile | ForEach-Object { Write-Host ('  ' + $_) } }
if ($compileCode -ne 0) { Write-Host 'dashboard: compile failed'; exit 1 }

$log = Join-Path $out 'dashboard-probe.log'
Remove-Item $log -ErrorAction SilentlyContinue

$process = Start-Process -FilePath $exe -PassThru -NoNewWindow -RedirectStandardOutput $log
if (-not $process.WaitForExit(60000))
{
    $process.Kill()
    Write-Host 'dashboard: probe timed out'
    exit 1
}

$text = ''
if (Test-Path $log) { $text = [IO.File]::ReadAllText($log); Write-Host $text.TrimEnd() }
if ($text -match '(?m)^RESULT ok')
{
    Write-Host 'dashboard: ok'
    exit 0
}

Write-Host 'dashboard: FAILED'
exit 1
