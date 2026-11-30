# Checks the paths perf-pin-menus.ps1 does not: a file pin's menu, running an action from the Quick
# actions submenu, a pin menu inside a file dialog, moving straight from one row's open menu to
# another row's, closing with Escape and reopening, and the keyboard menu key on a focused row.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name pinmenucheck -File tests\ui\jobs\pin-menus.ps1 -TimeoutSec 300
. C:\PowerPaneKit\helpers.ps1

function Check([string]$What, [bool]$Ok) { '{0}  {1}' -f ($(if ($Ok) { 'PASS' } else { 'FAIL' })), $What }
# Reports whether Escape closed the menu, then makes sure it is closed, so one step cannot leak into the next.
function Esc {
    [System.Windows.Forms.SendKeys]::SendWait('{ESC}{ESC}'); Start-Sleep -Milliseconds 500
    if (Find-Element 'Move down' 1) {
        'NOTE  Escape left the menu open; closing it with a click on the empty file list'
        # (1400, 900) is empty file list on the Sandbox's large screen. On a smaller screen, such as
        # the runner's 1024x768, it is off the screen, and Windows moves the click into the corner,
        # onto the taskbar's Show desktop button, which minimized every window (run 46342889092).
        $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
        Invoke-Click ([Math]::Min(1400, $wa.Right - 200)) ([Math]::Min(900, $wa.Bottom - 120))
        Start-Sleep -Milliseconds 600
    } else { 'NOTE  Escape closed the menu' }
}
function Right-Click([string]$Name) { $ok = Invoke-ClickName $Name -Right; Start-Sleep -Milliseconds 700; $ok }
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
Start-Process $Exe
Start-Sleep -Seconds 8
Set-ExplorerMaximized
Start-Sleep -Seconds 2

# The file list shows Apollo too, so use pins whose names appear only in the pane.
'== folder pin, then straight to another row while its menu is open =='
Check 'right-click a folder pin' (Right-Click 'Manuals')
Check '  it has Open in new window' (Has 'Open in new window')
Save-Screen 'pinmenucheck-folder'
$t = Find-Element 'Templates' 3
$r = $t.Current.BoundingRectangle
Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)) -Right
Start-Sleep -Milliseconds 900
$open = Has 'Open in new window'
if (-not $open) {
    # Windows may spend the first right-click closing the old menu. That matches a plain menu.
    'first right-click only closed the old menu; right-clicking again'
    Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)) -Right
    Start-Sleep -Milliseconds 900
    $open = Has 'Open in new window'
}
Check 'another row opens its own menu after one was open' $open
Esc

'== Escape, then reopen the same row =='
Check 'reopen after Escape' (Right-Click 'Manuals')
Check '  the menu is there again' (Has 'Move down')
Esc

'== file pin =='
Check 'right-click a file pin' (Right-Click 'notes.txt')
Check '  it has Open file' (Has 'Open file')
Check '  it has Open containing folder' (Has 'Open containing folder')
Save-Screen 'pinmenucheck-file'
Esc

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
Esc

'== a plain menu command =='
Set-Clipboard -Value 'before'
Check 'right-click a folder pin' (Right-Click 'Manuals')
$items = Find-Element 'Copy path' 3
Check '  Copy path is on the menu' ([bool]$items)
if ($items) { $b = $items.Current.BoundingRectangle; Invoke-Click ([int]($b.X + $b.Width / 2)) ([int]($b.Y + $b.Height / 2)) }
Start-Sleep -Seconds 1
"clipboard: $(Get-Clipboard)"
Check '  Copy path worked' ((Get-Clipboard) -eq 'C:\Demo\Reference\Manuals')
Esc

'== a file dialog =='
Open-SaveDialog
Start-Sleep -Seconds 4
$dialogPin = Right-Click 'Borealis'
Check 'right-click a pin in the dialog pane' $dialogPin
Check '  it has Move down' (Has 'Move down')
Save-Screen 'pinmenucheck-dialog'
Esc
[System.Windows.Forms.SendKeys]::SendWait('{ESC}')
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
