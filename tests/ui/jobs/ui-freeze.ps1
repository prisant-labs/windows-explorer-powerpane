# Suite job: the freeze watch's [ui] lines (#375). A stop of PowerPane's UI thread is logged once, with its
# length. A stop of the whole process, a menu held open and a tab drag held after several moves are not logged. The app's exit
# line must show that pings were sent. A build without the watch, 4.8.0 or older, fails sections 1 and 2.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name uifreeze -File tests\ui\jobs\ui-freeze.ps1 -TimeoutSec 240
# pane.ps1 is loaded before suite-lib.ps1, so Check and Write-Result are the suite library's.
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1

if (-not ('UiFreeze' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Threading;
public static class UiFreeze {
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [DllImport("kernel32.dll")] static extern uint GetTickCount();
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] static extern int SuspendThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern int ResumeThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint id);
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    public static long IdleMs() {
        var i = new LASTINPUTINFO(); i.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
        if (!GetLastInputInfo(ref i)) return -1;
        return unchecked(GetTickCount() - i.dwTime);
    }
    public static IntPtr PaneOf(IntPtr cabinet) { return FindWindowEx(cabinet, IntPtr.Zero, null, "PowerPaneSidebar"); }
    public static uint ThreadOf(IntPtr h) { uint pid; return GetWindowThreadProcessId(h, out pid); }
    public static uint ProcessOf(IntPtr h) { uint pid; GetWindowThreadProcessId(h, out pid); return pid; }

    // Both stop and resume inside one call, so a script that ends early cannot leave the app stopped.
    // "ok" means that the stop really happened.
    public static string StopThread(uint id, int ms) {
        IntPtr h = OpenThread(0x0002, false, id);
        if (h == IntPtr.Zero) return "OpenThread failed";
        int before = -1;
        try { before = SuspendThread(h); Thread.Sleep(ms); }
        finally { if (before >= 0) ResumeThread(h); CloseHandle(h); }
        return before == 0 ? "ok" : "SuspendThread returned " + before;
    }
    public static string StopProcess(uint id, int ms) {
        IntPtr h = OpenProcess(0x0800, false, id);
        if (h == IntPtr.Zero) return "OpenProcess failed";
        int status = -1;
        try { status = NtSuspendProcess(h); Thread.Sleep(ms); }
        finally { if (status == 0) NtResumeProcess(h); CloseHandle(h); }
        return status == 0 ? "ok" : "NtSuspendProcess returned " + status;
    }
    // A clock of this process, which PowerPane cannot hold up: the longest time between two 20 ms sleeps.
    static volatile bool _beating; static long _gap; static Thread _beat;
    public static void StartClock() {
        _gap = 0; _beating = true;
        _beat = new Thread(() => {
            var w = System.Diagnostics.Stopwatch.StartNew(); long last = 0;
            while (_beating) { Thread.Sleep(20); long now = w.ElapsedMilliseconds; _gap = Math.Max(_gap, now - last); last = now; }
        });
        _beat.IsBackground = true; _beat.Start();
    }
    public static long StopClock() { _beating = false; _beat.Join(); return _gap; }
    // Stops the thread first, so that a ping is out and has no answer when the whole process stops.
    public static string StopThreadThenProcess(uint thread, uint process, int leadMs, int ms) {
        IntPtr h = OpenThread(0x0002, false, thread);
        if (h == IntPtr.Zero) return "OpenThread failed";
        int before = -1; string stopped = "not tried";
        try { before = SuspendThread(h); Thread.Sleep(leadMs); if (before == 0) stopped = StopProcess(process, ms); }
        finally { if (before >= 0) ResumeThread(h); CloseHandle(h); }
        return before == 0 ? stopped : "SuspendThread returned " + before;
    }
}
"@
}

$logs = Join-Path $env:APPDATA 'PowerPane\Logs'
function Read-Log([string]$File = 'debug.log') { @(Get-Content (Join-Path $logs $File) -ErrorAction SilentlyContinue) }
# The freeze lines written after the first $From lines of a log.
function Get-FreezeLines([int]$From, [string]$File = 'debug.log') { @(Read-Log $File | Select-Object -Skip $From | Where-Object { $_ -match '\[ui\] the UI thread ' }) }
# A line without its time and session, for a check's detail.
function Get-Said($Lines) {
    $said = @($Lines | Where-Object { $_ } | ForEach-Object { $_ -replace '^.*?\[ui\] ', '' })
    if ($said.Count) { $said -join ' / ' } else { 'no freeze line' }
}

# The watch voids a ping when a tick comes 750 ms or more after the last one. Ticks are 250 ms apart, so a pause
# of about 500 ms can do that. 450 leaves room for a tick that was a little late already.
$pauseMs = 450
$script:repeats = 0   # stops tried again, each of which left a voided ping

# One pixel of real mouse movement. It counts as input, which SetCursorPos does not, and the watch sends
# no ping after 10 s without input.
function Send-Input { [QpIn]::mouse_event(0x0001, 1, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 50 }

# Stops the UI thread for 1.2 s and checks that this gave exactly one freeze line. A ping can go out up to
# 250 ms after the stop, so the line can say about 950 ms.
# When the whole PC stands still during the stop, the watch's own timer is late, and it must void the ping
# instead of logging it. A Sandbox on a busy PC does that: one session of 40 stops had five pauses of 1.39 s or
# more and missed five freezes, and 280 stops beside a steady clock missed none. So a stop without its line is
# tried again, but only when this process's own clock paused too. A miss with a steady clock fails at once.
# A shorter pause can delay the ping instead, and the line then says less, by as much as the pause at most.
function Test-Stop([string]$What) {
    for ($try = 1; ; $try++) {
        Send-Input
        $from = (Read-Log).Count; $fromEvents = (Read-Log 'events.log').Count
        [UiFreeze]::StartClock()
        $stopped = [UiFreeze]::StopThread($uiThread, 1200)
        Start-Sleep -Milliseconds 1000
        $gap = [UiFreeze]::StopClock()
        $lines = @(Get-FreezeLines $from)
        if ($lines.Count -or $gap -lt $pauseMs -or $try -ge 4) { break }
        Note "${What}: the PC itself stood still for $gap ms, so this stop says nothing. Try $($try + 1)"
        $script:repeats++
        Start-Sleep -Seconds 2
    }
    $least = 900; if ($gap -ge 100) { $least = [Math]::Max(500, 900 - $gap) }
    $ms = -1; if ($lines.Count -eq 1 -and $lines[0] -match 'did not answer for (\d+) ms, step \S+$') { $ms = [int]$Matches[1] }
    Check "$What gives one freeze line" ($stopped -eq 'ok' -and $ms -ge $least -and $ms -le 1900) "stop: $stopped; $(Get-Said $lines); at least $least ms expected; longest pause of the PC: $gap ms, try $try"
    Check "  the same line is in events.log" (@(Get-FreezeLines $fromEvents 'events.log').Count -eq 1) (Get-Said (Get-FreezeLines $fromEvents 'events.log'))
}

# Leaves a loop of the app running for a while and checks that it gave no freeze line. Silence alone proves
# nothing, because a watch that sends no ping is silent too. So the input must be recent enough for pings
# the whole time, and a stop inside the same loop must be logged.
function Test-Loop([string]$What, [int]$Seconds, [scriptblock]$StillOpen) {
    Send-Input
    $from = (Read-Log).Count
    Start-Sleep -Seconds $Seconds
    $idle = [UiFreeze]::IdleMs()
    $lines = @(Get-FreezeLines $from)
    Check "$What for $Seconds s gives no freeze line" ($lines.Count -eq 0) (Get-Said $lines)
    Check "  pings were allowed the whole time" ($idle -ge 0 -and $idle -lt 9000) "$idle ms since the last input, and pings stop at 10000"
    Check "  it was still open at the end" ([bool](& $StillOpen))
    Test-Stop "a 1.2 s stop during it"
}

# How many labels in the pane carry a name. Two means that a tab drag shows its drop marker.
function Count-Labels([string]$Name) { try { @(Get-PaneTexts | Where-Object { $_.Name -eq $Name }).Count } catch { -1 } }
# UI Automation can time out during a drag, as tab-drag found, so one bad answer is asked again.
function Test-Marker([string]$Name, [int]$Before) {
    for ($i = 0; $i -lt 5; $i++) { if ((Count-Labels $Name) -gt $Before) { return $true }; Start-Sleep -Milliseconds 200 }
    return $false
}

Set-ExplorerMaximized
$cabinet = Get-ExplorerWindow
$pane = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(15)
while ($pane -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) { $pane = [UiFreeze]::PaneOf($cabinet); Start-Sleep -Milliseconds 300 }
# The app and its watchdog are both named PowerPane, so the ids come from the pane's own window.
$uiThread = [UiFreeze]::ThreadOf($pane); $appId = [UiFreeze]::ProcessOf($pane)
$owner = (Get-Process -Id $appId -ErrorAction SilentlyContinue).ProcessName
$ready = ($pane -ne [IntPtr]::Zero -and $owner -eq 'PowerPane')
Check 'the Explorer window has a pane of PowerPane' $ready "pane $pane, process $owner"

if ($ready) {
    '== 1. the watch =='
    # It starts with the first pane, or 30 s after the app.
    $started = @(); $deadline = (Get-Date).AddSeconds(35)
    do {
        $started = @(Read-Log | Where-Object { $_ -match '\[ui\] freeze watch started: limit 500 ms, tick 250 ms$' })
        if ($started.Count) { break }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    $said = 'debug.log has the started line'
    if (-not $started.Count) { $said = 'debug.log has no [ui] line, so this build has no freeze watch' }
    Check 'the freeze watch started' ($started.Count -gt 0) $said

    # The watch writes at most six freeze lines in ten minutes, and this job needs three of them.
    Note "before the job: $(Get-Said (Get-FreezeLines 0))"

    '== 2. the UI thread stops for 1.2 s =='
    Close-Menu                       # a real click on the empty title strip, so the watch sees input
    Note "input: $([UiFreeze]::IdleMs()) ms ago"
    Start-Sleep -Seconds 1
    Test-Stop 'a 1.2 s stop of the UI thread'

    if (-not $started.Count) { Note 'the other cases check that something is not logged, which means nothing without a watch, so they are left out' }
    else {
        '== 3. the whole process stops for 3 s =='
        Close-Menu
        Start-Sleep -Seconds 1
        $from = (Read-Log).Count
        Send-Input
        # An idle UI thread answers a ping at once, and an answered ping is no freeze however long the process
        # then stands still. So the UI thread stops 400 ms earlier: a ping goes out every 250 ms, and the one
        # that is out then stays open through the stop. Only the late-tick rule keeps it from being a freeze.
        $stopped = [UiFreeze]::StopThreadThenProcess($uiThread, $appId, 400, 3000)
        Start-Sleep -Milliseconds 1500
        $lines = @(Get-FreezeLines $from)
        Check 'a 3 s stop of the whole process gives no freeze line' ($stopped -eq 'ok' -and $lines.Count -eq 0) "stop: $stopped; $(Get-Said $lines)"
        # The exit line below must also count a voided ping, but it counts the whole session, so this check is the proof.

        '== 4. a menu held open =='
        # Manuals is a pin of the Reference group. Explorer's list shows Projects, so it has no such name.
        $from = (Read-Log).Count
        $row = Find-InPane 'Manuals'
        if ($row) { [void](Show-Element $row); Click-Element $row -Right; Start-Sleep -Milliseconds 800 }
        if (Find-InPane 'Move down' 3) {
            Note "while the menu opened: $(Get-Said (Get-FreezeLines $from))"
            Test-Loop 'a menu held open' 4 { Find-InPane 'Move down' 1 }
            Save-ExplorerWindow 'uifreeze-01-menu'
        } else { Check 'the pin menu opened' $false }
        Close-Menu; Start-Sleep -Seconds 1

        '== 5. a tab drag held still =='
        $tab = Find-InPane 'Clients' 3
        $labels = Count-Labels 'Clients'
        $other = $null
        if ($tab) {
            [void](Show-Element $tab)
            $at = Center-Of $tab
            $other = Get-PaneTexts | Where-Object { $_.Name -eq 'Projects' -and [Math]::Abs($_.Y - $tab.Current.BoundingRectangle.Y) -le 20 } | Select-Object -First 1
        }
        if ($tab -and $other -and $labels -ge 1) {
            $from = (Read-Log).Count
            [void][QpIn]::SetCursorPos($at[0], $at[1]); Start-Sleep -Milliseconds 200
            [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 250
            try {
                for ($i = 1; $i -le 12; $i++) {
                    [void][QpIn]::SetCursorPos([int]($at[0] + ($other.X + 2 - $at[0]) * $i / 12), $at[1]); Start-Sleep -Milliseconds 60
                }
                Start-Sleep -Milliseconds 500
                Check 'the drag shows its drop marker' (Test-Marker 'Clients' $labels) "Clients labels: $labels before the drag"
                Note "while the drag began: $(Get-Said (Get-FreezeLines $from))"
                Save-ExplorerWindow 'uifreeze-02-drag'
                $from = (Read-Log).Count
                Test-Loop 'a tab drag held still' 4 { Test-Marker 'Clients' $labels }
                $said = Get-Said (Get-FreezeLines $from)
                Check '  its line names the drag as the step' ($said -match 'step drag$') $said
                # Back to where it began, so the drop changes nothing.
                for ($i = 1; $i -le 6; $i++) { [void][QpIn]::SetCursorPos([int]($other.X + 2 + ($at[0] - $other.X - 2) * $i / 6), $at[1]); Start-Sleep -Milliseconds 60 }
            }
            finally { [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero) }
            Start-Sleep -Seconds 2
        } else { Check 'the tabs Projects and Clients are in one row' $false "Clients labels: $labels" }

        '== 6. the exit line =='
        Check 'PowerPane is still the same process' ([bool](Get-Process -Id $appId -ErrorAction SilentlyContinue))
        Stop-Pane
        # Only this session's lines, because the log can hold an earlier one.
        $session = [regex]::Match($started[-1], '\{[^}]*\}').Value
        $own = @(Read-Log | Where-Object { $_.Contains($session) })
        $exit = @($own | Where-Object { $_ -match '\[ui\] at exit: ' })
        $form = 'at exit: worst answer (\d+) ms, freezes (\d+), not written (\d+), voided (\d+), pings (\d+)$'
        if ($exit.Count -eq 1 -and $exit[0] -match $form) {
            $freezes = [int]$Matches[2]; $notWritten = [int]$Matches[3]; $voided = [int]$Matches[4]; $pings = [int]$Matches[5]
            $ended = @($own | Where-Object { $_ -match '\[ui\] the UI thread did not answer for ' }).Count
            Check 'the exit line counts every freeze, and all are in the log' ($freezes -eq $ended -and $notWritten -eq 0) "$(Get-Said $exit); $ended end lines"
            # The cases above need about 20 s with input, at up to four pings a second.
            Check 'pings were sent all along' ($pings -ge 40) "$pings pings"
            # Each stop that was tried again left a voided ping of its own.
            Check 'the stop of the whole process voided a ping' ($voided -ge 1 + $script:repeats) "$voided voided, $script:repeats stops tried again"
        } else { Check 'the app wrote one exit line' $false "$($exit.Count) lines: $(Get-Said $exit)" }
        Start-Pane
    }
}
Write-Result
