# Suite job for #311 (a narrow file dialog loses its address bar when the pane attaches). A dialog
# takes the foreground about 0.4 s before it shows, while its controls sit at placeholder places. A
# build that attached then recorded those places and kept the file area (DUIViewWndClassName) over the
# address bar (WorkerW), and the bottom toolbar at 0x0. The fix waits until the dialog is visible.
# Steps, as in the earlier untracked job probe-dialog-narrow-layout.ps1: with PowerPane stopped, open a Save As, size it
# narrow, close it so the shell remembers that size, start PowerPane, and open the dialog again.
# A build before PR #312 must fail this job.
. C:\PowerPaneKit\suite-lib.ps1
if (-not ('QpN311' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class QpN311 {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    // x,y,w,h,visible of the first direct child of the given class, client-relative; null if none.
    public static int[] Child(IntPtr dlg, string cls) {
        for (var c = GetWindow(dlg, 5); c != IntPtr.Zero; c = GetWindow(c, 2)) {
            var sb = new StringBuilder(64); GetClassName(c, sb, 64);
            if (sb.ToString() != cls) continue;
            RECT r; GetWindowRect(c, out r);
            var p = new POINT { X = r.L, Y = r.T }; ScreenToClient(dlg, ref p);
            return new[] { p.X, p.Y, r.R - r.L, r.B - r.T, IsWindowVisible(c) ? 1 : 0 };
        }
        return null;
    }
}
"@
}
function Close-SaveDialog {
    Send-DialogKeys '{ESC}'
    $deadline = (Get-Date).AddSeconds(5)
    while ([QpIn]::FindVisibleByClass('#32770') -ne [IntPtr]::Zero -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    Start-Sleep -Milliseconds 500
}
function Show([int[]]$r) { if ($r) { '{0},{1} {2}x{3}{4}' -f $r[0], $r[1], $r[2], $r[3], $(if ($r[4]) { '' } else { ' hidden' }) } else { 'missing' } }

$exe = (Get-Process $QpApp -ErrorAction SilentlyContinue | Select-Object -First 1).Path
Check 'PowerPane is running at the start' ([bool]$exe)
Close-Menu
& $exe --exit
Start-Sleep -Seconds 3
Open-SaveDialog
$dlg = [QpIn]::FindVisibleByClass('#32770')
[void][QpN311]::SetWindowPos($dlg, [IntPtr]::Zero, 40, 40, 680, 510, 0x0014)
Start-Sleep -Seconds 1
Close-SaveDialog

Start-Process $exe
Start-Sleep -Seconds 8
Open-SaveDialog
$dlg = [QpIn]::FindVisibleByClass('#32770')
$kind = Get-DialogPaneKind
$work = [QpN311]::Child($dlg, 'WorkerW')
$dui = [QpN311]::Child($dlg, 'DUIViewWndClassName')
$tb = [QpN311]::Child($dlg, 'ToolbarWindow32')
"address bar (WorkerW): $(Show $work)"
"file area (DUIViewWndClassName): $(Show $dui)"
"bottom toolbar (ToolbarWindow32): $(Show $tb)"
Check 'the narrow dialog has the inside pane' ($kind -eq 'inside') $kind
Check 'the address bar is visible with a height' ($work -and $work[4] -eq 1 -and $work[3] -gt 0)
Check 'the file area starts below the address bar' ($work -and $dui -and $dui[1] -ge ($work[1] + $work[3] - 2)) ("file area y " + $(if ($dui) { $dui[1] } else { '?' }))
Check 'the bottom toolbar has a size' ($tb -and $tb[2] -gt 0 -and $tb[3] -gt 0)
Save-Screen 'suite-dialog-narrow-311' | Out-Null
Close-SaveDialog
Write-Result
