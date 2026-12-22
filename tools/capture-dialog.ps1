# Captures a modal dialog of the hub (lint report / help) with PrintWindow.
# The main window capture in capture.ps1 targets the frame; this one targets any
# top-level window owned by the process whose title starts with the given text.
param(
    [Parameter(Mandatory = $true)][string]$TitlePrefix,
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$LaunchArgs = '',
    [int]$WaitMs = 3200,
    [int]$SettleMs = 2400
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'bin\hub.exe'
if (-not (Test-Path $exe)) { throw "hub.exe not found: $exe" }

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class WinEnum {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);

    public static List<IntPtr> WindowsOf(uint pid) {
        var list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h)) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static string Title(IntPtr h) {
        var sb = new StringBuilder(512);
        GetWindowText(h, sb, 512);
        return sb.ToString();
    }
}
"@

Get-Process hub -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 250

if ($LaunchArgs) { $proc = Start-Process -FilePath $exe -ArgumentList $LaunchArgs -PassThru }
else { $proc = Start-Process -FilePath $exe -PassThru }

$deadline = (Get-Date).AddMilliseconds($WaitMs)
$target = [IntPtr]::Zero
while ((Get-Date) -lt $deadline -and $target -eq [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 200
    foreach ($h in [WinEnum]::WindowsOf([uint32]$proc.Id)) {
        if ([WinEnum]::Title($h).StartsWith($TitlePrefix, [StringComparison]::OrdinalIgnoreCase)) { $target = $h; break }
    }
}
if ($target -eq [IntPtr]::Zero) { throw "dialog '$TitlePrefix' not found (pid $($proc.Id))" }

Start-Sleep -Milliseconds $SettleMs

$rect = New-Object WinEnum+RECT
[WinEnum]::GetWindowRect($target, [ref]$rect) | Out-Null
$w = $rect.Right - $rect.Left
$h = $rect.Bottom - $rect.Top
if ($w -le 0 -or $h -le 0) { throw "bad dialog rect ${w}x${h}" }

$bmp = New-Object System.Drawing.Bitmap($w, $h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [WinEnum]::PrintWindow($target, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()
if (-not $ok) { throw 'PrintWindow failed' }

$outPath = Join-Path $root $Out
$dir = Split-Path -Parent $outPath
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 400
Get-Process hub -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host ("captured {0} ({1}x{2})" -f $outPath, $w, $h)
