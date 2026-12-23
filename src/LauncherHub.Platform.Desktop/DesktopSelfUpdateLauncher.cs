using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace LauncherHub.Platform.Desktop;

/// <summary>
/// Launches a detached helper that waits for the running App to exit, swaps the installed
/// app/cli directories from a verified staging directory, and restarts the App. The helper
/// keeps a backup until the swap succeeds and restores it on failure.
/// </summary>
public sealed class DesktopSelfUpdateLauncher : ISelfUpdateLauncher
{
    private readonly int? _parentProcessId;

    public DesktopSelfUpdateLauncher()
    {
    }

    internal DesktopSelfUpdateLauncher(int parentProcessId)
    {
        _parentProcessId = parentProcessId;
    }

    public bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public void Start(SelfUpdateLaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsSupported)
            throw new PlatformNotSupportedException("Self-update is not supported on this platform.");

        string root = Path.GetFullPath(request.InstallRoot);
        string staging = Path.GetFullPath(request.StagingDirectory);
        string logPath = Path.GetFullPath(request.LogPath);
        Validate(request, root, staging);

        string updateRoot = Path.Combine(root, ".launcher-hub-update");
        Directory.CreateDirectory(updateRoot);
        string helperId = Guid.NewGuid().ToString("N");
        string appRel = request.AppExecutableRelativePath.Replace('\\', '/');
        string cliRel = request.CliExecutableRelativePath.Replace('\\', '/');
        int parentPid = _parentProcessId ?? Environment.ProcessId;

        if (OperatingSystem.IsWindows())
        {
            string scriptPath = Path.Combine(updateRoot, "apply-" + helperId + ".ps1");
            File.WriteAllText(scriptPath, WindowsScript, new UTF8Encoding(false));
            StartProcess("powershell.exe", new[]
            {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-WindowStyle",
                "Hidden",
                "-File",
                scriptPath,
                "-ParentPid",
                parentPid.ToString(CultureInfo.InvariantCulture),
                "-Root",
                root,
                "-Staging",
                staging,
                "-AppRel",
                appRel,
                "-CliRel",
                cliRel,
                "-LogPath",
                logPath,
                "-Version",
                request.Version,
            }, root);
            return;
        }

        string shellScriptPath = Path.Combine(updateRoot, "apply-" + helperId + ".sh");
        File.WriteAllText(shellScriptPath, UnixScript, new UTF8Encoding(false));
        StartProcess("/bin/sh", new[]
        {
            shellScriptPath,
            parentPid.ToString(CultureInfo.InvariantCulture),
            root,
            staging,
            appRel,
            cliRel,
            logPath,
            request.Version,
        }, root);
    }

    private static void Validate(SelfUpdateLaunchRequest request, string root, string staging)
    {
        if (string.IsNullOrWhiteSpace(request.Version))
            throw new ArgumentException("An update version is required.", nameof(request));
        if (!Directory.Exists(root))
            throw new InvalidOperationException("安装目录不存在: " + root);
        if (!Directory.Exists(staging))
            throw new InvalidOperationException("更新暂存目录不存在: " + staging);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        if (!staging.StartsWith(rootPrefix, comparison))
            throw new InvalidOperationException("更新暂存目录必须位于安装目录内");
        ValidateRelativeExecutable(request.AppExecutableRelativePath, "app", nameof(request.AppExecutableRelativePath));
        ValidateRelativeExecutable(request.CliExecutableRelativePath, "cli", nameof(request.CliExecutableRelativePath));
    }

    private static void ValidateRelativeExecutable(string path, string expectedDirectory, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
            throw new ArgumentException("Executable path must be relative to the install root.", parameterName);
        string normalized = path.Replace('\\', '/');
        if (normalized.Contains("..", StringComparison.Ordinal) ||
            !normalized.StartsWith(expectedDirectory + "/", StringComparison.Ordinal))
            throw new ArgumentException("Executable path must stay inside the installed " + expectedDirectory + " directory.", parameterName);
    }

    private static void StartProcess(string fileName, IReadOnlyList<string> arguments, string workingDirectory)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
        using Process? helper = Process.Start(startInfo);
        if (helper is null)
            throw new InvalidOperationException("无法启动更新助手进程");
    }

    private const string WindowsScript = """
param(
    [int]$ParentPid,
    [string]$Root,
    [string]$Staging,
    [string]$AppRel,
    [string]$CliRel,
    [string]$LogPath,
    [string]$Version
)
$ErrorActionPreference = 'Stop'

function Write-Log([string]$Message) {
    try {
        $dir = Split-Path -Parent $LogPath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        $line = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss') + ' [self-update] ' + $Message
        Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
    } catch { }
}

function Remove-Tree([string]$Path) {
    if ($Path -and (Test-Path -LiteralPath $Path)) {
        try { Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop } catch { }
    }
}

function Move-WithRetry([string]$Source, [string]$Destination) {
    for ($i = 0; $i -lt 30; $i++) {
        try {
            Move-Item -LiteralPath $Source -Destination $Destination -Force -ErrorAction Stop
            return
        } catch {
            if ($i -eq 29) { throw }
            Start-Sleep -Milliseconds 250
        }
    }
}

function Stop-ProcessesUnder([string]$Root) {
    try {
        Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
            $_.ExecutablePath -and $_.ExecutablePath.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)
        } | ForEach-Object {
            try { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } catch { }
        }
    } catch { }
}

function Start-App([string]$Exe) {
    if (-not (Test-Path -LiteralPath $Exe)) { return }
    try {
        Start-Process -FilePath $Exe -WorkingDirectory (Split-Path -Parent $Exe) | Out-Null
        Write-Log ('restarted ' + $Exe)
    } catch {
        Write-Log ('restart failed: ' + $_.Exception.Message)
    }
}

Write-Log ('helper started version=' + $Version + ' root=' + $Root)
$stagedApp = Join-Path $Staging 'app'
$stagedCli = Join-Path $Staging 'cli'
$appDir = Join-Path $Root (Split-Path -Parent $AppRel)
$cliDir = Join-Path $Root (Split-Path -Parent $CliRel)
$appExe = Join-Path $Root $AppRel
$backup = Join-Path $Root ('.launcher-hub-update-backup-' + [Guid]::NewGuid().ToString('N'))
$appBackup = Join-Path $backup 'app'
$cliBackup = Join-Path $backup 'cli'

if (-not (Test-Path -LiteralPath $stagedApp) -or -not (Test-Path -LiteralPath $stagedCli)) {
    Write-Log 'staging directory is incomplete'
    exit 1
}

$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline) {
    if (-not (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 200
}
if (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue) {
    Write-Log ('parent process did not exit: ' + $ParentPid)
    exit 1
}
Stop-ProcessesUnder $Root
Start-Sleep -Milliseconds 700

$movedApp = $false
$movedCli = $false
$installedApp = $false
$installedCli = $false

function Restore-Backup {
    if ($installedApp -and (Test-Path -LiteralPath $appDir)) { Remove-Tree $appDir }
    if ($installedCli -and (Test-Path -LiteralPath $cliDir)) { Remove-Tree $cliDir }
    if ($movedApp -and (Test-Path -LiteralPath $appBackup)) {
        try { Move-Item -LiteralPath $appBackup -Destination $appDir -Force -ErrorAction Stop } catch { Write-Log ('restore app failed: ' + $_.Exception.Message) }
    }
    if ($movedCli -and (Test-Path -LiteralPath $cliBackup)) {
        try { Move-Item -LiteralPath $cliBackup -Destination $cliDir -Force -ErrorAction Stop } catch { Write-Log ('restore cli failed: ' + $_.Exception.Message) }
    }
    Remove-Tree $backup
}

try {
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    if (Test-Path -LiteralPath $appDir) {
        Move-WithRetry $appDir $appBackup
        $movedApp = $true
    }
    if (Test-Path -LiteralPath $cliDir) {
        Move-WithRetry $cliDir $cliBackup
        $movedCli = $true
    }
    Move-WithRetry $stagedApp $appDir
    $installedApp = $true
    Move-WithRetry $stagedCli $cliDir
    $installedCli = $true
    if (-not (Test-Path -LiteralPath $appExe)) { throw 'new app executable is missing after swap' }
    Remove-Tree $backup
    Remove-Tree $Staging
    Get-ChildItem -LiteralPath $Root -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like 'app.bak-*' -or $_.Name -like 'cli.bak-*' -or $_.Name -like '.launcher-hub-update-backup-*' } |
        ForEach-Object { Remove-Tree $_.FullName }
    Write-Log 'update applied'
    Start-App $appExe
    Write-Log 'helper finished'
    exit 0
} catch {
    Write-Log ('update failed: ' + $_.Exception.Message)
    Restore-Backup
    Start-App $appExe
    exit 1
}
""";

    private const string UnixScript = """
#!/bin/sh
PARENT_PID="$1"
ROOT="$2"
STAGING="$3"
APP_REL="$4"
CLI_REL="$5"
LOG_PATH="$6"
VERSION="$7"

log() {
    mkdir -p "$(dirname "$LOG_PATH")" 2>/dev/null || true
    printf '%s [self-update] %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "$*" >> "$LOG_PATH" 2>/dev/null || true
}

start_app() {
    EXE="$ROOT/$APP_REL"
    if [ ! -x "$EXE" ]; then return 0; fi
    APP_DIR="$(dirname "$EXE")"
    (cd "$APP_DIR" 2>/dev/null && nohup "$EXE" >/dev/null 2>&1 &) || true
    log "restarted $EXE"
}

log "helper started version=$VERSION root=$ROOT"
STAGED_APP="$STAGING/app"
STAGED_CLI="$STAGING/cli"
APP_DIR="$ROOT/$(dirname "$APP_REL")"
CLI_DIR="$ROOT/$(dirname "$CLI_REL")"
APP_EXE="$ROOT/$APP_REL"
BACKUP="$ROOT/.launcher-hub-update-backup-$$"
APP_BACKUP="$BACKUP/app"
CLI_BACKUP="$BACKUP/cli"
MOVED_APP=0
MOVED_CLI=0
INSTALLED_APP=0
INSTALLED_CLI=0

if [ ! -d "$STAGED_APP" ] || [ ! -d "$STAGED_CLI" ]; then
    log "staging directory is incomplete"
    exit 1
fi

i=0
while [ "$i" -lt 450 ]; do
    if ! kill -0 "$PARENT_PID" 2>/dev/null; then break; fi
    sleep 0.2
    i=$((i + 1))
done
if kill -0 "$PARENT_PID" 2>/dev/null; then
    log "parent process did not exit: $PARENT_PID"
    exit 1
fi
sleep 0.5

rollback() {
    if [ "$INSTALLED_APP" = 1 ]; then rm -rf "$APP_DIR"; fi
    if [ "$INSTALLED_CLI" = 1 ]; then rm -rf "$CLI_DIR"; fi
    if [ "$MOVED_APP" = 1 ] && [ -d "$APP_BACKUP" ]; then mv "$APP_BACKUP" "$APP_DIR" || true; fi
    if [ "$MOVED_CLI" = 1 ] && [ -d "$CLI_BACKUP" ]; then mv "$CLI_BACKUP" "$CLI_DIR" || true; fi
    rm -rf "$BACKUP"
}

move_retry() {
    i=0
    while [ "$i" -lt 20 ]; do
        if mv "$1" "$2" 2>/dev/null; then return 0; fi
        sleep 0.25
        i=$((i + 1))
    done
    return 1
}

fail() {
    log "$1"
    rollback
    start_app
    exit 1
}

mkdir -p "$BACKUP" || { log "cannot create backup directory"; exit 1; }
if [ -d "$APP_DIR" ]; then
    move_retry "$APP_DIR" "$APP_BACKUP" || fail "failed to back up app"
    MOVED_APP=1
fi
if [ -d "$CLI_DIR" ]; then
    move_retry "$CLI_DIR" "$CLI_BACKUP" || fail "failed to back up cli"
    MOVED_CLI=1
fi
move_retry "$STAGED_APP" "$APP_DIR" || fail "failed to install app"
INSTALLED_APP=1
move_retry "$STAGED_CLI" "$CLI_DIR" || fail "failed to install cli"
INSTALLED_CLI=1
[ -f "$APP_EXE" ] || fail "new app executable is missing after swap"
chmod +x "$ROOT/$APP_REL" "$ROOT/$CLI_REL" 2>/dev/null || true
rm -rf "$BACKUP" "$STAGING" 2>/dev/null || true
for d in "$ROOT"/app.bak-* "$ROOT"/cli.bak-*; do
    [ -e "$d" ] && rm -rf "$d" 2>/dev/null || true
done
log "update applied"
start_app
log "helper finished"
exit 0
""";
}
