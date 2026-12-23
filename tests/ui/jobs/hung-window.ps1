# Suite job: while one Explorer window is hung, a pin click in another window must still land (#377). The job
# suspends the thread of window A for a few seconds and clicks in window B. A build without the fix reads
# Explorer's list one entry after another, stops at A, and the click lands only after A is resumed. Such a
# build fails AC-6 (one tab in B) and AC-7 (two tabs in B), and passes every setup check.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name hung -File tests\ui\jobs\hung-window.ps1 -TimeoutSec 300
# A must come before B in Explorer's list. An old build finds a one-tab window that comes first without
# reading A, and AC-6 would pass there.
# While A is suspended, the job uses only input, window titles, window classes and files. Shell.Application and
# UI Automation could wait for A, and the job would hang with it. A second process resumes A after 20 s, for
# the case that this one cannot.
. C:\PowerPaneKit\suite-lib.ps1

if (-not ('HungWin' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
public static class HungWin {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] static extern int SuspendThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern int ResumeThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    static IntPtr _thread;
    public static uint ThreadOf(IntPtr h) { uint p; return GetWindowThreadProcessId(h, out p); }
    public static uint ProcessOf(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }
    public static IntPtr PaneOf(IntPtr cabinet, string title) { return FindWindowEx(cabinet, IntPtr.Zero, null, title); }
    public static IntPtr[] Tabs(IntPtr cabinet) {
        var l = new List<IntPtr>(); IntPtr t = IntPtr.Zero;
        while (l.Count < 64 && (t = FindWindowEx(cabinet, t, "ShellTabWindowClass", null)) != IntPtr.Zero) l.Add(t);
        return l.ToArray();
    }
    // Whether the window's thread takes a message that does nothing.
    public static bool Answers(IntPtr h, int ms) { IntPtr r; return SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 0, (uint)ms, out r) != IntPtr.Zero; }
    public static bool Suspend(IntPtr h) {
        _thread = OpenThread(2, false, ThreadOf(h));
        return _thread != IntPtr.Zero && SuspendThread(_thread) >= 0;
    }
    // Does nothing the second time, so it can be called wherever the job may end.
    public static void Resume() {
        if (_thread == IntPtr.Zero) return;
        ResumeThread(_thread);
        CloseHandle(_thread);
        _thread = IntPtr.Zero;
    }
}
// One read of Explorer's own list, in its order. Only for the time when nothing is suspended.
public class HungList {
    public bool Complete;
    public string Said = "";
    public List<long> Handles = new List<long>();
    public List<string> Places = new List<string>();
    static object Ask(object o, string name, BindingFlags how, params object[] args) { return o.GetType().InvokeMember(name, how, null, o, args); }
    // On a thread of its own with a time limit, so an Explorer that does not answer cannot hang the job.
    public static HungList Read(int timeoutMs) {
        var r = new HungList();
        var t = new Thread(() => {
            try {
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                object list = Ask(shell, "Windows", BindingFlags.InvokeMethod);
                int count = Convert.ToInt32(Ask(list, "Count", BindingFlags.GetProperty)), bad = 0;
                for (int i = 0; i < count; i++) {
                    long h = 0; string place = "";
                    try {
                        object w = Ask(list, "Item", BindingFlags.InvokeMethod, i);
                        h = Convert.ToInt64(Ask(w, "HWND", BindingFlags.GetProperty));
                        place = Ask(w, "LocationURL", BindingFlags.GetProperty) as string;
                    } catch { }
                    if (h == 0) { bad++; continue; }
                    r.Handles.Add(h);
                    r.Places.Add(string.IsNullOrEmpty(place) ? "" : new Uri(place).LocalPath);
                }
                r.Said = count + " entries, " + bad + " unreadable";
                r.Complete = bad == 0;
            }
            catch (Exception ex) { r.Said = "the list could not be read: " + ex.GetBaseException().Message; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        // A new object, because the late thread may still write to the first one.
        return t.Join(timeoutMs) ? r : new HungList { Said = "no answer within " + timeoutMs + " ms" };
    }
}
"@
}

$projects = 'C:\Demo\Projects'
$appLog = Join-Path $env:APPDATA "$QpApp\Logs\debug.log"
$script:Watchdog = $null

# Notes go to the host, so a function's result stays its own.
function Note([string]$Text) { Write-Host "NOTE  $Text" }
function Hex([IntPtr]$Handle) { '{0:X}' -f $Handle.ToInt64() }
function Get-Folders { [QpIn]::AllVisibleByClass('CabinetWClass') }
function Read-Log { Get-Content $appLog -ErrorAction SilentlyContinue }

# Opens a folder window and returns it, or IntPtr.Zero.
function Open-Folder([string]$Path) {
    $before = @(Get-Folders)
    Start-Process explorer.exe "`"$Path`""
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt 15000) {
        $new = @(Get-Folders | Where-Object { $before -notcontains $_ })
        if ($new.Count) { return $new[0] }
        Start-Sleep -Milliseconds 100
    }
    return [IntPtr]::Zero
}

# The first complete read of the list within 10 s that has this many entries of the window, or the last read.
function Read-List([IntPtr]$Window, [int]$Entries) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $list = [HungList]::Read(5000)
        if ($list.Complete -and @($list.Handles | Where-Object { $_ -eq $Window.ToInt64() }).Count -eq $Entries) { break }
        Start-Sleep -Milliseconds 500
    } while ($clock.ElapsedMilliseconds -lt 10000)
    return $list
}

# Milliseconds until the window's title starts with the name, or -1. Reading a title never waits for Explorer.
function Wait-Title([IntPtr]$Window, [string]$Name, [int]$LimitMs) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ([QpIn]::Txt($Window) -like "$Name*") { return [int]$clock.ElapsedMilliseconds }
        Start-Sleep -Milliseconds 20
    } while ($clock.ElapsedMilliseconds -lt $LimitMs)
    return -1
}

# Brings the window to the front and returns the centre of a pin in its own pane, or nothing. Every folder
# window has a pane with the same pins, so a search of the whole desktop could find another window's.
function Get-PinPoint([IntPtr]$Window, [string]$Name) {
    if (-not (Set-Foreground $Window)) { Note "window $(Hex $Window) did not come to the front"; return }
    $byName = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    $pin = $null
    for ($i = 0; -not $pin -and $i -lt 30; $i++) {
        $pane = [HungWin]::PaneOf($Window, "${QpApp}Sidebar")
        if ($pane -ne [IntPtr]::Zero) {
            try { $pin = [System.Windows.Automation.AutomationElement]::FromHandle($pane).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byName) } catch { }
        }
        if (-not $pin) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $pin) { Note "the pane of window $(Hex $Window) has no pin named $Name"; return }
    $shown = Show-Element $pin
    if ($shown -ne $true) { Note "the pin $Name may be covered: $shown" }
    $r = $pin.Current.BoundingRectangle
    return @([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
}

# Clicks a pin in B while nothing is suspended. Returns whether it landed and opened no window, and what to say.
function Test-PlainClick([IntPtr]$B, [string]$Pin) {
    $at = @(Get-PinPoint $B $Pin)
    if ($at.Count -ne 2) { return [pscustomobject]@{ Ok = $false; Said = 'the pin could not be clicked' } }
    $before = @(Get-Folders).Count
    Invoke-Click $at[0] $at[1]
    $ms = Wait-Title $B $Pin 10000
    Start-Sleep -Seconds 1
    $after = @(Get-Folders).Count
    return [pscustomobject]@{ Ok = ($ms -ge 0 -and $after -eq $before); Said = "title '$([QpIn]::Txt($B))', folder windows $before then $after" }
}

# A second process that resumes the thread after 20 s, in case this one cannot.
function Start-Watchdog([uint32]$Thread) {
    $code = "Start-Sleep -Seconds 20; Add-Type -Name R -Namespace W -MemberDefinition '[DllImport(""kernel32.dll"")] public static extern IntPtr OpenThread(uint a, bool i, uint t); [DllImport(""kernel32.dll"")] public static extern int ResumeThread(IntPtr h);'; [void][W.R]::ResumeThread([W.R]::OpenThread(2, `$false, $Thread))"
    $script:Watchdog = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code)))
}

# Resumes A. The watchdog goes too, or it could resume A in the middle of the next click.
function Resume-Window {
    [HungWin]::Resume()
    if ($script:Watchdog) { Stop-Process -Id $script:Watchdog.Id -Force -ErrorAction SilentlyContinue; $script:Watchdog = $null }
}

# Suspends A, clicks a pin in B, and resumes A at least 3 s after the click, so that the lookup thread that
# waited for A is late enough to be logged. Hung says that A answered nothing from before the click until the
# resume, and answers again now. Without that the other results mean nothing.
function Test-HungClick([IntPtr]$A, [IntPtr]$B, [string]$Pin) {
    $r = [pscustomobject]@{ Hung = $false; HungSaid = 'the pin could not be clicked'; Landed = $false; Said = ''; Late = $false; LateSaid = ''; Before = 0; After = 0 }
    $at = @(Get-PinPoint $B $Pin)
    if ($at.Count -ne 2) { return $r }
    $title = [QpIn]::Txt($B)
    $r.Before = @(Get-Folders).Count
    $from = @(Read-Log).Count
    $limit = 9000; $ms = -1; $deafFirst = $false; $deafLast = $false
    try {
        Start-Watchdog ([HungWin]::ThreadOf($A))
        if (-not [HungWin]::Suspend($A)) { $r.HungSaid = "the thread of window $(Hex $A) could not be suspended"; return $r }
        $deafFirst = -not [HungWin]::Answers($A, 300)
        # The time includes the click helper's own waits, about 600 ms.
        $clock = [Diagnostics.Stopwatch]::StartNew()
        Invoke-Click $at[0] $at[1]
        if ((Wait-Title $B $Pin ($limit - $clock.ElapsedMilliseconds)) -ge 0) { $ms = $clock.ElapsedMilliseconds }
        while ($clock.ElapsedMilliseconds -lt 3000) { Start-Sleep -Milliseconds 50 }
        $deafLast = -not [HungWin]::Answers($A, 300)
    }
    finally { Resume-Window }
    $resumed = [Diagnostics.Stopwatch]::StartNew()
    $settled = Wait-Title $B $Pin 10000
    $back = [HungWin]::Answers($A, 5000)
    $r.Hung = $deafFirst -and $deafLast -and $back
    $r.HungSaid = "A silent before the click: $deafFirst, silent until the resume: $deafLast, answers after it: $back"

    $r.Landed = $ms -ge 0 -and $ms -le 2000
    if ($ms -ge 0) { $r.Said = "landed $ms ms after the click began" }
    else {
        $r.Said = "B still showed '$title' $limit ms after the click"
        if ($settled -ge 0) { $r.Said += " and went to $Pin about $settled ms after A was resumed, so the click waited for the hung window (#377)" }
        else { $r.Said += ' and did not go there after A was resumed either' }
    }

    $late = @()
    do {
        $log = @(Read-Log | Select-Object -Skip $from)
        $late = @($log | Where-Object { $_ -match '\[lookup\] an entry answered after \d+ ms; 0 threads still waiting\.' })
        if ($late.Count) { break }
        Start-Sleep -Milliseconds 250
    } while ($resumed.ElapsedMilliseconds -lt 12000)
    foreach ($line in @($log | Where-Object { $_ -match '\[(navigate|lookup|lane)\]|task on PowerPaneNavigator' })) { Note "log: $($line -replace '^\S+ \S+ \[\w+\s*\] \{[^}]*\} ', '')" }
    $r.Late = $late.Count -gt 0
    $r.LateSaid = "$($late.Count) such lines"
    $r.After = @(Get-Folders).Count
    return $r
}

# Opens a second tab in the window, in front.
function Open-SecondTab([IntPtr]$Window) {
    $tabs = @([HungWin]::Tabs($Window))
    if ($tabs.Count -ne 1) { return $false }
    [void][QpIn]::PostMessage($tabs[0], 0x0111, [IntPtr]0xA21B, [IntPtr]::Zero)
    for ($try = 0; $try -lt 2; $try++) {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while ($clock.ElapsedMilliseconds -lt 5000) {
            if (@([HungWin]::Tabs($Window)).Count -eq 2) { Start-Sleep -Seconds 3; return $true }
            Start-Sleep -Milliseconds 100
        }
        if ($try -eq 0 -and (Set-Foreground $Window)) { [System.Windows.Forms.SendKeys]::SendWait('^t') }
    }
    return $false
}

$a = [IntPtr]::Zero
try {
    '== 1. two folder windows =='
    $first = Get-ExplorerWindow
    if ($first -eq [IntPtr]::Zero) { $first = Open-Folder $projects }
    $second = Open-Folder 'C:\Demo\Clients'
    $ready = $first -ne [IntPtr]::Zero -and $second -ne [IntPtr]::Zero
    Check 'setup: two folder windows are open' $ready "$(Hex $first) and $(Hex $second)"
    if ($ready) {
        $list = Read-List $second 1
        $one = $list.Handles.IndexOf($first.ToInt64()); $two = $list.Handles.IndexOf($second.ToInt64())
        $a = $first; $b = $second
        if ($two -lt $one) { $a = $second; $b = $first }
        $sameProcess = [HungWin]::ProcessOf($a) -eq [HungWin]::ProcessOf($b)
        Note "A is $(Hex $a) and B is $(Hex $b), in one process: $sameProcess"
        $ready = $list.Complete -and $one -ge 0 -and $two -ge 0 -and [HungWin]::ThreadOf($a) -ne [HungWin]::ThreadOf($b)
        Check "setup: A comes before B in Explorer's list, and each has its own thread" $ready "$($list.Said), positions $one and $two"
    }
    if ($ready) {
        [void][QpIn]::ShowWindow($a, 9); [void][QpIn]::ShowWindow($b, 3); Start-Sleep -Seconds 2
        $plain = Test-PlainClick $b 'Apollo'
        $ready = $plain.Ok
        Check 'with nothing hung, a pin click in B lands and opens no window' $ready $plain.Said
    }

    if ($ready) {
        '== 2. A hangs, and B has one tab =='
        $click = Test-HungClick $a $b 'Borealis'
        Save-Screen 'hung-01-one-tab'
        Check 'setup: A was hung during the click and recovered' $click.Hung $click.HungSaid
        $ready = $click.Hung
    }
    if ($ready) {
        Check 'AC-6 with A hung, a pin click in B lands within 2 s' $click.Landed $click.Said
        Check 'AC-6 the log says that an entry answered late, and no lookup thread is left' $click.Late $click.LateSaid
        Check 'AC-10 the click opened no window' ($click.After -eq $click.Before) "folder windows $($click.Before) then $($click.After)"

        '== 3. A hangs, and B has two tabs =='
        $ready = Open-SecondTab $b
        Check 'setup: B has a second tab' $ready "$(@([HungWin]::Tabs($b)).Count) tabs"
    }
    if ($ready) {
        $plain = Test-PlainClick $b 'Cascade'
        $ready = $plain.Ok
        Check 'with nothing hung, a pin click moves the new tab' $ready $plain.Said
    }
    if ($ready) {
        $click = Test-HungClick $a $b 'Apollo'
        Save-Screen 'hung-02-two-tabs'
        Check 'setup: A was hung during the second click and recovered' $click.Hung $click.HungSaid
        $ready = $click.Hung
    }
    if ($ready) {
        Check 'AC-7 with A hung, a pin click in B moves its front tab within 2 s' $click.Landed $click.Said
        Check 'AC-7 the log says that an entry answered late, and no lookup thread is left' $click.Late $click.LateSaid
        Check 'AC-10 the second click opened no window' ($click.After -eq $click.Before) "folder windows $($click.Before) then $($click.After)"
        # The title names the front tab, so with the folders of both tabs it says which one moved. An old
        # build passes this too, because its click lands in the right tab after the resume.
        $list = Read-List $b 2
        $places = @(for ($i = 0; $i -lt $list.Handles.Count; $i++) { if ($list.Handles[$i] -eq $b.ToInt64()) { $list.Places[$i] } }) | Sort-Object
        $kept = ($places -join ', ') -eq "$projects\Apollo, $projects\Borealis" -and [QpIn]::Txt($b) -like 'Apollo*'
        Check 'AC-7 the other tab of B kept its folder' $kept "tabs at $($places -join ', '); title '$([QpIn]::Txt($b))'; $($list.Said)"
    }
    # Windows holds a click on the pane of a hung window until the window recovers (Sandbox probe of
    # 2026-12-22, two of two), so PowerPane cannot see it during the hang and there is nothing to judge.
    Note 'AC-8 (a click in the hung window itself) is void here. Unit tests cover a read that gives up.'
}
catch { Check 'the job ran to its end' $false "line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)" }
finally {
    '== cleanup =='
    Resume-Window
    if ($a -ne [IntPtr]::Zero) { Check 'the job left A running' ([HungWin]::Answers($a, 5000)) "window $(Hex $a)" }
}
Write-Result
