# Sandbox job: pass/fail checks for resizing a Save dialog that has the pane inside
# (prisant-labs/windows-explorer-powerpane#103). During a border drag the pane hides; on release it is
# back inside, with the dialog's controls clear of it; and the next dialog of the same app still gets
# the pane inside, which a resize used to prevent for the rest of the session.
. C:\PowerPaneKit\helpers.ps1
if (-not ('QpDlg' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class QpDlg {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder sb, int n);
    static string Txt(IntPtr h) { var sb = new System.Text.StringBuilder(64); GetWindowText(h, sb, 64); return sb.ToString(); }
    public static IntPtr Pane(IntPtr dlg) {
        for (var c = GetWindow(dlg, 5); c != IntPtr.Zero; c = GetWindow(c, 2)) if (Txt(c) == "PowerPaneSidebar") return c;
        return IntPtr.Zero;
    }
    // Leftmost client x of the dialog's own visible controls, the pane excluded.
    public static int LeftmostControl(IntPtr dlg) {
        int best = int.MaxValue;
        for (var c = GetWindow(dlg, 5); c != IntPtr.Zero; c = GetWindow(c, 2)) {
            if (!IsWindowVisible(c) || Txt(c) == "PowerPaneSidebar") continue;
            RECT r; if (!GetWindowRect(c, out r) || r.R - r.L <= 0 || r.B - r.T <= 0) continue;
            var p = new POINT { X = r.L, Y = r.T }; ScreenToClient(dlg, ref p);
            if (p.X < best) best = p.X;
        }
        return best;
    }
    public static int[] Pos(IntPtr h) { RECT r; GetWindowRect(h, out r); return new int[] { r.L, r.T, r.R - r.L, r.B - r.T }; }
}
"@
}
function Result([bool]$ok, [string]$text) { "{0} {1}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $text }

Close-Menu
Open-SaveDialog
$dlg = [QpIn]::FindVisibleByClass('#32770')
$kind = Get-DialogPaneKind
Result ($kind -eq 'inside') "first dialog opens with the pane $kind"
$start = [QpDlg]::Pos($dlg)
$paneW = [QpDlg]::Pos([QpDlg]::Pane($dlg))[2]
Result ([QpDlg]::LeftmostControl($dlg) -ge $paneW - 2) "controls clear of the pane at open (leftmost x=$([QpDlg]::LeftmostControl($dlg)), pane w=$paneW)"

# Drag the right border 160 px wider.
[void][QpIn]::SetForegroundWindow($dlg); Start-Sleep -Milliseconds 300
$x = $start[0] + $start[2] - 3; $y = $start[1] + [int]($start[3] / 2)
[void][QpIn]::SetCursorPos($x, $y); Start-Sleep -Milliseconds 200
[QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100
for ($i = 1; $i -le 16; $i++) {
    [void][QpIn]::SetCursorPos($x + 10 * $i, $y); Start-Sleep -Milliseconds 40
    if ($i -eq 8) {
        $p = [QpDlg]::Pane($dlg)
        Result (-not ($p -ne [IntPtr]::Zero -and [QpDlg]::IsWindowVisible($p))) "pane hidden mid-drag"
    }
}
[QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 1500

$kind = Get-DialogPaneKind
Result ($kind -eq 'inside') "after the resize the pane is $kind"
$now = [QpDlg]::Pos($dlg)
Result ([Math]::Abs($now[2] - ($start[2] + 160)) -le 12) "dialog keeps the width the user dragged to ($($start[2]) -> $($now[2]))"
$p = [QpDlg]::Pane($dlg)
Result ($p -ne [IntPtr]::Zero -and [QpDlg]::IsWindowVisible($p)) "pane visible after release"
Result ([QpDlg]::LeftmostControl($dlg) -ge $paneW - 2) "controls clear of the pane after release (leftmost x=$([QpDlg]::LeftmostControl($dlg)))"
Save-Screen 'dialog-after-resize' | Out-Null

# Title-bar move: the pane stays inside and visible.
[void][QpIn]::SetCursorPos($now[0] + 200, $now[1] + 15); Start-Sleep -Milliseconds 200
[QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100
for ($i = 1; $i -le 10; $i++) { [void][QpIn]::SetCursorPos($now[0] + 200 + 8 * $i, $now[1] + 15 + 4 * $i); Start-Sleep -Milliseconds 40 }
$p = [QpDlg]::Pane($dlg)
Result ($p -ne [IntPtr]::Zero -and [QpDlg]::IsWindowVisible($p)) "pane visible during a title-bar move"
[QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 1200
Result ((Get-DialogPaneKind) -eq 'inside') "pane still inside after the move"

# Close, then open another dialog from the same app.
Send-DialogKeys '{ESC}'; Start-Sleep -Seconds 1
Open-SaveDialog
$kind = Get-DialogPaneKind
Result ($kind -eq 'inside') "the next dialog of the same app opens with the pane $kind"
Send-DialogKeys '{ESC}'
'--- PowerPane dialog log:'
Get-PowerPaneDialogLog 6
