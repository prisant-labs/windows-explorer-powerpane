# Suite job: what the pane opens comes to the front (#379). Program starts and menu windows left the pane's
# UI thread for background lanes. Windows gives the right to come to the front to a process, not to a
# thread, so this should change nothing, and this job checks that. It is a guard: it passes on the build
# before the change too, and it cannot show that any freeze is gone.
#   AC-10  a file opened by a click on its pin, by the pin's "Open file" and by a Recent row's
#          "Open file" is in front within 5 s
#   AC-11  "Open in new window" on a folder pin and on This PC opens one new window, in front
# The files have an invented extension, .ppdemo, registered for this job's user. Opening one starts a
# console with a known title. A .txt file is no good here: the Sandbox answers it with "Select an app".
#   pwsh -File tests\ui\sandbox\job.ps1 -Name openfrompane -File tests\ui\jobs\open-from-pane.ps1 -TimeoutSec 300
# pane.ps1 is loaded before suite-lib.ps1, so Check and Write-Result are the suite library's.
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1

if (-not ('OpenFromPane' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class OpenFromPane {
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(int ev, uint flags, IntPtr a, IntPtr b);
}
"@
}

$title = 'PPDemoOpenFromPane'
$dir = 'C:\Demo\Reference'
$pinFile = "$dir\pp-pinned.ppdemo"
$recentFile = "$dir\pp-recent.ppdemo"
$recentFolder = [Environment]::GetFolderPath('Recent')
$extKey = 'HKCU:\Software\Classes\.ppdemo'
$progKey = 'HKCU:\Software\Classes\PowerPaneDemo.ppdemo'
$script:Cab = [IntPtr]::Zero

function Get-Prompts { @(Get-Process OpenWith -ErrorAction SilentlyContinue).Count }
function Get-Cabinets { @([QpIn]::AllVisibleByClass('CabinetWClass')) }
function Get-FrontTitle { [QpIn]::Txt([QpIn]::GetForegroundWindow()) }
# Ends every console an earlier step opened, so a console in front later belongs to the step just made.
function Stop-Consoles {
    Get-CimInstance Win32_Process -Filter "Name = 'cmd.exe'" | Where-Object { $_.CommandLine -match $title } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-FrontTitle) -like "*$title*" -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    Start-Sleep -Milliseconds 500
}
# A left click with no pause after the release, so a wait that follows is timed from the click.
function Press-Element($El) {
    $r = $El.Current.BoundingRectangle
    [void][QpIn]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)); Start-Sleep -Milliseconds 150
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 60
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
}
function Find-Row([string]$Name) {
    $el = Find-InPane $Name 10
    if ($el) { [void](Show-Element $el) }
    return $el
}
# The pane has two elements named This PC, the section's header and the row under it. Only the row opens
# This PC, and it is the lower one.
function Find-ThisPcRow {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $best = $null
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $c = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), 'This PC', ([System.Windows.Automation.PropertyConditionFlags]::IgnoreCase)),
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id))
        foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            $r = $el.Current.BoundingRectangle
            if ($r.IsEmpty) { continue }
            if (-not $best -or $r.Y -gt $best.Current.BoundingRectangle.Y) { $best = $el }
        }
    }
    if ($best) { [void](Show-Element $best) }
    return $best
}

# Opens a demo file from a row, by a click or through an entry of the row's menu.
function Test-FileOpens([string]$What, [string]$Row, [string]$MenuEntry) {
    Stop-Consoles
    [void](Set-Foreground $script:Cab)
    $el = Find-Row $Row
    if (-not $el) { Check $What $false "no row '$Row' in the pane"; return }
    if ($MenuEntry) {
        Click-Element $el -Right; Start-Sleep -Milliseconds 700
        $el = Find-InPane $MenuEntry 5
        if (-not $el) { Check $What $false "no '$MenuEntry' in the menu of '$Row'"; Close-Menu; return }
    }
    $prompts = Get-Prompts
    Press-Element $el
    $sw = [Diagnostics.Stopwatch]::StartNew(); $ms = -1
    do {
        if ((Get-FrontTitle) -like "*$title*") { $ms = [int]$sw.ElapsedMilliseconds; break }
        Start-Sleep -Milliseconds 50
    } while ($sw.ElapsedMilliseconds -lt 5000)
    Check $What ($ms -ge 0) ("in front after {0} ms, -1 means not within 5 s; in front: '{1}'" -f $ms, (Get-FrontTitle))
    Check '  with no Windows prompt' ((Get-Prompts) -le $prompts)
    Save-Screen ('openfrompane-{0:00}' -f $script:SuiteChecks) | Out-Null
    Stop-Consoles
}

# Chooses "Open in new window" on a row, and closes the window that opened.
function Test-NewWindow([string]$What, $El, [string]$TitlePattern) {
    if (-not $El) { Check $What $false 'the row is not in the pane'; return }
    [void](Set-Foreground $script:Cab)
    $before = @(Get-Cabinets)
    Click-Element $El -Right; Start-Sleep -Milliseconds 700
    $entry = Find-InPane 'Open in new window' 5
    if (-not $entry) { Check $What $false 'no "Open in new window" in the menu'; Close-Menu; return }
    Press-Element $entry
    $sw = [Diagnostics.Stopwatch]::StartNew(); $ms = -1
    do {
        $front = [QpIn]::GetForegroundWindow()
        if ($before -notcontains $front -and [QpIn]::Cls($front) -eq 'CabinetWClass') { $ms = [int]$sw.ElapsedMilliseconds; break }
        Start-Sleep -Milliseconds 50
    } while ($sw.ElapsedMilliseconds -lt 5000)
    Start-Sleep -Seconds 2   # time for a second window to show, if one were coming
    $new = @(Get-Cabinets | Where-Object { $before -notcontains $_ })
    $titles = @($new | ForEach-Object { [QpIn]::Txt($_) }) -join ' | '
    Check $What (($new.Count -eq 1) -and ($ms -ge 0)) ("{0} new window(s), in front after {1} ms, -1 means not within 5 s" -f $new.Count, $ms)
    Check '  and it shows the place asked for' (($new.Count -eq 1) -and ($titles -like $TitlePattern)) $titles
    Save-Screen ('openfrompane-{0:00}' -f $script:SuiteChecks) | Out-Null
    foreach ($h in $new) { [void][QpIn]::PostMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
    Start-Sleep -Seconds 2
}

try {
    # The pin and the Recent link are written while the app is stopped, so its first scan reads both.
    Stop-Pane
    New-Item -ItemType Directory -Force $dir | Out-Null
    'invented demo file' | Set-Content $pinFile
    'invented demo file' | Set-Content $recentFile
    New-Item -Path $extKey -Force | Out-Null
    Set-Item -Path $extKey -Value 'PowerPaneDemo.ppdemo'
    New-Item -Path "$progKey\shell\open\command" -Force | Out-Null
    Set-Item -Path "$progKey\shell\open\command" -Value "`"$env:SystemRoot\System32\cmd.exe`" /k title $title"
    [OpenFromPane]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)

    # The pin's name differs from the file's, so its row is never confused with a Recent row.
    $lnk = $script:Wsh.CreateShortcut((Join-Path $script:GroupsDir '02_Reference\01_Docs\004_PP Pinned.lnk'))
    $lnk.TargetPath = $pinFile
    $lnk.Save()
    $lnk = $script:Wsh.CreateShortcut((Join-Path $recentFolder 'pp-recent.ppdemo.lnk'))
    $lnk.TargetPath = $recentFile
    $lnk.Save()
    Start-Pane -Shows 'PP Pinned'
    $script:Cab = Get-ExplorerWindow

    Check 'the pane shows the pinned demo file' (Has-Pane 'PP Pinned' 15)
    Check 'Recent shows the other demo file' (Has-Pane 'pp-recent.ppdemo' 15)

    '== AC-10: files =='
    Test-FileOpens 'a click on a pinned file opens it in front' 'PP Pinned' ''
    Test-FileOpens "a pin's Open file opens it in front" 'PP Pinned' 'Open file'
    Test-FileOpens "a Recent row's Open file opens it in front" 'pp-recent.ppdemo' 'Open file'

    '== AC-11: new windows =='
    Test-NewWindow "a pin's Open in new window opens one window in front" (Find-Row 'Manuals') 'Manuals*'
    Test-NewWindow "This PC's Open in new window opens one window in front" (Find-ThisPcRow) 'This PC*'

    # For a failure: a start that failed writes a log line that names the file.
    $log = Join-Path $env:APPDATA 'PowerPane\Logs\debug.log'
    @(Get-Content $log -ErrorAction SilentlyContinue | Where-Object { $_ -match 'ERROR.*ppdemo' }) |
        Select-Object -Last 4 | ForEach-Object { Note ('log: ' + $_.Substring(0, [Math]::Min(220, $_.Length))) }
}
catch {
    Check 'the job ran to its end' $false "line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)"
}
finally {
    # The reset between jobs removes the demo folders and groups, but not these.
    Stop-Consoles
    Get-ChildItem $recentFolder -Filter 'pp-*.lnk' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    Remove-Item $extKey, $progKey -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.ppdemo' -Recurse -Force -ErrorAction SilentlyContinue
    [OpenFromPane]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
}

Write-Result
