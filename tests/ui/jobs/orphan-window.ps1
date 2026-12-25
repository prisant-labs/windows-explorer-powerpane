# Suite job: a click in a folder window that Explorer no longer lists (#373). Such a window lives in a second
# Explorer process and stays open when the main one restarts. No click can navigate it, so PowerPane must open
# the folder in one new window. A build without the fix fails the click (AC-9), the double click (AC-10) and
# the log lines (AC-12), and passes every setup check.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name orphan -File tests\ui\jobs\orphan-window.ps1 -TimeoutSec 300
# THIS JOB RESTARTS EXPLORER, so it runs last. A plain restart cannot show the bug, because it closes the
# folder windows too. The job closes the unlisted window itself, and its last check counts what is left.
# On 2026-12-25 the click in section 1 did nothing, and neither this log nor PowerPane's could say whether it
# had reached the pin. So that step now notes what was under the click, and a failure saves a screenshot, the
# pin's position after the click and PowerPane's log lines. The click and the waits are unchanged.
. C:\PowerPaneKit\suite-lib.ps1

if (-not ('OrphanWin' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
public static class OrphanWin {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static bool Exists(IntPtr h) { return IsWindow(h); }
    public static bool Shown(IntPtr h) { return IsWindow(h) && IsWindowVisible(h); }
    public static int ProcessOf(IntPtr h) { uint p = 0; if (h != IntPtr.Zero) GetWindowThreadProcessId(h, out p); return (int)p; }
    public static int TaskbarProcess() { return ProcessOf(FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null)); }
    public static IntPtr PaneOf(IntPtr cabinet, string title) { return FindWindowEx(cabinet, IntPtr.Zero, null, title); }
}
// One read of Explorer's own list. Complete means that every entry gave a handle and the count did not change
// meanwhile, so a window that is not in Handles really is not listed.
public class OrphanList {
    public bool Complete;
    public string Said = "";
    public List<long> Handles = new List<long>();
    static object Ask(object o, string name, BindingFlags how, params object[] args) { return o.GetType().InvokeMember(name, how, null, o, args); }
    // On a thread of its own with a time limit, so an Explorer that does not answer cannot hang the job.
    public static OrphanList Read(int timeoutMs) {
        var r = new OrphanList();
        var t = new Thread(() => {
            try {
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                object list = Ask(shell, "Windows", BindingFlags.InvokeMethod);
                int count = Convert.ToInt32(Ask(list, "Count", BindingFlags.GetProperty)), bad = 0;
                for (int i = 0; i < count; i++) {
                    long h = 0;
                    try { h = Convert.ToInt64(Ask(Ask(list, "Item", BindingFlags.InvokeMethod, i), "HWND", BindingFlags.GetProperty)); } catch { }
                    if (h == 0) bad++; else r.Handles.Add(h);
                }
                int after = Convert.ToInt32(Ask(list, "Count", BindingFlags.GetProperty));
                r.Said = count + " entries, " + bad + " unreadable, " + after + " at the end";
                r.Complete = bad == 0 && after == count;
            }
            catch (Exception ex) { r.Said = "the list could not be read: " + ex.GetBaseException().Message; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        // A new object, because the late thread may still write to the first one.
        return t.Join(timeoutMs) ? r : new OrphanList { Said = "no answer within " + timeoutMs + " ms" };
    }
}
"@
}

$projects = 'C:\Demo\Projects'
$advanced = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
$eventLog = Join-Path $env:APPDATA "$QpApp\Logs\events.log"

# Notes go to the host, so a function's result stays its own.
function Note([string]$Text) { Write-Host "NOTE  $Text" }
function Hex([IntPtr]$Handle) { '{0:X}' -f $Handle.ToInt64() }
# Every folder window on the screen, whether or not Explorer lists it.
function Get-Folders { [QpIn]::AllVisibleByClass('CabinetWClass') }
function Get-Titles($Windows) { (@($Windows | ForEach-Object { "'$([QpIn]::Txt($_))'" }) -join ', ') }
function Read-Events { Get-Content $eventLog -ErrorAction SilentlyContinue }

# Opens a folder window and returns it, or IntPtr.Zero.
function Open-Folder([string]$Arguments) {
    $before = @(Get-Folders)
    Start-Process explorer.exe $Arguments
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt 15000) {
        $new = @(Get-Folders | Where-Object { $before -notcontains $_ })
        if ($new.Count) { return $new[0] }
        Start-Sleep -Milliseconds 100
    }
    return [IntPtr]::Zero
}

# Closes a window by its handle, which also works for one that Explorer does not list. A window that ignores
# that loses its process, unless the process owns the taskbar.
function Close-Folder([IntPtr]$Window) {
    $owner = [OrphanWin]::ProcessOf($Window)
    [void][QpIn]::PostMessage($Window, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ([OrphanWin]::Exists($Window) -and $clock.ElapsedMilliseconds -lt 8000) { Start-Sleep -Milliseconds 100 }
    if ([OrphanWin]::Exists($Window) -and $owner -and $owner -ne [OrphanWin]::TaskbarProcess()) {
        Note "window $(Hex $Window) did not close, so its process $owner is stopped"
        Stop-Process -Id $owner -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
    }
}

# Stops the process that owns the taskbar, and no other, and waits for a taskbar of a new one. Waiting for any
# explorer process would be wrong, because the folder window's own process is still running.
function Restart-Taskbar {
    $old = [OrphanWin]::TaskbarProcess(); $now = 0; $started = $false
    $clock = [Diagnostics.Stopwatch]::StartNew()
    if ($old) { Stop-Process -Id $old -Force -ErrorAction SilentlyContinue }
    while ($clock.ElapsedMilliseconds -lt 60000) {
        $now = [OrphanWin]::TaskbarProcess()
        if ($now -and $now -ne $old) { break }
        if (-not $started -and (-not $old -or $clock.ElapsedMilliseconds -ge 30000)) { Start-Process explorer.exe; $started = $true }
        Start-Sleep -Milliseconds 200
    }
    $ok = [bool]($now -and $now -ne $old)
    Note "Explorer restart: taskbar process $old, then $now after $($clock.ElapsedMilliseconds) ms, explorer.exe started by the job: $started"
    if ($ok) { Start-Sleep -Seconds 6 }
    return $ok
}

# Opens the folder and returns its window when it is outside the taskbar's process. Otherwise closes it and
# returns IntPtr.Zero.
function Open-Outside([string]$How, [string]$Arguments) {
    $window = Open-Folder $Arguments
    if ($window -eq [IntPtr]::Zero) { Note "${How}: no new folder window within 15 s"; return $window }
    $owner = [OrphanWin]::ProcessOf($window); $taskbar = [OrphanWin]::TaskbarProcess()
    Note "${How}: window $(Hex $window) in process $owner, taskbar in process $taskbar"
    if ($taskbar -and $owner -ne $taskbar) { return $window }
    Close-Folder $window
    return [IntPtr]::Zero
}

# The first complete read of the list within 10 s, or the last incomplete one.
function Read-List {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $list = [OrphanList]::Read(5000)
        if ($list.Complete) { break }
        Start-Sleep -Milliseconds 500
    } while ($clock.ElapsedMilliseconds -lt 10000)
    return $list
}

function Wait-Pane([IntPtr]$Window) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $pane = [OrphanWin]::PaneOf($Window, "${QpApp}Sidebar")
        if ($pane -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 200
    } while ($clock.ElapsedMilliseconds -lt 15000)
    return $pane
}

# Brings the window to the front and returns the centre of a pin in its own pane, or nothing. Every folder
# window has a pane with the same pins, so a search of the whole desktop could find another window's.
function Get-PinPoint([IntPtr]$Window, [string]$Name) {
    [void][QpIn]::ShowWindow($Window, 3); Start-Sleep -Milliseconds 800
    if (-not (Set-Foreground $Window)) { Note "window $(Hex $Window) did not come to the front"; return }
    Start-Sleep -Seconds 1
    $pane = Wait-Pane $Window
    if ($pane -eq [IntPtr]::Zero) { Note "window $(Hex $Window) has no pane"; return }
    $byName = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    $pin = $null
    for ($i = 0; -not $pin -and $i -lt 10; $i++) {
        try { $pin = [System.Windows.Automation.AutomationElement]::FromHandle($pane).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byName) } catch { }
        if (-not $pin) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $pin) { Note "the pane has no pin named $Name"; return }
    $shown = Show-Element $pin
    if ($shown -ne $true) { Note "the pin $Name may be covered: $shown" }
    $r = $pin.Current.BoundingRectangle
    return @([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
}

# What a click at this point would meet: the element there, and the window in front. Read only.
function Get-PointFacts($At) {
    $hit = 'nothing'
    try {
        $c = [System.Windows.Automation.AutomationElement]::FromPoint((New-Object System.Windows.Point $At[0], $At[1])).Current
        $hit = "$($c.ControlType.ProgrammaticName) '$($c.Name)' of process $($c.ProcessId)"
    } catch { $hit = "unreadable: $($_.Exception.Message)" }
    $front = [QpIn]::GetForegroundWindow()
    return "point $($At[0]),$($At[1]) is over $hit; in front: $(Hex $front) '$([QpIn]::Txt($front))'"
}

# Two presses 100 ms apart. Invoke-Click waits longer than that after each one.
function Invoke-DoubleClick([int]$X, [int]$Y) {
    [void][QpIn]::SetCursorPos($X, $Y); Start-Sleep -Milliseconds 120
    for ($i = 0; $i -lt 2; $i++) {
        [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 40
        [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 60
    }
}

# Clicks a pin of the window Explorer does not list, and returns the folder windows that this opened, whether
# it went as it must, and what to say about it.
function Test-PinClick([IntPtr]$Window, [string]$Name, [switch]$Double) {
    $result = [pscustomobject]@{ Ok = $false; Said = 'the pin could not be clicked'; New = @(); Log = @() }
    $at = @(Get-PinPoint $Window $Name)
    if ($at.Count -ne 2) { return $result }
    $before = @(Get-Folders); $from = @(Read-Events).Count
    $clock = [Diagnostics.Stopwatch]::StartNew(); $ms = -1
    if ($Double) { Invoke-DoubleClick $at[0] $at[1] } else { Invoke-Click $at[0] $at[1] }
    # The clock starts before the pointer moves, and the click helpers wait before the press and after the
    # release. The window is looked for only after that, so the time in the note is an upper limit.
    $looked = $clock.ElapsedMilliseconds
    while ($ms -lt 0 -and $clock.ElapsedMilliseconds -lt 10000) {
        $new = @(Get-Folders | Where-Object { $before -notcontains $_ })
        if (@($new | Where-Object { [QpIn]::Txt($_) -like "$Name*" }).Count) { $ms = $clock.ElapsedMilliseconds } else { Start-Sleep -Milliseconds 50 }
    }
    if ($ms -ge 0) { Note "$Name was first seen $ms ms after the click began, and was not looked for before $looked ms; the new window is in front: $($new -contains [QpIn]::GetForegroundWindow())" }
    # Time for a second window, which must not come.
    Start-Sleep -Seconds 4
    $result.New = @(Get-Folders | Where-Object { $before -notcontains $_ })
    $result.Log = @(Read-Events | Select-Object -Skip $from | Where-Object { $_ -match '\[navigate\]' })
    foreach ($line in $result.Log) { Note "log: $($line -replace '^.*?\[navigate\] ', '')" }
    $result.Ok = ($ms -ge 0 -and $result.New.Count -eq 1)
    $result.Said = "$($result.New.Count) new windows: $(Get-Titles $result.New)"
    if (-not $result.New.Count) { $result.Said = "no new window within 14 s, and the clicked window shows '$([QpIn]::Txt($Window))', so the click was lost (#373)" }
    return $result
}

$window = [IntPtr]::Zero
$restart = $false; $changed = $false; $hadValue = $false; $oldValue = $null
try {
    '== 1. a folder window outside the process that owns the taskbar =='
    # With a window on this folder open, Explorer could bring that one forward instead of opening one.
    foreach ($f in @(Get-Folders)) { Close-Folder $f }
    $how = 'a plain open'
    $window = Open-Outside $how "`"$projects`""
    if ($window -eq [IntPtr]::Zero) {
        $how = '/separate'
        $window = Open-Outside $how "/separate,$projects"
    }
    if ($window -eq [IntPtr]::Zero) {
        $how = 'SeparateProcess = 1'
        $value = Get-ItemProperty $advanced -Name SeparateProcess -ErrorAction SilentlyContinue
        if ($null -ne $value) { $hadValue = $true; $oldValue = $value.SeparateProcess }
        $changed = $true; $restart = $true
        Set-ItemProperty $advanced -Name SeparateProcess -Value 1 -Type DWord
        [void](Restart-Taskbar)
        $window = Open-Outside $how "`"$projects`""
    }
    $ready = $window -ne [IntPtr]::Zero
    $said = 'setup not reproduced: every way gave a window in the process that owns the taskbar, or none'
    if ($ready) { $said = "by $how" }
    Check 'setup: a folder window is open in a second Explorer process' $ready $said

    if ($ready) {
        $id = Hex $window
        $ready = (Wait-Pane $window) -ne [IntPtr]::Zero
        Check 'setup: the window has a pane' $ready "window $id"
    }
    if ($ready) {
        $list = Read-List
        $ready = $list.Complete -and $list.Handles.Contains($window.ToInt64())
        $said = $list.Said; if (-not $ready) { $said = "setup not reproduced: $said" }
        Check 'setup: Explorer lists the window' $ready $said
    }
    if ($ready) {
        # The same click while the window is listed. It shows that the clicks below reach the pane.
        $before = @(Get-Folders).Count
        $at = @(Get-PinPoint $window 'Apollo')
        $from = @(Read-Events).Count
        if ($at.Count -eq 2) { Note "before the click, $(Get-PointFacts $at)"; Invoke-Click $at[0] $at[1] }
        else { Note 'the pin Apollo was not clicked, because it has no position' }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while ([QpIn]::Txt($window) -notlike 'Apollo*' -and $clock.ElapsedMilliseconds -lt 10000) { Start-Sleep -Milliseconds 50 }
        Start-Sleep -Seconds 2
        $after = @(Get-Folders).Count
        $ready = [QpIn]::Txt($window) -like 'Apollo*'
        $ok = $ready -and $after -eq $before
        Check 'while the window is listed, a pin click opens in it and opens no window' $ok "title '$([QpIn]::Txt($window))', windows $before then $after"
        if (-not $ok) {
            # The screen first, because the second look for the pin can move the window or the pane's view.
            Save-Screen 'orphan-00-listed-click'
            if ($at.Count -eq 2) { Note "after the click, $(Get-PointFacts $at)" }
            $again = @(Get-PinPoint $window 'Apollo')
            Note "the pin Apollo was at $($at -join ','), and is now at $($again -join ',')"
            $lines = @(Read-Events | Select-Object -Skip $from)
            Note "$($lines.Count) lines in PowerPane's event log since the click"
            foreach ($line in $lines) { Note "log: $line" }
        }
    }

    if ($ready) {
        '== 2. the main Explorer process restarts =='
        $restart = $true
        $ready = Restart-Taskbar
        Check 'setup: a new taskbar came within 60 s' $ready
    }
    if ($ready) {
        $list = Read-List
        $open = [OrphanWin]::Shown($window)
        $listed = $list.Handles.Contains($window.ToInt64())
        $ready = $open -and $list.Complete -and -not $listed
        $said = "window $id open: $open, listed: $listed, $($list.Said)"; if (-not $ready) { $said = "setup not reproduced: $said" }
        Check 'setup: the window is still open and Explorer no longer lists it' $ready $said
    }

    if ($ready) {
        '== 3. a click =='
        $click = Test-PinClick $window 'Borealis'
        Save-Screen 'orphan-01-click'
        Check 'AC-9 a pin click shows its folder in exactly one new window' $click.Ok $click.Said
        $missing = "no Explorer window matched hwnd $id in two complete reads ("
        $opened = "opened '$projects\Borealis' in a new window instead."
        $said = "$($click.Log.Count) [navigate] lines since the click"
        Check 'AC-12 the log says that Explorer does not list the window' (@($click.Log | Where-Object { $_.Contains($missing) }).Count -gt 0) $said
        Check 'AC-12 the log says that the folder opened in a new window' (@($click.Log | Where-Object { $_.Contains($opened) }).Count -gt 0) $said
        foreach ($f in $click.New) { Close-Folder $f }

        '== 4. a double click =='
        $click = Test-PinClick $window 'Cascade' -Double
        Save-Screen 'orphan-02-double-click'
        Check 'AC-10 a double click opens exactly one new window' $click.Ok $click.Said
        # Without this, a second click that never arrived would pass the check above. Old builds log this too.
        $arrived = @($click.Log | Where-Object { $_.Contains("no Explorer window matched hwnd $id") }).Count
        Check '  both clicks of the double click reached PowerPane' ($arrived -eq 2) "$arrived lookups that found no window"
    }
}
catch { Check 'the job ran to its end' $false "line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)" }
finally {
    '== cleanup =='
    # Windows first: a restart would leave any that is still open unlisted.
    foreach ($f in @(Get-Folders)) { Close-Folder $f }
    if ($changed) {
        if ($hadValue) { Set-ItemProperty $advanced -Name SeparateProcess -Value $oldValue -Type DWord }
        else { Remove-ItemProperty $advanced -Name SeparateProcess -ErrorAction SilentlyContinue }
    }
    if ($restart -or -not [OrphanWin]::TaskbarProcess()) { [void](Restart-Taskbar) }
    $left = @(Get-Folders).Count
    Check 'the job left no folder window and a running taskbar' ($left -eq 0 -and [OrphanWin]::TaskbarProcess() -ne 0) "$left folder windows, taskbar process $([OrphanWin]::TaskbarProcess())"
}
Write-Result
