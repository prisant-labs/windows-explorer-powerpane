# Suite job for #376 (dialog hand-offs): a file dialog keeps its inside pane while the user drags it, and
# a dialog that really does keep undoing the pane's layout still goes to the beside follower, with a log
# line that says why. Three cases, each with a fresh PowerPane, because two dialogs that fight the pane
# send every later dialog of their app beside, and every dialog here comes from powershell.exe.
#   1. A title-bar drag within 300 ms of a border drag's release, which restarts the 2-second settling
#      period. A build before the #376 fix counted every pass, moved or not, so it should hand the dialog
#      over here.
#   2. The job moves all of the dialog's controls back and nudges the dialog by 1 px. The dialog goes
#      beside at once, by the position test.
#   3. After a border drag, the job moves two buttons back and nudges the dialog, waits until PowerPane
#      puts them back, and does it again, until the dialog goes beside or the settling period ends.
# Cases 2 and 3 play a hostile app. On a build before the fix, three checks should fail: the early drag,
# and the two checks of the hand-off line, which that build does not write. Both "goes beside" checks
# should pass there. That is the expectation the job was written to, not a result: the job had not run
# on such a build when this was written. The clock defect (a tick count that is negative) cannot be
# shown here, because a Sandbox starts near zero; the unit tests cover it.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name dialog-early-drag -File tests\ui\jobs\dialog-early-drag.ps1 -TimeoutSec 180
. C:\PowerPaneKit\suite-lib.ps1
if (-not ('QpEarly' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
public static class QpEarly {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder sb, int n);
    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);
    public static string PaneTitle = "PowerPaneSidebar";
    static string Txt(IntPtr h) { var sb = new System.Text.StringBuilder(64); GetWindowText(h, sb, 64); return sb.ToString(); }
    public static IntPtr Pane(IntPtr dlg) {
        for (var c = GetWindow(dlg, 5); c != IntPtr.Zero; c = GetWindow(c, 2)) if (Txt(c) == PaneTitle) return c;
        return IntPtr.Zero;
    }
    public static bool PaneShown(IntPtr dlg) { var p = Pane(dlg); return p != IntPtr.Zero && IsWindowVisible(p); }
    // Every direct child of the dialog but the pane, hidden ones too: PowerPane records those as well,
    // and its position test needs more than half of all it recorded.
    public static IntPtr[] Controls(IntPtr dlg) {
        var list = new List<IntPtr>();
        for (var c = GetWindow(dlg, 5); c != IntPtr.Zero; c = GetWindow(c, 2)) if (Txt(c) != PaneTitle) list.Add(c);
        return list.ToArray();
    }
    public static int[] Screen(IntPtr h) { RECT r; GetWindowRect(h, out r); return new int[] { r.L, r.T, r.R - r.L, r.B - r.T }; }
    public static int[] Client(IntPtr dlg, IntPtr h) {
        RECT r; GetWindowRect(h, out r);
        var p = new POINT { X = r.L, Y = r.T }; ScreenToClient(dlg, ref p);
        return new int[] { p.X, p.Y, r.R - r.L, r.B - r.T };
    }
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint flags);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);
    static bool Near(int[] a, int[] b) { return Math.Abs(a[0] - b[0]) <= 2 && Math.Abs(a[1] - b[1]) <= 2; }
    // SWP_NOZORDER | SWP_NOACTIVATE, the flags PowerPane moves a dialog's controls with.
    public static void Move(IntPtr h, int[] to) { SetWindowPos(h, IntPtr.Zero, to[0], to[1], to[2], to[3], 0x0014); }
    // A 1 px move, not a resize, so the dialog does not lay its own controls out again.
    public static void Nudge(IntPtr dlg, int dx) {
        RECT r; GetWindowRect(dlg, out r);
        SetWindowPos(dlg, IntPtr.Zero, r.L + dx, r.T, 0, 0, 0x0015);
    }
    // One round of the fight. Returns { code, milliseconds }: 1 both controls were put back, 0 they were not
    // in time, 2 the pane left the dialog, 3 the controls never left their place, which is no round.
    public static long[] Round(IntPtr dlg, IntPtr a, IntPtr b, int[] homeA, int[] homeB, int dx, int nudge, int deadlineMs) {
        var awayA = new int[] { homeA[0] + dx, homeA[1], homeA[2], homeA[3] };
        var awayB = new int[] { homeB[0] + dx, homeB[1], homeB[2], homeB[3] };
        var sw = Stopwatch.StartNew();
        Move(a, awayA); var readA = Client(dlg, a);
        Move(b, awayB); var readB = Client(dlg, b);
        if (!(Near(readA, awayA) && Near(readB, awayB))) { Move(a, homeA); Move(b, homeB); return new long[] { 3, sw.ElapsedMilliseconds }; }
        Nudge(dlg, nudge);
        while (sw.ElapsedMilliseconds < deadlineMs) {
            if (Pane(dlg) == IntPtr.Zero) return new long[] { 2, sw.ElapsedMilliseconds };
            if (Near(Client(dlg, a), homeA) && Near(Client(dlg, b), homeB)) return new long[] { 1, sw.ElapsedMilliseconds };
            Thread.Sleep(1);
        }
        return new long[] { 0, sw.ElapsedMilliseconds };
    }
}
"@
}
[QpEarly]::PaneTitle = "${QpApp}Sidebar"

function Note([string]$Text) { Write-Host "NOTE  $Text" }
$exe = "C:\$QpApp\$QpApp.exe"
$logPath = Join-Path $env:APPDATA "$QpApp\Logs\debug.log"
# The new part of a hand-off line. It is anchored at the end, so it can hold nothing but these numbers
# and fixed words: no window title and no path.
$handOffForm = 'passes=\d+ putBack=\d+ most=\d+/\d+ sized=\d+ size=\d+x\d+\.\.\d+x\d+ span=\d+ms pane=\d+ refits=\d+ sinceAttach=\d+\.\ds$'

function Read-Log {
    if (-not (Test-Path $logPath)) { return }
    $fs = [IO.File]::Open($logPath, 'Open', 'Read', 'ReadWrite,Delete')
    try { (New-Object IO.StreamReader $fs).ReadToEnd() -split "`r?`n" | Where-Object { $_ } } finally { $fs.Dispose() }
}

# The lines that hand this dialog over, without their time and session, waiting up to 3 s for the first. A
# build before the #376 fix writes two for one hand-off by the count. The last one is the watcher's own.
function Get-HandOffLines([IntPtr]$Dlg) {
    $hex = $Dlg.ToInt64().ToString('X')
    $deadline = (Get-Date).AddSeconds(3)
    do {
        $lines = @(Read-Log | Where-Object { $_ -cmatch "\[glitch\] .*\bdialog $hex\b.*handed to the beside follower" })
        if ($lines.Count) { return @($lines | ForEach-Object { $_ -replace '^.*?\[glitch\] ', '' }) }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return @()
}

function Wait-Beside([int]$Ms) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ((Get-DialogPaneKind) -ne 'beside' -and $sw.ElapsedMilliseconds -lt $Ms) { Start-Sleep -Milliseconds 200 }
    return (Get-DialogPaneKind)
}

# A dialog remembers its size, and a drag here leaves it larger. Every case starts from the default.
function Clear-DialogSizes {
    Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32\CIDSizeMRU' -Recurse -Force -ErrorAction SilentlyContinue
}

# A restart clears PowerPane's per-app count of dialogs that fought it.
function Restart-App {
    if (Get-Process $QpApp -ErrorAction SilentlyContinue) {
        Start-Process $exe -ArgumentList '--exit' -Wait
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Process $QpApp -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
        # A copy that stayed would keep its count and its mutex, so the new one would not start.
        $left = @(Get-Process $QpApp -ErrorAction SilentlyContinue)
        if ($left.Count) { $left | Stop-Process -Force; Start-Sleep -Seconds 1; Note "$QpApp did not exit within 15 s and was stopped" }
    }
    Start-Process $exe
    Start-Sleep -Seconds 6
}

# A fresh PowerPane and a new Save dialog with the pane inside. Returns the dialog, or zero when none opened.
# The caller checks that the pane is inside.
function Start-Case {
    Close-StandardDialogs
    Restart-App
    Clear-DialogSizes
    $before = @([QpIn]::AllVisibleByClass('#32770'))
    Open-SaveDialog
    $new = @([QpIn]::AllVisibleByClass('#32770') | Where-Object { $before -notcontains $_ })
    if (-not $new.Count) { return [IntPtr]::Zero }
    $deadline = (Get-Date).AddSeconds(8)
    while (-not [QpEarly]::PaneShown($new[0]) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    return $new[0]
}

# Drags the dialog's right border and returns a stopwatch started at the button release, once PowerPane has
# fitted the pane again. It drags outwards, or inwards where the screen has no room. BorderHidden and
# BorderShown say whether PowerPane saw a border drag: without both, the settling period did not restart.
function Invoke-BorderDrag([IntPtr]$Dlg) {
    [void](Set-Foreground $Dlg)
    $s = [QpEarly]::Screen($Dlg)
    $work = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $dx = 60; if ($s[0] + $s[2] + $dx -gt $work.Right) { $dx = -60 }
    $x = $s[0] + $s[2] - 3; $y = $s[1] + [int]($s[3] / 2)
    [void][QpIn]::SetCursorPos($x, $y); Start-Sleep -Milliseconds 150
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80
    for ($i = 1; $i -le 8; $i++) { [void][QpIn]::SetCursorPos([int]($x + $dx * $i / 8), $y); Start-Sleep -Milliseconds 30 }
    Start-Sleep -Milliseconds 50
    $script:BorderHidden = -not [QpEarly]::PaneShown($Dlg)
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Milliseconds 30
    # PowerPane shows the pane again once it has fitted it, which is the last step of the release.
    while (-not [QpEarly]::PaneShown($Dlg) -and $sw.ElapsedMilliseconds -lt 1000) { Start-Sleep -Milliseconds 10 }
    $script:BorderShown = [QpEarly]::PaneShown($Dlg)
    Start-Sleep -Milliseconds 30
    return $sw
}

# 30 steps of 30 ms on the title bar. TitlePressed is what $Since showed at the button press, and TitleMoved
# how far the dialog went.
function Invoke-TitleDrag([IntPtr]$Dlg, $Since) {
    $s = [QpEarly]::Screen($Dlg)
    $x = $s[0] + 200; $y = $s[1] + 15
    [void][QpIn]::SetCursorPos($x, $y); [Threading.Thread]::Sleep(20)
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
    $script:TitlePressed = [int]$Since.ElapsedMilliseconds
    [Threading.Thread]::Sleep(10)
    for ($i = 1; $i -le 30; $i++) { [void][QpIn]::SetCursorPos($x + 4 * $i, $y + 2 * $i); [Threading.Thread]::Sleep(30) }
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    $after = [QpEarly]::Screen($Dlg)
    $script:TitleMoved = @(($after[0] - $s[0]), ($after[1] - $s[1]))
}

# With "Show window contents while dragging" off, as on a GitHub-hosted runner, a drag moves an outline and
# the dialog itself does not follow the pointer. Changed only after a successful read, as in beside-edges.
$dragFull = $false
$dragRead = [QpEarly]::SystemParametersInfo(0x0026, 0, [ref]$dragFull, 0)   # SPI_GETDRAGFULLWINDOWS
"show window contents while dragging: $(if ($dragRead) { $dragFull } else { 'could not read; left alone' })"
$dragChanged = $dragRead -and -not $dragFull
if ($dragChanged) { [void][QpEarly]::SystemParametersInfo(0x0025, 1, [IntPtr]::Zero, 2); 'turned it on for this job' }   # SPI_SETDRAGFULLWINDOWS, SPIF_SENDCHANGE

[void][QpEarly]::timeBeginPeriod(1)
try {
    '== 1. a title-bar drag right after a border drag =='
    $dlg = Start-Case
    $inside = $dlg -ne [IntPtr]::Zero -and (Get-DialogPaneKind) -eq 'inside'
    Check 'the dialog for the early drag opens with the pane inside' $inside "dialog $dlg"
    if ($inside) {
        Start-Sleep -Milliseconds 2500   # the attach's own settling period is over
        $since = Invoke-BorderDrag $dlg
        Invoke-TitleDrag $dlg $since
        # The pointer moved by 120,60. Half of that shows that Windows really dragged the dialog.
        $setup = $script:BorderHidden -and $script:BorderShown -and $script:TitlePressed -le 300 -and
                 $script:TitleMoved[0] -ge 60 -and $script:TitleMoved[1] -ge 30
        Check 'the title-bar drag began within 300 ms of the border release, and moved the dialog' $setup "pane hidden during the border drag $($script:BorderHidden), back after it $($script:BorderShown), press $($script:TitlePressed) ms after the release, moved $($script:TitleMoved -join ',')"
        Start-Sleep -Milliseconds 2500   # past the settling period and two of the sweep's passes
        $kind = Get-DialogPaneKind
        $said = ''
        if ($kind -ne 'inside') { $said = "; the log says: $(@(Get-HandOffLines $dlg) -join ' / ')" }
        Check 'pane stays inside through an early drag' ($kind -eq 'inside' -and [QpEarly]::PaneShown($dlg)) "after the drag: $kind$said"
        Save-Screen 'dialog-early-drag-1' | Out-Null
    }

    '== 2. every control moved back =='
    $dlg = Start-Case
    $inside = $dlg -ne [IntPtr]::Zero -and (Get-DialogPaneKind) -eq 'inside'
    Check 'the dialog for the moved controls opens with the pane inside' $inside "dialog $dlg"
    if ($inside) {
        Start-Sleep -Milliseconds 2500
        $controls = @([QpEarly]::Controls($dlg))
        $homes = @(foreach ($c in $controls) { , [QpEarly]::Client($dlg, $c) })
        $tries = 0
        # A sweep that runs between two of the moves puts some controls back before the nudge, so the
        # majority is not there. The next try moves them all again.
        while ((Get-DialogPaneKind) -eq 'inside' -and $tries -lt 3) {
            $tries++
            for ($i = 0; $i -lt $controls.Count; $i++) {
                $h = $homes[$i]
                [QpEarly]::Move($controls[$i], [int[]]@(($h[0] - 40), $h[1], $h[2], $h[3]))
            }
            [QpEarly]::Nudge($dlg, 1)
            [void](Wait-Beside 3000)   # the sweep's full pass can be 2 s away
        }
        $kind = Get-DialogPaneKind
        Check 'a dialog that moves its controls back goes beside' ($kind -eq 'beside') "$kind after $tries tries with $($controls.Count) controls"
        $line = [string](@(Get-HandOffLines $dlg) | Select-Object -Last 1)
        Check 'the hand-off line has the position route, counts, sizes and the time since attach' ($line -cmatch "route=position $handOffForm") "$(if ($line) { $line } else { 'no hand-off line' })"
        Save-Screen 'dialog-early-drag-2' | Out-Null
    }

    '== 3. a dialog that keeps fighting =='
    $dlg = Start-Case
    $inside = $dlg -ne [IntPtr]::Zero -and (Get-DialogPaneKind) -eq 'inside'
    Check 'the dialog for the fight opens with the pane inside' $inside "dialog $dlg"
    if ($inside) {
        Start-Sleep -Milliseconds 2500
        $since = Invoke-BorderDrag $dlg
        # Two buttons, which every Save dialog has (Save and Cancel), and which PowerPane placed.
        $buttons = @([QpEarly]::Controls($dlg) | Where-Object { [QpIn]::Cls($_) -eq 'Button' -and [QpIn]::IsWindowVisible($_) })
        $rounds = 0; $unmoved = 0; $late = 0; $times = @()
        $started = -1
        if ($buttons.Count -ge 2) {
            $homeA = [QpEarly]::Client($dlg, $buttons[0]); $homeB = [QpEarly]::Client($dlg, $buttons[1])
            $started = [int]$since.ElapsedMilliseconds
            while ($since.ElapsedMilliseconds -lt 2000 -and [QpEarly]::Pane($dlg) -ne [IntPtr]::Zero) {
                $nudge = 1; if (($rounds + $late) % 2 -eq 1) { $nudge = -1 }
                $r = [QpEarly]::Round($dlg, $buttons[0], $buttons[1], $homeA, $homeB, -40, $nudge, 600)
                if ($r[0] -eq 1) { $rounds++; $times += [int]$r[1] }
                elseif ($r[0] -eq 0) { $late++ }
                elseif ($r[0] -eq 3) { $unmoved++; [Threading.Thread]::Sleep(20) }
                else { break }
            }
        }
        $ended = [int]$since.ElapsedMilliseconds
        $setup = $script:BorderHidden -and $script:BorderShown -and $started -ge 0 -and $started -le 300
        Check 'the rounds began within 300 ms of the border release' $setup "pane hidden during the border drag $($script:BorderHidden), back after it $($script:BorderShown), rounds began $started ms after the release, $($buttons.Count) buttons"
        if ($times.Count) {
            $sorted = @($times | Sort-Object)
            Note "rounds: $rounds put back, $late not in time, $unmoved not moved; median $($sorted[[int][Math]::Floor(($sorted.Count - 1) / 2)]) ms, max $($sorted[$sorted.Count - 1]) ms; ended $ended ms after the release"
        } else { Note "rounds: none put back, $late not in time, $unmoved not moved" }
        $kind = Wait-Beside 3000
        Check 'a dialog that keeps fighting goes beside' ($kind -eq 'beside') "$kind after $rounds rounds put back"
        $line = [string](@(Get-HandOffLines $dlg) | Select-Object -Last 1)
        Check 'the hand-off line says route=count, with counts, sizes and the time since attach' ($line -cmatch "route=count $handOffForm") "$(if ($line) { $line } else { 'no hand-off line' })"
        Save-Screen 'dialog-early-drag-3' | Out-Null
    }
} catch {
    Check 'the job ran to its end' $false "line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)"
} finally {
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    [void][QpEarly]::timeEndPeriod(1)
    if ($dragChanged) { [void][QpEarly]::SystemParametersInfo(0x0025, 0, [IntPtr]::Zero, 2) }
    Close-StandardDialogs
    Clear-DialogSizes
    Restart-App
}
Write-Result
