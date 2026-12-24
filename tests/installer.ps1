# Installer regression: silent install, upgrade, uninstall and the guards around them.
# Everything runs under a throw-away directory and the LauncherHub.Test app id, so the
# real installation and the real uninstall entry are never touched.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tests\installer.ps1
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class LongPathName
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathName(string shortPath, StringBuilder longPath, uint bufferLength);

    public static string Of(string path)
    {
        try
        {
            var buffer = new StringBuilder(1024);
            uint length = GetLongPathName(path, buffer, (uint)buffer.Capacity);
            return length > 0 && length <= buffer.Capacity ? buffer.ToString() : path;
        }
        catch
        {
            return path;
        }
    }
}

public static class ShortcutInfo
{
    private const string ShellLinkClsid = "00021401-0000-0000-C000-000000000046";

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    public static string TargetPath(string linkPath)
    {
        object com = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid(ShellLinkClsid));
            com = Activator.CreateInstance(type);
            var link = (IShellLinkW)com;
            ((IPersistFile)com).Load(linkPath, 0);
            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.ToString();
        }
        finally
        {
            if (com != null && Marshal.IsComObject(com))
            {
                try { Marshal.FinalReleaseComObject(com); } catch { }
            }
        }
    }
}
'@
$root = Split-Path -Parent $PSScriptRoot
$passed = 0
$failed = 0

function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) {
        $script:passed++
        Write-Host ("  PASS  " + $Name)
    } else {
        $script:failed++
        Write-Host ("  FAIL  " + $Name + $(if ($Detail) { "  (" + $Detail + ")" } else { '' }))
    }
}

function Wait-Deleted {
    param([string]$Path, [int]$Seconds = 6)
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (-not (Test-Path $Path)) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return -not (Test-Path $Path)
}

function Normalize-Path {
    param([string]$Path)
    if (-not $Path) { return '' }
    try { return [LongPathName]::Of([IO.Path]::GetFullPath($Path.Trim('"'))).TrimEnd('\') }
    catch { return $Path.Trim('"').TrimEnd('\') }
}

function Same-Path {
    param([string]$Left, [string]$Right)
    return ([string]::Equals((Normalize-Path $Left), (Normalize-Path $Right), [StringComparison]::OrdinalIgnoreCase))
}

function Dump-Logs {
    param([string]$Dir)
    $local = Join-Path $Dir 'install.log'
    if (Test-Path $local) {
        Write-Host '--- install.log ---'
        Get-Content $local -Tail 40 | ForEach-Object { Write-Host ('  ' + $_) }
    }
    $newest = Get-ChildItem $env:TEMP -Filter 'launcher-hub-setup-*.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($newest) {
        Write-Host ('--- ' + $newest.Name + ' ---')
        Get-Content $newest.FullName -Tail 40 | ForEach-Object { Write-Host ('  ' + $_) }
    }
}

$hubInfo = Get-Content (Join-Path $root 'src\Core\HubInfo.cs') -Raw
$version = [regex]::Match($hubInfo, 'Version\s*=\s*"([^"]+)"').Groups[1].Value
$setup = Join-Path $root ("dist\launcher-hub-" + $version + "-setup.exe")
$work = Join-Path $env:TEMP 'launcher-hub-installer-test'
$appId = 'LauncherHub.Test'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\' + $appId
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$desktop = [Environment]::GetFolderPath('Desktop')
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Launcher Hub Test'
$setupArgs = @(('/APPID=' + $appId), '/DESKTOP=0', '/STARTMENU=0', '/LAUNCH=0', '/AUTOSTART=0')
$expectAvalonia = Test-Path (Join-Path $root 'build\avalonia-installer.zip')

Write-Host ("installer test: " + $setup)
Check 'setup package exists' (Test-Path $setup) $setup
if (-not (Test-Path $setup)) {
    Write-Host 'run: powershell -File build.ps1 -Target setup'
    exit 1
}
Check 'setup package is not empty' ((Get-Item $setup).Length -gt 500KB) ([string](Get-Item $setup).Length)

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
if (Test-Path $uninstallKey) { Remove-Item $uninstallKey -Recurse -Force }
foreach ($linkName in @('Launcher Hub Test.lnk', ('Launcher Hub Test (' + [char]0x7ECF + [char]0x5178 + [char]0x7248 + ').lnk'))) {
    $linkPath = Join-Path $desktop $linkName
    if (Test-Path $linkPath) { Remove-Item $linkPath -Force }
}
if (Test-Path $menu) { Remove-Item $menu -Recurse -Force }
$runKeyItem = Get-ItemProperty $runKey -ErrorAction SilentlyContinue
if ($runKeyItem -and ($runKeyItem.PSObject.Properties.Name -contains $appId)) {
    Remove-ItemProperty -Path $runKey -Name $appId -ErrorAction SilentlyContinue
}

$target = Join-Path $work 'install'

# ---------------------------------------------------------------- fresh install
Write-Host ''
Write-Host '[1] silent install'
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $target)) + $setupArgs) -Wait -PassThru
if ($p.ExitCode -ne 0) { Dump-Logs $target }
Check 'install exit code 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
Check 'hub.exe installed' (Test-Path (Join-Path $target 'bin\hub.exe'))
if ($expectAvalonia) {
    Check 'Avalonia app installed' (Test-Path (Join-Path $target 'app\LauncherHub.exe'))
    Check 'Avalonia CLI installed' (Test-Path (Join-Path $target 'cli\launcher-hub.exe'))
}
Check 'hub-cli.exe installed' (Test-Path (Join-Path $target 'bin\hub-cli.exe'))
Check 'uninstall.exe installed' (Test-Path (Join-Path $target 'bin\uninstall.exe'))
Check 'template app copied' (Test-Path (Join-Path $target 'apps\_template.json'))
Check 'docs copied' (Test-Path (Join-Path $target 'docs'))
Check 'source copied' (Test-Path (Join-Path $target 'src\Core\HubInfo.cs'))
Check 'install record written' (Test-Path (Join-Path $target 'install.json'))
if (Test-Path (Join-Path $target 'install.json')) {
    $record = Get-Content (Join-Path $target 'install.json') -Raw | ConvertFrom-Json
    Check 'record app id' ($record.appId -eq $appId) $record.appId
    Check 'record version' ($record.version -eq $version) $record.version
    $recordDir = [LongPathName]::Of([IO.Path]::GetFullPath([string]$record.installDir)).TrimEnd('\')
    $targetDir = [LongPathName]::Of([IO.Path]::GetFullPath($target)).TrimEnd('\')
    Check 'record install dir' ($recordDir -eq $targetDir) ($recordDir + ' != ' + $targetDir)
}
Check 'uninstall registry entry' (Test-Path $uninstallKey)
if (Test-Path $uninstallKey) {
    $entry = Get-ItemProperty $uninstallKey
    Check 'registry version' ($entry.DisplayVersion -eq $version) $entry.DisplayVersion
    Check 'registry uninstall string' ($entry.UninstallString -like '*uninstall.exe*') $entry.UninstallString
    if ($expectAvalonia) {
        $displayIcon = ([string]$entry.DisplayIcon).Trim('"') -replace ',\d+$', ''
        Check 'registry display icon points at Avalonia' (Same-Path $displayIcon (Join-Path $target 'app\LauncherHub.exe')) $entry.DisplayIcon
    } else {
        Check 'registry display icon' ($entry.DisplayIcon -like '*hub.exe,0') $entry.DisplayIcon
    }
}
$runValue = Get-ItemProperty $runKey -ErrorAction SilentlyContinue
Check 'no autostart value' (-not ($runValue -and $runValue.PSObject.Properties.Name -contains $appId))
Check 'no desktop shortcut when disabled' (-not (Test-Path (Join-Path $desktop 'Launcher Hub Test.lnk')))
Check 'no start menu folder when disabled' (-not (Test-Path $menu))

$cli = Join-Path $target 'bin\hub-cli.exe'
$cliVersion = (& $cli --version) -join ' '
Check 'installed CLI runs' ($LASTEXITCODE -eq 0) ([string]$LASTEXITCODE)
Check 'installed CLI reports version' ($cliVersion -like ('*' + $version + '*')) $cliVersion

$logs = Get-ChildItem $env:TEMP -Filter 'launcher-hub-setup-*.log' | Sort-Object LastWriteTime -Descending
Check 'setup log written' ($logs.Count -gt 0)
if ($logs.Count -gt 0) {
    $logText = Get-Content $logs[0].FullName -Raw
    Check 'log records success' ($logText -like '*RESULT ok*')
}

# ---------------------------------------------------------------- default shortcuts
Write-Host ''
Write-Host '[1b] default shortcuts and autostart target'
$shortcutTarget = Join-Path $work 'shortcut'
$classicDesk = Join-Path $desktop ('Launcher Hub Test (' + [char]0x7ECF + [char]0x5178 + [char]0x7248 + ').lnk')
$shortcutArgs = @(('/APPID=' + $appId), '/DESKTOP=1', '/STARTMENU=1', '/LAUNCH=0', '/AUTOSTART=1')
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $shortcutTarget)) + $shortcutArgs) -Wait -PassThru
if ($p.ExitCode -ne 0) { Dump-Logs $shortcutTarget }
Check 'shortcut install exit code 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
$deskLink = Join-Path $desktop 'Launcher Hub Test.lnk'
Check 'desktop shortcut created' (Test-Path $deskLink)
if (Test-Path $deskLink) {
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($deskLink)
    if ($expectAvalonia) {
        Check 'desktop shortcut points at Avalonia' (Same-Path $link.TargetPath (Join-Path $shortcutTarget 'app\LauncherHub.exe')) $link.TargetPath
        Check 'classic desktop shortcut kept' (Test-Path $classicDesk)
        if (Test-Path $classicDesk) {
            $classicTarget = [ShortcutInfo]::TargetPath($classicDesk)
            Check 'classic shortcut points at hub.exe' (Same-Path $classicTarget (Join-Path $shortcutTarget 'bin\hub.exe')) $classicTarget
        }
    } else {
        Check 'desktop shortcut points at classic hub' (Same-Path $link.TargetPath (Join-Path $shortcutTarget 'bin\hub.exe')) $link.TargetPath
    }
    $menuLink = Join-Path $menu 'Launcher Hub Test.lnk'
    Check 'start menu shortcut created' (Test-Path $menuLink)
    if (Test-Path $menuLink) {
        $start = $shell.CreateShortcut($menuLink)
        if ($expectAvalonia) {
            Check 'start menu shortcut points at Avalonia' (Same-Path $start.TargetPath (Join-Path $shortcutTarget 'app\LauncherHub.exe')) $start.TargetPath
        } else {
            Check 'start menu shortcut points at classic hub' (Same-Path $start.TargetPath (Join-Path $shortcutTarget 'bin\hub.exe')) $start.TargetPath
        }
    }
}
$runNow = Get-ItemProperty $runKey -ErrorAction SilentlyContinue
$runCmd = if ($runNow -and ($runNow.PSObject.Properties.Name -contains $appId)) { [string]$runNow.$appId } else { '' }
$runExe = if ($runCmd -match '^\s*"([^"]+)"') { $Matches[1] } else { '' }
if ($expectAvalonia) {
    Check 'autostart points at Avalonia' (Same-Path $runExe (Join-Path $shortcutTarget 'app\LauncherHub.exe')) $runCmd
} else {
    Check 'autostart points at classic hub' (Same-Path $runExe (Join-Path $shortcutTarget 'bin\hub.exe')) $runCmd
}
$p = Start-Process -FilePath (Join-Path $shortcutTarget 'bin\uninstall.exe') -ArgumentList @('/S', '/PURGE') -Wait -PassThru
if ($p.ExitCode -ne 0) { Dump-Logs $shortcutTarget }
Check 'shortcut uninstall exit 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
Check 'shortcuts removed on uninstall' ((-not (Test-Path $deskLink)) -and (-not (Test-Path $classicDesk)) -and (-not (Test-Path $menu)))
Check 'shortcut uninstall purges target' (Wait-Deleted $shortcutTarget)
if (Test-Path $shortcutTarget) { Remove-Item $shortcutTarget -Recurse -Force -ErrorAction SilentlyContinue }

# ---------------------------------------------------------------- non-empty guard
Write-Host ''
Write-Host '[2] non-empty target guard'
$junk = Join-Path $work 'junk'
New-Item -ItemType Directory $junk -Force | Out-Null
Set-Content (Join-Path $junk 'keep.txt') 'x'
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $junk)) + $setupArgs) -Wait -PassThru
Check 'non-empty target rejected' ($p.ExitCode -eq 4) ([string]$p.ExitCode)
Check 'rejected target untouched' (-not (Test-Path (Join-Path $junk 'bin')))
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $junk), '/FORCE') + $setupArgs) -Wait -PassThru
Check 'force installs into non-empty target' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
$p = Start-Process -FilePath (Join-Path $junk 'bin\uninstall.exe') -ArgumentList @('/S', '/PURGE') -Wait -PassThru
if ($p.ExitCode -ne 0) { Dump-Logs $junk }
Check 'force install uninstalls' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
Check 'purge removes install root' (Wait-Deleted $junk)

# ---------------------------------------------------------------- upgrade keeps data
Write-Host ''
Write-Host '[3] upgrade keeps data'
New-Item -ItemType Directory (Join-Path $target 'state') -Force | Out-Null
Set-Content (Join-Path $target 'apps\probe.json') '{"id":"probe"}' -Encoding utf8
Set-Content (Join-Path $target 'state\settings.json') '{"appearance":{}}' -Encoding utf8
$staleBackup = Join-Path $target 'app.bak-test'
New-Item -ItemType Directory $staleBackup -Force | Out-Null
Set-Content (Join-Path $staleBackup 'old.txt') 'old'
$staleApp = Join-Path $target 'app\stale-old.txt'
New-Item -ItemType Directory (Join-Path $target 'app') -Force | Out-Null
Set-Content $staleApp 'stale'
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $target)) + $setupArgs) -Wait -PassThru
Check 'upgrade exit code 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
Check 'upgrade keeps app file' (Test-Path (Join-Path $target 'apps\probe.json'))
Check 'upgrade keeps settings' (Test-Path (Join-Path $target 'state\settings.json'))
Check 'upgrade keeps hub.exe' (Test-Path (Join-Path $target 'bin\hub.exe'))
Check 'upgrade cleans old update backup' (-not (Test-Path $staleBackup))
Check 'upgrade removes stale Avalonia files' (-not (Test-Path $staleApp))
if ($expectAvalonia) {
    Check 'upgrade installs Avalonia app' (Test-Path (Join-Path $target 'app\LauncherHub.exe'))
}

# ---------------------------------------------------------------- autostart on upgrade
Write-Host ''
Write-Host '[3b] autostart is preserved by an upgrade without /AUTOSTART'
$auto = Join-Path $work 'auto'
$autoArgs = @(('/APPID=' + $appId), '/DESKTOP=0', '/STARTMENU=0', '/LAUNCH=0', '/AUTOSTART=1')
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $auto)) + $autoArgs) -Wait -PassThru
Check 'autostart install exit 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
$runNow = Get-ItemProperty $runKey -ErrorAction SilentlyContinue
Check 'autostart value written' ([bool]($runNow -and ($runNow.PSObject.Properties.Name -contains $appId)))
$plainArgs = @(('/APPID=' + $appId), '/DESKTOP=0', '/STARTMENU=0', '/LAUNCH=0')
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $auto)) + $plainArgs) -Wait -PassThru
Check 'autostart upgrade exit 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
$runNow = Get-ItemProperty $runKey -ErrorAction SilentlyContinue
Check 'autostart value kept' ([bool]($runNow -and ($runNow.PSObject.Properties.Name -contains $appId)))
$p = Start-Process -FilePath (Join-Path $auto 'bin\uninstall.exe') -ArgumentList @('/S', '/KEEP') -Wait -PassThru
if ($p.ExitCode -ne 0) { Dump-Logs $auto }
Check 'autostart uninstall exit 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
$runNow = Get-ItemProperty $runKey -ErrorAction SilentlyContinue
Check 'autostart value removed on uninstall' (-not ($runNow -and ($runNow.PSObject.Properties.Name -contains $appId)))
if (Test-Path $auto) { Remove-Item $auto -Recurse -Force -ErrorAction SilentlyContinue }

# ---------------------------------------------------------------- uninstall, keep data
Write-Host ''
Write-Host '[4] uninstall keeps data'
$p = Start-Process -FilePath (Join-Path $target 'bin\uninstall.exe') -ArgumentList @('/S', '/KEEP') -Wait -PassThru
if ($p.ExitCode -ne 0) { Dump-Logs $target }
Check 'uninstall exit code 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
Check 'program files removed' (Wait-Deleted (Join-Path $target 'bin'))
if ($expectAvalonia) {
    Check 'Avalonia app removed on uninstall' (-not (Test-Path (Join-Path $target 'app')))
    Check 'Avalonia CLI removed on uninstall' (-not (Test-Path (Join-Path $target 'cli')))
}
Check 'uninstaller removed itself' (-not (Test-Path (Join-Path $target 'bin\uninstall.exe')))
Check 'data kept' (Test-Path (Join-Path $target 'apps\probe.json'))
Check 'settings kept' (Test-Path (Join-Path $target 'state\settings.json'))
Check 'uninstall registry entry removed' (-not (Test-Path $uninstallKey))
Check 'install root kept' (Test-Path $target)

# ---------------------------------------------------------------- reinstall then purge
Write-Host ''
Write-Host '[5] reinstall and purge'
$p = Start-Process -FilePath $setup -ArgumentList (@('/S', ('/D=' + $target)) + $setupArgs) -Wait -PassThru
Check 'reinstall over kept data' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
Check 'reinstall keeps app file' (Test-Path (Join-Path $target 'apps\probe.json'))
$p = Start-Process -FilePath (Join-Path $target 'bin\uninstall.exe') -ArgumentList @('/S', '/PURGE') -Wait -PassThru
if ($p.ExitCode -ne 0) { Dump-Logs $target }
Check 'purge uninstall exit code 0' ($p.ExitCode -eq 0) ([string]$p.ExitCode)
Check 'purge removes everything' (Wait-Deleted $target 8)

# ---------------------------------------------------------------- cleanup
if (Test-Path $work) { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path $uninstallKey) { Remove-Item $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path $classicDesk) { Remove-Item $classicDesk -Force -ErrorAction SilentlyContinue }

Write-Host ''
Write-Host ("result: " + $passed + " passed, " + $failed + " failed")
if ($failed -gt 0) { exit 1 }
exit 0
