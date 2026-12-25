# #299 Pin shortcuts: Sandbox checks on the feat/pin-hotkeys-299 build.
# Host steps: start.ps1 -Exe <worktree exe>; start.ps1 stages lib\pane.ps1 for the job; then
#   pwsh -File tests\ui\sandbox\job.ps1 -Name hk299 -File tests\ui\jobs\pin-hotkeys.ps1 -TimeoutSec 600
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
$settingsPath = Join-Path $env:APPDATA 'PowerPane\settings.json'
$tab = "$script:GroupsDir\01_Keys\01_Main"
$t0 = [datetime]'2026-11-01 09:00'

Add-Type -Namespace Hk -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, System.UIntPtr extra);
[DllImport("user32.dll")] public static extern bool RegisterHotKey(System.IntPtr hwnd, int id, uint mods, uint vk);
[DllImport("user32.dll")] public static extern bool UnregisterHotKey(System.IntPtr hwnd, int id);
'@

function Press-Pin([int]$Digit) {
    $vk = [byte](0x30 + $Digit)
    [Hk.Native]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)   # ctrl down
    [Hk.Native]::keybd_event(0x12, 0, 0, [UIntPtr]::Zero)   # alt down
    [Hk.Native]::keybd_event($vk, 0, 0, [UIntPtr]::Zero)
    [Hk.Native]::keybd_event($vk, 0, 2, [UIntPtr]::Zero)
    [Hk.Native]::keybd_event(0x12, 0, 2, [UIntPtr]::Zero)
    [Hk.Native]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
    Start-Sleep -Seconds 3
}
function Explorer-Paths {
    $sh = New-Object -ComObject Shell.Application
    @(foreach ($w in $sh.Windows()) { try { $w.Document.Folder.Self.Path } catch { } })
}
function Send-ExplorerTo([string]$Path) {
    $sh = New-Object -ComObject Shell.Application
    foreach ($w in $sh.Windows()) { try { $w.Navigate2($Path); break } catch { } }
    Start-Sleep -Seconds 2
}
function Focus-Explorer { Close-Menu; Start-Sleep -Milliseconds 700 }
function Saved { Get-Content $settingsPath -Raw | ConvertFrom-Json }
function Keys { $p = @((Saved).profiles)[0]; if ($p.pinHotkeys) { (@($p.pinHotkeys | ForEach-Object { "$($_.slot)=$(Split-Path $_.target -Leaf)" }) -join ', ') } else { '(none)' } }
function Click-MenuItem([string]$Name, [int]$TimeoutSec = 4) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            if ($el.Current.ControlType.ProgrammaticName -eq 'ControlType.MenuItem') { Click-Element $el; Start-Sleep -Milliseconds 500; return $true }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    Write-Host "NOTE  menu item not found: $Name"
    return $false
}
function Expand-MenuItem([string]$Name) {
    foreach ($el in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name))) {
        if ($el.Current.ControlType.ProgrammaticName -eq 'ControlType.MenuItem') {
            try { $el.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep -Milliseconds 800; return $true } catch { }
        }
    }
    return $false
}
function Assign([string]$Pin, [string]$Item) {
    [void](Click-Pane $Pin -Right); Start-Sleep -Milliseconds 700
    $ok = Expand-MenuItem 'Assign shortcut'
    if ($ok) { $ok = Click-MenuItem $Item }
    Start-Sleep -Seconds 2
    $ok
}
function Close-Settings {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id
        foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $c)) {
            if ($w.Current.Name -like '*Settings*') { try { $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { } }
        }
    }
    Start-Sleep -Seconds 2
}
function Toggle-Named([string]$Name) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
        try { $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Seconds 2; return $true } catch { }
    }
    Note "no toggle named $Name"
    return $false
}
function Open-KeyboardPage {
    [void](Click-Name 'Settings'); Start-Sleep -Seconds 4
    [void](Click-Name 'Keyboard and mouse'); Start-Sleep -Seconds 2
}

Stop-Pane
# A rerun starts from the last run's settings, so drop every pin shortcut field first.
if (Test-Path $settingsPath) {
    $j = Get-Content $settingsPath -Raw | ConvertFrom-Json
    foreach ($f in 'pinHotkeys', 'pinHotkeyModifiers') { if ($j.PSObject.Properties[$f]) { $j.PSObject.Properties.Remove($f) } }
    foreach ($p in @($j.profiles)) { if ($p -and $p.PSObject.Properties['pinHotkeys']) { $p.PSObject.Properties.Remove('pinHotkeys') } }
    # Without a byte-order mark, which Set-Content adds here. Builds before 4.10.2 cannot read the mark, and
    # this job then ran on default settings instead of on this file (#385).
    [IO.File]::WriteAllText($settingsPath, ($j | ConvertTo-Json -Depth 20), (New-Object Text.UTF8Encoding $false))
}
if (Test-Path $script:GroupsDir) { Remove-Item $script:GroupsDir -Recurse -Force }
foreach ($n in 'Apollo', 'Borealis', 'Contoso', 'Start') { New-Item -ItemType Directory -Force "C:\Demo\Sort\$n" | Out-Null }
[void](New-PinAt $tab 1 'Apollo' $t0)
[void](New-PinAt $tab 2 'Borealis' $t0)
[void](New-PinAt $tab 3 'Contoso' $t0)
Start-Pane -Shows 'Apollo'
Save-ExplorerWindow 'h299-00-start'

'== 1. off by default: no menu entry, no key =='
[void](Click-Pane 'Apollo' -Right); Start-Sleep -Milliseconds 700
Check 'the pin menu has no Assign shortcut while off' (-not (Find-Element 'Assign shortcut' 1))
Close-AllMenus
Check 'settings.json has no pinHotkeys switch' (-not (Saved).pinHotkeys)

'== 2. turn it on in Settings =='
Open-KeyboardPage
Check 'the Pin shortcuts switch exists' (Has-Pane 'Let keyboard shortcuts open pinned folders')
[void](Toggle-Named 'Let keyboard shortcuts open pinned folders')
Check 'the switch is saved on' ([bool](Saved).pinHotkeys)
Check 'the prefix box reads ctrl+alt' ((Find-InPane 'Pin shortcut prefix' 3) -ne $null)
Check 'the list says nothing is assigned' (Has-Pane 'No pinned folder has a shortcut yet.')
Save-Screen 'h299-01-keyboard-page'
Close-Settings

'== 3. assign and press =='
Check 'assign Ctrl+Alt+1 to Apollo' (Assign 'Apollo' 'Ctrl+Alt+1')
Check 'Apollo holds 1' ((Keys) -eq '1=Apollo') (Keys)
Check 'assign Ctrl+Alt+2 to Borealis' (Assign 'Borealis' 'Ctrl+Alt+2')
[void](Click-Pane 'Borealis' -Right); Start-Sleep -Milliseconds 700
[void](Expand-MenuItem 'Assign shortcut')
Save-ExplorerWindow 'h299-02-assign-submenu'
Close-AllMenus
Send-ExplorerTo 'C:\Demo\Sort\Start'
Focus-Explorer
Press-Pin 1
Check 'Ctrl+Alt+1 sends Explorer to Apollo' ((Explorer-Paths) -contains 'C:\Demo\Sort\Apollo') ((Explorer-Paths) -join ' | ')
Focus-Explorer
Press-Pin 2
Check 'Ctrl+Alt+2 sends Explorer to Borealis' ((Explorer-Paths) -contains 'C:\Demo\Sort\Borealis') ((Explorer-Paths) -join ' | ')

'== 4. a reorder keeps the key =='
Check 'Move down on Apollo' ((Click-Pane 'Apollo' -Right) -and (Click-Name 'Move down'))
Start-Sleep -Seconds 2
Focus-Explorer
Press-Pin 1
Check 'Ctrl+Alt+1 still opens Apollo after the reorder' ((Explorer-Paths) -contains 'C:\Demo\Sort\Apollo') ((Explorer-Paths) -join ' | ')

'== 5. Edit path moves the key to the new folder =='
Check 'right-click Apollo and choose Edit path' ((Click-Pane 'Apollo' -Right) -and (Click-Name 'Edit path'))
Start-Sleep -Seconds 2
[System.Windows.Forms.SendKeys]::SendWait('^a'); Start-Sleep -Milliseconds 200
[System.Windows.Forms.SendKeys]::SendWait('C:\Demo\Sort\Contoso'); Start-Sleep -Milliseconds 300
[System.Windows.Forms.SendKeys]::SendWait('{ENTER}'); Start-Sleep -Seconds 3
Check 'the key now names Contoso' ((Keys) -eq '1=Contoso, 2=Borealis') (Keys)
Send-ExplorerTo 'C:\Demo\Sort\Start'
Focus-Explorer
Press-Pin 1
Check 'Ctrl+Alt+1 now opens Contoso' ((Explorer-Paths) -contains 'C:\Demo\Sort\Contoso') ((Explorer-Paths) -join ' | ')

'== 6. a removed pin: listed as no longer pinned, and its key does nothing =='
Check 'remove the Borealis pin' ((Click-Pane 'Borealis' -Right) -and (Click-Name 'Remove pin'))
Start-Sleep -Seconds 2
Send-ExplorerTo 'C:\Demo\Sort\Start'
Focus-Explorer
Press-Pin 2
Check 'Ctrl+Alt+2 did nothing' (-not ((Explorer-Paths) -contains 'C:\Demo\Sort\Borealis')) ((Explorer-Paths) -join ' | ')
Open-KeyboardPage
Check 'the list says Borealis is no longer pinned' (Has-Pane 'Ctrl+Alt+2: Borealis (no longer pinned)')
Save-Screen 'h299-03-orphan-listed'

'== 7. a key another program holds is reported =='
$heldOk = [Hk.Native]::RegisterHotKey([IntPtr]::Zero, 77, 0x0003, 0x33)   # this job holds Ctrl+Alt+3
Note "the job registered Ctrl+Alt+3 first: $heldOk"
Close-Settings
Check 'assign Ctrl+Alt+3 to Apollo''s pin (now Contoso)' (Assign 'Apollo' 'Ctrl+Alt+3')
Open-KeyboardPage
Start-Sleep -Seconds 2
Check 'the list says Windows refused Ctrl+Alt+3' (Has-Pane 'Ctrl+Alt+3: Apollo (Windows refused this key, because another program holds it)')
Save-Screen 'h299-04-refused'
[void][Hk.Native]::UnregisterHotKey([IntPtr]::Zero, 77)

'== 8. remove a key from Settings =='
$rm = Find-InPane 'Remove pin shortcut Ctrl+Alt+2' 3
$invoked = $false
if ($rm) { try { $rm.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); $invoked = $true } catch { Note "invoke failed: $_" } }
Check 'press Remove pin shortcut Ctrl+Alt+2' $invoked
Start-Sleep -Seconds 2
Check 'Borealis''s entry is gone' ((Keys) -eq '3=Contoso') (Keys)

'== 9. switch it off: the key is given back =='
$taken = [Hk.Native]::RegisterHotKey([IntPtr]::Zero, 79, 0x0003, 0x33)
Check 'while on, PowerPane holds Ctrl+Alt+3' (-not $taken)
if ($taken) { [void][Hk.Native]::UnregisterHotKey([IntPtr]::Zero, 79) }
[void](Toggle-Named 'Let keyboard shortcuts open pinned folders')
Close-Settings
Send-ExplorerTo 'C:\Demo\Sort\Start'
Focus-Explorer
$held = [Hk.Native]::RegisterHotKey([IntPtr]::Zero, 78, 0x0003, 0x33)
Check 'with the feature off, another program can take Ctrl+Alt+3' $held
if ($held) { [void][Hk.Native]::UnregisterHotKey([IntPtr]::Zero, 78) }

"RESULT: fails=$script:fails"
