# Helpers for jobs that run INSIDE Windows Sandbox or on a GitHub-hosted runner. Windows PowerShell
# 5.1 syntax only. Everything there is fake demo data, so a full-screen capture is safe to share.
# Dot-source this file from a job: . C:\PowerPaneKit\helpers.ps1
# guard.ps1 throws anywhere else, so a job started on a developer's desktop stops here.
. (Join-Path $PSScriptRoot 'guard.ps1')
. (Join-Path $PSScriptRoot 'wait-pane.ps1')

Add-Type -AssemblyName System.Drawing, System.Windows.Forms, WindowsBase, UIAutomationClient, UIAutomationTypes
if (-not ('QpIn' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class QpIn {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll", EntryPoint = "SetCursorPos")] static extern bool SetCursorPosNative(int x, int y);
    [DllImport("user32.dll", EntryPoint = "mouse_event")] static extern void MouseEventNative(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    // Someone's real mouse that crosses the Sandbox window moves the pointer in it too. On 2026-12-23
    // that sent a click meant for the pane's gear to Explorer, and it looked like a click the app had
    // lost. So every job moves and presses through these two, and they say so when the pointer is not
    // where the job left it. They only report. Moving the pointer back would change what is tested.
    // The note goes to the console, so that a function's output stays its own. The Sandbox's job loop
    // puts the console in the job's log. The hosted runner does not, and nobody's mouse is there.
    // A move while a button is held gets its own note, once for each press, because the drag has
    // already followed the stray pointer by the time the next step puts it back.
    static POINT _left; static bool _known, _told, _held, _heldTold;
    static bool Moved(out POINT now) {
        now = _left;
        return _known && GetCursorPos(out now) && (Math.Abs(now.X - _left.X) > 2 || Math.Abs(now.Y - _left.Y) > 2);
    }
    public static bool SetCursorPos(int x, int y) {
        POINT now;
        if ((_held ? !_heldTold : !_told) && Moved(out now)) {
            if (_held) _heldTold = true; else _told = true;
            Console.WriteLine(_held
                ? "NOTE  the pointer was moved from outside during a drag: left at {0},{1}, found at {2},{3}, so the drag may have gone somewhere else (reported once per drag)"
                : "NOTE  the pointer was moved from outside between two actions: left at {0},{1}, found at {2},{3} (reported once per job)",
                _left.X, _left.Y, now.X, now.Y);
        }
        bool ok = SetCursorPosNative(x, y);
        // Read back, because Windows keeps the pointer on the screen.
        _known = GetCursorPos(out _left);
        return ok;
    }
    public static void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra) {
        POINT now;
        if ((flags & 0x007E) != 0 && Moved(out now)) {
            Console.WriteLine("NOTE  the pointer was moved from outside just before a button went {0}: left at {1},{2}, found at {3},{4}, so this action may have hit something else",
                (flags & 0x002A) != 0 ? "down" : "up", _left.X, _left.Y, now.X, now.Y);
            _left = now;
        }
        if ((flags & 0x002A) != 0) { _held = true; _heldTold = false; }
        if ((flags & 0x0054) != 0) _held = false;
        MouseEventNative(flags, dx, dy, data, extra);
        // The job moved the pointer itself, and Windows applies that later.
        if ((flags & 0x0001) != 0) _known = false;
    }
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    // PowerShell turns $null into "" when it calls a native string parameter, and FindWindow then
    // matches only untitled windows. This overload takes the class name alone.
    public static IntPtr FindByClass(string cls) { return FindWindow(cls, null); }
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder sb, int n);
    public static string Cls(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
    public static string Txt(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    // FindWindow also returns hidden windows, and Windows keeps hidden #32770 windows around, so
    // dialog lookups must only consider visible top-level windows.
    public static IntPtr FindVisibleByClass(string cls) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => { if (IsWindowVisible(h) && Cls(h) == cls) { found = h; return false; } return true; }, IntPtr.Zero);
        return found;
    }
    public static IntPtr[] AllVisibleByClass(string cls) {
        var found = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((h, l) => { if (IsWindowVisible(h) && Cls(h) == cls) found.Add(h); return true; }, IntPtr.Zero);
        return found.ToArray();
    }
}
"@
}
[void][QpIn]::SetProcessDPIAware()

$QpOut = 'C:\PowerPaneIO\out'
# The staged app's name, from start.ps1: PowerPane, or QuickPane when a job stages an old build.
$QpApp = 'PowerPane'
if (Test-Path 'C:\PowerPaneKit\app-name.txt') { $QpApp = (Get-Content 'C:\PowerPaneKit\app-name.txt' -TotalCount 1).Trim() }

# Capture the whole sandbox screen, including open menus and popups, to out\<Name>.png.
function Save-Screen([string]$Name) {
    $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
    $g.Dispose()
    $file = Join-Path $QpOut "$Name.png"
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    "saved $file"
}

# Click at screen coordinates. Synthetic input stays inside the sandbox.
function Invoke-Click([int]$X, [int]$Y, [switch]$Right) {
    [void][QpIn]::SetCursorPos($X, $Y); Start-Sleep -Milliseconds 120
    if ($Right) { $down = 0x0008; $up = 0x0010 } else { $down = 0x0002; $up = 0x0004 }
    [QpIn]::mouse_event($down, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 60
    [QpIn]::mouse_event($up, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 400
}

# Find a UI Automation element by its visible name anywhere on the desktop. Returns the first match.
# ToolTips are skipped: a control's tooltip often carries the control's own name, such as the pane
# gear's "Settings", and it stays in the tree after the pointer leaves. Returned first, it sent the
# click to whatever lay under the tooltip's position, so nothing opened (#325).
function Find-Element([string]$Name, [int]$TimeoutSec = 5) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $AE = [System.Windows.Automation.AutomationElement]
    $byName = New-Object System.Windows.Automation.PropertyCondition ($AE::NameProperty), $Name
    $tip = New-Object System.Windows.Automation.PropertyCondition ($AE::ControlTypeProperty), ([System.Windows.Automation.ControlType]::ToolTip)
    $notTip = [System.Windows.Automation.NotCondition]::new($tip)
    $cond = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@($byName, $notTip))
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($el) { return $el }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}

# True when a click at the centre of the element would reach it: the rectangle is not empty, and
# UI Automation's hit test at that point finds the element or one of its descendants. A pane row
# scrolled below the pane's view keeps a full rectangle in WPF, so the rectangle alone cannot say.
function Test-Clickable($El) {
    $r = $El.Current.BoundingRectangle
    if ($r.IsEmpty -or $r.Width -le 0 -or $r.Height -le 0) { return $false }
    try { $hit = [System.Windows.Automation.AutomationElement]::FromPoint((New-Object System.Windows.Point ($r.X + $r.Width / 2), ($r.Y + $r.Height / 2))) } catch { return $false }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    for ($i = 0; $hit -and $i -lt 12; $i++) {
        if ([System.Windows.Automation.Automation]::Compare($hit, $El)) { return $true }
        $hit = $walker.GetParent($hit)
    }
    return $false
}

# Scroll an element into view through the scroll pattern of its nearest ancestor that scrolls
# vertically. On a short screen, such as the runner's 1024x768, the pane's lower sections start below
# the pane's view, and a click at such a row's centre lands on whatever covers that point (run
# 46366557189). The climb passes ancestors that scroll only sideways, such as a group's tab strip.
# A clickable element returns $true at once, so on a tall screen nothing changes. Otherwise it
# returns $true once the element is clickable, or a short reason why it could not make it so. When
# scrolling does not help, the scroller goes back to where it was, so a hit test that was wrong
# leaves later steps the pane they expect.
function Show-Element($El) {
    if (Test-Clickable $El) { return $true }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $scroller = $walker.GetParent($El)
    $scroll = $null
    while ($scroller) {
        if ([bool]$scroller.GetCurrentPropertyValue([System.Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty)) {
            $p = $scroller.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
            if ($p.Current.VerticallyScrollable) { $scroll = $p; break }
        }
        $scroller = $walker.GetParent($scroller)
    }
    if (-not $scroll) { return 'the centre is covered and no ancestor scrolls vertically' }
    $startPercent = $scroll.Current.VerticalScrollPercent
    $er = $El.Current.BoundingRectangle; $sr = $scroller.Current.BoundingRectangle
    $amounts = @([System.Windows.Automation.ScrollAmount]::SmallIncrement, [System.Windows.Automation.ScrollAmount]::SmallDecrement)
    if (-not $er.IsEmpty -and $er.Y -lt $sr.Y) { [array]::Reverse($amounts) }
    foreach ($amount in $amounts) {
        for ($i = 0; $i -lt 40; $i++) {
            try { $scroll.ScrollVertical($amount) } catch { break }
            Start-Sleep -Milliseconds 100
            if (Test-Clickable $El) { Start-Sleep -Milliseconds 200; return $true }
        }
    }
    try { $scroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, $startPercent) } catch { }
    Start-Sleep -Milliseconds 200
    return "still covered after scrolling '$($scroller.Current.Name)' both ways; scrolled back"
}

# Click the centre of the first element with this name, scrolling it into view first if it is out
# of view. Returns $true if found.
function Invoke-ClickName([string]$Name, [switch]$Right) {
    $el = Find-Element $Name
    # Notes go to the host, never the pipeline: callers pass this function's result to a [bool]
    # parameter, and a second output value would make it an array (run 46342889092's script error).
    if (-not $el) { Write-Host "NOTE  not found: $Name"; return $false }
    $shown = Show-Element $el
    if ($shown -ne $true) { Write-Host "NOTE  clicking '$Name' at its centre anyway: $shown" }
    $r = $el.Current.BoundingRectangle
    Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)) -Right:$Right
    return $true
}

# The first Explorer window, or IntPtr.Zero.
function Get-ExplorerWindow { [QpIn]::FindVisibleByClass('CabinetWClass') }

# Maximize the first Explorer window so captures read well.
function Set-ExplorerMaximized {
    $h = Get-ExplorerWindow
    if ($h -ne [IntPtr]::Zero) { [void][QpIn]::ShowWindow($h, 3); Start-Sleep -Seconds 2 }
}

# Capture just the first Explorer window's rectangle (menus over it included) to out\<Name>.png.
function Save-ExplorerWindow([string]$Name) {
    $h = Get-ExplorerWindow
    if ($h -eq [IntPtr]::Zero) { 'no Explorer window'; return }
    $r = New-Object QpIn+RECT; [void][QpIn]::GetWindowRect($h, [ref]$r)
    $vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $x = [Math]::Max($r.L, $vs.Left); $y = [Math]::Max($r.T, $vs.Top)
    $w = [Math]::Min($r.R, $vs.Right) - $x; $hgt = [Math]::Min($r.B, $vs.Bottom) - $y
    $bmp = New-Object System.Drawing.Bitmap $w, $hgt
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($x, $y, 0, 0, $bmp.Size)
    $g.Dispose()
    $file = Join-Path $QpOut "$Name.png"
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    "saved $file"
}

# Click a control by its tooltip text. WPF exposes a ToolTip as UI Automation HelpText, which is the
# only text an icon-only button such as PowerPane's settings gear carries.
function Invoke-ClickHelpText([string]$Text) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::HelpTextProperty), $Text
    $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $el) { "not found (tooltip): $Text"; return $false }
    $r = $el.Current.BoundingRectangle
    Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2))
    return $true
}

# Click the element named $Name that sits closest below the element named $Below. Use this when a
# label such as "Off" appears in several places on one screen.
function Invoke-ClickNameBelow([string]$Name, [string]$Below) {
    $anchor = Find-Element $Below
    if (-not $anchor) { "not found: $Below"; return $false }
    $ay = $anchor.Current.BoundingRectangle.Y
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    $best = $null; $bestDy = [double]::MaxValue
    foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
        $dy = $el.Current.BoundingRectangle.Y - $ay
        if ($dy -gt 0 -and $dy -lt $bestDy) { $best = $el; $bestDy = $dy }
    }
    if (-not $best) { "not found: $Name below $Below"; return $false }
    $r = $best.Current.BoundingRectangle
    Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2))
    return $true
}

# Bring a window to the front and return whether it got there. SetForegroundWindow is only a request,
# and Windows can refuse it when a background process such as a job asks. On Sandbox build 26100.10022
# the hidden Search window holds the foreground after start and Windows refuses, so Escape never
# reached the file dialogs: they piled up, and dialog-matrix clicked one and read another. A real
# click on the title bar takes the foreground where the request, and a tap of Alt, did not.
function Set-Foreground([IntPtr]$h) {
    [void][QpIn]::SetForegroundWindow($h); Start-Sleep -Milliseconds 300
    if ([QpIn]::GetForegroundWindow() -eq $h) { return $true }
    $r = New-Object QpIn+RECT; [void][QpIn]::GetWindowRect($h, [ref]$r)
    Write-Host "NOTE  Windows refused the foreground for '$([QpIn]::Txt($h))'; clicking its title bar"
    Invoke-Click ([int](($r.L + $r.R) / 2)) ($r.T + 12)
    return ([QpIn]::GetForegroundWindow() -eq $h)
}

# Close every open standard dialog with Escape. One that stays open is a failure, because Escape must
# work in a dialog that holds a pane, and it is then closed with WM_CLOSE so that later steps start
# clean. The FAIL line goes to the host, so a caller's output stays its own.
function Close-StandardDialogs {
    for ($i = 0; $i -lt 4 -and [QpIn]::FindVisibleByClass('#32770') -ne [IntPtr]::Zero; $i++) { [void](Send-DialogKeys '{ESC}') }
    foreach ($h in [QpIn]::AllVisibleByClass('#32770')) {
        Write-Host "FAIL  dialog '$([QpIn]::Txt($h))' stayed open after Escape; closing it with WM_CLOSE"
        [void][QpIn]::PostMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        Start-Sleep -Milliseconds 800
    }
}

# Wait for a visible standard dialog that is not in $Before, and return it, or IntPtr.Zero. Waiting
# for any visible dialog would return one that a failed close left behind.
function Wait-NewDialog([IntPtr[]]$Before, [int]$TimeoutSec = 15) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($h in [QpIn]::AllVisibleByClass('#32770')) { if ($Before -notcontains $h) { return $h } }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return [IntPtr]::Zero
}

# Open a standard Save dialog from a separate process, the way another app would, and wait for it.
function Open-SaveDialog {
    $before = [QpIn]::AllVisibleByClass('#32770')
    $cmd = 'Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.SaveFileDialog; $d.InitialDirectory = ''C:\Demo''; $d.FileName = ''report.txt''; [void]$d.ShowDialog()'
    Start-Process powershell.exe -ArgumentList '-NoProfile', '-WindowStyle', 'Hidden', '-Command', $cmd | Out-Null
    [void](Wait-NewDialog $before 10)
    Start-Sleep -Seconds 3   # PowerPane's dialog sweep runs about once a second
}

# Which PowerPane pane the open standard dialog has: 'inside' (a PowerPaneSidebar child), 'beside'
# (PowerPane's follower window, a visible top-level window titled exactly "PowerPane"), or 'none'.
function Get-DialogPaneKind {
    if (Test-DialogHasInsidePane) { return 'inside' }
    $qp = @(Get-Process $QpApp -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    $found = $false
    $cb = [QpIn+EnumProc]{
        param($h, $l)
        if ([QpIn]::IsWindowVisible($h) -and [QpIn]::Txt($h) -eq $QpApp) { $script:found = $true; return $false }
        return $true
    }
    $script:found = $false
    [void][QpIn]::EnumWindows($cb, [IntPtr]::Zero)
    if ($script:found) { return 'beside' }
    return 'none'
}

# PowerPane's own log lines that mention dialogs, newest last, to explain inside-versus-beside choices.
function Get-PowerPaneDialogLog([int]$Last = 8) {
    $dir = Join-Path $env:APPDATA "$QpApp\Logs"
    $f = Get-ChildItem $dir -Filter *.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    if ($f) { Get-Content $f.FullName | Where-Object { $_ -match 'dialog' } | Select-Object -Last $Last }
}

# Does the open standard dialog have a PowerPane pane inside it (inside mode)?
function Test-DialogHasInsidePane {
    $d = [QpIn]::FindVisibleByClass('#32770')
    if ($d -eq [IntPtr]::Zero) { return $false }
    $c = [QpIn]::GetWindow($d, 5)
    while ($c -ne [IntPtr]::Zero) {
        if ([QpIn]::Txt($c) -eq "${QpApp}Sidebar") { return $true }
        $c = [QpIn]::GetWindow($c, 2)
    }
    return $false
}

# Bring the first Explorer window to the front and send keys to it, e.g. '^t' for a new tab.
function Send-ExplorerKeys([string]$Keys) {
    $h = Get-ExplorerWindow
    if ($h -eq [IntPtr]::Zero) { 'no Explorer window'; return }
    if (-not (Set-Foreground $h)) { Write-Host "NOTE  Explorer is not in front, so '$Keys' was not sent"; return }
    [System.Windows.Forms.SendKeys]::SendWait($Keys); Start-Sleep -Milliseconds 800
}

# Close an open PowerPane menu with a click on the empty title-bar strip. Since #321 an inside pane's
# menu takes the keyboard and closes on Escape, but a click also closes a menu that never got it, and
# it sends no key that a host window could take as Cancel.
function Close-Menu {
    $h = Get-ExplorerWindow
    if ($h -eq [IntPtr]::Zero) { return }
    $r = New-Object QpIn+RECT; [void][QpIn]::GetWindowRect($h, [ref]$r)
    Invoke-Click ($r.R - 400) ($r.T + 12)
}

# Bring the first standard dialog (#32770: file pickers, message boxes) to the front and send keys.
function Send-DialogKeys([string]$Keys) {
    $h = [QpIn]::FindVisibleByClass('#32770')
    if ($h -eq [IntPtr]::Zero) { 'no dialog'; return }
    if (-not (Set-Foreground $h)) { Write-Host "NOTE  the dialog is not in front, so '$Keys' was not sent"; return }
    [System.Windows.Forms.SendKeys]::SendWait($Keys); Start-Sleep -Milliseconds 800
}

# Title of the first standard dialog, or '' when none is open.
function Get-DialogTitle {
    $h = [QpIn]::FindVisibleByClass('#32770')
    if ($h -eq [IntPtr]::Zero) { return '' }
    [QpIn]::Txt($h)
}

# Number of items in the Recycle Bin.
function Get-RecycleCount { (New-Object -ComObject Shell.Application).NameSpace(10).Items().Count }

# Report each Explorer window's tabs against the PowerPane pane, in z-order (top tab first).
# A tab whose left edge is left of the pane's right edge is drawn over the pane.
function Get-TabLayout {
    foreach ($cab in @(Get-ExplorerWindow)) {
        if ($cab -eq [IntPtr]::Zero) { 'no Explorer window'; return }
        $cr = New-Object QpIn+RECT; [void][QpIn]::GetWindowRect($cab, [ref]$cr)
        $tabs = @(); $paneRight = $null
        $c = [QpIn]::GetWindow($cab, 5)
        while ($c -ne [IntPtr]::Zero) {
            $r = New-Object QpIn+RECT; [void][QpIn]::GetWindowRect($c, [ref]$r)
            if ([QpIn]::Cls($c) -eq 'ShellTabWindowClass') { $tabs += ('{0}/{1}' -f ($r.L - $cr.L), ($r.R - $r.L)) }
            if ([QpIn]::Txt($c) -eq "${QpApp}Sidebar") { $paneRight = $r.R - $cr.L }
            $c = [QpIn]::GetWindow($c, 2)
        }
        $top = if ($tabs.Count) { [int]($tabs[0].Split('/')[0]) } else { -1 }
        $all = ($paneRight -ne $null) -and $tabs.Count -gt 0
        foreach ($t in $tabs) { if ([int]($t.Split('/')[0]) -lt $paneRight) { $all = $false } }
        'pane right edge={0}  tabs (z-order, left/width)={1}  topTabClearsPane={2}  allTabsClearPane={3}' -f $paneRight, ($tabs -join ', '), ($paneRight -ne $null -and $top -ge $paneRight), $all
    }
}
