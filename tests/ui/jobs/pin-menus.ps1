# Checks the paths perf-pin-menus.ps1 does not: a file pin's menu, running an action from the Quick
# actions submenu, a pin menu inside a file dialog, moving straight from one row's open menu to
# another row's, closing with Escape and reopening, and the keyboard menu key on a focused row.
# Since #321 an inside pane borrows the keyboard while its menu is open, so Escape is a check here, not
# a note: one Escape closes the menu, the host's focus goes back to the window that had it before the
# right-click, Rename still takes typing, and a Save As dialog survives the Escape that closes its
# pane's menu. Escape is sent once, because a second one would cancel the dialog.
# The Quick actions submenu also copies the path of a pin whose folder is gone (#381). Before that fix a
# disk check came first, so nothing was copied and that check printed the clipboard's old text, 'before'.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name pinmenucheck -File tests\ui\jobs\pin-menus.ps1 -TimeoutSec 300
. C:\PowerPaneKit\helpers.ps1

function Check([string]$What, [bool]$Ok, [string]$Detail) {
    $state = 'FAIL'; if ($Ok) { $state = 'PASS' }
    if ($Detail) { '{0}  {1}  ({2})' -f $state, $What, $Detail } else { '{0}  {1}' -f $state, $What }
}

# The focused window on a host window's own GUI thread, which is where a key goes.
if (-not ('PmFocus' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class PmFocus {
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct GUITHREADINFO {
        public int cbSize; public int flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public RECT rcCaret;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO gi);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static IntPtr Of(IntPtr host) {
        if (host == IntPtr.Zero) return IntPtr.Zero;
        uint pid; uint tid = GetWindowThreadProcessId(host, out pid);
        var g = new GUITHREADINFO(); g.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
        return GetGUIThreadInfo(tid, ref g) ? g.hwndFocus : IntPtr.Zero;
    }
}
"@
}
function Describe([IntPtr]$h) { if ($h -eq [IntPtr]::Zero) { '(none)' } else { "0x{0:X} {1}" -f $h.ToInt64(), [QpIn]::Cls($h) } }

# The window that should get the keyboard back when the menu closes: the host's focus just before the
# right-click. Explorer replaces its file list window when it opens another folder, so read it each time.
$script:HostWin = [IntPtr]::Zero
$script:FocusBefore = [IntPtr]::Zero
# A right-click while another row's menu is open keeps the first menu's loan, so the pane's own window
# is never the one to go back to.
function Note-Focus {
    $f = [PmFocus]::Of($script:HostWin)
    if (-not ([QpIn]::Cls($f)).StartsWith("HwndWrapper[$QpApp.exe;")) { $script:FocusBefore = $f }
}

# Sends one Escape and checks that it closed the menu and gave the host its focus back. A menu still
# open after that is closed with a click, so one step cannot leak into the next.
# A pin menu shows Move down; the "+" menu shows its Add entries.
function Test-PinMenu { [bool](Find-Element 'Move down' 1) }
function Test-AddMenu {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $mc = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), ([System.Windows.Automation.ControlType]::MenuItem)
    foreach ($m in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $mc)) { if ($m.Current.Name -like 'Add folder to*') { return $true } }
    return $false
}
function Close-Leftover {
    'NOTE  closing the menu with a click on the empty file list'
    # (1400, 900) is empty file list on the Sandbox's large screen. On a smaller screen, such as
    # the runner's 1024x768, it is off the screen, and Windows moves the click into the corner,
    # onto the taskbar's Show desktop button, which minimized every window (run 46342889092).
    $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    Invoke-Click ([Math]::Min(1400, $wa.Right - 200)) ([Math]::Min(900, $wa.Bottom - 120))
    Start-Sleep -Milliseconds 600
}
function Esc([string]$Where, [switch]$AddMenu) {
    $open = if ($AddMenu) { Test-AddMenu } else { Test-PinMenu }
    Check "a menu is open before Escape ($Where)" $open
    if (-not $open) { return }
    [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep -Milliseconds 800
    $open = if ($AddMenu) { Test-AddMenu } else { Test-PinMenu }
    Check "one Escape closes the menu ($Where)" (-not $open)
    $now = [PmFocus]::Of($script:HostWin)
    Check "  the host's focus goes back to where it was ($Where)" ($now -eq $script:FocusBefore) "before $(Describe $script:FocusBefore), after $(Describe $now)"
    if ($open) { Close-Leftover }
}
# After a menu command, the command itself closed the menu: check that, then close any leftover.
function Test-CommandClosed([string]$Where) {
    $open = Test-PinMenu
    Check "  the command closed the menu ($Where)" (-not $open)
    if ($open) { Close-Leftover }
}
function Right-Click([string]$Name) { Note-Focus; $ok = Invoke-ClickName $Name -Right; Start-Sleep -Milliseconds 700; $ok }
function Has([string]$Name) { [bool](Find-Element $Name 3) }

$Exe = 'C:\PowerPane\PowerPane.exe'
$SettingsPath = Join-Path $env:APPDATA 'PowerPane\settings.json'

# Turn the Quick actions section on, so the pin's submenu exists.
Start-Process $Exe -ArgumentList '--exit' -Wait
$deadline = (Get-Date).AddSeconds(20)
while ((Get-Process PowerPane -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
if (Test-Path $SettingsPath) {
    $json = [IO.File]::ReadAllText($SettingsPath) | ConvertFrom-Json
    foreach ($s in $json.Sections) { if ($s.Type -eq 'quickactions') { $s.Visible = $true } }
    [IO.File]::WriteAllText($SettingsPath, ($json | ConvertTo-Json -Depth 30), (New-Object Text.UTF8Encoding($false)))
} else {
    [IO.File]::WriteAllText($SettingsPath, '{"sections":[{"type":"quickactions","visible":true,"order":7}]}', (New-Object Text.UTF8Encoding($false)))
}
# A pin whose folder is gone, made while the app is closed. The folder exists while the shortcut is saved,
# so the pin is an ordinary folder pin that lost its folder. The row's own name, Gone pin, is not the
# folder's, so nothing else on the screen can have it.
$gone = 'C:\Demo\Gone'
New-Item -ItemType Directory -Force $gone | Out-Null
$lnk = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $env:APPDATA 'PowerPane\Groups\02_Reference\01_Docs\004_Gone pin.lnk'))
$lnk.TargetPath = $gone
$lnk.Save()
Remove-Item $gone -Recurse -Force
Start-Process $Exe
Start-Sleep -Seconds 8
Set-ExplorerMaximized
Start-Sleep -Seconds 2
Wait-PaneShown 'Gone pin'
$script:HostWin = Get-ExplorerWindow

# The file list shows Apollo too, so use pins whose names appear only in the pane.
'== folder pin, then straight to another row while its menu is open =='
Check 'right-click a folder pin' (Right-Click 'Manuals')
Check '  it has Open in new window' (Has 'Open in new window')
Save-Screen 'pinmenucheck-folder'
$t = Find-Element 'Templates' 3
$r = $t.Current.BoundingRectangle
Note-Focus
Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)) -Right
Start-Sleep -Milliseconds 900
$open = Has 'Open in new window'
if (-not $open) {
    # Windows may spend the first right-click closing the old menu. That matches a plain menu. The
    # old menu can also open over Templates, so that right-click can choose its Open entry instead.
    'first right-click only closed the old menu; right-clicking again'
    Note-Focus
    Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)) -Right
    Start-Sleep -Milliseconds 900
    $open = Has 'Open in new window'
}
Check 'another row opens its own menu after one was open' $open
Esc 'second row'

'== Escape, then reopen the same row =='
Check 'reopen after Escape' (Right-Click 'Manuals')
Check '  the menu is there again' (Has 'Move down')
Esc 'reopened'

'== file pin =='
Check 'right-click a file pin' (Right-Click 'notes.txt')
Check '  it has Open file' (Has 'Open file')
Check '  it has Open containing folder' (Has 'Open containing folder')
Save-Screen 'pinmenucheck-file'
Esc 'file pin'

'== an action from the Quick actions submenu =='
Set-Clipboard -Value 'before'
Check 'right-click a folder pin' (Right-Click 'Manuals')
Check '  open its Quick actions submenu' (Invoke-ClickName 'Quick actions')
Start-Sleep -Milliseconds 600
Save-Screen 'pinmenucheck-submenu'
Check '  run Copy path' (Invoke-ClickName 'Copy path in quotes')
Start-Sleep -Seconds 2
$clip = Get-Clipboard
"clipboard: $clip"
Check '  the clipboard holds the pin path in quotes' ($clip -eq '"C:\Demo\Reference\Manuals"')
Test-CommandClosed 'submenu action'

'== a copy action on a pin whose folder is gone (#381) =='
Set-Clipboard -Value 'before'
Check 'the folder is gone' (-not (Test-Path $gone))
Check 'right-click the pin of the missing folder' (Right-Click 'Gone pin')
Check '  open its Quick actions submenu' (Invoke-ClickName 'Quick actions')
Start-Sleep -Milliseconds 600
Save-Screen 'pinmenucheck-missing'
Check '  run Copy path in quotes' (Invoke-ClickName 'Copy path in quotes')
Start-Sleep -Seconds 2
$clip = Get-Clipboard
Check '  the clipboard holds the missing folder path in quotes' ($clip -eq '"C:\Demo\Gone"') "clipboard: $clip"
Test-CommandClosed 'missing folder'

'== a plain menu command =='
Set-Clipboard -Value 'before'
Check 'right-click a folder pin' (Right-Click 'Manuals')
$items = Find-Element 'Copy path' 3
Check '  Copy path is on the menu' ([bool]$items)
if ($items) { $b = $items.Current.BoundingRectangle; Invoke-Click ([int]($b.X + $b.Width / 2)) ([int]($b.Y + $b.Height / 2)) }
Start-Sleep -Seconds 1
"clipboard: $(Get-Clipboard)"
Check '  Copy path worked' ((Get-Clipboard) -eq 'C:\Demo\Reference\Manuals')
$now = [PmFocus]::Of($script:HostWin)
Check '  the host has its focus back after the command' ($now -eq $script:FocusBefore) "before $(Describe $script:FocusBefore), after $(Describe $now)"
Test-CommandClosed 'plain command'

'== the + menu, opened in code =='
$plus = $null
$root = [System.Windows.Automation.AutomationElement]::RootElement
$bc = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), ([System.Windows.Automation.ControlType]::Button)
foreach ($b in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $bc)) { if ($b.Current.Name -like 'Add to "*"') { $plus = $b; break } }
Check 'found a + button' ([bool]$plus) $(if ($plus) { $plus.Current.Name })
if ($plus) {
    Note-Focus
    $pr = $plus.Current.BoundingRectangle
    Invoke-Click ([int]($pr.X + $pr.Width / 2)) ([int]($pr.Y + $pr.Height / 2)); Start-Sleep -Milliseconds 900
    Check '  the + menu opened' (Test-AddMenu)
    Esc '+ menu' -AddMenu
}

'== Rename takes typing =='
Check 'right-click a folder pin' (Right-Click 'Manuals')
Check '  click Rename' (Invoke-ClickName 'Rename')
Start-Sleep -Seconds 1
[System.Windows.Forms.SendKeys]::SendWait('^a'); Start-Sleep -Milliseconds 200
[System.Windows.Forms.SendKeys]::SendWait('Manuals renamed{ENTER}'); Start-Sleep -Seconds 2
Check '  typing a new name renames the pin' (Has 'Manuals renamed')
Start-Sleep -Milliseconds 600
$now = [PmFocus]::Of($script:HostWin)
Check '  the host has its focus back after the prompt' ($now -eq $script:FocusBefore) "before $(Describe $script:FocusBefore), after $(Describe $now)"
if (Find-Element 'Manuals renamed' 1) {
    [void](Invoke-ClickName 'Manuals renamed' -Right); Start-Sleep -Milliseconds 900
    [void](Invoke-ClickName 'Rename'); Start-Sleep -Seconds 1
    [System.Windows.Forms.SendKeys]::SendWait('^a'); Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait('Manuals{ENTER}'); Start-Sleep -Seconds 2
    Check '  renamed back' (Has 'Manuals')
}

'== a file dialog =='
Open-SaveDialog
Start-Sleep -Seconds 4
$dialog = [QpIn]::FindVisibleByClass('#32770')
$script:HostWin = $dialog
$dialogPin = Right-Click 'Borealis'
Check 'right-click a pin in the dialog pane' $dialogPin
Check '  it has Move down' (Has 'Move down')
Save-Screen 'pinmenucheck-dialog'
Esc 'Save As dialog'
Check '  the Save As dialog is still open after that Escape' ($dialog -ne [IntPtr]::Zero -and [QpIn]::IsWindowVisible($dialog))
Send-DialogKeys '{ESC}'
Start-Sleep -Seconds 1
Get-Process notepad -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

'== log =='
$path = Join-Path $env:APPDATA 'PowerPane\Logs\debug.log'
$fs = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite,Delete')
try { $log = (New-Object IO.StreamReader $fs).ReadToEnd() -split "`r?`n" } finally { $fs.Dispose() }
$errs = @($log | Where-Object { $_ -match '\[ERROR\]' -and $_ -notmatch 'check for updates' })
Check 'no errors in debug.log' ($errs.Count -eq 0)
$errs | Select-Object -First 8
Check 'no build-menu failure logged' (@($log | Where-Object { $_ -match 'build context menu' }).Count -eq 0)
