# Demo target for the Launcher Hub smoke test: a fake service with start/stop/status.
# Pure ASCII on purpose (PowerShell 5.1 reads BOM-less UTF-8 as ANSI).
# Idempotent: any leftover listener on the port is killed first, so repeated runs of
# the smoke test cannot accumulate orphan servers holding log/pipe handles.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$logDir = Join-Path $root 'logs'
if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }

# One stable log name: the hub tails a single file, so "newest file" is never ambiguous.
$log = Join-Path $logDir 'current.log'
Remove-Item $log -Force -ErrorAction SilentlyContinue
$pidFile = Join-Path $root 'demo.pid'
$port = 18099

function Say([string]$text) {
    Add-Content -Path $log -Value ("[" + (Get-Date -Format HH:mm:ss) + "] " + $text) -ErrorAction SilentlyContinue
}

Say "start requested"

# 1) stale listener on the port (from an interrupted run)
$pattern = ("^\s*TCP\s+\S+:{0}\s+\S+\s+LISTENING\s+(\d+)\s*$" -f $port)
foreach ($line in @(netstat -ano -p tcp 2>$null)) {
    if ($line -match $pattern) {
        $old = [int]$Matches[1]
        Stop-Process -Id $old -Force -ErrorAction SilentlyContinue
        Say ("stopped stale listener " + $old)
        Start-Sleep -Milliseconds 400
    }
}

# 2) stale pid file
if (Test-Path $pidFile) {
    $old = Get-Content $pidFile -ErrorAction SilentlyContinue
    if ($old) { Stop-Process -Id ([int]$old) -Force -ErrorAction SilentlyContinue; Say ("stopped stale pid " + $old) }
    Remove-Item $pidFile -Force -ErrorAction SilentlyContinue
}

$python = (Get-Command python.exe).Source
$outLog = Join-Path $logDir 'python.out'
$errLog = Join-Path $logDir 'python.err'
Remove-Item $outLog, $errLog -Force -ErrorAction SilentlyContinue

$p = Start-Process -FilePath $python `
    -ArgumentList '-m', 'http.server', $port, '--bind', '127.0.0.1' `
    -WorkingDirectory $root -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput $outLog `
    -RedirectStandardError $errLog

Set-Content -Path $pidFile -Value $p.Id
Say ("python pid=" + $p.Id)

$deadline = (Get-Date).AddSeconds(25)
$ok = $false
while ((Get-Date) -lt $deadline) {
    try {
        $c = New-Object Net.Sockets.TcpClient
        $c.Connect('127.0.0.1', $port)
        $c.Close()
        $ok = $true
        break
    } catch {
        Start-Sleep -Milliseconds 300
    }
}

Say ("ready=" + $ok)
if (-not $ok) { Write-Error "port $port never opened"; exit 1 }
Write-Output "demo service up on 127.0.0.1:$port (pid $($p.Id))"
exit 0
