# Demo target: stop the fake service. Kills the pid from the pid file and whatever
# still listens on the demo port, so a stale pid can never leak a listener.
$ErrorActionPreference = 'Continue'
$root = $PSScriptRoot
$logDir = Join-Path $root 'logs'
if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }
$log = Join-Path $logDir 'current.log'
$pidFile = Join-Path $root 'demo.pid'
$port = 18099

Add-Content -Path $log -Value ("[" + (Get-Date -Format HH:mm:ss) + "] stop requested")

if (Test-Path $pidFile) {
    $pidText = Get-Content $pidFile -ErrorAction SilentlyContinue
    if ($pidText) {
        $target = [int]$pidText
        Stop-Process -Id $target -Force -ErrorAction SilentlyContinue
        Add-Content -Path $log -Value ("[" + (Get-Date -Format HH:mm:ss) + "] killed pid " + $target)
    }
    Remove-Item $pidFile -Force -ErrorAction SilentlyContinue
} else {
    Add-Content -Path $log -Value "no pid file"
}

# belt and braces: anything else still listening on the demo port
$pattern = ("^\s*TCP\s+\S+:{0}\s+\S+\s+LISTENING\s+(\d+)\s*$" -f $port)
$killed = 0
foreach ($line in @(netstat -ano -p tcp 2>$null)) {
    if ($line -match $pattern) {
        $other = [int]$Matches[1]
        Stop-Process -Id $other -Force -ErrorAction SilentlyContinue
        $killed++
        Add-Content -Path $log -Value ("[" + (Get-Date -Format HH:mm:ss) + "] killed listener " + $other)
    }
}

Write-Output ("demo service stopped (" + $killed + " listener(s) on port " + $port + ")")
exit 0
