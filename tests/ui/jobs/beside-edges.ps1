# Suite job: the beside pane's edges (#235). A copy of the earlier untracked job verify-beside-edges-235.ps1 with one change,
# made 2026-11-29. PowerPane runs as two processes, the app and its watchdog, and the original took
# whichever was listed first. When that was the watchdog, which owns no pane, it found no pane and
# read every dialog sample as hidden. This copy asks each PowerPane process in turn.
# Since 2026-12-23 it also waits up to 40 s for each pane (Wait-PaneFor), because a slow start read as hidden.
# Sandbox check for #235 part 1: with a beside pane, a right-edge drag keeps the pane visible and flush; left, top, bottom, corner and title-bar drags hide it and never show it misplaced. Explorer window and a beside Save dialog.
. C:\PowerPaneKit\helpers.ps1
$ErrorActionPreference = 'Continue'
function Check([string]$What, [bool]$Ok) { '{0}  {1}' -f ($(if ($Ok) { 'PASS' } else { 'FAIL' })), $What }
$appData = Join-Path $env:APPDATA 'PowerPane'
$settingsPath = Join-Path $appData 'settings.json'

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class QpDrag {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    public static RECT Visible(IntPtr h) { RECT r; if (DwmGetWindowAttribute(h, 9, out r, 16) != 0) GetWindowRect(h, out r); return r; }
    public static RECT Rect(IntPtr h) { RECT r; GetWindowRect(h, out r); return r; }
    // The pane: a top-level window owned by the Explorer window and belonging to PowerPane.
    public static IntPtr PaneFor(IntPtr owner, uint qpPid) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p);
            if (p == qpPid && GetWindow(h, 4) == owner) { found = h; return false; } return true; }, IntPtr.Zero);
        return found;
    }
}
"@

# The pane belongs to the app process, not the watchdog, so try every PowerPane process.
function Find-PaneFor([IntPtr]$Owner) {
    foreach ($p in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $h = [QpDrag]::PaneFor($Owner, [uint32]$p.Id)
        if ($h -ne [IntPtr]::Zero) { $script:qp = $p.Id; return $h }
    }
    return [IntPtr]::Zero
}
# Waits until the owner's pane exists and is on screen, for at most 40 s, and returns it, or zero. The
# job used to look once, about 7 s after starting the app. On a busy PC the app needs longer, and every
# sample then read hidden (2026-12-23: found in 7 runs with a start of 5.4 s or less, missed at 6.2 s
# and 8.5 s). If the pane never comes, the checks fail as they did before.
function Wait-PaneFor([IntPtr]$Owner) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $h = Find-PaneFor $Owner
        $shown = $h -ne [IntPtr]::Zero -and [QpDrag]::IsWindowVisible($h)
        if ($shown) { break }
        Start-Sleep -Milliseconds 250
    } while ($clock.Elapsed.TotalSeconds -lt 40)
    $end = if ($shown) { 'found' } elseif ($h -ne [IntPtr]::Zero) { 'it exists but never showed' } else { 'it never came' }
    # The runners repeat a NOTE line beside the verdict, so a slow start that passes is still seen.
    $mark = if (-not $shown -or $clock.Elapsed.TotalSeconds -gt 2) { 'NOTE  ' } else { '' }
    Write-Host ("{0}waited {1:N1} s more for the pane: {2}" -f $mark, $clock.Elapsed.TotalSeconds, $end)
    # Let a pane that has just appeared settle beside its window before the first sample.
    if ($clock.Elapsed.TotalSeconds -gt 0.5) { Start-Sleep -Milliseconds 1500 }
    return $h
}
function Stop-PowerPane {
    if (Get-Process PowerPane -ErrorAction SilentlyContinue) {
        Start-Process 'C:\PowerPane\PowerPane.exe' -ArgumentList '--exit' -Wait
        Start-Sleep -Seconds 3
        Get-Process PowerPane -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 1
    }
}

function Set-Mode([string]$Mode) {
    $json = Get-Content $settingsPath -Raw
    $json = $json -replace '"mode"\s*:\s*"[a-z]*"\s*,?', ''
    $json = $json -replace '^\s*\{', ('{"mode":"' + $Mode + '",')
    $json = $json -replace ',\s*\}', '}'
    [IO.File]::WriteAllText($settingsPath, $json, (New-Object Text.UTF8Encoding $false))
}

# One sample: hidden, flush (right edge within 2 px of the window's visible left, same top), or misplaced.
function State([IntPtr]$Cab, [IntPtr]$Pane) {
    if (-not [QpDrag]::IsWindowVisible($Pane)) { return 'hidden' }
    $c = [QpDrag]::Visible($Cab); $p = [QpDrag]::Rect($Pane)
    if ([Math]::Abs($p.Right - $c.Left) -le 2 -and [Math]::Abs($p.Top - $c.Top) -le 2) { return 'flush' }
    return ('misplaced(dx={0},dy={1})' -f ($p.Right - $c.Left), ($p.Top - $c.Top))
}


# ---- #235 part 1: which drags hide a beside pane.
# Drag one edge (or the title bar) of $Win from ($x,$y) by ($dx,$dy) in 30 steps; returns the samples.
function Drag-Edge([IntPtr]$Win, [IntPtr]$Pane, [int]$x, [int]$y, [int]$dx, [int]$dy) {
    [QpDrag]::SetForegroundWindow($Win) | Out-Null; Start-Sleep -Milliseconds 300
    # Through QpIn, which says when something else moved the pointer.
    [QpIn]::SetCursorPos($x, $y) | Out-Null; Start-Sleep -Milliseconds 250
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100
    $s = @()
    $script:firstMis = ''
    foreach ($i in 1..30) {
        [QpIn]::SetCursorPos($x + [int]($dx * $i / 30), $y + [int]($dy * $i / 30)) | Out-Null
        Start-Sleep -Milliseconds 20
        $one = State $Win $Pane
        # Evidence for #336, never part of a verdict: which step the first misplaced sample was, and
        # whether the pane was hidden by the time the rectangles had been read. A hide that lands
        # between State's reads still counts as misplaced, so this read must not change $one.
        if (-not $script:firstMis -and $one -like 'misplaced*') {
            $script:firstMis = '; first misplaced at step {0}, vis2={1}' -f $i, $(if ([QpDrag]::IsWindowVisible($Pane)) { 'visible' } else { 'hidden' })
        }
        $s += $one
    }
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 900
    return ,$s
}

function Summ($s) {
    $f = @($s | Where-Object { $_ -eq 'flush' }).Count
    $h = @($s | Where-Object { $_ -eq 'hidden' }).Count
    $m = @($s | Where-Object { $_ -like 'misplaced*' })
    "flush=$f hidden=$h misplaced=$($m.Count)" + $(if ($m.Count) { ' first=' + $m[0] } else { '' })
}

function Test-Edges([string]$Label, [IntPtr]$Win, [IntPtr]$Pane, [scriptblock]$Reset) {
    "---- $Label  pane=$Pane at rest: $(State $Win $Pane)"
    $cases = @(
        @{ n = 'right edge';   keep = $true;  at = { param($c) @(($c.Right - 4), [int](($c.Top + $c.Bottom) / 2)) }; d = @(180, 0) },
        @{ n = 'right narrower'; keep = $true; at = { param($c) @(($c.Right - 4), [int](($c.Top + $c.Bottom) / 2)) }; d = @(-150, 0) },
        @{ n = 'bottom edge';  keep = $false; at = { param($c) @([int](($c.Left + $c.Right) / 2), ($c.Bottom - 4)) }; d = @(0, -120) },
        @{ n = 'left edge';    keep = $false; at = { param($c) @(([QpDrag]::Visible($Win).Left), [int](($c.Top + $c.Bottom) / 2)) }; d = @(120, 0) },
        @{ n = 'corner';       keep = $false; at = { param($c) @(($c.Right - 5), ($c.Bottom - 5)) }; d = @(-120, -80) },
        @{ n = 'title bar';    keep = $false; at = { param($c) @(($c.Left + [Math]::Min(400, $c.Right - $c.Left - 200)), ($c.Top + 20)) }; d = @(150, 60) }
    )
    foreach ($k in $cases) {
        & $Reset
        $c = [QpDrag]::Rect($Win)   # the real rect, so a press lands in the resize border
        $before = [QpDrag]::Visible($Win)
        $p = & $k.at $c
        $s = Drag-Edge $Win $Pane $p[0] $p[1] $k.d[0] $k.d[1]
        $after = State $Win $Pane
        $v = [QpDrag]::Visible($Win)
        # The #336 evidence goes last. The left-edge known pattern stops at "after="; ci.txt's title-bar
        # pattern reads on through "moved" to the step, so keep this line's shape in step with it.
        $changed = "L$($v.Left - $before.Left) T$($v.Top - $before.Top) R$($v.Right - $before.Right) B$($v.Bottom - $before.Bottom)" + $script:firstMis
        $mis = @($s | Where-Object { $_ -like 'misplaced*' }).Count
        if ($k.keep) {
            $ok = (@($s | Where-Object { $_ -ne 'flush' }).Count -eq 0) -and $after -eq 'flush'
            Check "$Label $($k.n): pane visible and flush throughout  [$(Summ $s); after=$after; moved $changed]" $ok
        } else {
            $ok = ($mis -eq 0) -and (@($s | Where-Object { $_ -eq 'hidden' }).Count -gt 0) -and $after -eq 'flush'
            Check "$Label $($k.n): pane hides, never misplaced, back after  [$(Summ $s); after=$after; moved $changed]" $ok
        }
    }
}

# The window rectangle each case starts from. The fixed rectangles below suit the Sandbox's large
# screen. On a smaller one, such as the runner's 1024x768, they run off the screen: the bottom-edge
# and corner presses then landed on the taskbar's Show desktop button and minimized the window
# (run 46342889092). There the window gets a rectangle that fits, with room for the pane on its
# left and for the right-edge drag, and with its title bar point clear of the caption buttons.
$wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
function Fit-Rect([int]$X, [int]$Y, [int]$W, [int]$H) {
    if (($X + $W + 200) -le $wa.Right -and ($Y + $H + 40) -le $wa.Bottom) { return @($X, $Y, $W, $H) }
    $fx = $wa.Left + [int]($wa.Width * 0.3); $fy = $wa.Top + 60
    return @($fx, $fy, ($wa.Right - $fx - 120), ($wa.Bottom - $fy - 140))
}
$cabRect = Fit-Rect 700 250 1300 800
$dlgRect = Fit-Rect 700 200 1000 700
"screen work area $($wa.Width)x$($wa.Height); explorer rect $($cabRect -join ','); dialog rect $($dlgRect -join ',')"

# The cases need Windows to resize the window while the mouse moves. With "Show window contents
# while dragging" off, as on the runner, Windows drags an outline and changes the window only at the
# release, so the pane never needs to hide and every sample reads flush (run 46366557189). Turn it
# on for this job, and put it back at the end.
Add-Type -Namespace QpSpi -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint ini);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, System.IntPtr value, uint ini);
'@
$dragFull = $false
$dragRead = [QpSpi.Native]::SystemParametersInfo(0x0026, 0, [ref]$dragFull, 0)   # SPI_GETDRAGFULLWINDOWS
"show window contents while dragging: $(if ($dragRead) { $dragFull } else { 'could not read; left alone' })"
# Change it only after a successful read, so a failed read never ends the job by turning it off.
$dragChanged = $dragRead -and -not $dragFull
if ($dragChanged) { [void][QpSpi.Native]::SystemParametersInfo(0x0025, 1, [IntPtr]::Zero, 2); 'turned it on for this job' }   # SPI_SETDRAGFULLWINDOWS, SPIF_SENDCHANGE

# Explorer window, beside mode.
Stop-PowerPane
Set-Mode 'beside'
Start-Process 'C:\PowerPane\PowerPane.exe'; Start-Sleep -Seconds 6
$qp = (Get-Process PowerPane | Select-Object -First 1).Id
$cab = Get-ExplorerWindow
$resetCab = { [QpDrag]::ShowWindow($cab, 9) | Out-Null; [QpDrag]::SetWindowPos($cab, [IntPtr]::Zero, $cabRect[0], $cabRect[1], $cabRect[2], $cabRect[3], 0x0004) | Out-Null; Start-Sleep -Milliseconds 1200 }
& $resetCab
$pane = Wait-PaneFor $cab
Test-Edges 'explorer' $cab $pane $resetCab

# Save dialog with a beside pane (dialogMode=beside).
Stop-PowerPane
$s = Get-Content $settingsPath -Raw | ConvertFrom-Json
if ($s.PSObject.Properties['dialogMode']) { $s.dialogMode = 'beside' } else { $s | Add-Member -NotePropertyName dialogMode -NotePropertyValue 'beside' }
[IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12))
Start-Process 'C:\PowerPane\PowerPane.exe'; Start-Sleep -Seconds 6
$qp = (Get-Process PowerPane | Select-Object -First 1).Id
Open-SaveDialog
$dlg = [QpIn]::FindVisibleByClass('#32770')
[void](Wait-PaneFor $dlg)
"dialog pane kind: $(Get-DialogPaneKind)"
$resetDlg = { [QpDrag]::SetWindowPos($dlg, [IntPtr]::Zero, $dlgRect[0], $dlgRect[1], $dlgRect[2], $dlgRect[3], 0x0004) | Out-Null; Start-Sleep -Milliseconds 1500 }
& $resetDlg
$dpane = Find-PaneFor $dlg
if ($dpane -eq [IntPtr]::Zero) {
    # The beside pane may be owned by another window; take PowerPane's visible top-level window titled PowerPane.
    $dpane = (Get-Process PowerPane | Select-Object -First 1).MainWindowHandle
    foreach ($h in @(Get-Process PowerPane | ForEach-Object { $_.MainWindowHandle })) { if ($h -ne [IntPtr]::Zero) { $dpane = $h } }
}
"dialog pane hwnd: $dpane owner-match=$(Find-PaneFor $dlg)"
# On a screen where Fit-Rect had to shrink the dialog, the rectangle can sit at or under the Save
# dialog's own minimum width: on the runner it was 597 px wide, the dialog would not get narrower,
# and the left-edge drag moved nothing, so the pane never hid (#320, run 46372777890). Measure the
# real minimum by dragging the right edge far inward, then size the dialog at least 150 px above it,
# with room on its left for the beside pane. The large Sandbox screen keeps the fixed rectangle.
if (($dlgRect[0] -ne 700) -or ($dlgRect[1] -ne 200) -or ($dlgRect[2] -ne 1000) -or ($dlgRect[3] -ne 700)) {
    $m = [QpDrag]::Rect($dlg)
    [void](Drag-Edge $dlg $dpane ($m.Right - 4) ([int](($m.Top + $m.Bottom) / 2)) -500 0)
    $m = [QpDrag]::Rect($dlg)
    $minW = $m.Right - $m.Left
    $maxRight = $wa.Right - 20
    $nx = [Math]::Max($dlgRect[0], $wa.Left + 260)
    $nw = [Math]::Min($minW + 200, $maxRight - $nx)
    if ($nw -lt ($minW + 150)) {
        $nx = [Math]::Max($wa.Left + 230, $maxRight - ($minW + 150))
        $nw = [Math]::Min($minW + 150, $maxRight - $nx)
        "NOTE: not enough room for the pane at 260 px, so the dialog starts at x=$nx"
    }
    $dlgRect = @($nx, $dlgRect[1], $nw, $dlgRect[3])
    "dialog minimum width measured $minW; dialog rect now $($dlgRect -join ',')"
    & $resetDlg
}
Test-Edges 'dialog' $dlg $dpane $resetDlg
Send-DialogKeys '{ESC}'
if ($dragChanged) { [void][QpSpi.Native]::SystemParametersInfo(0x0025, 0, [IntPtr]::Zero, 2) }
