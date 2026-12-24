# Suite job: quick actions, custom commands and selection actions (#189 to #191). A copy of
# the earlier untracked job verify-quick-actions-189-191.ps1 with three changes, made 2026-11-29 when the suite found the
# original out of date. None of them changes what PowerPane is expected to do today:
# - The pin picker's button is named Add since the 4.0 rename, not Pin.
# - Apollo is already pinned in the demo world, and since 4.1.0 (#252) the picker refuses a duplicate
#   and keeps Add disabled, so the original left the picker open. The open picker then covered the
#   custom command rows, and every later click on them hit the picker. This copy pins Northwind, which
#   no tab holds, and closes the picker if Add stays disabled.
# - Since 4.2.x, Copy path copies the selected items when anything is selected, so the check expects them.
# Changed 2026-12-24, after a full run on a busy PC failed five checks: a command took 7.5 s, and the job read
# its output file after 5 s. The file then arrived late and was blamed on the next check. The job now waits
# for the file, the clipboard, the row's message and the pane. A check that nothing ran keeps its fixed
# pause, because waiting longer for nothing proves nothing, and it first needs proof that the row was clicked.
# #189, #190, #191: per-action defaults and the ten new actions, custom commands, and selection actions.
# Runs the dev build. Every folder and file here is invented inside the sandbox.
. C:\PowerPaneKit\helpers.ps1
$appData = Join-Path $env:APPDATA 'PowerPane'; $settingsPath = Join-Path $appData 'settings.json'; $exe = 'C:\PowerPane\PowerPane.exe'
$script:fails = 0
function Check([string]$Name, [bool]$Ok, [string]$Detail) {
  $state = 'FAIL'; if ($Ok) { $state = 'PASS' } else { $script:fails++ }
  "$state  $Name  ($Detail)"
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
function Read-Settings { Get-Content $settingsPath -Raw | ConvertFrom-Json }

function Set-PaneActions([string[]]$Ids, [string]$Shows) {
  Start-Process $exe -ArgumentList '--exit' -Wait; Start-Sleep -Seconds 3
  $s = Read-Settings
  foreach ($sec in $s.sections) { $sec.visible = ($sec.type -eq 'quickactions' -or $sec.type -eq 'groups') }
  foreach ($a in $s.quickActions) { $a.enabled = ($Ids -contains $a.id) }
  [IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12))
  Start-Process $exe; Start-Sleep -Seconds 8
  Set-ExplorerMaximized; Start-Sleep -Seconds 2
  Wait-PaneShown $Shows
}
# The clipboard after a click on a copy row. -Unchanged is for a click that must copy nothing.
function Copied([string]$RowName, [switch]$Unchanged) {
  Set-Clipboard -Value 'sentinel'
  [void](Invoke-ClickName $RowName); Start-Sleep -Milliseconds 1500
  $deadline = (Get-Date).AddSeconds(15)
  do {
    $text = Get-Clipboard -Raw
    if ($Unchanged -or ($text -and $text -ne 'sentinel')) { break }
    Start-Sleep -Milliseconds 300
  } while ((Get-Date) -lt $deadline)
  $text
}
# Deletes a command's output files, clicks its row, and waits until the file it writes last has text.
function Run-Command([string]$RowName, [string]$LastFile, [int]$Sec = 30) {
  foreach ($f in 'args.txt', 'cwd.txt', 'batch.txt') { Remove-Item "$tools\$f" -ErrorAction SilentlyContinue }
  [void](Invoke-ClickName $RowName)
  $clock = [Diagnostics.Stopwatch]::StartNew()
  do { Start-Sleep -Milliseconds 300; $file = Get-Item -LiteralPath "$tools\$LastFile" -ErrorAction SilentlyContinue } while (-not ($file -and $file.Length -gt 0) -and $clock.Elapsed.TotalSeconds -lt $Sec)
  if ($clock.Elapsed.TotalSeconds -gt 5) { Write-Host ("NOTE  '{0}' took {1:N1} s to write {2}" -f $RowName, $clock.Elapsed.TotalSeconds, $LastFile) }
  Start-Sleep -Seconds 1   # The program closes its console window, which can cover the row.
}
function Read-Out([string]$File) { Get-Content -LiteralPath "$tools\$File" -ErrorAction SilentlyContinue }
function Shell-Window {
  $sh = New-Object -ComObject Shell.Application
  foreach ($w in $sh.Windows()) { if ($w.FullName -like '*explorer.exe') { return $w } }
}
function Go([string]$Path) { (Shell-Window).Navigate2($Path); Start-Sleep -Seconds 2 }
function Select-Items([string[]]$Names) {
  $doc = (Shell-Window).Document
  $first = $true
  foreach ($n in $Names) {
    $item = $doc.Folder.ParseName($n)
    if ($first) { $doc.SelectItem($item, 4); $doc.SelectItem($item, 1 + 8 + 16); $first = $false } else { $doc.SelectItem($item, 1) }
  }
  Start-Sleep -Milliseconds 500
}
function Clear-Selection {
  $doc = (Shell-Window).Document
  $any = $doc.Folder.Items().Item(0)
  $doc.SelectItem($any, 4); $doc.SelectItem($any, 0); Start-Sleep -Milliseconds 500
}
function Set-Text([string]$Name, [string]$Value) {
  $el = Find-Element $Name 5
  $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Value)
  Start-Sleep -Milliseconds 400
}
function Press([string]$Name) {
  $el = Find-Element $Name 5
  if (-not $el) { "not found: $Name"; return }
  $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
  Start-Sleep -Milliseconds 800
}

# ---- #189: defaults ----------------------------------------------------------------------------
$orig = 'copy-path','copy-path-quoted','copy-path-forward','copy-path-wsl','copy-markdown-link','new-text-file','new-markdown-file','new-dated-folder','open-terminal','open-vscode'
$s = Read-Settings
$wrong = @($s.quickActions | Where-Object { $_.enabled -ne ($orig -contains $_.id) } | ForEach-Object { $_.id })
Check 'only the original ten start on' ($wrong.Count -eq 0) "$($s.quickActions.Count) actions; wrong: $($wrong -join ',')"

# ---- #189: the ten -----------------------------------------------------------------------------
$ten = 'copy-folder-name','copy-parent-path','copy-file-url','copy-cd-powershell','new-powershell-script','new-readme','new-gitignore','open-powershell','open-wsl','pin-folder'
Set-PaneActions $ten 'Copy folder name'
$here = 'C:\Demo\Projects\Apollo'
Go $here
Save-Screen 'ten-actions'
Check 'Copy folder name' ((Copied 'Copy folder name') -eq 'Apollo') 'clipboard'
Check 'Copy parent folder path' ((Copied 'Copy parent folder path') -eq 'C:\Demo\Projects') 'clipboard'
Check 'Copy as file URL' ((Copied 'Copy as file URL') -eq 'file:///C:/Demo/Projects/Apollo') 'clipboard'
Check 'Copy PowerShell command' ((Copied 'Copy PowerShell change-directory command') -eq "Set-Location -LiteralPath 'C:\Demo\Projects\Apollo'") 'clipboard'

[void](Invoke-ClickName 'New PowerShell script'); Start-Sleep -Seconds 1
[void](Invoke-ClickName 'New PowerShell script'); Start-Sleep -Seconds 1
Check 'New PowerShell script, twice' ((Test-Path "$here\script.ps1") -and (Test-Path "$here\script (2).ps1")) 'second copy numbered'
[void](Invoke-ClickName 'New README'); Start-Sleep -Seconds 1
Check 'New README has the heading' ((Get-Content "$here\README.md" -Raw).Trim() -eq '# Apollo') 'file content'
[void](Invoke-ClickName 'New .gitignore'); Start-Sleep -Seconds 1
$ignored = Get-Content -LiteralPath "$here\.gitignore" -Raw
[void](Invoke-ClickName 'New .gitignore'); Start-Sleep -Seconds 1
Check 'New .gitignore never overwrites' (($ignored -match 'node_modules/') -and (Test-Path -LiteralPath "$here\.gitignore (2)")) 'second copy numbered'

$before = @(Get-Process powershell, pwsh -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
[void](Invoke-ClickName 'Open PowerShell here'); Start-Sleep -Seconds 4
$new = @(Get-Process powershell, pwsh -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id })
Save-Screen 'open-powershell'
Check 'Open PowerShell here starts one' ($new.Count -ge 1) "new processes: $($new.Count)"
$new | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

Check 'Open WSL here is hidden without a distribution' ($null -eq (Find-Element 'Open WSL here' 1)) 'no distribution in the sandbox'

# Pin a folder no tab holds yet, so the picker accepts it (#252 refuses a duplicate).
Go 'C:\Demo\Clients\Northwind'
$links = @(Get-ChildItem (Join-Path $appData 'Groups') -Recurse -Filter *.lnk).Count
# The app and its watchdog are both PowerPane.exe, so compare with the count before the pin.
$running = @(Get-Process PowerPane).Count
[void](Invoke-ClickName 'Pin this folder'); Start-Sleep -Seconds 4
Save-Screen 'pin-picker'
$pinButton = Find-Element 'Add' 5
Check 'Pin this folder opens the picker' ($null -ne $pinButton) 'found its Add button'
if ($pinButton) { "INFO picker button rect: $($pinButton.Current.BoundingRectangle) offscreen=$($pinButton.Current.IsOffscreen)" }
if ($pinButton -and $pinButton.Current.IsEnabled) { Press 'Add'; Start-Sleep -Seconds 3 }
elseif ($pinButton) { 'INFO Add is disabled; closing the picker so it cannot cover later rows'; Press 'Cancel'; Start-Sleep -Seconds 2 }
$after = @(Get-ChildItem (Join-Path $appData 'Groups') -Recurse -Filter *.lnk).Count
Check 'the pin is added' ($after -eq $links + 1) "shortcuts $links to $after"
Check 'the pin process exits with its picker' (@(Get-Process PowerPane).Count -eq $running) "processes: $running before, $(@(Get-Process PowerPane).Count) after"

# ---- #191: selection ---------------------------------------------------------------------------
$sel = 'copy-path','copy-selected-names','copy-selected-paths','copy-selected-quoted','copy-selected-forward','copy-selected-wsl','copy-selected-urls','copy-selected-markdown'
Set-PaneActions $sel 'Copy selected names'
Go $here
Select-Items 'notes.txt','plan.md'
Save-Screen 'selection'
$nl = "`r`n"
Check 'Copy selected names' ((Copied 'Copy selected names') -eq "notes.txt${nl}plan.md") 'clipboard'
Check 'Copy selected paths' ((Copied 'Copy selected paths') -eq "$here\notes.txt${nl}$here\plan.md") 'clipboard'
Check 'selection survives a click on the pane' ((Copied 'Copy selected names') -eq "notes.txt${nl}plan.md") 'second read'
Check 'Copy selected in quotes' ((Copied 'Copy selected paths in quotes') -eq "`"$here\notes.txt`"${nl}`"$here\plan.md`"") 'clipboard'
Check 'Copy selected forward' ((Copied 'Copy selected paths with forward slashes') -eq "C:/Demo/Projects/Apollo/notes.txt${nl}C:/Demo/Projects/Apollo/plan.md") 'clipboard'
Check 'Copy selected WSL' ((Copied 'Copy selected WSL paths') -eq "/mnt/c/Demo/Projects/Apollo/notes.txt${nl}/mnt/c/Demo/Projects/Apollo/plan.md") 'clipboard'
Check 'Copy selected URLs' ((Copied 'Copy selected as file URLs') -eq "file:///C:/Demo/Projects/Apollo/notes.txt${nl}file:///C:/Demo/Projects/Apollo/plan.md") 'clipboard'
Check 'Copy selected Markdown' ((Copied 'Copy selected as Markdown links') -eq "[notes.txt](<C:/Demo/Projects/Apollo/notes.txt>)${nl}[plan.md](<C:/Demo/Projects/Apollo/plan.md>)") 'clipboard'
Check 'Copy path copies the selection when files are selected' ((Copied 'Copy path') -eq "$here\notes.txt${nl}$here\plan.md") 'with files selected'

Clear-Selection
$clip = Copied 'Copy selected paths' -Unchanged
$msg = Find-Element 'Nothing selected' 15
Save-Screen 'nothing-selected'
if ($msg) { $clip = Get-Clipboard -Raw }   # The row has answered by now, so a copy would show.
Check 'nothing selected leaves the clipboard alone' ($clip -eq 'sentinel') "clipboard: $clip"
Check 'nothing selected says so in the row' ($null -ne $msg) 'row text'

# The trap that made these separate rows: going up selects the folder you came from.
Go 'C:\Demo\Projects\Apollo'
Send-ExplorerKeys '%{UP}'; Start-Sleep -Seconds 2
$selectedAfterUp = (Shell-Window).Document.SelectedItems().Count
"INFO items selected after going up: $selectedAfterUp"
Check 'after going up, Copy path is the folder on screen' ((Copied 'Copy path') -eq 'C:\Demo\Projects') "selected after up: $selectedAfterUp"

# ---- #190: custom commands through the Settings page -------------------------------------------
$tools = 'C:\Temp190'; New-Item -ItemType Directory -Force $tools | Out-Null
Set-Content "$tools\argdump.ps1" @'
$args | Set-Content -LiteralPath C:\Temp190\args.txt
(Get-Location).Path | Set-Content -LiteralPath C:\Temp190\cwd.txt
'@
Set-Content "$tools\hello.cmd" "@echo %CD%> C:\Temp190\batch.txt"

[void](Invoke-ClickName 'Settings'); Start-Sleep -Seconds 3
Press 'Quick actions'; Start-Sleep -Seconds 2
Set-Text 'Custom command name' 'Demo list'
Set-Text 'Custom command template' 'cmd /c echo {path}'
$add = Find-Element 'Add custom command' 3
Check 'editor refuses cmd with a placeholder' (-not $add.Current.IsEnabled) 'Add is disabled'
Save-Screen 'editor-refused'
Set-Text 'Custom command template' '%COMSPEC% /c echo {path}'
$add = Find-Element 'Add custom command' 3
Check 'editor refuses %COMSPEC% with a placeholder' (-not $add.Current.IsEnabled) 'Add is disabled'
Set-Text 'Custom command template' "powershell -NoProfile -ExecutionPolicy Bypass -File $tools\argdump.ps1 {paths}"
$add = Find-Element 'Add custom command' 3
Check 'editor accepts a direct program' ($add.Current.IsEnabled) 'Add is enabled'
Save-Screen 'editor-preview'
Press 'Add custom command'; Start-Sleep -Seconds 2

Set-Text 'Custom command name' 'Batch demo'
Set-Text 'Custom command template' "$tools\hello.cmd"
Press 'Add custom command'; Start-Sleep -Seconds 2
Set-Text 'Custom command name' 'Missing demo'
Set-Text 'Custom command template' 'nosuchtool-190 {path}'
Press 'Add custom command'; Start-Sleep -Seconds 3
Save-Screen 'custom-rows'

$s = Read-Settings
Check 'three commands are stored' (@($s.customCommands).Count -eq 3) "count: $(@($s.customCommands).Count)"
Check 'a new command starts on' (@($s.quickActions | Where-Object { $_.id -like 'custom:*' -and $_.enabled }).Count -eq 3) 'quickActions entries'

# Names that would break a command line built by string pasting.
$hostile = 'C:\Demo\R&D x;y 100%PATH%'
[void][IO.Directory]::CreateDirectory($hostile)
$one = "a&calc it's.txt"; $two = 'b^c $HOME.txt'
foreach ($n in $one, $two) { Set-Content -LiteralPath (Join-Path $hostile $n) 'demo' }
Go $hostile
Select-Items $one, $two
$calcBefore = @(Get-Process calc*, CalculatorApp -ErrorAction SilentlyContinue).Count
Run-Command 'Demo list' 'cwd.txt'
$got = @(Read-Out 'args.txt')
$want = @((Join-Path $hostile $one), (Join-Path $hostile $two))
Check 'each hostile path arrives as one argument' (($got.Count -eq 2) -and ($got[0] -ceq $want[0]) -and ($got[1] -ceq $want[1])) ($got -join ' | ')
Check 'the command starts in the folder' ((Read-Out 'cwd.txt') -eq $hostile) (Read-Out 'cwd.txt')
Check 'no calculator started' (@(Get-Process calc*, CalculatorApp -ErrorAction SilentlyContinue).Count -eq $calcBefore) 'process count unchanged'

Clear-Selection
Run-Command 'Demo list' 'cwd.txt'
Check 'with nothing selected, {paths} is the folder' ((Read-Out 'args.txt') -eq $hostile) (Read-Out 'args.txt')

Go $here
Run-Command 'Batch demo' 'batch.txt'
Check 'a batch file with no placeholder runs in the folder' ((Test-Path "$tools\batch.txt") -and ((Get-Content "$tools\batch.txt").Trim() -eq $here)) "$(Get-Content "$tools\batch.txt" -ErrorAction SilentlyContinue)"

[void](Invoke-ClickName 'Missing demo'); Start-Sleep -Seconds 1
$missing = Find-Element 'Program not found: nosuchtool-190' 15
Save-Screen 'program-not-found'
Check 'a missing program says so in the row' ($null -ne $missing) 'row text'

# A pinned row's submenu has custom commands, and no selection or pin actions.
[void](Invoke-ClickName 'Apollo' -Right); Start-Sleep -Seconds 1
[void](Invoke-ClickName 'Quick actions'); Start-Sleep -Seconds 1
Save-Screen 'pinned-submenu'
# The pane shows the same names, so a lookup by name proves nothing here. Read the screenshot.
Close-Menu; Start-Sleep -Seconds 1

# Edit and delete.
[void](Invoke-ClickName 'Settings'); Start-Sleep -Seconds 3
Press 'Quick actions'; Start-Sleep -Seconds 2
Press 'Edit Demo list'; Start-Sleep -Seconds 1
Set-Text 'Custom command name' 'Renamed demo'
Press 'Save changes to the custom command'; Start-Sleep -Seconds 3
Check 'an edit reaches the pane' ($null -ne (Find-Element 'Renamed demo' 3)) 'row name'
Press 'Delete Missing demo'; Start-Sleep -Seconds 1
Save-Screen 'delete-confirm'
Press 'Delete'; Start-Sleep -Seconds 3
$s = Read-Settings
Check 'delete removes the command' (@($s.customCommands | Where-Object { $_.name -eq 'Missing demo' }).Count -eq 0) "count: $(@($s.customCommands).Count)"

# ---- #196: the adversarial review's two high findings ------------------------------------------
# A selected item with no place on disk must stop the command, not point it at the folder.
# The control comes first: without it, "no args file" would also pass for a row that was never clicked.
Go $here
Select-Items 'notes.txt'
Run-Command 'Renamed demo' 'cwd.txt'
Check 'control: the row runs on a readable selection' ((Read-Out 'args.txt') -eq "$here\notes.txt") "args: $(Read-Out 'args.txt')"
Remove-Item "$tools\args.txt" -ErrorAction SilentlyContinue
Go 'shell:AppsFolder'; Start-Sleep -Seconds 3
$doc = (Shell-Window).Document
$app = $doc.Folder.Items().Item(0)
"virtual item: $($app.Name) path: $($app.Path)"
$doc.SelectItem($app, 1 + 4 + 8 + 16); Start-Sleep -Milliseconds 800
[void](Invoke-ClickName 'Renamed demo'); Start-Sleep -Seconds 1
$could = Find-Element 'Could not read the selection' 15
Save-Screen 'selection-unreadable'
Check 'an unreadable selection says so in the row' ($null -ne $could) 'row text'
Start-Sleep -Seconds 4
Check 'an unreadable selection runs nothing' (-not (Test-Path "$tools\args.txt")) "args: $(Read-Out 'args.txt')"

# A stored template can skip the editor, through a hand edit or an old backup.
Go $hostile
Select-Items $one, $two
Start-Process $exe -ArgumentList '--exit' -Wait; Start-Sleep -Seconds 3
$s = Read-Settings
foreach ($c in $s.customCommands) { if ($c.name -eq 'Renamed demo' -or $c.name -eq 'Batch demo') { $c.template = '%COMSPEC% /c echo {path}'; $c.name = 'Comspec demo'; break } }
[IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12))
Start-Process $exe; Start-Sleep -Seconds 8
Set-ExplorerMaximized; Start-Sleep -Seconds 2
Wait-PaneShown 'Comspec demo'
Select-Items $one, $two
$calcBefore = @(Get-Process calc*, CalculatorApp -ErrorAction SilentlyContinue).Count
$cmdBefore = @(Get-Process cmd -ErrorAction SilentlyContinue).Count
# Without this check, the two below also passed when the row was never found (2026-12-24).
Check 'control: the stored %COMSPEC% row is there to click' ([bool](Invoke-ClickName 'Comspec demo')) 'row found'
Start-Sleep -Seconds 1
Save-Screen 'comspec-refused'
Start-Sleep -Seconds 3
Check 'a stored %COMSPEC% template starts nothing' (@(Get-Process calc*, CalculatorApp -ErrorAction SilentlyContinue).Count -eq $calcBefore) 'no calculator'
Check 'a stored %COMSPEC% template starts no cmd' (@(Get-Process cmd -ErrorAction SilentlyContinue).Count -eq $cmdBefore) "cmd $cmdBefore before"

Save-Screen 'final'
"FAILS=$script:fails"
