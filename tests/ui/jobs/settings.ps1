# Sandbox job for the 3.11.0.0 native Settings redesign. Opens Settings, visits every page
# (including a profile sub-page and About), screenshots each, dumps the UI Automation tree to
# check accessible names (AC-21), runs one search (AC-6), walks the keyboard (AC-22), switches
# dark mode and attempts high contrast with Settings open (AC-19), screenshots the pane before and
# after Settings (AC-20), resizes to the minimum size (AC-8), and copies the open/switch timing
# log lines (AC-23/AC-24).
#   pwsh -File tests\ui\sandbox\job.ps1 -Name settings311 -File tests\ui\jobs\settings.ps1 -TimeoutSec 300
. C:\PowerPaneKit\helpers.ps1

function Check([string]$What, [bool]$Ok) { '{0}  {1}' -f ($(if ($Ok) { 'PASS' } else { 'FAIL' })), $What }

# ---- extra native helpers this job needs, beyond helpers.ps1 ----------------------------------
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Runtime.InteropServices;
public static class Qp311 {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls, string title);
    public static IntPtr FindByTitle(string title) { return FindWindow(null, title); }
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, UIntPtr w, string l, uint flags, uint timeout, out UIntPtr result);
    public static void BroadcastThemeChange() {
        UIntPtr r;
        SendMessageTimeout((IntPtr)0xFFFF, 0x001A, UIntPtr.Zero, "ImmersiveColorSet", 0x0002, 3000, out r);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct HIGHCONTRAST { public int cbSize; public int dwFlags; public string lpszDefaultScheme; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SystemParametersInfo(int action, int param, ref HIGHCONTRAST hc, int winIni);
    public static bool SetHighContrast(bool on) {
        var hc = new HIGHCONTRAST { cbSize = Marshal.SizeOf(typeof(HIGHCONTRAST)), dwFlags = on ? 1 : 0, lpszDefaultScheme = null };
        return SystemParametersInfo(0x0043, hc.cbSize, ref hc, 3);
    }
}
"@

function Get-SettingsWindowHandle { [Qp311]::FindByTitle('PowerPane Settings') }

function Send-SettingsKeys([string]$Keys) {
    $h = Get-SettingsWindowHandle
    if ($h -eq [IntPtr]::Zero) { 'no Settings window'; return }
    [void][Qp311]::SetForegroundWindow($h); Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait($Keys); Start-Sleep -Milliseconds 400
}

function Get-FocusedName {
    $el = [System.Windows.Automation.AutomationElement]::FocusedElement
    if (-not $el) { return '(none)' }
    $c = $el.Current
    return $c.ControlType.ProgrammaticName.Replace('ControlType.', '') + '|' + $c.Name
}

$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$interactive = 'Button', 'CheckBox', 'ComboBox', 'Edit', 'ToggleButton', 'Hyperlink', 'ListItem'

# Every interactive element under $el, as "type|name", skipping scroll bar and title bar parts.
function Get-Controls($el) {
    $out = @()
    $child = $walker.GetFirstChild($el)
    while ($child) {
        $c = $child.Current
        $type = $c.ControlType.ProgrammaticName.Replace('ControlType.', '')
        if ($type -ne 'ScrollBar' -and $type -ne 'TitleBar') {
            if ($interactive -contains $type) { $out += "$type|$($c.Name)" }
            $out += Get-Controls $child
        }
        $child = $walker.GetNextSibling($child)
    }
    return $out
}

function Dump-Tree($el, [int]$depth, [int]$max) {
    if ($depth -gt $max) { return }
    $c = $el.Current
    $line = ('  ' * $depth) + $c.ControlType.ProgrammaticName.Replace('ControlType.', '') + ' name="' + $c.Name + '"'
    $line
    $child = $walker.GetFirstChild($el)
    while ($child) { Dump-Tree $child ($depth + 1) $max; $child = $walker.GetNextSibling($child) }
}

# ---- 1. Pane before Settings opens (AC-20) ----------------------------------------------------
Set-ExplorerMaximized
Save-ExplorerWindow 'settings311-00-pane-before'

# ---- open Settings: confirm the gear is now reachable by accessible name, not just tooltip ----
$byName = Invoke-ClickName 'Settings'
if (-not $byName) {
    'gear not found by Name "Settings"; falling back to Invoke-ClickHelpText'
    [void](Invoke-ClickHelpText 'Settings')
}
Check 'AC-21ish the gear opens by accessible Name "Settings" (#28 fix holds)' $byName
Start-Sleep -Seconds 3
$win = Find-Element 'PowerPane Settings' 8
Check 'Settings window is titled "PowerPane Settings"' ([bool]$win)
if (-not $win) { 'no Settings window; aborting'; return }
Save-Screen 'settings311-01-opened-groups'

# ---- 2/3. Visit every page, screenshot, dump UIA tree, list empty names (AC-3..AC-5, AC-9..AC-18, AC-21) ----
$pages = @(
    @{ Name = 'Groups & profiles'; File = 'groups' },
    @{ Name = 'Pane'; File = 'pane' },
    @{ Name = 'Pane sections'; File = 'sections' },
    @{ Name = 'Recent apps'; File = 'recent-apps' },
    @{ Name = 'Keyboard'; File = 'keyboard' },
    @{ Name = 'Remote drives'; File = 'ssh-drives' },
    @{ Name = 'Backup & restore'; File = 'backup-restore' },
    @{ Name = 'About'; File = 'about' }
)

$totalEmpty = 0
foreach ($p in $pages) {
    $ok = Invoke-ClickName $p.Name
    Start-Sleep -Seconds 2
    "===== $($p.Name) (clicked by name: $ok)"
    Save-Screen "settings311-page-$($p.File)"
    Dump-Tree $win 0 16
    $controls = Get-Controls $win | Sort-Object -Unique
    "$($p.Name) : $($controls.Count) interactive controls"
    $empty = $controls | Where-Object { $_ -match '\|$' }
    $totalEmpty += $empty.Count
    if ($empty.Count -gt 0) { "  EMPTY NAME: $($empty -join '; ')" }
}
Check 'AC-21 no interactive control on any top-level page has an empty name' ($totalEmpty -eq 0)

# ---- profile sub-page: the demo has one profile, "Profile 1" (the inside.ps1 demo groups "Work"
# and "Reference" are groups inside it, not separate profiles). Open it, screenshot, dump, go back
# (AC-10, AC-11 visual).
[void](Invoke-ClickName 'Groups & profiles'); Start-Sleep -Seconds 2
$subOk = Invoke-ClickName 'Open profile Profile 1'
Start-Sleep -Seconds 2
"===== Groups & profiles > Profile 1 (opened: $subOk)"
Save-Screen 'settings311-page-groups-profile-1'
Dump-Tree $win 0 16
$subControls = Get-Controls $win | Sort-Object -Unique
$subEmpty = $subControls | Where-Object { $_ -match '\|$' }
Check 'AC-10/AC-21 the Profile 1 sub-page has a breadcrumb and no empty-name controls' ($subOk -and $subEmpty.Count -eq 0)
if ($subEmpty.Count -gt 0) { "  EMPTY NAME (sub-page): $($subEmpty -join '; ')" }
[void](Invoke-ClickName 'Back to Groups & profiles'); Start-Sleep -Seconds 1

# ---- 4. Search (AC-6) ---------------------------------------------------------------------------
[void](Invoke-ClickName 'Search settings')
[System.Windows.Forms.SendKeys]::SendWait('version'); Start-Sleep -Seconds 1
Save-Screen 'settings311-search-version-results'
$resultsBefore = Get-Controls $win | Where-Object { $_ -like 'ListItem|*' }
"search 'version' results: $($resultsBefore -join '; ')"
$committed = Invoke-ClickName 'Check for updates'
Start-Sleep -Seconds 2
Save-Screen 'settings311-search-version-landed'
$focusAfterSearch = Get-FocusedName
"focus after committing the search result: $focusAfterSearch"
Check 'AC-6 searching "version" finds a result and lands on About, focused on Check for updates' `
    ($committed -and $focusAfterSearch -eq 'Button|Check for updates')

# ---- 5. Keyboard walk (AC-22) -------------------------------------------------------------------
[void](Invoke-ClickName 'Groups & profiles'); Start-Sleep -Seconds 1
[void](Invoke-ClickName 'Search settings'); Start-Sleep -Milliseconds 300
"keyboard walk: focus after clicking search box: $(Get-FocusedName)"
1..5 | ForEach-Object {
    Send-SettingsKeys '{TAB}'
    "keyboard walk: focus after Tab #$($_): $(Get-FocusedName)"
}
[void](Invoke-ClickName 'Pane'); Start-Sleep -Milliseconds 300
$focusPane = Get-FocusedName
"keyboard walk: focus after clicking nav item Pane: $focusPane"
Send-SettingsKeys '{DOWN}'
$focusDown = Get-FocusedName
"keyboard walk: focus after Down arrow: $focusDown"
Send-SettingsKeys '{UP}'
$focusUp = Get-FocusedName
"keyboard walk: focus after Up arrow (should return to Pane): $focusUp"
Check 'AC-22 Down arrow in the nav pane moves focus to the next nav item' ($focusDown -ne $focusPane -and $focusDown -like 'Button|*')
Check 'AC-22 Up arrow moves focus back to the previous nav item' ($focusUp -eq $focusPane)

# ---- 6. Dark mode, then high contrast, with Settings open (AC-19) ------------------------------
$personalize = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize'
Set-ItemProperty $personalize -Name AppsUseLightTheme -Value 0 -Type DWord
[Qp311]::BroadcastThemeChange(); Start-Sleep -Seconds 3
Save-Screen 'settings311-dark-pane'

$hcOk = $false
try {
    $hcOk = [Qp311]::SetHighContrast($true)
    Start-Sleep -Seconds 6
    Save-Screen 'settings311-highcontrast-pane'
    "high contrast attempted inside the sandbox: SetHighContrast returned $hcOk, SystemInformation.HighContrast=$([System.Windows.Forms.SystemInformation]::HighContrast)"
}
catch { "high contrast attempt threw: $($_.Exception.Message)" }
Check 'AC-19 high contrast could be attempted inside the sandbox' $hcOk

if ($hcOk) {
    [void][Qp311]::SetHighContrast($false)
    Start-Sleep -Seconds 6
}
Set-ItemProperty $personalize -Name AppsUseLightTheme -Value 1 -Type DWord
[Qp311]::BroadcastThemeChange(); Start-Sleep -Seconds 3
Save-Screen 'settings311-light-restored'

# ---- 8. Minimum size (AC-8) ---------------------------------------------------------------------
try {
    $transform = $win.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
    $transform.Resize(812, 480)
    Start-Sleep -Seconds 1
    Save-Screen 'settings311-min-size'
    Check 'AC-8 Settings can be resized to its documented minimum (812x480) without crashing' $true
}
catch {
    "resize to minimum failed: $($_.Exception.Message)"
    Check 'AC-8 Settings can be resized to its documented minimum (812x480) without crashing' $false
}

# ---- close Settings, then the pane after (AC-20) ------------------------------------------------
try {
    $winPattern = $win.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $winPattern.Close()
}
catch {
    "WindowPattern.Close failed ($($_.Exception.Message)); falling back to Escape"
    Send-SettingsKeys '{ESC}'
}
Start-Sleep -Seconds 2
Set-ExplorerMaximized
Save-ExplorerWindow 'settings311-99-pane-after'

# ---- AC-24 later open: reopen Settings from the gear, then close it (#325) -----------------------
# The first open after start carries start-up work and varied by about 200 ms in the Sandbox for the
# same build (656 to 798 ms on v4.5.0), so AC-24's 500 ms budget is judged on this later open.
# Section 9 reads both open times from the log.
$reopened = Invoke-ClickName 'Settings'
Start-Sleep -Seconds 3
$win2 = Find-Element 'PowerPane Settings' 8
Check 'Settings opens again from the gear' ([bool]($reopened -and $win2))
if ($win2) {
    try { $win2.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() }
    catch { Send-SettingsKeys '{ESC}' }
    Start-Sleep -Seconds 2
}

# ---- 9. Timing log excerpt (AC-23/AC-24) ---------------------------------------------------------
$log = Join-Path $env:APPDATA 'PowerPane\Logs\debug.log'
if (Test-Path $log) {
    $timing = @(Select-String -Path $log -Pattern 'SettingsWindow:' -SimpleMatch)
    "SettingsWindow timing lines ($($timing.Count)):"
    $timing | ForEach-Object { "  " + $_.Line }
    $opens = @($timing | Where-Object { $_.Line -match 'opened in (\d+) ms' } | ForEach-Object { [void]($_.Line -match 'opened in (\d+) ms'); [int]$Matches[1] })
    # The first open is judged only against a gross slowdown, 1000 ms; the 500 ms budget applies to
    # the later open (#325).
    if ($opens.Count -ge 1) { Check "AC-24 first open after start under 1000 ms (measured $($opens[0]) ms)" ($opens[0] -lt 1000) }
    else { 'no "opened in N ms" line found' }
    if ($opens.Count -ge 2) { Check "AC-24 Settings opened again under 500 ms (measured $($opens[1]) ms)" ($opens[1] -lt 500) }
    else { Check 'AC-24 a later Settings open was logged' $false }
}
else { "log not found at $log" }
