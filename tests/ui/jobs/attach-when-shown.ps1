# Suite job: the "pane shown" line (#378). Each new Explorer window writes one line that says how long the
# window was on screen before its pane appeared, and how long ago PowerPane began building that pane. Two
# new windows are checked: one that explorer.exe opens, and one made hidden and shown later, as a window
# that Windows preloads is. The job also times each window from outside and prints that as a NOTE, as a
# check on the app's own number. No time is judged. A build from before v4.9.0 writes no such line
# and fails the line checks. The restart with six windows open is not here yet: it needs the change to one
# pane per timer tick.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name attachshown -File tests\ui\jobs\attach-when-shown.ps1 -TimeoutSec 300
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
        # Explorer can refuse the first request with E_FAIL, as it did once on a GitHub-hosted runner.
        for ($try = 1; $hidden -eq [IntPtr]::Zero; $try++) {
            try { $hidden = [IntPtr]([AttachShown]::CreateHidden()) }
            catch {
                if ($try -ge 5) { throw }
                Write-Host "NOTE  making the hidden window failed, try ${try}: $($_.Exception.Message)"
                Start-Sleep -Seconds 1
            }
        }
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
}
finally {
    try { [AttachShown]::Quit() } catch { Write-Host "NOTE  Quit failed: $($_.Exception.Message)" }
    foreach ($h in $made) {
        if ([AttachShown]::IsWindow([IntPtr]$h)) { [void][AttachShown]::PostMessage([IntPtr]$h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
    }
}
Write-Result
