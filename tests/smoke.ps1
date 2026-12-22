# End-to-end smoke test for the Launcher Hub CLI (and a few GUI-adjacent features).
# Runs against tests\fixture\apps (a fake python http.server), so it never touches the
# real services on the desktop.
# ASCII only: PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
# State assertions use --json so they do not depend on console encoding.
#
# Why Start-Process instead of "cmd /c ... > file":
# capturing a native command's stdout makes PowerShell wait for EOF on that pipe, and a
# service started by the CLI inherits the handle, so the harness would hang forever.
# Start-Process writes the redirection to real files and waits for the CLI only.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cli = Join-Path $root 'bin\hub-cli.exe'
$apps = Join-Path $root 'tests\fixture\apps'

if (-not (Test-Path $cli)) { throw "build first: $cli not found" }

$script:stamp = [Guid]::NewGuid().ToString('n').Substring(0, 8)
$script:seq = 0
$script:runner = Join-Path $PSScriptRoot 'run-cli.cmd'

$script:pass = 0
$script:fail = 0

function Run-Hub {
    param([string[]]$Arguments)

    # tests\run-cli.cmd does the redirection itself, driven by environment variables.
    # Why not Start-Process -Wait -RedirectStandardOutput: that variant waits for the
    # redirected streams to reach EOF, and a service started by the CLI inherits the
    # handle, so it blocks until the service stops. Why not `cmd /c ...` from PowerShell:
    # PowerShell captures native stdout through a pipe, same inheritance problem.
    $parts = @()
    foreach ($a in $Arguments) {
        if ($a -match '[\s"]') { $parts += ('"' + ($a -replace '"', '\"') + '"') } else { $parts += $a }
    }

    $codeFile = Join-Path $env:TEMP ('hub-smoke-' + $script:stamp + '.' + $script:seq + '.code')
    # A service started by the CLI inherits the stdout handle and keeps the file open, so
    # every call needs its own file: a shared name cannot be truncated a second time.
    $outFile = Join-Path $env:TEMP ('hub-smoke-' + $script:stamp + '.' + $script:seq + '.out')
    $errFile = Join-Path $env:TEMP ('hub-smoke-' + $script:stamp + '.' + $script:seq + '.err')
    $script:seq++
    Remove-Item $outFile, $errFile, $codeFile -Force -ErrorAction SilentlyContinue

    $env:HUB_CLI = $cli
    $env:HUB_ARGS = ($parts -join ' ')
    $env:HUB_OUT = $outFile
    $env:HUB_ERR = $errFile
    $env:HUB_CODE = $codeFile

    $p = Start-Process -FilePath $script:runner -PassThru -WindowStyle Hidden
    $p.WaitForExit()

    $code = 1
    if (Test-Path $codeFile) {
        $raw = Get-Content $codeFile -Raw
        if ($null -ne $raw) { [int]::TryParse($raw.Trim(), [ref]$code) | Out-Null }
    }

    $textOut = ''
    if (Test-Path $outFile) { $textOut += (Get-Content $outFile -Raw -Encoding UTF8) }
    if (Test-Path $errFile) { $textOut += (Get-Content $errFile -Raw -Encoding UTF8) }
    return [pscustomobject]@{ Code = $code; Text = $textOut }
}

function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail)
    if ($Condition) {
        $script:pass++
        Write-Host ("  PASS  " + $Name)
    } else {
        $script:fail++
        Write-Host ("  FAIL  " + $Name)
        if ($Detail) { Write-Host ("        " + ($Detail -replace "`r?`n", " | ")) }
    }
}

Write-Host "Launcher Hub smoke test"
Write-Host ("cli  : " + $cli)
Write-Host ("apps : " + $apps)
Write-Host ""

# clean slate (ignore result: it may already be stopped)
Run-Hub @('--apps', $apps, 'stop', 'demo-service') | Out-Null

Write-Host '[1] validate'
$r = Run-Hub @('--apps', $apps, 'validate')
Check 'validate exits 0' ($r.Code -eq 0) $r.Text
Check 'manifest is OK' ($r.Text -match 'OK') $r.Text

Write-Host '[2] status before start'
$r = Run-Hub @('--apps', $apps, 'status', 'demo-service', '--json')
Check 'status exits 1 when stopped' ($r.Code -eq 1) $r.Text
Check 'json state = stopped' ($r.Text -match '"state":"stopped"') $r.Text

Write-Host '[3] start'
$r = Run-Hub @('--apps', $apps, 'start', 'demo-service')
Check 'start exits 0' ($r.Code -eq 0) $r.Text

Write-Host '[4] status after start'
$r = Run-Hub @('--apps', $apps, 'status', 'demo-service', '--json')
Check 'status exits 0 when running' ($r.Code -eq 0) $r.Text
Check 'json state = running' ($r.Text -match '"state":"running"') $r.Text
Check 'json reports http 200' ($r.Text -match '"detail":"[^"]*http 200') $r.Text

Write-Host '[5] list'
$r = Run-Hub @('--apps', $apps, 'list', '--json')
Check 'list exits 0' ($r.Code -eq 0) $r.Text
Check 'list shows running' ($r.Text -match '"state":"running"') $r.Text

Write-Host '[6] tail log'
$r = Run-Hub @('--apps', $apps, 'tail', 'demo-service', '-n', '20')
Check 'tail exits 0' ($r.Code -eq 0) $r.Text
Check 'log contains ready=True' ($r.Text -match 'ready=True') $r.Text

Write-Host '[7] duplicate start is refused (singleton)'
$r = Run-Hub @('--apps', $apps, 'start', 'demo-service')
Check 'second start exits 0' ($r.Code -eq 0) $r.Text
# ASCII-only assertion on purpose: this file is read as ANSI by PowerShell 5.1, so a
# Chinese regex would itself be mojibake. "exit=" only appears when a command actually ran.
Check 'second start skipped' ($r.Text -notmatch 'exit=') $r.Text

Write-Host '[8] deep status (project status command)'
$r = Run-Hub @('--apps', $apps, 'status', 'demo-service', '--json', '--deep')
Check 'deep status exits 0' ($r.Code -eq 0) $r.Text
Check 'deep exit is 0' ($r.Text -match '"deepExit":0') $r.Text

Write-Host '[9] stop'
$r = Run-Hub @('--apps', $apps, 'stop', 'demo-service')
Check 'stop exits 0' ($r.Code -eq 0) $r.Text

Write-Host '[10] status after stop'
$r = Run-Hub @('--apps', $apps, 'status', 'demo-service', '--json')
Check 'status exits 1 after stop' ($r.Code -eq 1) $r.Text
Check 'json state = stopped again' ($r.Text -match '"state":"stopped"') $r.Text

Write-Host '[11] settings (config get/set around a fixture-specific state dir)'
$settingsFile = Join-Path $root 'tests\fixture\state\settings.json'
Remove-Item $settingsFile -Force -ErrorAction SilentlyContinue
$r = Run-Hub @('--apps', $apps, 'config', 'list')
Check 'config list exits 0' ($r.Code -eq 0) $r.Text
Check 'config lists theme' ($r.Text -match 'appearance\.theme') $r.Text
$r = Run-Hub @('--apps', $apps, 'config', 'set', 'appearance.theme', 'light')
Check 'config set exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'config', 'get', 'appearance.theme')
Check 'config get returns light' ($r.Text -match 'light') $r.Text
Check 'settings file written' (Test-Path $settingsFile) $settingsFile
$r = Run-Hub @('--apps', $apps, 'config', 'set', 'appearance.theme', 'bogus-value')
Check 'invalid theme is clamped' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'config', 'get', 'appearance.theme')
Check 'clamped to a valid theme' ($r.Text -match 'dark|light|system') $r.Text
$r = Run-Hub @('--apps', $apps, 'config', 'reset')
Check 'config reset exits 0' ($r.Code -eq 0) $r.Text

Write-Host '[12] autostart (HKCU Run key, cleaned up again)'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$before = (Get-ItemProperty -Path $runKey -Name LauncherHub -ErrorAction SilentlyContinue).LauncherHub
$r = Run-Hub @('--apps', $apps, 'autostart', 'on')
Check 'autostart on exits 0' ($r.Code -eq 0) $r.Text
$value = (Get-ItemProperty -Path $runKey -Name LauncherHub -ErrorAction SilentlyContinue).LauncherHub
Check 'registry value written' ($null -ne $value) ([string]$value)
Check 'registry points at hub.exe' ($value -match 'hub\.exe') ([string]$value)
$r = Run-Hub @('--apps', $apps, 'autostart', 'status', '--json')
Check 'autostart status reports enabled' ($r.Text -match '"enabled":true') $r.Text
$r = Run-Hub @('--apps', $apps, 'autostart', 'off')
Check 'autostart off exits 0' ($r.Code -eq 0) $r.Text
$after = (Get-ItemProperty -Path $runKey -Name LauncherHub -ErrorAction SilentlyContinue).LauncherHub
Check 'registry value removed' ($null -eq $after) ([string]$after)
if ($null -ne $before) {
    # do not change the user's machine: restore whatever was there before the test
    Set-ItemProperty -Path $runKey -Name LauncherHub -Value $before
    Write-Host ("        (restored previous autostart value)")
}

Write-Host '[13] scan (script registry)'
$r = Run-Hub @('--apps', $apps, 'scan', '--json')
Check 'scan exits 0' ($r.Code -eq 0) $r.Text
$scanDoc = $null
try { $scanDoc = $r.Text | ConvertFrom-Json } catch { }
$fixtureCount = @(Get-ChildItem (Join-Path $apps '*.json') | Where-Object { $_.Name -notlike '_*' }).Count
Check 'scan checks the registered apps' ($scanDoc.checked -eq $fixtureCount) ([string]$scanDoc.checked)
$withScript = @($scanDoc.entries | Where-Object { $_.target -match '\.(cmd|ps1|exe)$' })
Check 'scan resolves script paths' ($withScript.Count -eq $fixtureCount) ([string]$withScript.Count)
$r = Run-Hub @('--apps', $apps, 'scan', '--desktop', 'all', '--json')
Check 'scan with discovery exits 0' ($r.Code -eq 0) $r.Text
$scanDoc = $null
try { $scanDoc = $r.Text | ConvertFrom-Json } catch { }
Check 'discovery result is reported' ($null -ne $scanDoc.discovered) $r.Text

Write-Host '[14] register (the drag-and-drop inference, same Core as the GUI)'
$regRoot = Join-Path $env:TEMP ('hub-reg-' + $script:stamp)
$regApps = Join-Path $regRoot 'apps'
$proj = Join-Path $regRoot 'demo-launcher'
New-Item -ItemType Directory -Path $regApps, $proj -Force | Out-Null
'{ "displayName": "Demo Console" }' | Set-Content (Join-Path $proj 'launcher.json') -Encoding ASCII
"@echo off`r`npowershell -NoProfile -File manage.ps1 -Port 45999" | Set-Content (Join-Path $proj 'start.cmd') -Encoding ASCII
"@echo off`r`necho stop" | Set-Content (Join-Path $proj 'stop.cmd') -Encoding ASCII
"@echo off`r`necho status" | Set-Content (Join-Path $proj 'status.cmd') -Encoding ASCII

$r = Run-Hub @('--apps', $regApps, 'register', $proj, '--json')
Check 'register folder exits 0' ($r.Code -eq 0) $r.Text
$rows = @()
try { $rows = $r.Text | ConvertFrom-Json } catch { }
Check 'register returns one row' ($rows.Count -eq 1) $r.Text
Check 'register reports success' ($rows[0].registered -eq $true) $r.Text
Check 'id comes from launcher.json displayName' ($rows[0].id -eq 'demo-console') ([string]$rows[0].id)
$manifestPath = Join-Path $regApps 'demo-console.json'
Check 'manifest written' (Test-Path $manifestPath) $manifestPath

$m = $null
try { $m = [IO.File]::ReadAllText($manifestPath, [Text.Encoding]::UTF8) | ConvertFrom-Json } catch { }
Check 'start uses the project wrapper' ($m.run.start -eq 'start.cmd') ([string]$m.run.start)
Check 'stop filled from stop.cmd' ($m.run.stop -eq 'stop.cmd') ([string]$m.run.stop)
Check 'status filled from status.cmd' ($m.run.status -eq 'status.cmd') ([string]$m.run.status)
Check 'port sniffed from the script' ($m.ports -contains 45999) ([string]$m.ports)
Check 'shell switched to cmd' ($m.run.shell -eq 'cmd') ([string]$m.run.shell)
Check 'probe uses the sniffed port' ($m.health.kind -eq 'port') ([string]$m.health.kind)
Check 'homeUrl derived from the port' ($m.homeUrl -eq 'http://127.0.0.1:45999/') ([string]$m.homeUrl)
Check 'source recorded' (([IO.Path]::GetFullPath($m.source.path).TrimEnd('\') -eq [IO.Path]::GetFullPath($proj).TrimEnd('\'))) ([string]$m.source.path)

$r = Run-Hub @('--apps', $regApps, 'register', $proj, '--json')
$rows = @()
try { $rows = $r.Text | ConvertFrom-Json } catch { }
Check 're-drop is reported as already registered' ($rows[0].skipped -eq $true) $r.Text
Check 're-drop did not write a second file' ((Get-ChildItem $regApps -Filter *.json).Count -eq 1) ''

$proj2 = Join-Path $regRoot 'dry-run-proj'
New-Item -ItemType Directory -Path $proj2 -Force | Out-Null
"@echo off`r`necho start" | Set-Content (Join-Path $proj2 'start.cmd') -Encoding ASCII
$r = Run-Hub @('--apps', $regApps, 'register', $proj2, '--dry-run', '--json')
Check 'dry run exits 0' ($r.Code -eq 0) $r.Text
Check 'dry run writes nothing' ((Get-ChildItem $regApps -Filter *.json).Count -eq 1) ('' + (Get-ChildItem $regApps -Filter *.json).Count)

$url = Join-Path $regRoot 'demo.url'
'[InternetShortcut]' + "`r`n" + 'URL=https://example.com/' | Set-Content $url -Encoding ASCII
$r = Run-Hub @('--apps', $regApps, 'register', $url)
Check 'url shortcut is rejected' ($r.Code -eq 1) $r.Text

$copy = Join-Path $regRoot 'copy-of-manifest.json'
Copy-Item $manifestPath $copy
$r = Run-Hub @('--apps', $regApps, 'register', $copy, '--json')
Check 'dropping an existing manifest is accepted' ($r.Code -eq 0) $r.Text

$r = Run-Hub @('--apps', $regApps, 'unregister', 'demo-console')
Check 'unregister exits 0' ($r.Code -eq 0) $r.Text
Check 'manifest deleted' (-not (Test-Path $manifestPath)) $manifestPath

Remove-Item $regRoot -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:TEMP ('hub-smoke-' + $script:stamp + '.*')) -Force -ErrorAction SilentlyContinue
# ---------------------------------------------------------------- [15] script spec
Write-Host "[15] script spec (lint / new)"

# A deliberately non-compliant project: bare pause, BOM-less .ps1.
$badRoot = Join-Path $env:TEMP ('hub-lint-' + $script:stamp)
$badApps = Join-Path $badRoot 'apps'
$badProj = Join-Path $badRoot 'proj'
New-Item -ItemType Directory -Path $badApps -Force | Out-Null
New-Item -ItemType Directory -Path $badProj -Force | Out-Null

[IO.File]::WriteAllText((Join-Path $badProj 'start.cmd'), "@echo off`r`npause`r`nexit /b 0`r`n", (New-Object Text.ASCIIEncoding))
[IO.File]::WriteAllText((Join-Path $badProj 'status.ps1'), "Write-Host 'x'`r`nexit 0`r`n", (New-Object Text.UTF8Encoding($false)))
$badManifest = @{
    schema = 'launcher-hub/v1'; id = 'lint-probe'; name = 'Lint Probe'; group = 'test'; order = 900
    workingDirectory = $badProj
    run = @{
        shell = 'cmd'; start = 'start.cmd'
        status = 'powershell -NoProfile -ExecutionPolicy Bypass -File status.ps1'
        timeoutSeconds = 60
    }
}
[IO.File]::WriteAllText((Join-Path $badApps 'lint-probe.json'), ($badManifest | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))

$r = Run-Hub @('--apps', $badApps, 'lint', '--json')
Check 'non-compliant project fails the gate' ($r.Code -eq 1) $r.Text
$bad = $null
try { $bad = $r.Text | ConvertFrom-Json } catch { }
$badRules = @($bad.findings | ForEach-Object { $_.rule })
Check 'bare pause is reported' ($badRules -contains 'LSC-020') ($badRules -join ',')
Check 'missing BOM is reported' ($badRules -contains 'LSC-030') ($badRules -join ',')

$r = Run-Hub @('--apps', $badApps, 'lint', '--fix', '--json')
$fixed = $null
try { $fixed = $r.Text | ConvertFrom-Json } catch { }
Check 'fix run applies a mechanical fix' ($fixed.fixed.Count -ge 1) $r.Text
$bom = [IO.File]::ReadAllBytes((Join-Path $badProj 'status.ps1'))
Check 'fix added the UTF-8 BOM' ($bom.Length -ge 3 -and $bom[0] -eq 0xEF -and $bom[1] -eq 0xBB -and $bom[2] -eq 0xBF) ([string]$bom.Length)
Check 'fix kept a backup' (Test-Path (Join-Path $badProj 'status.ps1.lh-bak')) ''

# cmd-local variables: a .cmd may set "REPO=%~dp0" and pass "%REPO%scripts\x.ps1"
# to powershell. Lint must resolve those from the .cmd itself instead of treating
# the literal %REPO% as a directory name and reporting a false LSC-002.
$varRoot = Join-Path $badRoot 'cmdvars'
$varApps = Join-Path $varRoot 'apps'
$varProj = Join-Path $varRoot 'proj'
New-Item -ItemType Directory -Path $varApps -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $varProj 'scripts') -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $varProj 'scripts\child.ps1'), "exit 0`r`n", (New-Object Text.UTF8Encoding($true)))
$varCmd = '@echo off' + "`r`n" + 'set "REPO=%~dp0"' + "`r`n" +
          'powershell -NoProfile -ExecutionPolicy Bypass -File "%REPO%scripts\child.ps1"' + "`r`n" +
          'exit /b 0' + "`r`n"
[IO.File]::WriteAllText((Join-Path $varProj 'start.cmd'), $varCmd, (New-Object Text.ASCIIEncoding))
$varManifest = @{
    schema = 'launcher-hub/v1'; id = 'lint-cmdvars'; name = 'Lint CmdVars'; group = 'test'; order = 902
    profile = 'action'
    workingDirectory = $varProj
    run = @{ shell = 'cmd'; start = 'start.cmd'; timeoutSeconds = 60 }
}
[IO.File]::WriteAllText((Join-Path $varApps 'lint-cmdvars.json'), ($varManifest | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))
$r = Run-Hub @('--apps', $varApps, 'lint', '--json')
Check 'cmd-local %VAR% references resolve' ($r.Code -eq 0) $r.Text

$varCmdMissing = '@echo off' + "`r`n" + 'set "REPO=%~dp0"' + "`r`n" +
                 'powershell -NoProfile -ExecutionPolicy Bypass -File "%REPO%scripts\absent.ps1"' + "`r`n" +
                 'exit /b 0' + "`r`n"
[IO.File]::WriteAllText((Join-Path $varProj 'missing.cmd'), $varCmdMissing, (New-Object Text.ASCIIEncoding))
$varManifest.id = 'lint-cmdmissing'
$varManifest.run.start = 'missing.cmd'
[IO.File]::WriteAllText((Join-Path $varApps 'lint-cmdmissing.json'), ($varManifest | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))
$r = Run-Hub @('--apps', $varApps, 'lint', 'lint-cmdmissing', '--json')
$varReport = $null
try { $varReport = $r.Text | ConvertFrom-Json } catch { }
$varRules = @($varReport.findings | ForEach-Object { $_.rule })
Check 'resolved missing cmd-local target still reports LSC-002' ($r.Code -eq 1 -and $varRules -contains 'LSC-002') $r.Text

# Scaffolding: a generated project must pass the same gate, runtime included.
$scaf = Join-Path $badRoot 'scaffold'
$r = Run-Hub @('--apps', $badApps, 'new', 'scaf-demo', '--dir', $scaf, '--port', '45998', '--group', 'test', '--start', 'echo hello')
Check 'scaffold exits 0' ($r.Code -eq 0) $r.Text
Check 'scaffold wrote the four entry points' ((Test-Path (Join-Path $scaf 'start.cmd')) -and (Test-Path (Join-Path $scaf 'stop.cmd')) -and (Test-Path (Join-Path $scaf 'status.cmd')) -and (Test-Path (Join-Path $scaf 'tail-log.cmd'))) ''

$r = Run-Hub @('--apps', $badApps, 'lint', 'scaf-demo', '--run', '--json')
Check 'scaffolded project passes the gate' ($r.Code -eq 0) $r.Text
$scafReport = $null
try { $scafReport = $r.Text | ConvertFrom-Json } catch { }
Check 'scaffold has zero errors' ($scafReport.errors -eq 0) ([string]$scafReport.errors)

$r = Run-Hub @('--apps', $badApps, 'new', 'BAD Id', '--dir', (Join-Path $badRoot 'nope'))
Check 'invalid scaffold id is rejected' ($r.Code -eq 1) $r.Text

# Profile rules: the same project shape means different contracts.
$profRoot = Join-Path $badRoot 'profiles'
$profApps = Join-Path $profRoot 'apps'
$profProj = Join-Path $profRoot 'proj'
New-Item -ItemType Directory -Path $profApps -Force | Out-Null
New-Item -ItemType Directory -Path $profProj -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $profProj 'start.cmd'), "@echo off`r`necho started`r`nexit /b 0`r`n", (New-Object Text.ASCIIEncoding))

function Write-ProfileManifest {
    param([string]$Id, [string]$Profile, [string]$ExtraJson)
    $json = '{"schema":"launcher-hub/v1","profile":"' + $Profile + '","id":"' + $Id + '","name":"' + $Id + '","group":"test","order":901,"workingDirectory":"' + ($profProj -replace '\\', '\\') + '","run":{"shell":"cmd","start":"start.cmd","timeoutSeconds":60}' + $ExtraJson + '}'
    [IO.File]::WriteAllText((Join-Path $profApps ($Id + '.json')), $json, (New-Object Text.UTF8Encoding($false)))
}

Write-ProfileManifest 'svc-no-status' 'service' ''
Write-ProfileManifest 'proc-no-process' 'process' ''
Write-ProfileManifest 'act-demo' 'action' ''

$r = Run-Hub @('--apps', $profApps, 'lint', '--json')
Check 'profile=service without status fails' ($r.Code -eq 1) $r.Text
$prof = $null
try { $prof = $r.Text | ConvertFrom-Json } catch { }
$profRules = @($prof.findings | ForEach-Object { $_.rule })
Check 'LSC-070 is reported' ($profRules -contains 'LSC-070') ($profRules -join ',')
Check 'LSC-072 is reported' ($profRules -contains 'LSC-072') ($profRules -join ',')

$r = Run-Hub @('--apps', $profApps, 'lint', 'act-demo', '--json')
Check 'action profile needs no status' ($r.Code -eq 0) $r.Text
$act = $null
try { $act = $r.Text | ConvertFrom-Json } catch { }
Check 'action profile has zero errors' ($act.errors -eq 0) ([string]$act.errors)

# Doctor: machine-readable health report over the real apps directory.
if ($realAppsReady) {
    $r = Run-Hub @('doctor', '--json')
    Check 'doctor exits 0' ($r.Code -eq 0) $r.Text
    $doc = $null
    try { $doc = $r.Text | ConvertFrom-Json } catch { }
    Check 'doctor reports the app count' ($doc.apps -ge 5) ([string]$doc.apps)
    Check 'doctor reports zero lint errors' ($doc.lint.errors -eq 0) ([string]$doc.lint.errors)
    Check 'doctor reports desktop shortcuts' ($doc.shortcuts -gt 0) ([string]$doc.shortcuts)
    Check 'doctor has no pending quarantine' (@($doc.quarantined).Count -eq 0) ([string]@($doc.quarantined).Count)
}
else {
    Write-Host '  SKIP  doctor over the real apps (their working directories are not on this machine)'
}

# Process profile: start returns at once; stop kills only the copy under workingDirectory.
$procRoot = Join-Path $badRoot 'proc'
$procApps = Join-Path $procRoot 'apps'
$procProj = Join-Path $procRoot 'proj'
New-Item -ItemType Directory -Path $procApps -Force | Out-Null
New-Item -ItemType Directory -Path $procProj -Force | Out-Null
Copy-Item (Join-Path $env:SystemRoot 'System32\PING.EXE') (Join-Path $procProj 'lh-pinger.exe') -Force
$procManifest = @{
    schema = 'launcher-hub/v1'; profile = 'process'; id = 'proc-demo'; name = 'Proc Demo'
    group = 'test'; order = 950; workingDirectory = $procProj
    expectProcess = @('lh-pinger')
    run = @{ shell = 'direct'; start = 'lh-pinger.exe -n 120 127.0.0.1'; timeoutSeconds = 30 }
}
[IO.File]::WriteAllText((Join-Path $procApps 'proc-demo.json'), ($procManifest | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))

$r = Run-Hub @('--apps', $procApps, 'start', 'proc-demo')
Check 'process profile starts' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $procApps, 'status', 'proc-demo')
Check 'process profile is running' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $procApps, 'stop', 'proc-demo')
Check 'process profile stops by name' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $procApps, 'status', 'proc-demo')
Check 'process profile is stopped' ($r.Code -eq 1) $r.Text

# ---------------------------------------------------------------- [16] script scan
Write-Host ""
Write-Host "[16] script scan / clean"

$scanRoot = Join-Path $env:TEMP ('hub-scan-' + $script:stamp)
$scanApps = Join-Path $scanRoot 'apps'
$scanProj = Join-Path $scanRoot 'proj'
New-Item -ItemType Directory -Path $scanApps -Force | Out-Null
New-Item -ItemType Directory -Path $scanProj -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $scanProj 'start.cmd'), "@echo off`r`nexit /b 0`r`n", (New-Object Text.UTF8Encoding($false)))

$scanManifest = @{
    schema = 'launcher-hub/v1'; profile = 'service'; id = 'scan-demo'; name = 'Scan Demo'
    group = 'test'; order = 900; workingDirectory = $scanProj
    run = @{ shell = 'cmd'; start = 'start.cmd'; timeoutSeconds = 30 }
    source = @{ kind = 'shortcut'; path = (Join-Path $env:USERPROFILE 'Desktop\Scan Demo.lnk') }
}
[IO.File]::WriteAllText((Join-Path $scanApps 'scan-demo.json'), ($scanManifest | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))

$r = Run-Hub @('--apps', $scanApps, 'scan', '--json')
$doc = $null; try { $doc = $r.Text | ConvertFrom-Json } catch { }
Check 'scan finds the script' ($r.Code -eq 0 -and $doc.dead -eq 0 -and $doc.ok -eq 1) $r.Text
Check 'scan reports the resolved path' ($doc.entries[0].target -like '*\start.cmd') ([string]$doc.entries[0].target)

$r = Run-Hub @('--apps', $scanApps, 'scan', '--repair')
Check 'repair exits 0' ($r.Code -eq 0) $r.Text
$after = Get-Content (Join-Path $scanApps 'scan-demo.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Check 'repair rewrites source to the script' ($after.source.kind -eq 'script' -and $after.source.path -like '*\start.cmd') ([string]$after.source.path)

Remove-Item (Join-Path $scanProj 'start.cmd') -Force
$r = Run-Hub @('--apps', $scanApps, 'scan', '--json')
$doc = $null; try { $doc = $r.Text | ConvertFrom-Json } catch { }
Check 'scan detects a missing script' ($r.Code -eq 1 -and $doc.dead -eq 1) $r.Text

$r = Run-Hub @('--apps', $scanApps, 'scan', '--clean')
Check 'clean exits 0' ($r.Code -eq 0) $r.Text
Check 'manifest moved out of apps' (-not (Test-Path (Join-Path $scanApps 'scan-demo.json'))) (Get-ChildItem $scanApps | Out-String)
$q = Join-Path (Join-Path $scanRoot 'state') 'quarantine\apps'
Check 'quarantine keeps the manifest' ((Get-ChildItem $q -Filter 'scan-demo-*.json' -ErrorAction SilentlyContinue | Measure-Object).Count -eq 1) ((Get-ChildItem $q -ErrorAction SilentlyContinue | Out-String))

$qFile = Get-ChildItem $q -Filter 'scan-demo-*.json' | Select-Object -First 1
Move-Item $qFile.FullName (Join-Path $scanApps 'scan-demo.json') -Force
[IO.File]::WriteAllText((Join-Path $scanProj 'start.cmd'), "@echo off`r`nexit /b 0`r`n", (New-Object Text.UTF8Encoding($false)))
$r = Run-Hub @('--apps', $scanApps, 'scan', '--json')
Check 'restored entry scans ok' ($r.Code -eq 0) $r.Text

$offProj = Join-Path $scanRoot 'offline'
$off = @{
    schema = 'launcher-hub/v1'; profile = 'service'; id = 'offline-demo'; name = 'Offline Demo'
    group = 'test'; order = 901; workingDirectory = $offProj
    run = @{ shell = 'cmd'; start = 'start.cmd' }
}
[IO.File]::WriteAllText((Join-Path $scanApps 'offline-demo.json'), ($off | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))
$r = Run-Hub @('--apps', $scanApps, 'scan', '--json')
$doc = $null; try { $doc = $r.Text | ConvertFrom-Json } catch { }
Check 'missing working directory is offline, not dead' ($doc.dead -eq 0 -and $doc.offline -eq 1) $r.Text
$r = Run-Hub @('--apps', $scanApps, 'scan', '--clean')
Check 'offline entry is not cleaned' (Test-Path (Join-Path $scanApps 'offline-demo.json')) (Get-ChildItem $scanApps | Out-String)

Remove-Item $scanRoot -Recurse -Force -ErrorAction SilentlyContinue

Remove-Item $badRoot -Recurse -Force -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- [17] boundaries
Write-Host ""
Write-Host "[17] hostile / boundary inputs"

$bRoot = Join-Path $env:TEMP ('hub-edge-' + $script:stamp)
$bApps = Join-Path $bRoot 'apps'
$bProj = Join-Path $bRoot 'proj'
New-Item -ItemType Directory $bApps, $bProj -Force | Out-Null

function Write-EdgeManifest {
    param([string]$File, [string]$Json)
    [IO.File]::WriteAllText((Join-Path $bApps $File), $Json, (New-Object Text.UTF8Encoding($false)))
}

function New-EdgeJson {
    param([string]$Id, [string]$Dir, [string]$Start, [string]$Stop, [int]$Timeout = 20)
    $run = '{"shell":"cmd","start":"' + $Start + '"'
    if ($Stop) { $run += ',"stop":"' + $Stop + '"' }
    $run += ',"timeoutSeconds":' + $Timeout + '}'
    return '{"schema":"launcher-hub/v1","profile":"service","id":"' + $Id + '","name":"' + $Id +
        '","group":"test","order":910,"workingDirectory":"' + ($Dir -replace '\\', '\\') + '","run":' + $run + '}'
}

# 1) CLI contract: usage and unknown names use dedicated exit codes
$r = Run-Hub @()
Check 'no arguments exits 2' ($r.Code -eq 2) $r.Text
$r = Run-Hub @('nosuchcommand')
Check 'unknown command exits 2' ($r.Code -eq 2) $r.Text
$r = Run-Hub @('--apps', $bApps, 'start', 'no-such-app')
Check 'unknown app exits 3' ($r.Code -eq 3) $r.Text

# 2) a start script that fails immediately must be reported as a failure, not "ok"
[IO.File]::WriteAllText((Join-Path $bProj 'fail.cmd'), "@echo off`r`nexit /b 7`r`n", (New-Object Text.ASCIIEncoding))
Write-EdgeManifest 'fail-demo.json' (New-EdgeJson 'fail-demo' $bProj 'fail.cmd' '')
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Run-Hub @('--apps', $bApps, 'start', 'fail-demo')
$elapsed = $sw.Elapsed.TotalSeconds
Check 'failed start exits non-zero' ($r.Code -ne 0) ($r.Text + ' code=' + $r.Code)
Check 'failed start reports the exit code' ($r.Text -match 'exit 7') $r.Text
Check 'failed start does not wait out the timeout' ($elapsed -lt 15) ([string][int]$elapsed)
$r = Run-Hub @('--apps', $bApps, 'status', 'fail-demo', '--json')
Check 'failed start leaves the app not running' (($r.Text -notmatch '"state":"running"')) $r.Text

# 3) a start script that does not exist fails fast and clearly
Write-EdgeManifest 'miss-demo.json' (New-EdgeJson 'miss-demo' $bProj 'no-such.cmd' '')
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Run-Hub @('--apps', $bApps, 'start', 'miss-demo')
Check 'missing script exits non-zero' ($r.Code -ne 0) ($r.Text + ' code=' + $r.Code)
Check 'missing script fails fast' ($sw.Elapsed.TotalSeconds -lt 15) ([string][int]$sw.Elapsed.TotalSeconds)

# 4) the hub must hand LAUNCHERHUB_NONINTERACTIVE to the scripts it runs:
#    every project uses it to skip "pause", which would otherwise block headless.
$envOut = Join-Path $bProj 'env.txt'
[IO.File]::WriteAllText((Join-Path $bProj 'stop.cmd'),
    "@echo off`r`n> `"%~dp0env.txt`" echo %LAUNCHERHUB_NONINTERACTIVE%`r`nexit /b 0`r`n", (New-Object Text.ASCIIEncoding))
Write-EdgeManifest 'env-demo.json' (New-EdgeJson 'env-demo' $bProj 'fail.cmd' 'stop.cmd')
$r = Run-Hub @('--apps', $bApps, 'stop', 'env-demo')
$envText = ''
if (Test-Path $envOut) { $envText = (Get-Content $envOut -Raw).Trim() }
Check 'stop script ran and exited 0' ($r.Text -match 'exit=0') $r.Text
Check 'hub passes LAUNCHERHUB_NONINTERACTIVE=1' ($envText -eq '1') ('[' + $envText + ']')

# 5) a working directory with non-ASCII characters still resolves the script
$cnDir = Join-Path $bRoot ([string][char]0x4E2D + [string][char]0x6587)
New-Item -ItemType Directory $cnDir -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $cnDir 'u.cmd'), "@echo off`r`nexit /b 3`r`n", (New-Object Text.ASCIIEncoding))
Write-EdgeManifest 'uni-demo.json' (New-EdgeJson 'uni-demo' $cnDir 'u.cmd' '')
$r = Run-Hub @('--apps', $bApps, 'start', 'uni-demo')
Check 'unicode path resolves and reports its own exit code' ($r.Text -match 'exit 3') $r.Text

# 6) duplicate ids and unparsable manifests are validation errors, not crashes
[IO.File]::WriteAllText((Join-Path $bApps 'dup-a.json'), (New-EdgeJson 'dup' $bProj 'fail.cmd' ''), (New-Object Text.UTF8Encoding($false)))
[IO.File]::WriteAllText((Join-Path $bApps 'dup-b.json'), (New-EdgeJson 'dup' $bProj 'fail.cmd' ''), (New-Object Text.UTF8Encoding($false)))
$r = Run-Hub @('--apps', $bApps, 'validate')
Check 'duplicate id fails validation' ($r.Code -eq 1) $r.Text
Remove-Item (Join-Path $bApps 'dup-b.json') -Force

[IO.File]::WriteAllText((Join-Path $bApps 'broken.json'), '{"schema":"launcher-hub/v1", oops}', (New-Object Text.UTF8Encoding($false)))
$r = Run-Hub @('--apps', $bApps, 'validate')
Check 'broken json fails validation' ($r.Code -eq 1) $r.Text
Check 'broken json is named' ($r.Text -match 'broken\.json') $r.Text
Check 'other manifests still validate' ($r.Text -match 'OK') $r.Text
Remove-Item (Join-Path $bApps 'broken.json') -Force

# 7) a corrupted settings file falls back to defaults instead of crashing
$bState = Join-Path $bRoot 'state'
New-Item -ItemType Directory $bState -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $bState 'settings.json'), '{ not json', (New-Object Text.UTF8Encoding($false)))
$r = Run-Hub @('--apps', $bApps, 'config', 'get', 'appearance.theme')
Check 'corrupt settings falls back to defaults' ($r.Code -eq 0 -and $r.Text -match 'dark|light|system') $r.Text

# 8) tail stays bounded on a large log
$bigLog = Join-Path $bProj 'big.log'
$sb = New-Object System.Text.StringBuilder
for ($i = 1; $i -le 120000; $i++) { [void]$sb.AppendLine('line ' + $i + ' ' + ('x' * 20)) }
[IO.File]::WriteAllText($bigLog, $sb.ToString(), (New-Object Text.ASCIIEncoding))
$bigJson = '{"schema":"launcher-hub/v1","profile":"service","id":"big-demo","name":"big-demo","group":"test","order":911,"workingDirectory":"' + ($bProj -replace '\\', '\\') + '","run":{"shell":"cmd","start":"fail.cmd","log":"big.log","timeoutSeconds":20}}'
Write-EdgeManifest 'big-demo.json' $bigJson
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Run-Hub @('--apps', $bApps, 'tail', 'big-demo', '-n', '3')
Check 'tail on a multi-MB log exits 0' ($r.Code -eq 0) $r.Text
Check 'tail returns the newest lines' ($r.Text -match 'line 120000') $r.Text
Check 'tail on a big log is fast' ($sw.Elapsed.TotalSeconds -lt 10) ([string][int]$sw.Elapsed.TotalSeconds)

# ---------------------------------------------------------------- [18] process identity
Write-Host ""
Write-Host "[18] process identity (expectCommandLine)"
$mRoot = Join-Path $env:TEMP ('hub-match-' + $script:stamp)
$mApps = Join-Path $mRoot 'apps'
$mProj = Join-Path $mRoot 'proj'
New-Item -ItemType Directory $mApps, $mProj -Force | Out-Null
Copy-Item (Join-Path $env:SystemRoot 'System32\PING.EXE') (Join-Path $mProj 'lh-pinger2.exe') -Force

function Write-MatchManifest {
    param([string]$Id, [string]$ExtraJson)
    $json = '{"schema":"launcher-hub/v1","profile":"process","id":"' + $Id + '","name":"' + $Id +
        '","group":"test","order":960,"workingDirectory":"' + ($mProj -replace '\\', '\\') +
        '","expectProcess":["lh-pinger2"]' + $ExtraJson +
        ',"run":{"shell":"direct","start":"lh-pinger2.exe -n 120 127.0.0.1","timeoutSeconds":30}}'
    [IO.File]::WriteAllText((Join-Path $mApps ($Id + '.json')), $json, (New-Object Text.UTF8Encoding($false)))
}

Write-MatchManifest 'match-any' ''
Write-MatchManifest 'match-token-ok' ',"expectCommandLine":["127.0.0.1"]'
Write-MatchManifest 'match-token-no' ',"expectCommandLine":["launcherhub-token-zzz"]'

$pinger = Start-Process -FilePath (Join-Path $mProj 'lh-pinger2.exe') -ArgumentList '-n', '120', '127.0.0.1' -WindowStyle Hidden -PassThru
# The process snapshot and the command-line cache both live for two seconds.
Start-Sleep -Seconds 3

$r = Run-Hub @('--apps', $mApps, 'status', 'match-any', '--json')
Check 'a name match alone still reports running' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $mApps, 'status', 'match-token-ok', '--json')
Check 'a token present in the command line reports running' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $mApps, 'status', 'match-token-no', '--json')
Check 'the same image name with another command line is stopped' ($r.Code -eq 1) $r.Text
Check 'the detail names the required token' ($r.Text -match 'launcherhub-token-zzz') $r.Text

Stop-Process -Id $pinger.Id -Force -ErrorAction SilentlyContinue
Remove-Item $mRoot -Recurse -Force -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- [19] verified stop
Write-Host ""
Write-Host "[19] stop is verified, never just exit 0"

$r = Run-Hub @('--apps', $apps, 'start', 'demo-service')
Check 'fixture service is up for the stop tests' ($r.Code -eq 0) $r.Text

$sRoot = Join-Path $env:TEMP ('hub-stop-' + $script:stamp)
$sApps = Join-Path $sRoot 'apps'
New-Item -ItemType Directory $sApps -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $apps '..\noop.cmd'), "@echo off`r`nexit /b 0`r`n", (New-Object Text.ASCIIEncoding))
$noopManifest = '{"schema":"launcher-hub/v1","profile":"service","id":"noop-stop","name":"Noop Stop","group":"test","order":961,' +
    '"workingDirectory":"' + ((Resolve-Path (Join-Path $apps '..')).Path -replace '\\', '\\') + '",' +
    '"ports":[18099],"run":{"shell":"cmd","start":"noop.cmd","stop":"noop.cmd","timeoutSeconds":20},' +
    '"health":{"kind":"http","url":"http://127.0.0.1:18099/","timeoutMs":2000}}'
[IO.File]::WriteAllText((Join-Path $sApps 'noop-stop.json'), $noopManifest, (New-Object Text.UTF8Encoding($false)))

# The stop script exits 0 but the fixture service keeps the port: that must be a failure.
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Run-Hub @('--apps', $sApps, 'stop', 'noop-stop')
Check 'a stop that leaves the service running exits non-zero' ($r.Code -ne 0) ($r.Text + ' code=' + $r.Code)
Check 'the stop script itself did exit 0' ($r.Text -match 'exit=0') $r.Text
Check 'the failure names the port that is still held' ($r.Text -match '18099') $r.Text
Check 'verification does not wait out the whole timeout' ($sw.Elapsed.TotalSeconds -lt 45) ([string][int]$sw.Elapsed.TotalSeconds)

# Raw "run" keeps its meaning: execute this command, report its exit code.
$r = Run-Hub @('--apps', $sApps, 'run', 'noop-stop', 'stop')
Check 'raw run still reports only the command exit code' ($r.Code -eq 0) $r.Text

# Stopping an already stopped app is a fast success, not an error.
$r = Run-Hub @('--apps', $apps, 'stop', 'demo-service')
Check 'stop of a running fixture succeeds' ($r.Code -eq 0) $r.Text
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Run-Hub @('--apps', $apps, 'stop', 'demo-service')
Check 'stop is idempotent' ($r.Code -eq 0) $r.Text
Check 'idempotent stop returns fast' ($sw.Elapsed.TotalSeconds -lt 25) ([string][int]$sw.Elapsed.TotalSeconds)

# restart without a restart command = stop + start, and it must really come back.
$r = Run-Hub @('--apps', $apps, 'start', 'demo-service')
Check 'fixture is up before restart' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'restart', 'demo-service')
Check 'restart exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'status', 'demo-service', '--json')
Check 'restart leaves the service running' ($r.Code -eq 0 -and $r.Text -match '"state":"running"') $r.Text

# A stop script that never returns must be killed at its timeout, not hang the hub.
[IO.File]::WriteAllText((Join-Path $apps '..\hang.cmd'), "@echo off`r`nping -n 60 127.0.0.1 >nul`r`nexit /b 0`r`n", (New-Object Text.ASCIIEncoding))
$hangManifest = '{"schema":"launcher-hub/v1","profile":"service","id":"hang-stop","name":"Hang Stop","group":"test","order":962,' +
    '"workingDirectory":"' + ((Resolve-Path (Join-Path $apps '..')).Path -replace '\\', '\\') + '",' +
    '"run":{"shell":"cmd","start":"hang.cmd","stop":"hang.cmd","timeoutSeconds":3}}'
[IO.File]::WriteAllText((Join-Path $sApps 'hang-stop.json'), $hangManifest, (New-Object Text.UTF8Encoding($false)))
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Run-Hub @('--apps', $sApps, 'stop', 'hang-stop')
Check 'a hanging stop script fails instead of blocking' ($r.Code -ne 0) ($r.Text + ' code=' + $r.Code)
Check 'a hanging stop script is cut at its timeout' ($sw.Elapsed.TotalSeconds -lt 40) ([string][int]$sw.Elapsed.TotalSeconds)

Run-Hub @('--apps', $apps, 'stop', 'demo-service') | Out-Null
Remove-Item (Join-Path $apps '..\noop.cmd'), (Join-Path $apps '..\hang.cmd') -Force -ErrorAction SilentlyContinue
Remove-Item $sRoot -Recurse -Force -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- [21] expectPath fallback
Write-Host ""
Write-Host "[21] process identity fallback (expectPath when WMI is unavailable)"

$pRoot = Join-Path $env:TEMP ('hub-path-' + $script:stamp)
$pApps = Join-Path $pRoot 'apps'
$pProj = Join-Path $pRoot 'proj'
New-Item -ItemType Directory $pApps, $pProj -Force | Out-Null
Copy-Item (Join-Path $env:SystemRoot 'System32\PING.EXE') (Join-Path $pProj 'lh-pinger3.exe') -Force
$pToken = Split-Path $pRoot -Leaf

function Write-PathManifest {
    param([string]$Id, [string]$ExtraJson)
    $json = '{"schema":"launcher-hub/v1","profile":"process","id":"' + $Id + '","name":"' + $Id +
        '","group":"test","order":970,"workingDirectory":"' + ($pProj -replace '\\', '\\') +
        '","expectProcess":["lh-pinger3"]' + $ExtraJson +
        ',"run":{"shell":"direct","start":"lh-pinger3.exe -n 120 127.0.0.1","timeoutSeconds":30}}'
    [IO.File]::WriteAllText((Join-Path $pApps ($Id + '.json')), $json, (New-Object Text.UTF8Encoding($false)))
}

Write-PathManifest 'path-primary' (',"expectPath":["' + $pToken + '"]')
Write-PathManifest 'path-fallback' (',"expectCommandLine":["launcherhub-token-zzz"],"expectPath":["' + $pToken + '"]')
Write-PathManifest 'path-fallback-miss' (',"expectCommandLine":["launcherhub-token-zzz"],"expectPath":["launcherhub-path-zzz"]')

$pinger3 = Start-Process -FilePath (Join-Path $pProj 'lh-pinger3.exe') -ArgumentList '-n', '120', '127.0.0.1' -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 3

$r = Run-Hub @('--apps', $pApps, 'status', 'path-primary', '--json')
Check 'a path-only rule reports running' ($r.Code -eq 0) $r.Text

$r = Run-Hub @('--apps', $pApps, 'status', 'path-fallback', '--json')
Check 'with a readable command line the fallback is not used' ($r.Code -eq 1) $r.Text

$env:LAUNCHERHUB_NO_WMI = '1'
try {
    $r = Run-Hub @('--apps', $pApps, 'status', 'path-fallback', '--json')
    Check 'without WMI the path fallback reports running' ($r.Code -eq 0) $r.Text
    $r = Run-Hub @('--apps', $pApps, 'status', 'path-fallback-miss', '--json')
    Check 'without WMI a wrong path still reports stopped' ($r.Code -eq 1) $r.Text
} finally {
    Remove-Item Env:\LAUNCHERHUB_NO_WMI -ErrorAction SilentlyContinue
}

Stop-Process -Id $pinger3.Id -Force -ErrorAction SilentlyContinue
Remove-Item $pRoot -Recurse -Force -ErrorAction SilentlyContinue

Remove-Item $bRoot -Recurse -Force -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- [22] app icon
Write-Host "[22] app icon (multi-size, per-size rendering)"

Add-Type -AssemblyName System.Drawing

$icoPath = Join-Path $root 'assets\hub.ico'
Check 'assets\hub.ico exists' (Test-Path $icoPath) ''
$icoBytes = [IO.File]::ReadAllBytes($icoPath)
Check 'icon is not a stub' ($icoBytes.Length -gt 8000) ("{0} bytes" -f $icoBytes.Length)

$count = [BitConverter]::ToUInt16($icoBytes, 4)
Check 'icon declares 10 frames' ($count -eq 10) ("count=" + $count)

$entries = New-Object System.Collections.Generic.List[object]
for ($i = 0; $i -lt $count; $i++) {
    $o = 6 + $i * 16
    $w = [int]$icoBytes[$o]
    if ($w -eq 0) { $w = 256 }
    $entries.Add([pscustomobject]@{
        Size   = $w
        Bytes  = [BitConverter]::ToInt32($icoBytes, $o + 8)
        Offset = [BitConverter]::ToInt32($icoBytes, $o + 12)
    })
}

$declared = @($entries | ForEach-Object { $_.Size }) -join ','
Check 'frames cover 16/20/24/32/40/48/64/96/128/256' ($declared -eq '16,20,24,32,40,48,64,96,128,256') $declared

$inBounds = $true
$allPng = $true
foreach ($e in $entries) {
    if ($e.Offset + $e.Bytes -gt $icoBytes.Length) { $inBounds = $false }
    if (-not ($icoBytes[$e.Offset] -eq 0x89 -and $icoBytes[$e.Offset + 1] -eq 0x50)) { $allPng = $false }
}
Check 'every frame is a PNG that fits inside the file' ($inBounds -and $allPng) ''

function Get-IconFrame {
    param($Entry)
    $slice = New-Object byte[] $Entry.Bytes
    [Array]::Copy($icoBytes, $Entry.Offset, $slice, 0, $Entry.Bytes)
    $ms = New-Object System.IO.MemoryStream(, $slice)
    $bmp = [System.Drawing.Bitmap]::FromStream($ms)
    $ms.Dispose()
    return $bmp
}

$frames = @{}
$badSize = @()
$badCorner = @()
$badInk = @()
foreach ($e in $entries) {
    $bmp = Get-IconFrame $e
    $frames[$e.Size] = $bmp
    if ($bmp.Width -ne $e.Size -or $bmp.Height -ne $e.Size) { $badSize += $e.Size }

    # A rounded tile leaves the extreme corner transparent; an opaque corner means
    # the frame was padded or mis-rendered.
    if ($bmp.GetPixel(0, 0).A -ne 0) { $badCorner += $e.Size }

    $ink = 0
    for ($y = 0; $y -lt $bmp.Height; $y++) {
        for ($x = 0; $x -lt $bmp.Width; $x++) {
            if ($bmp.GetPixel($x, $y).A -gt 128) { $ink++ }
        }
    }
    $pct = 100.0 * $ink / ($bmp.Width * $bmp.Height)
    if ($pct -lt 60 -or $pct -gt 99) { $badInk += ("{0}px={1:N0}%" -f $e.Size, $pct) }
}
Check 'every frame decodes at its declared size' ($badSize.Count -eq 0) ($badSize -join ',')
Check 'every frame keeps a transparent corner' ($badCorner.Count -eq 0) ($badCorner -join ',')
Check 'every frame covers 60-99% of its canvas' ($badInk.Count -eq 0) ($badInk -join ',')

# The mark must sit centred and leave the dial hollow: this catches a regression
# to a solid blob, and it fails if the generator goes back to a play triangle.
$big = $frames[256]
$minX = 999; $maxX = -1; $minY = 999; $maxY = -1
for ($y = 0; $y -lt 256; $y++) {
    for ($x = 0; $x -lt 256; $x++) {
        $c = $big.GetPixel($x, $y)
        if ($c.A -gt 128 -and $c.R -gt 235 -and $c.G -gt 235 -and $c.B -gt 235) {
            if ($x -lt $minX) { $minX = $x }
            if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }
            if ($y -gt $maxY) { $maxY = $y }
        }
    }
}
$glyphW = $maxX - $minX + 1
$glyphH = $maxY - $minY + 1
$centerX = ($minX + $maxX) / 2.0
$centerY = ($minY + $maxY) / 2.0
Check 'mark spans 50-60% of the canvas' (($glyphW -ge 126 -and $glyphW -le 154) -and ($glyphH -ge 126 -and $glyphH -le 154)) ("{0}x{1}" -f $glyphW, $glyphH)
Check 'mark is optically centred (+-6px)' (([Math]::Abs($centerX - 128) -le 6) -and ([Math]::Abs($centerY - 128) -le 6)) ("center " + $centerX + "," + $centerY)

# Sample below the stem: its round cap reaches the centre, so (128,128) is white
# by design; a solid disc would be white here too and must fail.
$hole = $big.GetPixel(128, 152)
$holeWhite = ($hole.R -gt 235 -and $hole.G -gt 235 -and $hole.B -gt 235)
Check 'mark keeps a hollow dial' (-not $holeWhite) ("dial pixel " + $hole.R + "," + $hole.G + "," + $hole.B)

# Per-size rendering is the whole point: a 16px frame that matches a downscale of
# the 256px master means the generator regressed to resampling.
$down = New-Object System.Drawing.Bitmap(16, 16)
$dg = [System.Drawing.Graphics]::FromImage($down)
$dg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$dg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$dg.DrawImage($big, (New-Object System.Drawing.Rectangle(0, 0, 16, 16)))
$dg.Dispose()
$small = $frames[16]
$delta = 0.0
for ($y = 0; $y -lt 16; $y++) {
    for ($x = 0; $x -lt 16; $x++) {
        $a = $small.GetPixel($x, $y)
        $b = $down.GetPixel($x, $y)
        $delta += [Math]::Abs($a.R - $b.R) + [Math]::Abs($a.G - $b.G) + [Math]::Abs($a.B - $b.B) + [Math]::Abs($a.A - $b.A)
    }
}
$down.Dispose()
$meanDelta = $delta / (16 * 16 * 4)
Check '16px frame is drawn, not downscaled (mean delta > 6)' ($meanDelta -gt 6) ("delta {0:N1}" -f $meanDelta)

$exeIcon = [System.Drawing.Icon]::ExtractAssociatedIcon((Join-Path $root 'bin\hub.exe'))
Check 'hub.exe carries an icon' ($null -ne $exeIcon -and $exeIcon.Width -ge 16) ''

$binIco = Join-Path $root 'bin\hub.ico'
$sameIcon = (Test-Path $binIco) -and ((Get-FileHash $binIco).Hash -eq (Get-FileHash $icoPath).Hash)
Check 'bin\hub.ico is the same file the build embedded' $sameIcon ''

foreach ($size in $frames.Keys) { $frames[$size].Dispose() }


Write-Host '[23] automation config (rule/scene CRUD, validation, pause)'
$autoDir = Join-Path $root 'tests\fixture\state'
New-Item -ItemType Directory -Force -Path $autoDir | Out-Null
Remove-Item (Join-Path $autoDir 'automation.json') -Force -ErrorAction SilentlyContinue

$r = Run-Hub @('--apps', $apps, 'automation', 'status', '--json')
Check 'automation status exits 0' ($r.Code -eq 0) $r.Text
Check 'automation starts enabled' ($r.Text -match '"enabled": true') $r.Text
Check 'fresh config has no rules' ($r.Text -match '"ruleCount": 0') $r.Text
Check 'fresh config has no errors' ($r.Text -match '"hasErrors": false') $r.Text
Check 'fresh config is not re-seeded with a hollow rule' ($r.Text -notmatch 'startup-apps') $r.Text

$r = Run-Hub @('--apps', $apps, 'automation', 'next', '--json')
Check 'automation next exits 0' ($r.Code -eq 0) $r.Text
Check 'no rules means no upcoming trigger' ($r.Text.Trim() -eq '[]') $r.Text

$r = Run-Hub @('--apps', $apps, 'rules', 'add', 'smoke clock', '--trigger', 'clock', '--at', '23:59', '--days', 'mon', '--target', 'demo-service', '--desired', 'running')
Check 'rules add exits 0' ($r.Code -eq 0) $r.Text

$r = Run-Hub @('--apps', $apps, 'rules', 'list', '--json')
Check 'rules list exits 0' ($r.Code -eq 0) $r.Text
Check 'rules list contains the new rule' ($r.Text -match '"smoke-clock"') $r.Text
Check 'rule targets the fixture app' ($r.Text -match '"targets": \["demo-service"\]') $r.Text

$r = Run-Hub @('--apps', $apps, 'rules', 'disable', 'smoke-clock')
Check 'rules disable exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'rules', 'list', '--json')
Check 'disabled rule is reported disabled' ($r.Text -match '"smoke-clock"[\s\S]*?"enabled": false') $r.Text

$r = Run-Hub @('--apps', $apps, 'rules', 'enable', 'smoke-clock')
Check 'rules enable exits 0' ($r.Code -eq 0) $r.Text

$r = Run-Hub @('--apps', $apps, 'automation', 'next', '--json')
Check 'next lists the clock rule' ($r.Text -match '"smoke-clock"') $r.Text
Check 'next carries an absolute timestamp' ($r.Text -match '"at": "\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}"') $r.Text

$r = Run-Hub @('--apps', $apps, 'rules', 'set', 'smoke-clock', '--desired', 'stopped')
Check 'rules set exits 0' ($r.Code -eq 0) $r.Text

# clock rules need a time: this must be rejected, not silently stored
$r = Run-Hub @('--apps', $apps, 'rules', 'add', 'bad rule', '--trigger', 'clock')
Check 'invalid rule exits 1' ($r.Code -eq 1) $r.Text
Check 'invalid rule explains why' ($r.Text -match 'at') $r.Text
$r = Run-Hub @('--apps', $apps, 'rules', 'rm', 'smoke-clock')
Check 'rules rm exits 0' ($r.Code -eq 0) $r.Text

$r = Run-Hub @('--apps', $apps, 'scenes', 'add', 'Morning', '--target', 'demo-service=running', '--order', '20')
Check 'scenes add exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'scenes', 'list', '--json')
Check 'scenes list contains the new scene' ($r.Text -match '"morning"') $r.Text
Check 'scene keeps the desired state' ($r.Text -match '"desired": "running"') $r.Text

$r = Run-Hub @('--apps', $apps, 'scenes', 'set', 'morning', '--target', 'demo-service=stopped')
Check 'scenes set exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'scenes', 'list', '--json')
Check 'scene update persists' ($r.Text -match '"desired": "stopped"') $r.Text

$r = Run-Hub @('--apps', $apps, 'scenes', 'add', 'Bad', '--target', 'no-such-app=running')
Check 'unknown scene target exits 1' ($r.Code -eq 1) $r.Text
$r = Run-Hub @('--apps', $apps, 'scenes', 'rm', 'morning')
Check 'scenes rm exits 0' ($r.Code -eq 0) $r.Text

$r = Run-Hub @('--apps', $apps, 'automation', 'pause', '30m')
Check 'automation pause exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'automation', 'status', '--json')
Check 'paused status reports a paused window' ($r.Text -match '"paused": "[^"]+') $r.Text
Check 'pausedUntil is set' ($r.Text -match '"pausedUntil": "\d{4}') $r.Text
$r = Run-Hub @('--apps', $apps, 'automation', 'resume')
Check 'automation resume exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'automation', 'status', '--json')
Check 'resumed status is unpaused' ($r.Text -match '"paused": ""') $r.Text

$r = Run-Hub @('--apps', $apps, 'automation', 'events', '--json', '-n', '5')
Check 'automation events exits 0' ($r.Code -eq 0) $r.Text

# The daemon itself is covered by the in-process self test; a real guard process would
# outlive the harness and start touching real apps here.
$r = Run-Hub @('--apps', $apps, 'automation', 'test')
Check 'automation self test exits 0' ($r.Code -eq 0) $r.Text
Check 'automation self test is fully green' ($r.Text -match '(\d+)/\1 ') $r.Text


Write-Host "[24] dependency order (plan, batch order, missing and cyclic dependencies)"

# A private apps directory keeps this section independent of the shared fixture.
$dRoot = Join-Path $env:TEMP ('hub-dep-' + $script:stamp)
$dApps = Join-Path $dRoot 'apps'
$dProj = Join-Path $dRoot 'proj'
New-Item -ItemType Directory $dApps, $dProj -Force | Out-Null

function Write-DepApp {
    param([string]$Id, [string]$Name, [int]$Order, [string[]]$Depends, [string]$Group = 'Dep')
    $map = [ordered]@{
        schema = 'launcher-hub/v1'
        id = $Id
        name = $Name
        group = $Group
        order = $Order
        workingDirectory = $dProj
        profile = 'action'
        run = [ordered]@{ shell = 'powershell'; start = 'exit 0' }
    }
    if ($Depends) { $map['dependsOn'] = @($Depends) }
    $json = $map | ConvertTo-Json -Depth 6
    # No BOM: the manifest reader expects plain UTF-8, like the files the CLI writes.
    [IO.File]::WriteAllText((Join-Path $dApps ($Id + '.json')), $json, (New-Object Text.UTF8Encoding($false)))
}

Write-DepApp -Id 'base-svc' -Name 'Base' -Order 10
Write-DepApp -Id 'mid-svc' -Name 'Mid' -Order 20 -Depends @('base-svc')
Write-DepApp -Id 'top-svc' -Name 'Top' -Order 5 -Depends @('mid-svc')

$r = Run-Hub @('--apps', $dApps, 'plan')
Check 'plan exits 0 for a complete graph' ($r.Code -eq 0) $r.Text
$iBase = $r.Text.IndexOf('base-svc')
$iMid = $r.Text.IndexOf('mid-svc')
$iTop = $r.Text.IndexOf('top-svc')
Check 'plan lists the dependency before its dependent' ($iBase -ge 0 -and $iMid -gt $iBase -and $iTop -gt $iMid) $r.Text

$r = Run-Hub @('--apps', $dApps, 'plan', '--json')
Check 'plan --json exits 0' ($r.Code -eq 0) $r.Text
Check 'plan --json starts with the independent app' ($r.Text -match '"start":\s*\[\s*\{[^}]*"id": "base-svc"') $r.Text
Check 'plan --json reverses the order for stop' ($r.Text -match '"stop":\s*\[\s*"top-svc",\s*"mid-svc",\s*"base-svc"') $r.Text

$r = Run-Hub @('--apps', $dApps, 'start', '--all', '--dry-run')
Check 'dry run exits 0' ($r.Code -eq 0) $r.Text
Check 'dry run keeps the dependency order' (($r.Text.IndexOf('base-svc') -ge 0) -and ($r.Text.IndexOf('base-svc') -lt $r.Text.IndexOf('top-svc'))) $r.Text
Check 'dry run lists every app once' (([regex]::Matches($r.Text, '(?m)^\s+\d+\. ')).Count -eq 3) $r.Text

Write-DepApp -Id 'needy-svc' -Name 'Needy' -Order 30 -Depends @('ghost-svc')
$r = Run-Hub @('--apps', $dApps, 'plan')
Check 'missing dependency is reported' ($r.Code -eq 1) $r.Text
Check 'missing dependency names the missing id' ($r.Text -match 'ghost-svc') $r.Text
$r = Run-Hub @('--apps', $dApps, 'start', '--all', '--dry-run')
Check 'missing dependency does not block a batch' ($r.Code -eq 0) $r.Text

Write-DepApp -Id 'cyc-a' -Name 'CycA' -Order 40 -Depends @('cyc-b') -Group 'Cycle'
Write-DepApp -Id 'cyc-b' -Name 'CycB' -Order 41 -Depends @('cyc-a') -Group 'Cycle'
$r = Run-Hub @('--apps', $dApps, 'plan')
Check 'cycle is reported' ($r.Code -eq 1) $r.Text
Check 'cycle names both apps' (($r.Text -match 'cyc-a') -and ($r.Text -match 'cyc-b')) $r.Text
$r = Run-Hub @('--apps', $dApps, 'start', '--all', '--dry-run')
Check 'cycle does not block a batch' ($r.Code -eq 0) $r.Text

$r = Run-Hub @('--apps', $dApps, 'list', '--json')
Check 'list --json exposes dependsOn' ($r.Text -match '"dependsOn":\s*\[\s*"mid-svc"') $r.Text

# A real batch against the shared fixture: demo-app depends on demo-service, so the
# service must come up first and go down last.
$r = Run-Hub @('--apps', $apps, 'stop', '--all')
Check 'batch stop exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'start', '--all')
Check 'batch start exits 0' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'status', 'demo-service', '--json')
Check 'batch start really started the dependency' ($r.Text -match '"state":\s*"running"') $r.Text
$r = Run-Hub @('--apps', $apps, 'stop', '--all')
Check 'batch stop really stopped the dependency' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'status', 'demo-service', '--json')
Check 'batch stop left the dependency stopped' ($r.Text -match '"state":\s*"stopped"') $r.Text

# Regression: a body written for the shell (`& '.\start.ps1'` with shell=powershell) must
# resolve to the real script. Before the fix the scan invented a path, called the entry
# dead, and the startup sweep quarantined a perfectly healthy project.
$r = Run-Hub @('--apps', $apps, 'scan')
Check 'scan resolves shell-wrapped start scripts' ($r.Code -eq 0) $r.Text
$r = Run-Hub @('--apps', $apps, 'scan', '--clean')
Check 'scan --clean leaves a healthy project alone' ($r.Code -eq 0) $r.Text
Check 'manifests survive a clean sweep' ((Test-Path (Join-Path $apps 'demo-service.json')) -and (Test-Path (Join-Path $apps 'demo-app.json'))) ''

Remove-Item $dRoot -Recurse -Force -ErrorAction SilentlyContinue

Remove-Item (Join-Path $root 'tests\fixture\state') -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ""
Write-Host ("result: " + $script:pass + " passed, " + $script:fail + " failed")
if ($script:fail -gt 0) { exit 1 }
exit 0
