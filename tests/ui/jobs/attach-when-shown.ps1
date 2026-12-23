# Suite job: when a pane appears (#378). Each new Explorer window writes one "pane shown" line that says how
# long the window was on screen before its pane appeared, and how long ago PowerPane began building that
# pane. Two new windows are checked: one that explorer.exe opens, and one made hidden and shown later, as a
# window that Windows preloads is. The job also times each window from outside and prints that as a NOTE, as
# a check on the app's own number. Neither time is judged. A build from before v4.9.0 writes no such line
# and fails the line checks.
# Then PowerPane restarts with six windows open. It must build one pane per attach pass, so no two
# "attach pass=" lines share a number, and every pane must show within 5 s of "ExplorerWatcher started". A
# build that attaches every queued window in one pass writes six lines with the same number. The window in
# front must get the first pane, even when another window is queued ahead of it.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name attachshown -File tests\ui\jobs\attach-when-shown.ps1 -TimeoutSec 300
# pane.ps1 is loaded before suite-lib.ps1, so Check and Write-Result are the suite library's.
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1

if (-not ('AttachShown' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

public static class AttachShown {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("kernel32.dll")] static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr routine, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    public static IntPtr Tab(IntPtr cab) { return FindWindowEx(cab, IntPtr.Zero, "ShellTabWindowClass", null); }
    public static IntPtr ChildByTitle(IntPtr cab, string title) { return FindWindowEx(cab, IntPtr.Zero, null, title); }
    // Every folder window, hidden ones included. The kit's own lists drop invisible windows.
    public static long[] Cabinets() {
        var l = new List<long>();
        foreach (var cls in new[] { "CabinetWClass", "ExploreWClass" }) {
            IntPtr c = IntPtr.Zero;
            while ((c = FindWindowEx(IntPtr.Zero, c, cls, null)) != IntPtr.Zero) l.Add(c.ToInt64());
        }
        return l.ToArray();
    }

    // Times the first folder window that becomes visible and is not in the list of those visible before:
    // from the first sample with the window visible to the first with its pane visible. It samples about
    // every millisecond on a thread of its own, started before the window is opened or shown.
    public class Sampler {
        public long Cabinet;
        public double ShownToPaneMs = -1;
        HashSet<long> _before; string _title; int _timeoutMs;
        Thread _thread;
        readonly ManualResetEvent _ready = new ManualResetEvent(false);

        public static Sampler Start(long[] visibleBefore, string paneTitle, int timeoutMs) {
            var s = new Sampler { _before = new HashSet<long>(visibleBefore), _title = paneTitle, _timeoutMs = timeoutMs };
            s._thread = new Thread(s.Run); s._thread.IsBackground = true; s._thread.Start();
            s._ready.WaitOne(2000);
            return s;
        }
        public bool Finish() { return _thread.Join(_timeoutMs + 2000); }

        void Run() {
            IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x1F0003);   // high resolution
            var sw = Stopwatch.StartNew();
            double shownAt = 0;
            _ready.Set();
            while (sw.Elapsed.TotalMilliseconds < _timeoutMs) {
                double now = sw.Elapsed.TotalMilliseconds;
                if (Cabinet == 0) {
                    foreach (var c in Cabinets())
                        if (!_before.Contains(c) && IsWindowVisible(new IntPtr(c))) { Cabinet = c; shownAt = now; break; }
                }
                if (Cabinet != 0) {
                    IntPtr pane = ChildByTitle(new IntPtr(Cabinet), _title);
                    if (pane != IntPtr.Zero && IsWindowVisible(pane)) { ShownToPaneMs = now - shownAt; break; }
                }
                if (timer == IntPtr.Zero) Thread.Sleep(1);
                else {
                    long due = -10000;
                    SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                    WaitForSingleObject(timer, 100);
                }
            }
            if (timer != IntPtr.Zero) CloseHandle(timer);
        }
    }

    // ---- a hidden folder window through COM, on one STA thread with a deadline on every call ----
    static readonly Queue<Action> Work = new Queue<Action>();
    static readonly AutoResetEvent Signal = new AutoResetEvent(false);
    static Thread _sta;
    static object _window;

    static object Do(Func<object> f) {
        if (_sta == null) {
            _sta = new Thread(() => {
                while (true) {
                    Signal.WaitOne();
                    while (true) {
                        Action a = null;
                        lock (Work) { if (Work.Count > 0) a = Work.Dequeue(); }
                        if (a == null) break;
                        a();
                    }
                }
            });
            _sta.SetApartmentState(ApartmentState.STA); _sta.IsBackground = true; _sta.Start();
        }
        object result = null; Exception error = null;
        var done = new ManualResetEvent(false);
        lock (Work) Work.Enqueue(() => { try { result = f(); } catch (Exception e) { error = e.InnerException ?? e; } finally { done.Set(); } });
        Signal.Set();
        if (!done.WaitOne(15000)) throw new TimeoutException("a COM call did not return within 15 s");
        if (error != null) throw new Exception(error.Message);
        return result;
    }
    static object Call(BindingFlags kind, string name, params object[] args) {
        return Do(() => _window.GetType().InvokeMember(name, kind, null, _window, args));
    }
    // A new ShellBrowserWindow, which stays hidden until Show. Returns its handle.
    public static long CreateHidden() {
        Do(() => { _window = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C08AFD90-F2A1-11D1-8455-00A0C91F3880"))); return null; });
        return Convert.ToInt64(Call(BindingFlags.GetProperty, "HWND"));
    }
    public static void Navigate(string path) { Call(BindingFlags.InvokeMethod, "Navigate2", path); }
    public static bool Busy() { return Convert.ToBoolean(Call(BindingFlags.GetProperty, "Busy")); }
    public static void Show() { Call(BindingFlags.SetProperty, "Visible", true); }
    public static void Quit() { if (_window == null) return; Call(BindingFlags.InvokeMethod, "Quit"); _window = null; }
}
"@
}

$paneTitle = "${QpApp}Sidebar"
$logFile = Join-Path $env:APPDATA "$QpApp\Logs\debug.log"
$made = New-Object System.Collections.ArrayList   # the windows this job opened, to close at the end

function Read-Log { @(Get-Content $logFile -ErrorAction SilentlyContinue) }
function Wait-Until([scriptblock]$Test, [int]$Ms) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (& $Test) { return $true }
        Start-Sleep -Milliseconds 100
    } while ($sw.ElapsedMilliseconds -lt $Ms)
    return $false
}
function Get-VisibleCabinets { @([AttachShown]::Cabinets() | Where-Object { [AttachShown]::IsWindowVisible([IntPtr]$_) }) }
# The "pane shown" lines for one window among those written after the first $From lines of the log.
function Get-ShownLines([string]$Hex, [int]$From) {
    @(Read-Log | Select-Object -Skip $From | Where-Object { $_ -cmatch "\} pane shown cabinet=$Hex " })
}

# The checks for one new window: its pane appears, one line in the exact form with both times as numbers,
# and one "attach pass=" line. The second time the sampler saw is only printed.
function Test-NewWindow([string]$What, $Sampler, [int]$From) {
    if (-not $Sampler.Finish()) { Write-Host "NOTE  ${What}: the sampler did not finish" }
    $hex = '{0:X}' -f $Sampler.Cabinet
    $appeared = $Sampler.Cabinet -ne 0 -and $Sampler.ShownToPaneMs -ge 0
    Check "${What}: the window shows and its pane appears" $appeared "window $hex"
    if (-not $appeared) { return }
    [void](Wait-Until { @(Get-ShownLines $hex $From).Count -gt 0 } 8000)
    Start-Sleep -Seconds 2          # a second line, if one came, is there by now
    $lines = @(Get-ShownLines $hex $From)
    $said = "$($lines.Count) lines for window $hex"
    if ($lines.Count -eq 0) { $said = "debug.log has no 'pane shown' line for window $hex; this build may not write it" }
    else { $said += ': ' + (@($lines | ForEach-Object { $_ -replace '^.*?\} ', '' }) -join ' / ') }
    $exact = "\} pane shown cabinet=$hex shownToPane=\d+ms attachToPane=\d+ms$"
    Check "${What}: one pane shown line with both times" ($lines.Count -eq 1 -and $lines[0] -cmatch $exact) $said
    $passes = @(Read-Log | Where-Object { $_ -cmatch "\} attach pass=\d+ cabinet=$hex queued=\d+$" })
    Check "${What}: an attach pass line names the window" ($passes.Count -ge 1) "$($passes.Count) lines"
    Write-Host ("NOTE  {0}: seen from outside, the pane was visible {1:F0} ms after the window" -f $What, $Sampler.ShownToPaneMs)
}

# The session of every "ExplorerWatcher started" line in the log. A new one tells a restarted app's lines
# from the old ones, even when the log rolled over in between.
function Get-StartedSessions {
    @(Read-Log | ForEach-Object { if ($_ -cmatch '\{([^}]*)\} ExplorerWatcher started') { $Matches[1] } })
}
function Get-LogTime([string]$Line) {
    [datetime]::ParseExact($Line.Substring(0, 23), 'yyyy-MM-dd HH:mm:ss.fff', [Globalization.CultureInfo]::InvariantCulture)
}

# Restarts PowerPane with six folder windows open, and checks how their panes were built.
function Test-Restart {
    Stop-Pane
    Check 'restart: PowerPane stopped' (-not (Get-Process $QpApp -ErrorAction SilentlyContinue))
    # Windows from earlier steps close first, so that exactly six are open. They open while the app is
    # stopped, so that none has a pane before the restart.
    foreach ($w in @((New-Object -ComObject Shell.Application).Windows())) { try { $w.Quit() } catch { } }
    [void](Wait-Until { @(Get-VisibleCabinets).Count -eq 0 } 10000)
    foreach ($folder in 'Projects', 'Clients', 'Reference', 'Archive', 'Projects\Apollo', 'Projects\Borealis') {
        Start-Process explorer.exe "C:\Demo\$folder"
        Start-Sleep -Milliseconds 1500
    }
    [void](Wait-Until { @(Get-VisibleCabinets).Count -eq 6 } 15000)
    Start-Sleep -Seconds 2          # the tab windows are there by now
    $windows = @(Get-VisibleCabinets)
    foreach ($w in $windows) { [void]$made.Add($w) }
    Check 'restart: six folder windows are open' ($windows.Count -eq 6) "$($windows.Count) windows"

    # The window in front gets the first pane, whatever its place in the queue. PowerPane queues the windows
    # as FindWindowEx lists them, which is Z-order, so the front window is normally queued first anyway, and
    # a build that ignored the foreground would pass. So another window is put ahead of the front one in
    # that order, without taking the foreground.
    $front = [IntPtr]::Zero
    $arranged = $false
    if ($windows.Count -ge 2) {
        $front = [IntPtr]$windows[0]
        [void](Set-Foreground $front)   # first: the topmost window could take this one's title-bar click
        $asHex = { param($h) '{0:X}' -f ([IntPtr]$h).ToInt64() }
        # Two ways, both with no move, size or activation. On a GitHub-hosted runner the first one returned True
        # and left the front window first in the list. The second lowers the front window itself (HWND_BOTTOM).
        foreach ($way in 'another window topmost', 'the front window at the bottom') {
            if ($way -like 'another*') { $moved = [AttachShown]::SetWindowPos([IntPtr]$windows[1], [IntPtr](-1), 0, 0, 0, 0, 0x13) }
            else { $moved = [AttachShown]::SetWindowPos($front, [IntPtr]1, 0, 0, 0, 0, 0x13) }
            Start-Sleep -Milliseconds 500
            $order = @(Get-VisibleCabinets)
            $now = [QpIn]::GetForegroundWindow()
            $arranged = $now -eq $front -and $order.Count -eq 6 -and $order[0] -ne $front.ToInt64()
            Write-Host "NOTE  restart: ${way}: $moved; arranged: $arranged; in front $(& $asHex $now), wanted $(& $asHex $front)"
            Write-Host "NOTE  restart: listed $(@($order | ForEach-Object { & $asHex $_ }) -join ' ')"
            if ($arranged) { break }
        }
    }

    $old = @(Get-StartedSessions)
    Start-Process $script:Exe
    [void](Wait-Until { @(Get-StartedSessions | Where-Object { $old -notcontains $_ }).Count -gt 0 } 20000)
    $session = Get-StartedSessions | Where-Object { $old -notcontains $_ } | Select-Object -Last 1
    Check 'restart: ExplorerWatcher started again' ([bool]$session)
    if (-not $session) { return }
    $stillFront = [QpIn]::GetForegroundWindow() -eq $front

    $hexes = @($windows | ForEach-Object { '{0:X}' -f $_ })
    [void](Wait-Until {
        $all = @(Read-Log | Where-Object { $_.Contains("{$session}") })
        @($hexes | Where-Object { $hex = $_; -not @($all | Where-Object { $_ -cmatch "\} pane shown cabinet=$hex " }).Count }).Count -eq 0
    } 20000)
    Start-Sleep -Seconds 2          # a second attach pass line, if one came, is there by now
    $lines = @(Read-Log | Where-Object { $_.Contains("{$session}") })

    $passes = @($lines | ForEach-Object {
        if ($_ -cmatch '\} attach pass=(\d+) cabinet=([0-9A-F]+) queued=(\d+)$') {
            [pscustomobject]@{ Pass = [int]$Matches[1]; Hex = $Matches[2]; Queued = [int]$Matches[3] }
        }
    })
    $named = @($hexes | Where-Object { @($passes | ForEach-Object { $_.Hex }) -ccontains $_ })
    Check 'restart: an attach pass line for each of the six windows' ($named.Count -eq 6) "$($named.Count) of 6"
    $numbers = @($passes | ForEach-Object { $_.Pass } | Sort-Object -Unique)
    $said = "$($passes.Count) lines, $($numbers.Count) pass numbers: " +
        (@($passes | ForEach-Object { "pass=$($_.Pass) queued=$($_.Queued)" }) -join ', ')
    Check 'restart: no two attach pass= lines share a number' ($passes.Count -ge 6 -and $numbers.Count -eq $passes.Count) $said

    $panes = @($windows | Where-Object {
        $pane = [AttachShown]::ChildByTitle([IntPtr]$_, $paneTitle)
        $pane -ne [IntPtr]::Zero -and [AttachShown]::IsWindowVisible($pane)
    })
    Check 'restart: all six windows have a visible pane' ($panes.Count -eq 6) "$($panes.Count) of 6"

    $started = $lines | Where-Object { $_ -cmatch '\} ExplorerWatcher started' } | Select-Object -First 1
    $times = @(foreach ($hex in $hexes) {
        $shown = $lines | Where-Object { $_ -cmatch "\} pane shown cabinet=$hex " } | Select-Object -First 1
        if ($shown -and $started) { [int]((Get-LogTime $shown) - (Get-LogTime $started)).TotalMilliseconds }
    })
    $slowest = ($times | Measure-Object -Maximum).Maximum
    Check 'restart: every pane shows within 5 s of "ExplorerWatcher started"' ($times.Count -eq 6 -and $slowest -le 5000) "$($times.Count) of 6, the last after $slowest ms"
    Write-Host "NOTE  restart: panes shown $(@($times | Sort-Object) -join ', ') ms after ExplorerWatcher started"
    $firstHex = @($passes | ForEach-Object { $_.Hex }) | Select-Object -First 1
    $frontHex = '{0:X}' -f $front.ToInt64()
    if ($arranged -and $stillFront) {
        $said = "in front $frontHex, queued first $(& $asHex $order[0]), first pane $firstHex. " +
            'A front window that was not ready would lose its turn'
        Check 'restart: the first pane goes to the window in front' ($firstHex -ceq $frontHex) $said
    } else {
        Write-Host ("NOTE  restart: the front window's priority was not judged (arranged before the start: $arranged, " +
            "still in front after it: $stillFront); in front $frontHex, first pane $firstHex")
    }
}

try {
    $first = Get-ExplorerWindow
    $ready = Wait-Until { [AttachShown]::ChildByTitle($first, $paneTitle) -ne [IntPtr]::Zero } 15000
    Check 'the window that was already open has a pane' $ready

    # --- a window that explorer.exe opens ------------------------------------------------------
    $from = (Read-Log).Count
    $visible = [long[]]@(Get-VisibleCabinets)
    $sampler = [AttachShown+Sampler]::Start($visible, $paneTitle, 15000)
    Start-Process explorer.exe 'C:\Demo\Clients'
    Test-NewWindow 'opened by explorer.exe' $sampler $from
    if ($sampler.Cabinet -ne 0) { [void]$made.Add($sampler.Cabinet) }

    # --- a window made hidden, then shown ------------------------------------------------------
    $from = (Read-Log).Count
    $hidden = [IntPtr]::Zero
    try {
        $hidden = [IntPtr]([AttachShown]::CreateHidden())
        [void]$made.Add($hidden.ToInt64())
        [AttachShown]::Navigate('C:\Demo\Reference')
        [void](Wait-Until { [AttachShown]::Tab($hidden) -ne [IntPtr]::Zero -and -not [AttachShown]::Busy() } 10000)
    } catch { Write-Host "NOTE  making the hidden window failed: $($_.Exception.Message)" }
    $isHidden = $hidden -ne [IntPtr]::Zero -and [AttachShown]::IsWindow($hidden) -and -not [AttachShown]::IsWindowVisible($hidden)
    Check 'made hidden: the Sandbox holds a hidden folder window' $isHidden
    if ($isHidden) {
        # Whether the pane is already built here is only noted, because it is not part of this check.
        $builtHidden = Wait-Until { [AttachShown]::ChildByTitle($hidden, $paneTitle) -ne [IntPtr]::Zero } 5000
        Write-Host "NOTE  made hidden: the pane was built while the window was hidden: $builtHidden"
        Start-Sleep -Seconds 2
        $hex = '{0:X}' -f $hidden.ToInt64()
        Check 'made hidden: no pane shown line while the window is hidden' (@(Get-ShownLines $hex $from).Count -eq 0)
        $visible = [long[]]@(Get-VisibleCabinets)
        $sampler = [AttachShown+Sampler]::Start($visible, $paneTitle, 15000)
        [AttachShown]::Show()
        Test-NewWindow 'made hidden, then shown' $sampler $from
    }

    # --- a restart with six windows open -------------------------------------------------------
    try { [AttachShown]::Quit() } catch { Write-Host "NOTE  Quit failed: $($_.Exception.Message)" }
    Test-Restart
}
finally {
    try { [AttachShown]::Quit() } catch { Write-Host "NOTE  Quit failed: $($_.Exception.Message)" }
    foreach ($h in $made) {
        if ([AttachShown]::IsWindow([IntPtr]$h)) { [void][AttachShown]::PostMessage([IntPtr]$h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
    }
}
Write-Result
