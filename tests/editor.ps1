# Manifest editor regression test.
#
#   .\tests\editor.ps1
#
# Compiles bin\editor-probe.exe from the real Core + App sources plus tests\ui\EditorProbe.cs,
# runs it in a hidden owner window and fails when any check fails. The probe walks the real
# AppEditorDialog controls, so port sync, validation and save are the code paths users exercise.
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
$sources += (Join-Path $root 'tests\ui\EditorProbe.cs')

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

$exe = Join-Path $out 'editor-probe.exe'
$cscArgs = @(
    '/nologo',
    '/target:exe',
    ('/out:' + $exe),
    '/langversion:latest',
    '/codepage:65001',
    '/optimize+',
    '/main:LauncherHub.EditorProbe.EditorProbeProgram'
)
foreach ($r in $refs) { $cscArgs += ('/r:' + $r) }
$cscArgs += $sources

Write-Host '> csc editor-probe.exe'
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$compile = & $csc $cscArgs 2>&1
$compileCode = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($compile) { $compile | ForEach-Object { Write-Host ('  ' + $_) } }
if ($compileCode -ne 0) { Write-Host 'editor: compile failed'; exit 1 }

$log = Join-Path $out 'editor-probe.log'
$err = Join-Path $out 'editor-probe.err'
Remove-Item $log, $err -ErrorAction SilentlyContinue

$process = Start-Process -FilePath $exe -PassThru -NoNewWindow -RedirectStandardOutput $log -RedirectStandardError $err
if (-not $process.WaitForExit(120000))
{
    $process.Kill()
    Write-Host 'editor: probe timed out'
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
    Write-Host 'editor: ok'
    exit 0
}

Write-Host 'editor: FAILED'
exit 1
