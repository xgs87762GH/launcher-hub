# Captures the hub window to a PNG so the UI can be reviewed without a human at the screen.
# Uses PrintWindow so the result does not depend on z-order or window position.
param(
    [string]$Out = 'docs\shots\capture.png',
    [string]$LaunchArgs = '',
    [int]$WaitMs = 2600,
    [int]$SettleMs = 4200,
    [switch]$Screen,
    [switch]$KeepDaemon
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'bin\hub.exe'
if (-not (Test-Path $exe)) { throw "hub.exe not found: $exe" }

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class WinCap {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT rect, int size);
}
"@

function Stop-HubUi {
    if (-not $KeepDaemon) { Get-Process hub -ErrorAction SilentlyContinue | Stop-Process -Force; return }
    Get-CimInstance Win32_Process -Filter "Name='hub.exe'" -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_.CommandLine -notlike '*--automation-daemon*') { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    }
}
Stop-HubUi
Start-Sleep -Milliseconds 250

if ($LaunchArgs) { $proc = Start-Process -FilePath $exe -ArgumentList $LaunchArgs -PassThru }
else { $proc = Start-Process -FilePath $exe -PassThru }

$deadline = (Get-Date).AddMilliseconds($WaitMs)
$handle = [IntPtr]::Zero
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 150
    $proc.Refresh()
    if ($proc.HasExited) { break }
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { $handle = $proc.MainWindowHandle; break }
}
if ($handle -eq [IntPtr]::Zero) { throw "window did not appear (args='$LaunchArgs')" }

[WinCap]::ShowWindow($handle, 9) | Out-Null

# wait until the window stops changing size (layout + first paint)
$rect = New-Object WinCap+RECT
$prev = ''
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 150
    [WinCap]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $key = "$($rect.Left),$($rect.Top),$($rect.Right),$($rect.Bottom)"
    if ($key -eq $prev) { break }
    $prev = $key
}
Start-Sleep -Milliseconds $SettleMs

[WinCap]::SetForegroundWindow($handle) | Out-Null
$w = $rect.Right - $rect.Left
$h = $rect.Bottom - $rect.Top
if ($w -le 0 -or $h -le 0) { throw "bad window rect ${w}x${h}" }

# Park the pointer in the bottom-right corner: a cursor that happens to sit over a list row
# leaves a hover highlight in the shot, which reads as a UI bug in review.
$savedCursor = [System.Windows.Forms.Cursor]::Position
$screenBounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
[System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point(($screenBounds.Right - 3), ($screenBounds.Bottom - 3))
Start-Sleep -Milliseconds 250

$bmp = New-Object System.Drawing.Bitmap($w, $h)
if ($Screen) {
    # real pixels: shows what the user actually sees, including the DWM caption
    # Move the window to a known position and capture that exact rectangle: every
    # coordinate query on a composited window proved unreliable here.
    [WinCap]::SetWindowPos($handle, [IntPtr]::new(-1), 0, 0, $w, $h, 0x0040) | Out-Null
    Start-Sleep -Milliseconds 500
    $g0 = [System.Drawing.Graphics]::FromImage($bmp)
    $g0.CopyFromScreen(0, 0, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $g0.Dispose()
    [WinCap]::SetWindowPos($handle, [IntPtr]::new(-2), 0, 0, 0, 0, 0x0001 -bor 0x0002) | Out-Null
    $ok = $true
} else {
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [WinCap]::PrintWindow($handle, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $g.Dispose()
}

if (-not $ok) {
    $g2 = [System.Drawing.Graphics]::FromImage($bmp)
    $g2.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $g2.Dispose()
    Write-Host "PrintWindow failed; fell back to screen copy"
}

$outPath = Join-Path $root $Out
$dir = Split-Path -Parent $outPath
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

Write-Host ("captured {0} ({1}x{2})" -f $outPath, $w, $h)

[System.Windows.Forms.Cursor]::Position = $savedCursor

Stop-HubUi
