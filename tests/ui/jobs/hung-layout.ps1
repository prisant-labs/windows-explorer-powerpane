# Suite job for #399: while an Explorer window is hung and its content is out of place beside the pane,
# PowerPane must keep answering, and must put the window right once it recovers. The job suspends the thread
# of window A, puts A's tab where Explorer puts it on every resize, at the left edge and under the pane, and
# reads PowerPane's own freeze watch. A build before 4.10.2 waits for A in SetWindowPos until A is resumed.
# A message sent to PowerPane cannot show this, because a thread that waits in SetWindowPos still answers it.
# The watch measures only while there is input, so the job keeps nudging the mouse.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name hunglayout -File tests\ui\jobs\hung-layout.ps1 -TimeoutSec 180
# While A is suspended, the job uses only window rectangles, files, and messages with a time limit. A second
# process resumes A after 20 s, for the case that this one cannot.
. C:\PowerPaneKit\suite-lib.ps1

if (-not ('HungLayout' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
public static class HungLayout {
    [StructLayout(LayoutKind.Sequential)] public struct RC { public int L, T, R, B; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] static extern int SuspendThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern int ResumeThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    static IntPtr _thread;
    public static uint ThreadOf(IntPtr h) { uint p; return GetWindowThreadProcessId(h, out p); }
    public static IntPtr PaneOf(IntPtr cabinet, string title) { return FindWindowEx(cabinet, IntPtr.Zero, null, title); }
    public static IntPtr TabOf(IntPtr cabinet) { return FindWindowEx(cabinet, IntPtr.Zero, "ShellTabWindowClass", null); }
    public static string Rect(IntPtr h) { RC r; return GetWindowRect(h, out r) ? r.L + "," + r.T + " " + (r.R - r.L) + "x" + (r.B - r.T) : "gone"; }
    public static bool Suspend(IntPtr h) { _thread = OpenThread(2, false, ThreadOf(h)); return _thread != IntPtr.Zero && SuspendThread(_thread) >= 0; }
    // Does nothing the second time, so it can be called wherever the job may end.
    public static void Resume() { if (_thread == IntPtr.Zero) return; ResumeThread(_thread); CloseHandle(_thread); _thread = IntPtr.Zero; }
    // Moves the tab without asking its thread first (SWP_NOSENDCHANGING). It keeps the size, because a new
    // size would ask that thread before anything moved. The call then waits for that
    // thread, so it runs on a thread of its own, which ends when the window is resumed.
    public static void Displace(IntPtr cabinet, IntPtr tab) {
        RC c, t; GetClientRect(cabinet, out c); GetWindowRect(tab, out t);
        var p = new PT { X = t.L, Y = t.T }; ScreenToClient(cabinet, ref p);
        new Thread(() => SetWindowPos(tab, IntPtr.Zero, 0, p.Y, 0, 0, 0x0415)) { IsBackground = true }.Start();
    }
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref PT p);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);
    // Real input that goes nowhere: one step out and one back, for this long.
    public static void Nudge(int ms) {
        var total = Stopwatch.StartNew(); int step = 1;
        while (total.ElapsedMilliseconds < ms) { mouse_event(1, step, 0, 0, UIntPtr.Zero); step = -step; Thread.Sleep(100); }
    }
    public static bool Answers(IntPtr h, int ms) { IntPtr r; return SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 0, (uint)ms, out r) != IntPtr.Zero; }
}
"@
}
$log = Join-Path $env:APPDATA "$QpApp\Logs\debug.log"
function Note([string]$Text) { Write-Host "NOTE  $Text" }
function Get-Folders { @([QpIn]::AllVisibleByClass('CabinetWClass')) }
function Get-Pane([IntPtr]$Window) { [HungLayout]::PaneOf($Window, "${QpApp}Sidebar") }
function Wait-Until([scriptblock]$Test, [int]$Ms) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do { if (& $Test) { return $true }; Start-Sleep -Milliseconds 100 } while ($clock.ElapsedMilliseconds -lt $Ms)
    return $false
}
function Open-Folder([string]$Path) {
    $before = Get-Folders
    Start-Process explorer.exe "`"$Path`""
    [void](Wait-Until { @(Get-Folders | Where-Object { $before -notcontains $_ }).Count -gt 0 } 15000)
    $new = @(Get-Folders | Where-Object { $before -notcontains $_ })
    if ($new.Count) { $new[0] } else { [IntPtr]::Zero }
}
function Start-Watchdog([uint32]$Thread) {
    $code = "Start-Sleep -Seconds 20; Add-Type -Name R -Namespace W -MemberDefinition '[DllImport(""kernel32.dll"")] public static extern IntPtr OpenThread(uint a, bool i, uint t); [DllImport(""kernel32.dll"")] public static extern int ResumeThread(IntPtr h);'; [void][W.R]::ResumeThread([W.R]::OpenThread(2, `$false, $Thread))"
    Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code)))
}

$watchdog = $null
try {
    $a = Get-ExplorerWindow
    if ($a -eq [IntPtr]::Zero) { $a = Open-Folder 'C:\Demo\Projects' }
    $b = Open-Folder 'C:\Demo\Clients'
    $ready = $a -ne [IntPtr]::Zero -and $b -ne [IntPtr]::Zero
    if ($ready) { $ready = Wait-Until { (Get-Pane $a) -ne [IntPtr]::Zero -and (Get-Pane $b) -ne [IntPtr]::Zero } 40000 }
    Check 'setup: two folder windows are open, each with a pane' $ready
    if ($ready) {
        [void][QpIn]::ShowWindow($a, 9); Start-Sleep -Seconds 3
        $tab = [HungLayout]::TabOf($a); $paneA = Get-Pane $a; $paneB = Get-Pane $b
        $tabHome = [HungLayout]::Rect($tab); $paneHome = [HungLayout]::Rect($paneA)
        Note "A's tab is at $tabHome and its pane at $paneHome"
        [HungLayout]::Nudge(2000)
        $from = @(Get-Content $log).Count
        $silent = $false; $tabDuring = ''; $paneDuring = ''; $stillSilent = $false
        try {
            $watchdog = Start-Watchdog ([HungLayout]::ThreadOf($a))
            if ([HungLayout]::Suspend($a)) {
                $silent = -not [HungLayout]::Answers($a, 300)
                [HungLayout]::Displace($a, $tab)
                Start-Sleep -Milliseconds 100
                $tabDuring = [HungLayout]::Rect($tab)
                [HungLayout]::Nudge(8000)
                $paneDuring = [HungLayout]::Rect($paneA)
                $stillSilent = -not [HungLayout]::Answers($a, 300)
            }
        }
        finally { [HungLayout]::Resume(); if ($watchdog) { Stop-Process -Id $watchdog.Id -Force -ErrorAction SilentlyContinue } }
        Check 'setup: A was hung with its tab out of place, and stayed hung' ($silent -and $stillSilent -and $tabDuring -ne $tabHome) "silent $silent, still silent at the end $stillSilent, tab at $tabDuring"
        Check "A's pane stays where it was while its tab cannot be moved" ($paneDuring -eq $paneHome) "$paneDuring"
        $back = Wait-Until { [HungLayout]::Rect($tab) -eq $tabHome -and [HungLayout]::Rect($paneA) -eq $paneHome } 5000
        Check 'after A recovers, its tab and pane are in the right place within 5 s' $back "tab $([HungLayout]::Rect($tab)), pane $([HungLayout]::Rect($paneA))"
        [HungLayout]::Nudge(2000)
        $new = @(Get-Content $log | Select-Object -Skip $from)
        $new | Where-Object { $_ -match '\[ui\]|layout' } | ForEach-Object { Note "log: $($_ -replace '^\S+ \S+ \[\w+\s*\] \{[^}]*\} ', '')" }
        Check 'PowerPane logged no freeze of 500 ms or more' (-not ($new -match 'the UI thread (did not answer|has not answered)'))
        # The exit line counts what the watch measured. Without it, a watch that was off would pass here.
        Start-Process "C:\$QpApp\$QpApp.exe" -ArgumentList '--exit' -Wait
        [void](Wait-Until { [bool](@(Get-Content $log | Select-Object -Skip $from) -match '\[ui\] at exit') } 15000)
        $exit = @(Get-Content $log | Select-Object -Skip $from) -match '\[ui\] at exit' | Select-Object -Last 1
        $pings = if ($exit -match 'pings (\d+)') { [int]$Matches[1] } else { 0 }
        Check 'setup: the freeze watch was measuring' ($pings -ge 20) "$pings pings"
    }
}
catch { Check 'the job ran to its end' $false "line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)" }
finally { [HungLayout]::Resume() }
Write-Result
