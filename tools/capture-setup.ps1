# Captures one wizard page of the installer or uninstaller so the layout can be reviewed
# without a human at the screen. The script's thread is per-monitor DPI aware, otherwise
# Windows virtualizes the window rect to 96 DPI on scaled displays and the PNG is cropped.
param(
    [int]$Page = 1,
    [string]$Out = 'docs\shots\install-options.png',
    [switch]$Uninstall,
    [int]$WaitMs = 6000
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ($Uninstall) {
    $exe = Join-Path $root 'bin\uninstall.exe'
    $launchArgs = ''
} else {
    $candidate = Get-ChildItem -Path (Join-Path $root 'dist') -Filter 'launcher-hub-*-setup.exe' -ErrorAction SilentlyContinue |
                 Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $candidate) { throw "setup.exe not found under dist" }
    $exe = $candidate.FullName
    $launchArgs = "/PAGE=$Page"
}
if (-not (Test-Path $exe)) { throw "installer not found: $exe" }

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class SetupCap {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
"@
[SetupCap]::SetThreadDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null

if ($launchArgs) { $proc = Start-Process -FilePath $exe -ArgumentList $launchArgs -PassThru }
else { $proc = Start-Process -FilePath $exe -PassThru }

$deadline = (Get-Date).AddMilliseconds($WaitMs)
$handle = [IntPtr]::Zero
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 150
    $proc.Refresh()
    if ($proc.HasExited) { break }
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { $handle = $proc.MainWindowHandle; break }
}
if ($handle -eq [IntPtr]::Zero) { throw "installer window did not appear (args='$launchArgs')" }

[SetupCap]::ShowWindow($handle, 5) | Out-Null
[SetupCap]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 900

$rect = New-Object SetupCap+RECT
[SetupCap]::GetWindowRect($handle, [ref]$rect) | Out-Null
$w = $rect.Right - $rect.Left
$h = $rect.Bottom - $rect.Top
if ($w -le 0 -or $h -le 0) { throw "bad window rect ${w}x${h}" }

$bmp = New-Object System.Drawing.Bitmap($w, $h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [SetupCap]::PrintWindow($handle, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()
if (-not $ok) { throw "PrintWindow failed" }

$outPath = Join-Path $root $Out
$dir = Split-Path -Parent $outPath
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Host ("captured {0} ({1}x{2})" -f $outPath, $w, $h)

if (-not $proc.HasExited) { $proc.CloseMainWindow() | Out-Null; Start-Sleep -Milliseconds 300 }
if (-not $proc.HasExited) { $proc.Kill() }
