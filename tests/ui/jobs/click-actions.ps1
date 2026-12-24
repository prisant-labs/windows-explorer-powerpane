# Suite job: the click actions chosen in Settings (#269). A copy of the earlier untracked job verify-269-click-actions.ps1
# with two changes, made 2026-11-29 when the suite found the original out of date:
# - Since PR #283 (v4.2.2, #282), a folder click saved as the built-in Copy path becomes the Copy path
#   quick action, which runs only while the Quick actions section is on. That section is off by default,
#   so this copy turns it on before the Ctrl + click check. The original failed that check by design.
# - Since 4.2.x the folder card expands through a header button named "Clicking a folder", not a chevron
#   named "Clicking a folder section". This copy uses the header button, and lists the names it can see
#   when neither is found.
# #269 click actions: Sandbox checks on the feature/269-click-actions build.
# Host steps: start.ps1 -Exe <worktree exe>; start.ps1 stages lib\pane.ps1 for the job; then
#   pwsh -File tests\ui\sandbox\job.ps1 -Name click269 -File tests\ui\jobs\click-actions.ps1 -TimeoutSec 600
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1

if (-not ('QpKeys' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class QpKeys {
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
"@
}
Add-Type -AssemblyName System.Windows.Forms

$SettingsFile = Join-Path $env:APPDATA 'PowerPane\settings.json'
$VK_SHIFT = 0x10; $VK_CONTROL = 0x11

function Get-Windows { @((New-Object -ComObject Shell.Application).Windows() | Where-Object { $_.FullName -like '*explorer.exe' }) }
function Get-Location {
    $w = Get-Windows | Select-Object -First 1
    if (-not $w) { return '' }
    try { return ([Uri]$w.LocationURL).LocalPath } catch { return [string]$w.LocationURL }
}
function Close-ExtraWindows([int]$Keep = 1) {
    $ws = Get-Windows
    for ($i = $Keep; $i -lt $ws.Count; $i++) { try { $ws[$i].Quit() } catch { } }
    Start-Sleep -Seconds 2
}
function Set-Prop($obj, [string]$Name, $Value) {
    if ($obj.PSObject.Properties[$Name]) { $obj.$Name = $Value } else { $obj | Add-Member -NotePropertyName $Name -NotePropertyValue $Value }
}
function Get-Clip { try { [System.Windows.Forms.Clipboard]::GetText() } catch { '' } }
function Clear-Clip { try { [System.Windows.Forms.Clipboard]::SetText('-') } catch { } }

function Invoke-RowClick([string]$Name, [string]$How) {
    $el = Find-InPane $Name 5
    if (-not $el) { Note "row not found: $Name"; return $false }
    $p = Center-Of $el
    [void][QpIn]::SetCursorPos($p[0], $p[1]); Start-Sleep -Milliseconds 200
    $keys = @()
    if ($How -eq 'ctrl' -or $How -eq 'ctrl-shift') { $keys += $VK_CONTROL }
    if ($How -eq 'shift' -or $How -eq 'ctrl-shift') { $keys += $VK_SHIFT }
    foreach ($k in $keys) { [QpKeys]::keybd_event([byte]$k, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80 }
    if ($How -eq 'middle') { $down = 0x0020; $up = 0x0040 } else { $down = 0x0002; $up = 0x0004 }
    [QpIn]::mouse_event($down, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80
    [QpIn]::mouse_event($up, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80
    foreach ($k in $keys) { [QpKeys]::keybd_event([byte]$k, 0, 2, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80 }
    Start-Sleep -Seconds 3
    return $true
}

function Reset-Explorer {
    Close-ExtraWindows 1
    [void](Invoke-RowClick 'Cascade' 'left')
}

# ---- 1. defaults: every left gesture opens, middle does nothing (AC-1) ----------------
Stop-Pane
if (Test-Path $SettingsFile) {
    $s = Get-Content $SettingsFile -Raw | ConvertFrom-Json
    if ($s.PSObject.Properties['clickActions']) { $s.PSObject.Properties.Remove('clickActions') }
    [IO.File]::WriteAllText($SettingsFile, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
}
Start-Pane -Shows 'Apollo'
Close-ExtraWindows 1
Save-Screen 'c269-00-start'

Reset-Explorer
[void](Invoke-RowClick 'Apollo' 'left')
Check 'default left click opens the folder here' ((Get-Location) -eq 'C:\Demo\Projects\Apollo') (Get-Location)

foreach ($how in 'ctrl', 'shift', 'ctrl-shift') {
    Reset-Explorer
    $before = @(Get-Windows).Count
    [void](Invoke-RowClick 'Borealis' $how)
    Check "default $how + click opens here, as before" (((Get-Location) -eq 'C:\Demo\Projects\Borealis') -and (@(Get-Windows).Count -eq $before)) ("{0}, windows {1}->{2}" -f (Get-Location), $before, @(Get-Windows).Count)
}

Reset-Explorer
$before = @(Get-Windows).Count
[void](Invoke-RowClick 'Apollo' 'middle')
Check 'default middle click does nothing' (((Get-Location) -eq 'C:\Demo\Projects\Cascade') -and (@(Get-Windows).Count -eq $before)) ("{0}, windows {1}->{2}" -f (Get-Location), $before, @(Get-Windows).Count)

# ---- 2. chosen actions (AC-2, AC-5..AC-7) ---------------------------------------------
Stop-Pane
$s = Get-Content $SettingsFile -Raw | ConvertFrom-Json
$clicks = @(
    [pscustomobject]@{ gesture = 'middle'; folder = 'new-window'; file = 'copy-path' },
    [pscustomobject]@{ gesture = 'ctrl'; folder = 'copy-path' },
    [pscustomobject]@{ gesture = 'shift'; folder = 'open-parent'; file = 'open-folder' },
    [pscustomobject]@{ gesture = 'ctrl-shift'; folder = 'none' },
    [pscustomobject]@{ gesture = 'bogus'; folder = 'copy-path' }
)
Set-Prop $s 'clickActions' $clicks
# #282: a folder Copy path click runs the Copy path quick action, which needs the Quick actions section on.
foreach ($sec in @($s.sections)) { if ($sec.type -eq 'quickactions') { $sec.visible = $true } }
[IO.File]::WriteAllText($SettingsFile, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
Start-Pane -Shows 'Apollo'
Close-ExtraWindows 1

Reset-Explorer
$before = @(Get-Windows).Count
[void](Invoke-RowClick 'Apollo' 'middle')
Start-Sleep -Seconds 2
$after = @(Get-Windows).Count
$paths = @(Get-Windows | ForEach-Object { try { ([Uri]$_.LocationURL).LocalPath } catch { '' } })
Check 'middle click opens the folder in a new window' (($after -eq $before + 1) -and ($paths -contains 'C:\Demo\Projects\Apollo') -and ((Get-Location) -eq 'C:\Demo\Projects\Cascade')) ("windows {0}->{1}: {2}" -f $before, $after, ($paths -join ', '))
Save-Screen 'c269-01-middle-new-window'
Close-ExtraWindows 1

Reset-Explorer
Clear-Clip
[void](Invoke-RowClick 'Borealis' 'ctrl')
Check 'ctrl + click copies the folder path, through the Copy path quick action (#282)' ((Get-Clip) -eq 'C:\Demo\Projects\Borealis') (Get-Clip)
Check 'ctrl + click does not navigate' ((Get-Location) -eq 'C:\Demo\Projects\Cascade') (Get-Location)

Reset-Explorer
[void](Invoke-RowClick 'Apollo' 'shift')
Check 'shift + click opens the parent folder' ((Get-Location) -eq 'C:\Demo\Projects') (Get-Location)

Reset-Explorer
[void](Invoke-RowClick 'Apollo' 'ctrl-shift')
Check 'ctrl + shift + click set to Do nothing does nothing' ((Get-Location) -eq 'C:\Demo\Projects\Cascade') (Get-Location)

# File row in the Reference group: notes.txt, which lives in Apollo.
Reset-Explorer
Clear-Clip
[void](Invoke-RowClick 'notes.txt' 'middle')
Check 'middle click on a file copies its path' ((Get-Clip) -eq 'C:\Demo\Projects\Apollo\notes.txt') (Get-Clip)

Reset-Explorer
[void](Invoke-RowClick 'notes.txt' 'shift')
Check 'shift + click on a file opens its containing folder' ((Get-Location) -eq 'C:\Demo\Projects\Apollo') (Get-Location)

Reset-Explorer
$procsBefore = @(Get-Process | ForEach-Object { $_.Id })
[void](Invoke-RowClick 'notes.txt' 'ctrl')
Start-Sleep -Seconds 3
$newProcs = @(Get-Process | Where-Object { $procsBefore -notcontains $_.Id } | ForEach-Object { $_.ProcessName })
Note ("ctrl + click on a file (Same as left click, so Open) started: {0}" -f ($newProcs -join ', '))
Check 'ctrl + click on a file does not navigate the window' ((Get-Location) -eq 'C:\Demo\Projects\Cascade') (Get-Location)
Save-Screen 'c269-01b-file-open'
# Close what that click opened. On the runner's small screen Notepad cascades over the pane, and
# when its left edge lands left of the row names the next clicks hit Notepad instead of the pane:
# runs 46415743995 and 46421795470 failed that way, and run 46421633541, with Notepad further
# right, passed. OpenWith is the Sandbox's "Select an app" dialog.
Get-Process | Where-Object { $procsBefore -notcontains $_.Id -and $_.ProcessName -in 'notepad', 'OpenWith' } |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

# ---- 2b. a release over a row whose press began elsewhere does nothing (Codex review finding 1)
Reset-Explorer
$blankRef = Find-InPane 'Recent apps' 5
$target = Find-InPane 'Apollo' 5
if ($blankRef -and $target) {
    $b = $blankRef.Current.BoundingRectangle
    $t = Center-Of $target
    # 120 px below the last section header is blank pane on the Sandbox's tall screen. On the
    # runner's 768 px screen it is off the bottom, and Windows moved the press onto the taskbar
    # (run 46361017044), so the press stays above the work area's last 60 px there.
    $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $below = [Math]::Max(8, [Math]::Min(120, ($wa.Bottom - 60) - [int]($b.Y + $b.Height)))
    $bx = $t[0]; $by = [int]($b.Y + $b.Height + $below)
    [void][QpIn]::SetCursorPos($bx, $by); Start-Sleep -Milliseconds 200
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200
    for ($i = 1; $i -le 12; $i++) { [void][QpIn]::SetCursorPos($bx, [int]($by + ($t[1] - $by) * $i / 12)); Start-Sleep -Milliseconds 50 }
    Start-Sleep -Milliseconds 200
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Seconds 3
    Check 'a press in blank space released over a row does nothing' ((Get-Location) -eq 'C:\Demo\Projects\Cascade') (Get-Location)
    Reset-Explorer
    [void](Invoke-RowClick 'Apollo' 'left')
    Check 'a normal left click still opens after that' ((Get-Location) -eq 'C:\Demo\Projects\Apollo') (Get-Location)
} else { Check 'found the blank area and the Apollo row' $false '' }

# ---- 3. the Settings page (the unknown "bogus" gesture above must not have stopped any click) --------------------------------------------------------------
[void](Click-Name 'Settings'); Start-Sleep -Seconds 4
[void](Click-Name 'Keyboard and mouse'); Start-Sleep -Seconds 2
Check 'Settings shows a Keyboard and mouse page with the folder card' (Has-Pane 'Clicking a folder' 5) ''
Check 'Settings shows the file card' (Has-Pane 'Clicking a file' 5) ''
$chev = Find-InPane 'Clicking a folder section' 2
# Since 4.2.x the card's header is one button named after the card, with no separate chevron.
if (-not $chev) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        # Name and process only: Windows PowerShell's New-Object wraps a ControlType value, which
        # PropertyCondition then refuses, so the control type is checked on each match instead.
        $c = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), 'Clicking a folder'),
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id))
        $hdr = $null
        foreach ($m in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            if ($m.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) { $hdr = $m; break }
        }
        if ($hdr) {
            Note 'expanding the folder card through its header button'
            try { $hdr.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { Click-Element $hdr }
            Start-Sleep -Seconds 1
            $chev = $hdr
            break
        }
    }
}
if ($chev) {
    try { $chev.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() } catch { Note "toggle failed: $_" }
    try { $chev.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { }
} else {
    Note 'folder card chevron not found; PowerPane names containing "folder" or "section":'
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $pc = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id
        foreach ($e in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $pc)) {
            $n = $e.Current.Name
            if ($n -match 'folder|section') { Note ('  {0} [{1}] offscreen={2}' -f $n, $e.Current.ControlType.ProgrammaticName, $e.Current.IsOffscreen) }
        }
    }
}
Start-Sleep -Seconds 1
Check 'the folder card lists the middle click row' (Has-Pane 'Middle click on a folder' 5) ''
Save-Screen 'c269-02-settings'

"RESULT fails=$script:fails"
