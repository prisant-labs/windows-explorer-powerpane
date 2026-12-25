# Suite job for #403: the pane and the file list go back below Explorer's toolbar when they end up over it. On a
# very busy PC, PowerPane placed a new window before its toolbar was laid out, and then read its own mistake
# back from the tabs on every pass. The job makes that state directly, by moving the tab to the top of the
# window. A build before 4.10.2 then moves the pane up as well and leaves both there.
# Full screen is the case where the top is right, so the job checks that too.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name toolbarcover -File tests\ui\jobs\toolbar-cover.ps1 -TimeoutSec 150
# pane.ps1 is loaded before suite-lib.ps1, so Check and Write-Result are the suite library's.
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1

if (-not ('ToolbarCover' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ToolbarCover {
    [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref PT p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int hh, uint f);
    public static IntPtr Tab(IntPtr cabinet) { return FindWindowEx(cabinet, IntPtr.Zero, "ShellTabWindowClass", null); }
    public static IntPtr Pane(IntPtr cabinet) { return FindWindowEx(cabinet, IntPtr.Zero, null, "PowerPaneSidebar"); }
    static PT Place(IntPtr cabinet, IntPtr child) {
        RC r; GetWindowRect(child, out r);
        var p = new PT { X = r.L, Y = r.T }; ScreenToClient(cabinet, ref p);
        return p;
    }
    // Where the child starts below the top of the window, or -1 when there is no such child.
    public static int Top(IntPtr cabinet, IntPtr child) { return child == IntPtr.Zero ? -1 : Place(cabinet, child).Y; }
    // Moves the tab to the top, as tall as the window, and leaves its left edge and width alone.
    public static void Cover(IntPtr cabinet) {
        RC c, t; var tab = Tab(cabinet);
        GetClientRect(cabinet, out c); GetWindowRect(tab, out t);
        SetWindowPos(tab, IntPtr.Zero, Place(cabinet, tab).X, 0, t.R - t.L, c.B, 0x0014);
    }
}
"@
}
function Get-Tops([IntPtr]$h) { [ToolbarCover]::Top($h, [ToolbarCover]::Tab($h)), [ToolbarCover]::Top($h, [ToolbarCover]::Pane($h)) }
function Wait-Tops([IntPtr]$h, [int]$Want, [int]$Ms) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $t = Get-Tops $h
        if ([Math]::Abs($t[0] - $Want) -le 2 -and [Math]::Abs($t[1] - $Want) -le 2) { return $true }
        Start-Sleep -Milliseconds 100
    } while ($clock.ElapsedMilliseconds -lt $Ms)
    return $false
}

Wait-PaneShown
Set-ExplorerMaximized
$h = Get-ExplorerWindow
$home0 = Get-Tops $h
$ready = $h -ne [IntPtr]::Zero -and $home0[0] -gt 40 -and [Math]::Abs($home0[0] - $home0[1]) -le 2
Check 'setup: the tab and the pane start below the toolbar' $ready "tab at $($home0[0]), pane at $($home0[1])"
if ($ready) {
    foreach ($i in 1..3) {
        [ToolbarCover]::Cover($h)
        $back = Wait-Tops $h $home0[0] 5000
        $steady = $false
        if ($back) { Start-Sleep -Milliseconds 1500; $steady = Wait-Tops $h $home0[0] 200 }   # one more sweep must not move it
        $now = Get-Tops $h
        Check "round ${i}: a tab moved over the toolbar goes back below it, and the pane stays there" $steady "tab at $($now[0]), pane at $($now[1])"
        if (-not $steady) { Save-Screen "toolbar-cover-0$i"; break }
    }
    [void](Set-Foreground $h); Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait('{F11}'); Start-Sleep -Seconds 2
    $full = Wait-Tops $h 0 3000
    $now = Get-Tops $h
    Save-Screen 'toolbar-cover-full-screen'
    Check 'in full screen, both start at the top' $full "tab at $($now[0]), pane at $($now[1])"
    [System.Windows.Forms.SendKeys]::SendWait('{F11}'); Start-Sleep -Seconds 2
    $left = Wait-Tops $h $home0[0] 5000
    $now = Get-Tops $h
    Check 'after full screen, both are below the toolbar again' $left "tab at $($now[0]), pane at $($now[1])"
}
Write-Result
