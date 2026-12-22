<#
.SYNOPSIS
    Launcher Hub - entry-script audit (static, no project code is executed).

.DESCRIPTION
    Walks every manifest in apps\, resolves the script behind run.start / run.stop /
    run.status, audits those files and the scripts they reference (depth 1 by default).

    Rules come from real incidents:
      * .cmd must be ASCII + CRLF  (LF or non-ASCII makes cmd.exe eat lines under CP936)
      * .cmd must not carry a UTF-8 BOM (cmd.exe prints the BOM as an error)
      * parenthesised blocks must close on their own line - an unquoted ')' inside
        the body silently ends the block and executes the trailing text as a command
      * a bare 'pause' blocks the hub until its timeout - it needs the
        LAUNCHERHUB_NONINTERACTIVE guard
      * .ps1 must parse; non-ASCII .ps1 must have a BOM (PS 5.1 reads no-BOM as ANSI)
      * .ps1 must not wait for a human (Read-Host / Pause / ReadKey)

.PARAMETER AppsDir
    manifests directory. Default: <repo>\apps

.PARAMETER Depth
    how many reference levels to follow. Default 1 (entry scripts + what they call).

.PARAMETER Json
    emit machine-readable JSON instead of the table.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\audit-scripts.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\audit-scripts.ps1 -Json
#>
[CmdletBinding()]
param(
    [string]$AppsDir,
    [int]$Depth = 1,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

if (-not $AppsDir) {
    $AppsDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'apps'
}
if (-not (Test-Path -LiteralPath $AppsDir)) {
    Write-Error "apps directory not found: $AppsDir"
    exit 2
}

$scriptFileRx = '(?i)([A-Za-z0-9_\-\.\\/:%$~ ]+?\.(?:ps1|cmd|bat))'
$issues = New-Object System.Collections.ArrayList
$audited = @{}   # full path -> $true

function Add-Issue {
    param([string]$File, [string]$Code, [string]$Level, [string]$Text)
    [void]$issues.Add([pscustomobject]@{
        file   = $File
        code   = $Code
        level  = $Level   # error | warn
        text   = $Text
    })
}

function Resolve-EnvPath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $null }
    $expanded = [Environment]::ExpandEnvironmentVariables($Path.Trim().Trim('"'))
    return $expanded
}

function Get-ScriptToken {
    # Pull the script file out of a command line: "start.cmd -NoBrowser",
    # "powershell ... -File scripts\x.ps1", "D:\a\b.cmd", "x.exe".
    param([string]$Command, [string]$WorkingDirectory)

    $cmd = $Command.Trim()
    if ([string]::IsNullOrWhiteSpace($cmd)) { return $null }

    # 1) -File <path> / -FilePath <path> is the explicit form and wins over everything
    $m = [regex]::Match($cmd, '(?i)-file(?:path)?\s+("([^"]+)"|''([^'']+)''|(\S+))')
    if ($m.Success) {
        $raw = @($m.Groups[2].Value, $m.Groups[3].Value, $m.Groups[4].Value) | Where-Object { $_ } | Select-Object -First 1
        return [pscustomobject]@{ Path = $raw; Kind = (Get-Kind $raw); Explicit = $true }
    }

    # 2) quoted path
    $m = [regex]::Match($cmd, '"([^"]+\.(?:ps1|cmd|bat|exe))"')
    if ($m.Success) {
        return [pscustomobject]@{ Path = $m.Groups[1].Value; Kind = (Get-Kind $m.Groups[1].Value); Explicit = $true }
    }

    # 3) the whole command can itself be the path - this is what keeps
    #    "D:\...\Internet Download Manager\IDMan.exe" (spaces, no quotes) intact
    $whole = [Environment]::ExpandEnvironmentVariables($cmd.Trim('"'))
    if ($whole -match '(?i)\.(ps1|cmd|bat|exe)$') {
        if ([IO.Path]::IsPathRooted($whole) -or $WorkingDirectory) {
            $probe = $whole
            if (-not [IO.Path]::IsPathRooted($probe)) { $probe = Join-Path $WorkingDirectory $probe }
            $probe = [IO.Path]::GetFullPath($probe)
            if (Test-Path -LiteralPath $probe) {
                return [pscustomobject]@{ Path = $whole; Kind = (Get-Kind $whole); Explicit = $false }
            }
        }
    }

    # 4) token scan, prefer the first token that exists on disk
    $tokens = $cmd -split '\s+'
    $candidates = @()
    foreach ($t in $tokens) {
        $clean = $t.Trim('"').Trim("'")
        if ($clean -match '(?i)\.(ps1|cmd|bat|exe)$') { $candidates += $clean }
    }
    foreach ($c in $candidates) {
        $full = $c
        if (-not [IO.Path]::IsPathRooted($c) -and $WorkingDirectory) {
            $full = Join-Path $WorkingDirectory $c
        }
        if (Test-Path -LiteralPath $full) {
            return [pscustomobject]@{ Path = $c; Kind = (Get-Kind $c); Explicit = $false }
        }
    }
    if ($candidates.Count -gt 0) {
        return [pscustomobject]@{ Path = $candidates[0]; Kind = (Get-Kind $candidates[0]); Explicit = $false }
    }
    return $null
}

function Get-Kind {
    param([string]$Path)
    $e = [IO.Path]::GetExtension($Path).ToLowerInvariant()
    switch ($e) {
        '.ps1' { 'ps1' }
        '.cmd' { 'cmd' }
        '.bat' { 'cmd' }
        '.exe' { 'exe' }
        default { 'other' }
    }
}

function Test-CmdFile {
    param([string]$Path)
    $bytes = [IO.File]::ReadAllBytes($Path)

    $bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    if ($bom) { Add-Issue $Path 'CMD_BOM' 'error' 'UTF-8 BOM in .cmd - cmd.exe prints it as a syntax error' }

    $bareLF = 0; $crlf = 0
    for ($i = 0; $i -lt $bytes.Length; $i++) {
        if ($bytes[$i] -eq 10) {
            if ($i -gt 0 -and $bytes[$i - 1] -eq 13) { $crlf++ } else { $bareLF++ }
        }
    }
    if ($bareLF -gt 0) {
        Add-Issue $Path 'CMD_LF' 'error' "$bareLF bare LF line ending(s) - use CRLF (cmd.exe mis-parses LF in blocks/labels)"
    }

    $nonAscii = 0
    foreach ($b in $bytes) { if ($b -ge 0x80) { $nonAscii++ } }
    if ($nonAscii -gt 0) {
        Add-Issue $Path 'CMD_ASCII' 'error' "$nonAscii non-ASCII byte(s) - .cmd must stay pure ASCII (CP936 eats following line breaks)"
    }

    $text = [Text.Encoding]::ASCII.GetString($bytes)
    $lines = $text -split "`r?`n"

    # parenthesised blocks: closing ')' must start its own line
    $depth = 0
    $lineNo = 0
    foreach ($line in $lines) {
        $lineNo++
        $t = $line.Trim()
        if ($t -eq '' -or $t -match '^(?i)rem\b' -or $t -match '^::') { continue }

        # ignore quoted content when counting
        $scan = $line -replace '"[^"]*"', '""'
        $opens = ([regex]::Matches($scan, '\(')).Count
        $closes = ([regex]::Matches($scan, '\)')).Count

        if ($depth -gt 0 -and $closes -gt 0) {
            $startsLine = $t.StartsWith(')')
            if (-not $startsLine) {
                Add-Issue $Path 'CMD_PAREN' 'error' ("line {0}: ')' inside a block must start its own line - it closes the block early and the rest is executed as a command: {1}" -f $lineNo, $t)
            }
        }
        $depth += $opens - $closes
        if ($depth -lt 0) { $depth = 0 }
    }
    if ($depth -ne 0) {
        Add-Issue $Path 'CMD_PAREN' 'error' "parenthesis depth ends at $depth - unbalanced block"
    }

    # bare pause: must be guarded by LAUNCHERHUB_NONINTERACTIVE on the same line
    $lineNo = 0
    foreach ($line in $lines) {
        $lineNo++
        $t = $line.Trim()
        if ($t -match '^(?i)rem\b' -or $t -match '^::') { continue }
        if ($t -match '(?i)(^|[&|(]\s*)pause(\s|$|[&|)])') {
            if ($t -notmatch 'LAUNCHERHUB_NONINTERACTIVE') {
                Add-Issue $Path 'CMD_PAUSE' 'warn' ("line {0}: bare 'pause' - blocks the hub until its timeout; guard with 'if not defined LAUNCHERHUB_NONINTERACTIVE'" -f $lineNo)
            }
        }
    }

    # exit inside a block: endlocal & exit /b is fine, a bare exit kills the caller's chain
    $lineNo = 0
    foreach ($line in $lines) {
        $lineNo++
        $t = $line.Trim()
        if ($t -match '^(?i)rem\b' -or $t -match '^::') { continue }
        if ($t -match '(?i)^exit\s+(?!\/b)') {
            Add-Issue $Path 'CMD_EXIT' 'warn' ("line {0}: 'exit' without /b terminates the whole console, not just this script" -f $lineNo)
        }
    }
}

function Test-Ps1File {
    param([string]$Path)
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    $nonAscii = 0
    foreach ($b in $bytes) { if ($b -ge 0x80) { $nonAscii++ } }
    # a BOM itself is 3 non-ASCII bytes
    $realNonAscii = if ($bom) { $nonAscii - 3 } else { $nonAscii }
    if ($realNonAscii -gt 0 -and -not $bom) {
        Add-Issue $Path 'PS1_NO_BOM' 'error' "$realNonAscii non-ASCII byte(s) without BOM - PowerShell 5.1 decodes it as ANSI and the script breaks"
    }

    $tokens = $null; $errors = $null
    try {
        [void][System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    } catch {
        Add-Issue $Path 'PS1_PARSE' 'error' "parser threw: $($_.Exception.Message)"
        return
    }
    if ($errors -and $errors.Count -gt 0) {
        foreach ($e in $errors) {
            Add-Issue $Path 'PS1_PARSE' 'error' ("line {0}: {1}" -f $e.Extent.StartLineNumber, $e.Message)
        }
    }

    $text = [IO.File]::ReadAllText($Path)
    # drop block comments but keep their line breaks so reported line numbers stay
    # aligned with the real file
    $code = [regex]::Replace($text, '(?s)<#.*?#>', {
            param($m)
            $n = ([regex]::Matches($m.Value, "`n")).Count
            "`n" * [Math]::Max($n, 1)
        })
    $lineNo = 0
    foreach ($line in ($code -split "`r?`n")) {
        $lineNo++
        $t = $line
        $hash = $t.IndexOf('#')
        if ($hash -ge 0) { $t = $t.Substring(0, $hash) }
        $t = $t.Trim()
        if ($t -eq '') { continue }
        if ($t -match '(?i)\b(Read-Host|Pause)\b' -or $t -match '(?i)\$Host\.UI\.RawUI\.ReadKey') {
            Add-Issue $Path 'PS1_INTERACTIVE' 'warn' ("line {0}: waits for a human ({1}) - the hub runs headless" -f $lineNo, $t)
        }
    }
}

function Test-ExeFile {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) {
        Add-Issue $Path 'EXE_MISSING' 'error' 'executable not found'
    }
}

function Get-References {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    $text = [IO.File]::ReadAllText($Path)
    $found = @()
    foreach ($line in ($text -split "`r?`n")) {
        $t = $line.Trim()
        # comments, banners and echo text do not execute anything - following them
        # produces false positives (upstream .bat files, interactive menus in docs)
        if ($t -eq '') { continue }
        if ($t -match '^(?i)rem\b') { continue }
        if ($t -match '^::') { continue }
        if ($t -match '^(?i)echo\b') { continue }
        if ($t -match '^(?i)title\b') { continue }
        if ($t -match '^\s*#') { continue }

        foreach ($m in [regex]::Matches($t, '(?i)([A-Za-z0-9_\-\.\\/ %~]+\.(?:ps1|cmd|bat))')) {
            $raw = $m.Groups[1].Value.Trim()
            # "%~dp0scripts\x.ps1" -> "scripts\x.ps1"; "%REPO%\scripts\x.ps1" -> "scripts\x.ps1"
            $raw = $raw -replace '(?i)%~dp0', ''
            $raw = $raw -replace '%[A-Za-z_][A-Za-z0-9_]*%', ''
            $raw = $raw.Trim().TrimStart('\').Trim()
            if ($raw -match '\s') { $raw = ($raw -split '\s+')[-1] }
            if ($raw) { $found += $raw }
        }
    }
    return ($found | Sort-Object -Unique)
}

function Audit-File {
    param([string]$Path, [int]$Level)

    if ($audited.ContainsKey($Path)) { return }
    $audited[$Path] = $true

    if (-not (Test-Path -LiteralPath $Path)) {
        Add-Issue $Path 'MISSING' 'error' 'referenced file does not exist'
        return
    }

    $kind = Get-Kind $Path
    switch ($kind) {
        'cmd' { Test-CmdFile $Path }
        'ps1' { Test-Ps1File $Path }
        'exe' { Test-ExeFile $Path }
    }

    if ($Level -le 0) { return }
    # never scan binaries: reading a 200 MB .exe as text stalls the audit (and can't contain refs)
    if ($kind -notin @('cmd', 'ps1')) { return }
    if ((Get-Item -LiteralPath $Path).Length -gt 1MB) { return }

    $dir = Split-Path -Parent $Path
    foreach ($ref in (Get-References $Path)) {
        $full = $ref
        if (-not [IO.Path]::IsPathRooted($ref)) { $full = Join-Path $dir $ref }
        try { $full = [IO.Path]::GetFullPath($full) } catch { continue }
        if (Test-Path -LiteralPath $full) {
            Audit-File -Path $full -Level ($Level - 1)
        }
    }
}

# ---- walk the manifests -----------------------------------------------------
$manifests = Get-ChildItem -LiteralPath $AppsDir -Filter '*.json' -File |
    Where-Object { $_.Name -ne '_template.json' } | Sort-Object Name

$rows = New-Object System.Collections.ArrayList

foreach ($mf in $manifests) {
    try {
        $j = Get-Content -LiteralPath $mf.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    } catch {
        Add-Issue $mf.FullName 'MANIFEST_JSON' 'error' "invalid JSON: $($_.Exception.Message)"
        continue
    }

    $wd = Resolve-EnvPath $j.workingDirectory
    foreach ($role in 'start', 'stop', 'status') {
        $command = $j.run.$role
        if ([string]::IsNullOrWhiteSpace($command)) { continue }

        $token = Get-ScriptToken -Command $command -WorkingDirectory $wd
        if (-not $token) {
            Add-Issue $mf.FullName 'UNRESOLVED' 'warn' "$role command has no script/exe target: $command"
            continue
        }

        $full = $token.Path
        if (-not [IO.Path]::IsPathRooted($full)) {
            if (-not $wd) {
                Add-Issue $mf.FullName 'NO_WD' 'error' "$role uses a relative path but workingDirectory is empty"
                continue
            }
            $full = Join-Path $wd $full
        }
        $full = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($full))

        [void]$rows.Add([pscustomobject]@{
            app  = $j.id
            role = $role
            kind = $token.Kind
            file = $full
            ok   = (Test-Path -LiteralPath $full)
        })

        Audit-File -Path $full -Level $Depth
    }
}

# ---- report ----------------------------------------------------------------
$errors = @($issues | Where-Object level -eq 'error')
$warns  = @($issues | Where-Object level -eq 'warn')

if ($Json) {
    [pscustomobject]@{
        appsDir = $AppsDir
        files   = @($rows)
        audited = @($audited.Keys | Sort-Object)
        issues  = @($issues)
        summary = [pscustomobject]@{
            apps   = $manifests.Count
            files  = $audited.Count
            errors = $errors.Count
            warns  = $warns.Count
        }
    } | ConvertTo-Json -Depth 6
} else {
    Write-Host ""
    Write-Host "脚本审计  ·  $AppsDir"
    Write-Host ("  {0} 个项目 · {1} 个文件 · {2} 错误 · {3} 警告" -f $manifests.Count, $audited.Count, $errors.Count, $warns.Count)
    Write-Host ('-' * 100)

    if ($issues.Count -eq 0) {
        Write-Host "  全部通过：没有发现编码、换行、语法、块结构或交互阻塞问题。"
    } else {
        foreach ($i in ($issues | Sort-Object level, file)) {
            $tag = if ($i.level -eq 'error') { 'ERROR' } else { 'warn ' }
            Write-Host ("  {0}  {1,-14} {2}" -f $tag, $i.code, $i.file)
            Write-Host ("         {0}" -f $i.text)
        }
    }
    Write-Host ('-' * 100)
    if ($errors.Count -gt 0) { Write-Host "  结论: 不通过 ($($errors.Count) 个错误)" } else { Write-Host "  结论: 通过" }
    Write-Host ""
}

if ($errors.Count -gt 0) { exit 1 } else { exit 0 }
