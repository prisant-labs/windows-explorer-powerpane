# Checks the rules in common\ that both runners trust, on sample text: how a suite list is read, how a
# job's log is scored, which app log belongs to which job, what the app-log summary counts, how a list
# is split into parts, and what makes the parts pass. For that last one it also runs ci\merge-shards.ps1
# on sample folders. It starts no app, loads nothing from kit\, and never looks at the desktop, so it is
# safe on any machine.
# It writes only to its own folder under the system temp folder.
#
# run-suite.ps1 and the UI workflows call it first, so a broken rule stops a run in a second instead of
# after an hour. It is not part of build-and-test, which gets no UI step.
#   pwsh -File tests\ui\common\selftest.ps1
# Exits 1 and lists every case that failed.
param()
$ErrorActionPreference = 'Stop'
$ui = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'suite-list.ps1')
. (Join-Path $PSScriptRoot 'app-log.ps1')

$script:Cases = 0
$script:Misses = New-Object System.Collections.Generic.List[string]
function Test-Case([string]$What, [bool]$Ok, [string]$Detail) {
    $script:Cases++
    if (-not $Ok) { $script:Misses.Add($(if ($Detail) { "$What ($Detail)" } else { $What })) }
}
# The message an action throws, or '' when it does not throw.
function Get-Thrown([scriptblock]$Action) {
    try { & $Action | Out-Null; return '' } catch { return $_.Exception.Message }
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ('ui-selftest-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Force (Join-Path $temp 'jobs') | Out-Null
    foreach ($name in 'tabs', 'settings', 'edges', 'style') { Set-Content (Join-Path $temp "jobs\$name.ps1") '# sample' }
    $sampleCi = Join-Path $temp 'ci.txt'
    $sampleSuite = Join-Path $temp 'suite.txt'
    Set-Content $sampleCi @(
        '# a note', '',
        'tabs     | jobs\tabs.ps1     | 150',
        'settings | jobs\settings.ps1 | 360 | - | - | slow .+ \(measured \d+ ms\)')
    Set-Content $sampleSuite @(
        'tabs     | jobs\tabs.ps1     | 150 | BROKEN|LOST | ^same\s',
        'settings | jobs\settings.ps1 | 360',
        'edges    | jobs\edges.ps1    | 400 | - | - | left edge: one sample',
        'style    | jobs\style.ps1    | 200')

    # The notes a runner repeats beside a verdict, and that they leave the verdict alone.
    $noted = @('PASS  one', 'NOTE  the pointer was moved from outside during a drag: left at 1,2, found at 3,4',
        '  NOTE  waited 14.5 s more for the pane: found', 'waited 0.1 s more for the pane: found',
        'NOTE  the job file was still in use, so the job started 1.5 s late: in use', 'NOTE  something else', 'RESULT: PASS') -join "`r`n"
    $notes = @(Get-RunNotes $noted)
    Test-Case 'a runner repeats the pointer note, a long wait and a late start, and nothing else' ($notes.Count -eq 3 -and $notes[0] -like '*during a drag*' -and $notes[1] -like 'NOTE  waited 14.5 s*' -and $notes[2] -like 'NOTE  the job file*') ($notes -join ' / ')
    Test-Case 'a log without notes, or an empty one, gives none' (@(Get-RunNotes 'PASS  one').Count -eq 0 -and @(Get-RunNotes '').Count -eq 0)
    $plain = [pscustomobject]@{ FailPattern = ''; PassPattern = ''; KnownPattern = '' }
    $v = Get-Verdict $noted $plain
    Test-Case 'notes never change a verdict' ($v.Verdict -eq 'PASS' -and $v.Passes -eq 1 -and $v.Fails -eq 0) "$($v.Verdict) $($v.Passes)/$($v.Fails)"

    # The list reader.
    $all = Read-SuiteList $sampleCi $temp $null
    Test-Case 'a list without -Only gives every job in order' (($all.Name -join ',') -eq 'tabs,settings') ($all.Name -join ',')
    Test-Case 'a "-" column is empty and the known pattern is read' ($all[1].FailPattern -eq '' -and $all[1].KnownPattern -like 'slow*')
    $first = @(Read-SuiteList $sampleSuite $temp $null)[0]
    Test-Case 'a pattern keeps its own "|"' ($first.FailPattern -eq 'BROKEN|LOST' -and $first.PassPattern -eq '^same\s') $first.FailPattern
    $some = @(Read-SuiteList $sampleSuite $temp @('style, tabs'))
    Test-Case '-Only takes one comma list and keeps the order of the suite list' (($some.Name -join ',') -eq 'tabs,style') ($some.Name -join ',')
    $thrown = Get-Thrown { Read-SuiteList $sampleSuite $temp @('tabs,typo') }
    Test-Case 'an unknown job name beside a known one stops the run and is named' ($thrown -like '*typo*') "threw '$thrown'"
    $thrown = Get-Thrown { Read-SuiteList $sampleSuite $temp @('typo') }
    Test-Case 'an unknown job name alone stops the run and is named' ($thrown -like '*typo*') "threw '$thrown'"
    Test-Case 'an -Only that names nothing stops the run' ((Get-Thrown { Read-SuiteList $sampleSuite $temp @(' , ') }) -ne '')
    foreach ($list in 'suite.txt', 'ci.txt') {
        $thrown = Get-Thrown { Read-SuiteList (Join-Path $ui $list) $ui $null }
        Test-Case "$list can be read" ($thrown -eq '') $thrown
    }

    # A probe on the runner: chosen jobs, repeated, that need not be in ci.txt yet.
    $probe = @(Read-ProbeList $sampleCi $sampleSuite $temp @('edges,settings'))
    Test-Case 'a probe runs the jobs it was given, in that order' (($probe.Name -join ',') -eq 'edges,settings') ($probe.Name -join ',')
    Test-Case 'a probed job outside ci.txt has no known pattern' ($probe[0].KnownPattern -eq '' -and $probe[0].Timeout -eq 400) $probe[0].KnownPattern
    Test-Case 'so a failure the Sandbox accepts fails the probe' ((Get-Verdict "FAIL  left edge: one sample`r`nRESULT: FAIL 1" $probe[0]).Verdict -eq 'FAIL')
    Test-Case 'a probed job in ci.txt keeps the line it has there' ($probe[1].KnownPattern -like 'slow*') $probe[1].KnownPattern
    $probe = @(Read-ProbeList $sampleCi $sampleSuite $temp @('tabs'))
    Test-Case 'ci.txt is read before suite.txt' ($probe.Count -eq 1 -and $probe[0].FailPattern -eq '') $probe[0].FailPattern
    $thrown = Get-Thrown { Read-ProbeList $sampleCi $sampleSuite $temp @('tabs,typo') }
    Test-Case 'a probe stops at an unknown job name and names it' ($thrown -like '*typo*') "threw '$thrown'"
    foreach ($none in @($null, @(''), @(' , '))) {
        Test-Case 'a probe without a job name stops, instead of running every job' ((Get-Thrown { Read-ProbeList $sampleCi $sampleSuite $temp $none }) -ne '')
    }
    $probe = @(Expand-SuiteRepeat (Read-ProbeList $sampleCi $sampleSuite $temp @('tabs,style')) 3)
    Test-Case 'each repeat is a row of its own' (($probe.Name -join ',') -eq 'tabs #1,tabs #2,tabs #3,style #1,style #2,style #3') ($probe.Name -join ',')
    Test-Case 'a repeat runs the same script' (@($probe | Where-Object { $_.File -like '*tabs.ps1' }).Count -eq 3)
    Test-Case 'one repeat keeps the plain name' ((@(Expand-SuiteRepeat $all 1).Name -join ',') -eq 'tabs,settings')
    Test-Case 'a file name holds no "#" and no space' ((Get-JobTag 2 'tabs #2') -eq '02-tabs-2') (Get-JobTag 2 'tabs #2')
    Test-Case 'a plain job keeps its file name' ((Get-JobTag 7 'settings') -eq '07-settings') (Get-JobTag 7 'settings')
    $rows = @([pscustomobject]@{ Verdict = 'PASS' }, [pscustomobject]@{ Verdict = 'FAIL' }, [pscustomobject]@{ Verdict = 'PASS' })
    Test-Case 'one failed repeat fails the run' ((Get-SuiteOverall $rows) -eq 'FAIL (1 of 3 jobs)') (Get-SuiteOverall $rows)

    # The verdict rules.
    $plain = [pscustomobject]@{ FailPattern = ''; PassPattern = ''; KnownPattern = '' }
    $known = [pscustomobject]@{ FailPattern = ''; PassPattern = ''; KnownPattern = 'one sample' }
    $dialog = [pscustomobject]@{ FailPattern = 'DRIFT'; PassPattern = '^same '; KnownPattern = '' }
    $errorRecord = "    + CategoryInfo          : NotSpecified`r`n    + FullyQualifiedErrorId : Sample"
    foreach ($c in @(
        @('RESULT: PASS passes',                   $plain,  "PASS  a`r`nRESULT: PASS", 'PASS'),
        @('RESULT: fails=0 passes',                $plain,  "PASS  a`r`nRESULT: fails=0", 'PASS'),
        @('RESULT: fails=2 fails',                 $plain,  "PASS  a`r`nRESULT: fails=2", 'FAIL'),
        @('a FAIL line fails',                     $plain,  "PASS  a`r`nFAIL  b", 'FAIL'),
        @('only a known failure passes',           $known,  "PASS  a`r`nFAIL  one sample`r`nRESULT: FAIL 1", 'PASS'),
        @('a known failure beside a real one fails', $known, "FAIL  one sample`r`nFAIL  b`r`nRESULT: FAIL 2", 'FAIL'),
        @('a known failure fails without its pattern', $plain, "PASS  a`r`nFAIL  one sample`r`nRESULT: FAIL 1", 'FAIL'),
        @('a fail pattern fails',                  $dialog, "same a`r`nDRIFT 4 px", 'FAIL'),
        @('a pass pattern passes',                 $dialog, 'same a', 'PASS'),
        @('a pass with error records is ERRORS',   $plain,  "PASS  a`r`n$errorRecord`r`nRESULT: PASS", 'ERRORS'),
        @('a log with no result is NO VERDICT',    $plain,  'hello', 'NO VERDICT'))) {
        $v = Get-Verdict $c[2] $c[1]
        Test-Case "verdict: $($c[0])" ($v.Verdict -eq $c[3]) "read $($v.Verdict)"
    }
    $rows = @([pscustomobject]@{ Verdict = 'PASS' }, [pscustomobject]@{ Verdict = 'TIMEOUT' })
    Test-Case 'a timeout fails the suite' ((Get-SuiteOverall $rows) -eq 'FAIL (1 of 2 jobs)') (Get-SuiteOverall $rows)
    Test-Case 'all passes pass the suite' ((Get-SuiteOverall @($rows[0])) -eq 'PASS (1 jobs)') (Get-SuiteOverall @($rows[0]))

    # Windows PowerShell writes a job's redirected output as UTF-16.
    $utf16 = Join-Path $temp 'job.log'
    $utf8 = Join-Path $temp 'job-kept.log'
    [IO.File]::WriteAllText($utf16, "PASS  caf$([char]0xE9)`r`nRESULT: PASS`r`n", [Text.Encoding]::Unicode)
    # A job that timed out may still hold its log open for writing.
    $held = New-Object IO.FileStream($utf16, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::Read)
    try { $thrown = Get-Thrown { Copy-LogAsUtf8 $utf16 $utf8 } } finally { $held.Dispose() }
    Test-Case 'a job log that is still open can be kept' ($thrown -eq '') $thrown
    $bytes = if (Test-Path $utf8) { [IO.File]::ReadAllBytes($utf8) } else { @() }
    Test-Case 'a job log is kept as UTF-8, so a plain search finds its lines' ($bytes.Count -gt 0 -and $bytes -notcontains 0)
    Test-Case 'with the same text' ((Get-Content $utf8 -Raw -Encoding UTF8 -ErrorAction SilentlyContinue) -eq (Get-Content $utf16 -Raw))

    # The app's logs, one folder per job.
    $exchange = Join-Path $temp 'out'
    $run = Join-Path $temp 'run'
    $latest = Join-Path $exchange 'app-logs-latest'
    New-Item -ItemType Directory -Force $exchange, $run | Out-Null
    function Set-SampleLatest([string]$Text) {
        New-Item -ItemType Directory -Force $latest | Out-Null
        Set-Content (Join-Path $latest 'debug.log') $Text
        Set-Content (Join-Path $latest 'events.log') $Text
    }
    Set-SampleLatest 'first job'
    $said = @(Receive-AppLogs $exchange $run '01-tabs' '')
    $kept = Join-Path $run 'app-logs\01-tabs\debug.log'
    Test-Case 'the saved logs move to a folder named for the job that ended' ((Test-Path $kept) -and (Get-Content $kept) -eq 'first job') "$said"
    Test-Case 'events.log moves with debug.log' (Test-Path (Join-Path $run 'app-logs\01-tabs\events.log'))
    Test-Case 'the saved logs are gone afterwards, so no other job can get them' (-not (Test-Path $latest))
    Test-Case 'a move that worked prints nothing' ($said.Count -eq 0) "$said"
    $said = @(Receive-AppLogs $exchange $run '02-settings' '')
    Test-Case 'a job whose logs were never saved reads "no log collected"' ("$said" -like '*no log collected*02-settings*') "$said"
    Test-Case 'and gets no folder' (-not (Test-Path (Join-Path $run 'app-logs\02-settings')))
    Set-SampleLatest 'logs of a half-finished reset'
    $said = @(Receive-AppLogs $exchange $run '03-edges' 'the reset after it timed out')
    Test-Case 'a job whose logs were lost says why' ("$said" -like '*no log collected*03-edges*the reset after it timed out*') "$said"
    Test-Case 'and leaves nothing for the next job to pick up' (-not (Test-Path $latest) -and -not (Test-Path (Join-Path $run 'app-logs\03-edges')))
    Set-SampleLatest 'logs of an earlier job'
    Set-Content (Join-Path $latest 'old-logs.txt') 'could not be deleted'
    $said = @(Receive-AppLogs $exchange $run '03-style' '')
    Test-Case 'old logs that the kit could not delete are not filed under the next job' ("$said" -like '*no log collected*03-style*' -and
        -not (Test-Path (Join-Path $run 'app-logs\03-style'))) "$said"
    # Which jobs lose their logs. A Sandbox is restarted after a timeout, and a hosted runner never is.
    foreach ($c in @(
        @('job', $true, $true, $true), @('reset', $true, $true, $true), @('save', $true, $true, $true),
        @('job', $true, $false, $false), @('reset', $true, $false, $false), @('save', $true, $false, $false),
        @('job', $false, $true, $false), @('reset', $false, $true, $false), @('save', $false, $true, $false))) {
        $why = Get-AppLogLoss $c[0] $c[1] $c[2]
        Test-Case "log lost: $($c[0]), timed out $($c[1]), restarts $($c[2])" (($why -ne '') -eq $c[3]) "said '$why'"
    }
    # A last job that timed out in the Sandbox. The logs there now are older, and must not become its own.
    Set-SampleLatest 'logs of an earlier job'
    $said = @(Receive-AppLogs $exchange $run '04-style' (Get-AppLogLoss 'job' $true $true))
    $row = @(Format-AppLogSummary (Read-AppLogs $run @('04-style'))) | Select-Object -Last 1
    Test-Case 'a last job that timed out in the Sandbox has no log' ("$said" -like '*no log collected*04-style*' -and $row -like '| 04-style | no log collected |*') "$said / $row"
    Set-SampleLatest 'logs of the job that timed out'
    $said = @(Receive-AppLogs $exchange $run '05-style' (Get-AppLogLoss 'job' $true $false))
    Test-Case 'a job that timed out on the runner keeps its log' ((Test-Path (Join-Path $run 'app-logs\05-style\debug.log')) -and $said.Count -eq 0) "$said"
    Set-SampleLatest 'logs from before a restart'
    Clear-LatestAppLogs $exchange
    Test-Case 'a restart empties the saved logs' (-not (Test-Path $latest))
    Test-Case 'emptying them twice is harmless' ((Get-Thrown { Clear-LatestAppLogs $exchange }) -eq '')

    # The app-log summary. Each line is one the app writes, or will write once the log gaps (#375) and the
    # dead clicks (#373) are done. "A" and "B" stand for two sessions of the app in one log.
    $script:SampleSecond = 0
    function Write-SampleLog([string]$Name, [string[]]$Lines, [string]$File = 'debug.log') {
        $folder = Join-Path $run "app-logs\$Name"
        New-Item -ItemType Directory -Force $folder | Out-Null
        $text = foreach ($line in $Lines) {
            $script:SampleSecond++
            if ($line -match '^(A|B) (INFO |ERROR|EVENT) (.*)$') {
                '2026-01-01 10:00:{0:00}.000 [{1}] {{{2}}} {3}' -f ($script:SampleSecond % 60), $Matches[2], ($Matches[1] * 8), $Matches[3]
            } else { $line }
        }
        [IO.File]::WriteAllLines((Join-Path $folder $File), [string[]]@($text))
        return $folder
    }
    $started = 'A INFO  [ui] freeze watch started: limit 500 ms, tick 250 ms'
    $exited = 'A INFO  [ui] at exit: worst answer 340 ms, freezes 0, not written 0, voided 1, pings 2210'

    $lines = @(
        'A INFO  PowerPane starting. args=[]',
        'A INFO  task on PowerPaneWorker ran 812 ms; 0 waiting',
        'A INFO  task on PowerPaneWorker ran 7221 ms; 1 waiting; job recent-query',
        'A EVENT [strip] appeared cabinet=A1 offset=220 pane=220',
        'A EVENT [strip] survived cabinet=A1 offset=220 widthChanges=3',
        'A EVENT [strip] gone cabinet=A1 viewChanged=True offsetNow=0 pane=220',
        "A EVENT [navigate] no Explorer window matched hwnd A1, so 'C:\Demo\Projects' was not opened in place.",
        'A EVENT [navigate] no Explorer window matched hwnd A1 in two complete reads (3 entries).',
        "A EVENT [navigate] the list of Explorer windows could not be read (1 of 3 entries), so 'C:\Demo\Projects' was not opened in place.",
        "A EVENT [navigate] window A1 closed before 'C:\Demo\Projects' could open in it.",
        "A EVENT [navigate] Navigate2 failed for 'C:\Demo\Projects' :: System.Exception: sample",
        '   at Sample.Method()',
        "A EVENT [navigate] in-place navigation failed for 'C:\Demo\Projects' :: System.Exception: sample",
        "A EVENT [navigate] opened 'C:\Demo\Projects' in a new window instead.",
        "A EVENT [navigate] opening 'C:\Demo\Projects' in a new window failed :: System.Exception: the file could not be read",
        "A EVENT [navigate] a new window for 'C:\Demo\Projects' was opened a moment ago, so this click opened no other.",
        'A EVENT [navigate] the title of Explorer window A1 names none of its tabs uniquely, so the tab on top was taken as the active one. Logged once per session.',
        'A EVENT [glitch] the sample dialog B2 moved its controls back 13 times in under 1.5 s, so it was handed to the beside follower.',
        'A EVENT [glitch] the sample dialog B2 ran its own layout over the inside pane (no recorded action), so it was handed to the beside follower and that app''s later dialogs skip the inside attempt for the rest of this session. route=count passes=13 putBack=26 most=4/18 sized=13 size=1024x700..1024x724 span=1402ms pane=257 refits=1 sinceAttach=19.4s',
        'A EVENT [glitch] the sample dialog B3 changed width under the inside pane, so this dialog alone was handed to the beside follower. route=position passes=0 putBack=0 most=2/18 sized=0 size=900x700..900x700 span=0ms pane=220 refits=3 sinceAttach=4.0s',
        'A EVENT [glitch] the sample dialog B4 closed on the folder path',
        'B EVENT [glitch] the sample dialog B3 changed width under the inside pane, so this dialog alone was handed to the beside follower.',
        'A ERROR background work failed on PowerPaneWorker :: System.Exception: sample',
        '  inner -> System.Exception: [ERROR] sample',
        'A INFO  a line that only mentions [ERROR] and [crash]',
        'A EVENT [crash] unhandled exception on a background thread :: System.Exception: sample')
    $folder = Write-SampleLog '01-counts' $lines
    # Log.Event writes each event to both files, so events.log must not be read as well.
    Write-SampleLog '01-counts' @($lines | Where-Object { $_ -like 'A EVENT*' }) 'events.log' | Out-Null
    $c = Read-AppLog $folder
    Test-Case 'slow jobs are counted, with and without a job name' ($c.SlowJobs.Count -eq 2 -and $c.SlowJobs[0].Name -eq '' -and
        $c.SlowJobs[1].Ms -eq 7221 -and $c.SlowJobs[1].Lane -eq 'PowerPaneWorker' -and $c.SlowJobs[1].Name -eq 'recent-query') "$($c.SlowJobs)"
    Test-Case 'strips are counted by what happened' ("$($c.StripsAppeared) $($c.StripsGone) $($c.StripsSurvived)" -eq '1 1 1')
    Test-Case 'the failed navigations are counted, each once' ($c.FailedNavigations -eq 6) $c.FailedNavigations
    Test-Case 'a new window that failed or was not repeated is no rescue' ($c.RescuedClicks -eq 1) $c.RescuedClicks
    # B3 counts once in each session, because Windows can use a window handle again.
    Test-Case 'a dialog that two places report is one hand-off, in each session' ($c.HandOffs -eq 3) $c.HandOffs
    Test-Case 'errors and crashes are counted by level and category, not by text' ("$($c.Errors) $($c.Crashes)" -eq '1 1') "$($c.Errors) $($c.Crashes)"

    # Freezes. A live line without its end line is the only trace of a freeze the job ended in.
    function Get-FreezeText($Log) { ($Log.Freezes | ForEach-Object { "$($_.Ms)/$($_.Step)/$($_.Ended)" }) -join ' ' }
    $f = Read-AppLog (Write-SampleLog '02-ended' @($started,
        'A EVENT [ui] the UI thread did not answer for 640 ms, step settings-open',
        'A EVENT [ui] the UI thread has not answered for 2010 ms so far, step layout',
        'A EVENT [ui] the UI thread did not answer for 2900 ms, step layout', $exited))
    Test-Case 'a freeze with a live line and an end line counts once' ((Get-FreezeText $f) -eq '640/settings-open/True 2900/layout/True') (Get-FreezeText $f)
    $f = Read-AppLog (Write-SampleLog '03-open' @($started,
        'A EVENT [ui] the UI thread has not answered for 2010 ms so far, step layout',
        'B INFO  [ui] freeze watch started: limit 500 ms, tick 250 ms',
        'B EVENT [ui] the UI thread did not answer for 700 ms, step none',
        'B EVENT [ui] the UI thread has not answered for 2020 ms so far, step dialog-attach',
        'B EVENT [ui] the UI thread has not answered for 2030 ms so far, step pane-attach'))
    $text = Get-FreezeText $f
    Test-Case 'a live line without an end line of its own session did not end' (@($f.Freezes).Count -eq 4 -and $text -like '*2010/layout/False*' -and
        $text -like '*700/none/True*' -and $text -like '*2020/dialog-attach/False*' -and $text -like '*2030/pane-attach/False*') $text
    Write-SampleLog '04-rolled' @($started, 'A EVENT [ui] the UI thread has not answered for 2010 ms so far, step layout') 'debug.log.1' | Out-Null
    $f = Read-AppLog (Write-SampleLog '04-rolled' @('A EVENT [ui] the UI thread did not answer for 2900 ms, step layout', $exited))
    Test-Case 'a log that rolled is read from its oldest part' ((Get-FreezeText $f) -eq '2900/layout/True') (Get-FreezeText $f)
    Write-SampleLog '05-calm' @($started, $exited) | Out-Null
    Write-SampleLog '06-nopings' @($started, ($exited -replace 'pings 2210', 'pings 0')) | Out-Null
    Write-SampleLog '07-noexit' @($started) | Out-Null
    Write-SampleLog '07-nostart' @($exited) | Out-Null
    Write-SampleLog '08-eventsonly' @('A EVENT [strip] appeared cabinet=A1') 'events.log' | Out-Null
    Write-SampleLog '09-empty' @() | Out-Null

    # The table.
    $names = '01-counts', '02-ended', '03-open', '05-calm', '06-nopings', '07-noexit', '07-nostart', '08-eventsonly', '09-empty', '10-missing'
    $table = @(Format-AppLogSummary (Read-AppLogs $run $names))
    function Get-Cells([string]$Name) {
        $row = @($table | Where-Object { $_ -like "| $Name |*" })
        if ($row.Count -ne 1) { return @("$($row.Count) rows for $Name") }
        return @($row[0].Trim('|').Split('|') | ForEach-Object { $_.Trim() })
    }
    Test-Case 'the table shows a slow job by name' ((Get-Cells '01-counts')[1] -like '2: 7221 ms recent-query*') (Get-Cells '01-counts')[1]
    Test-Case 'a counted freeze shows its step' ((Get-Cells '02-ended')[2] -like '2: *640 ms settings-open*') (Get-Cells '02-ended')[2]
    Test-Case 'a freeze that did not end says so, and no missing exit line hides it' ((Get-Cells '03-open')[2] -like '4: *2010 ms layout, did not end*') (Get-Cells '03-open')[2]
    Test-Case 'a measured job without a freeze reads 0' ((Get-Cells '05-calm')[2] -eq '0') (Get-Cells '05-calm')[2]
    foreach ($name in '01-counts', '06-nopings', '07-noexit', '07-nostart') {
        $cell = (Get-Cells $name)[2]
        Test-Case "freezes that were not measured read n/a ($name)" ($cell -eq 'n/a') $cell
    }
    foreach ($name in '08-eventsonly', '09-empty', '10-missing') {
        $cells = Get-Cells $name
        Test-Case "a missing log reads 'no log collected', never zero ($name)" ($cells[1] -eq 'no log collected' -and $cells -notcontains '0') ($cells -join ' / ')
    }

    # The summary is a report. Nothing in it may change a run's result.
    $summary = Join-Path $run 'summary.md'
    $step = Join-Path $run 'step.md'
    Set-Content $summary '# Sample run'
    $said = @(Add-AppLogSummary { Read-AppLogs $run $names } @($summary, $step, ''))
    Test-Case 'the table is added to every summary' ((Get-Content $summary -Raw) -like '# Sample run*| 02-ended |*' -and (Get-Content $step -Raw) -like '*| 02-ended |*')
    Test-Case 'adding it prints nothing' ($said.Count -eq 0) "$said"
    $before = Get-Content $summary -Raw
    $overall = Get-SuiteOverall @([pscustomobject]@{ Verdict = 'PASS' })
    foreach ($broken in @({ throw "broken`r`nreader" }, { Get-Item (Join-Path $run 'nothing-here') }, { $overall = 'FAIL'; $global:LASTEXITCODE = 3; throw 'broken' })) {
        # Continue is PowerShell's own default, so the function must not rely on a caller that sets Stop.
        $script:Said = @(); $thrown = Get-Thrown { $ErrorActionPreference = 'Continue'; $script:Said = @(Add-AppLogSummary $broken @($summary)) }
        $said = $script:Said
        Test-Case 'a broken reader never stops the run' ($thrown -eq '') $thrown
        Test-Case 'a broken reader prints one line' ($said.Count -eq 1 -and "$said" -notmatch '[\r\n]') "$said"
        Test-Case 'a broken reader leaves the verdict alone' ($overall -eq 'PASS (1 jobs)') $overall
    }
    Test-Case 'a broken reader leaves the summary alone' ((Get-Content $summary -Raw) -eq $before)

    # The parts of the ui-smoke workflow. A list is split into unbroken parts by its timeout column.
    function New-SampleJobs([int[]]$Timeouts) {
        $i = 0
        foreach ($t in $Timeouts) { $i++; [pscustomobject]@{ Name = "job$i"; Timeout = $t } }
    }
    function Get-PartNames($Jobs, [int]$Of) {
        (1..$Of | ForEach-Object { (@(Get-SuitePlan $Jobs $_ $Of) | ForEach-Object { $_.Job.Name }) -join ',' }) -join ' / '
    }
    foreach ($c in @(
        @('equal jobs make equal parts',                          @(100, 100, 100, 100, 100, 100), 3, 'job1,job2 / job3,job4 / job5,job6'),
        @('a long job fills a part on its own',                   @(600, 100, 100, 100),           2, 'job1 / job2,job3,job4'),
        @('a job whose middle is on a border goes to the later part', @(100, 100, 100),            2, 'job1 / job2,job3'),
        @('a very long job can leave a part empty',               @(1000, 10, 10),                 3, ' / job1 / job2,job3'),
        @('one part is the whole list',                           @(100, 100),                     1, 'job1,job2'))) {
        $got = Get-PartNames (New-SampleJobs $c[1]) $c[2]
        Test-Case "split: $($c[0])" ($got -eq $c[3]) $got
    }
    foreach ($c in @(@(0, 3), @(4, 3), @(1, 0))) {
        $thrown = Get-Thrown { Get-SuitePlan (New-SampleJobs 100, 100) $c[0] $c[1] }
        Test-Case "part $($c[0]) of $($c[1]) stops the run" ($thrown -like '*part*') "threw '$thrown'"
    }
    # The real lists, so a new job always lands in exactly one part.
    foreach ($list in 'ci.txt', 'suite.txt') {
        $jobs = @(Read-SuiteList (Join-Path $ui $list) $ui $null)
        foreach ($of in 1..5) {
            $parts = @(foreach ($k in 1..$of) { , @(Get-SuitePlan $jobs $k $of) })
            $steps = @($parts | ForEach-Object { $_ })
            Test-Case "the $of parts of $list together are the list, in order" (($steps.Job.Name -join ',') -eq ($jobs.Name -join ','))
            Test-Case "no part of $of is empty for $list" (@($parts | Where-Object { $_.Count -eq 0 }).Count -eq 0)
            $wrong = @(for ($i = 0; $i -lt $steps.Count; $i++) {
                if ($steps[$i].Number -ne ($i + 1) -or $steps[$i].Tag -ne (Get-JobTag ($i + 1) $jobs[$i].Name)) { $steps[$i].Tag } })
            Test-Case "a job keeps its number from the whole $list in $of parts" ($wrong.Count -eq 0) "$wrong"
            $wrong = @(foreach ($part in $parts) {
                for ($i = 0; $i -lt $part.Count; $i++) {
                    $ended = if ($i) { $part[$i - 1].Tag } else { '' }
                    if ($part[$i].Reset -ne ($i -gt 0) -or $part[$i].Ended -ne $ended) { $part[$i].Tag }
                } })
            Test-Case "a reset runs before every job but the first of its part ($list, $of parts)" ($wrong.Count -eq 0) "$wrong"
        }
    }
    $first = @(Get-SuitePlan (Read-SuiteList (Join-Path $ui 'ci.txt') $ui $null) 2 3)[0]
    Test-Case 'the first job of part 2 asks for no reset, though it is not the first of the list' (
        $first.Number -gt 1 -and $first.Reset -eq $false -and $first.Ended -eq '') "number $($first.Number), reset $($first.Reset)"

    # What the ui-smoke job decides from the parts.
    $listed = @(New-SampleJobs 100, 100, 100, 100)
    function New-SampleRow([string]$Job, [string]$Verdict = 'PASS', [int]$Known = 0) {
        [pscustomobject]@{ Job = $Job; Tag = "01-$Job"; Verdict = $Verdict; Passes = 1; Fails = 0; Known = $Known; Errors = 0; Seconds = 1; FirstFail = '' }
    }
    function New-SamplePart([int]$Shard, [int]$Of, $Rows, [bool]$Finished = $true, [string]$Hash = 'aaaa') {
        [pscustomobject]@{ Shard = $Shard; Of = $Of; Finished = $Finished; Build = 'sample build'; Hash = $Hash
            Runner = 'sample runner'; Minutes = 1.5; Label = ''; Rows = @($Rows) }
    }
    $one = New-SamplePart 1 2 @((New-SampleRow 'job1'), (New-SampleRow 'job2' 'PASS' 1))
    $two = New-SamplePart 2 2 @((New-SampleRow 'job3'), (New-SampleRow 'job4'))
    function Test-Parts([string]$What, $Parts, [string]$Want, [string]$Build = 'success', [string]$Shards = 'success') {
        $problems = @(Get-ShardProblems $listed $Parts $Build $Shards)
        $text = $problems -join '; '
        $ok = if ($Want) { $text -like $Want } else { $problems.Count -eq 0 }
        Test-Case "ui-smoke: $What" $ok "problems: $text"
    }
    Test-Parts 'all parts, all jobs, passes and a known failure pass' @($one, $two) ''
    Test-Parts 'a missing part fails' @($one) '*part 2 of 2*job3 has no row*job4 has no row*'
    Test-Parts 'a missing first part fails' @($two) '*part 1 of 2*'
    Test-Parts 'no part at all fails' @() '*no part*job1 has no row*'
    Test-Parts 'a repeated job fails' @($one, (New-SamplePart 2 2 @((New-SampleRow 'job2'), (New-SampleRow 'job3'), (New-SampleRow 'job4')))) '*job2 has 2 rows*'
    Test-Parts 'a job without a row fails' @($one, (New-SamplePart 2 2 @(New-SampleRow 'job3'))) '*job4 has no row*'
    Test-Parts 'a row for a job the list does not hold fails' @($one, (New-SamplePart 2 2 @((New-SampleRow 'job3'), (New-SampleRow 'job4'), (New-SampleRow 'job9')))) '*job9*'
    Test-Parts 'a part that did not finish fails' @($one, (New-SamplePart 2 2 @((New-SampleRow 'job3'), (New-SampleRow 'job4')) $false)) '*part 2 of 2 did not finish*'
    Test-Parts 'a part that reported twice fails' @($one, $two, $two) '*part 2 of 2*2 results*'
    Test-Parts 'parts that disagree on the count fail' @($one, (New-SamplePart 2 3 @((New-SampleRow 'job3'), (New-SampleRow 'job4')))) '*disagree*'
    Test-Parts 'a part number beyond the count fails' @($one, $two, (New-SamplePart 3 2 @())) '*part 3 of 2*'
    Test-Parts 'parts that tested different builds fail' @($one, (New-SamplePart 2 2 @((New-SampleRow 'job3'), (New-SampleRow 'job4')) $true 'bbbb')) '*different builds*'
    Test-Parts 'an empty part beside full ones passes' @((New-SamplePart 1 3 @()), (New-SamplePart 2 3 @((New-SampleRow 'job1'), (New-SampleRow 'job2'))), (New-SamplePart 3 3 @((New-SampleRow 'job3'), (New-SampleRow 'job4')))) ''
    foreach ($verdict in 'FAIL', 'ERRORS', 'NO VERDICT', 'TIMEOUT', 'MISSING') {
        Test-Parts "a $verdict row fails" @($one, (New-SamplePart 2 2 @((New-SampleRow 'job3' $verdict), (New-SampleRow 'job4')))) "*job3: $verdict*"
    }
    # A part's rows can all pass while its job did not succeed, such as an upload that was cancelled.
    foreach ($result in 'failure', 'cancelled', 'skipped', '') {
        Test-Parts "parts that ended as '$result' fail" @($one, $two) "*ui-shard*'$result'*" 'success' $result
        Test-Parts "a build that ended as '$result' fails" @($one, $two) "*build*'$result'*" $result
    }

    # The part files, as the download lays them out.
    $partsDir = Join-Path $temp 'parts'
    Save-SuitePart (Join-Path $partsDir 'ui-smoke-2') (New-SamplePart 2 3 @(New-SampleRow 'settings'))
    Save-SuitePart (Join-Path $partsDir 'ui-smoke-1') (New-SamplePart 1 3 @((New-SampleRow 'tabs'), (New-SampleRow 'edges')))
    Save-SuitePart (Join-Path $partsDir 'ui-smoke-3') (New-SamplePart 3 3 @())
    $read = @(Read-SuiteParts $partsDir)
    $got = ($read | ForEach-Object { "$($_.Shard):$(@($_.Rows).Count)" }) -join ' '
    Test-Case 'part files are read in part order, with their rows' ($got -eq '1:2 2:1 3:0') $got
    Test-Case 'a part knows its own folder' ($read[1].Dir -eq (Join-Path $partsDir 'ui-smoke-2')) $read[1].Dir
    Test-Case 'a row is read back whole' ($read[1].Rows[0].Job -eq 'settings' -and $read[1].Rows[0].Verdict -eq 'PASS' -and $read[1].Finished -eq $true)
    # The download action puts a single artifact straight into its folder, with no folder of its own.
    $lone = Join-Path $temp 'lone'
    Save-SuitePart $lone (New-SamplePart 2 3 @(New-SampleRow 'settings'))
    $read = @(Read-SuiteParts $lone)
    Test-Case 'a lone part that lands flat is found' ($read.Count -eq 1 -and $read[0].Shard -eq 2)
    Test-Case 'a download that found nothing gives no part' (@(Read-SuiteParts (Join-Path $temp 'nothing')).Count -eq 0)
    Set-Content (Join-Path $partsDir 'ui-smoke-3\part.json') '{ "Shard": 3, "Ro'
    $read = @(Read-SuiteParts $partsDir 3>$null)
    Test-Case 'a part file that was cut short is left out, so its part reads as missing' (($read.Shard -join ',') -eq '1,2') ($read.Shard -join ',')

    # The summary of one run and the joined summary share these lines.
    $exe = Join-Path $temp 'PowerPane.exe'
    Set-Content $exe 'not a program'
    $table = @(Format-SuiteTable @(New-SampleRow 'tabs'))
    $md = @(Format-SuiteSummary 'Sample title' $exe '' 1.5 'PASS (1 jobs)' @(New-SampleRow 'tabs'))
    Test-Case 'a run summary names its build' ($md -contains "- Build: $(Get-BuildNote $exe).") ($md -join ' / ')
    Test-Case 'a run summary ends with the table of rows' (($md[-$table.Count..-1] -join "`n") -eq ($table -join "`n")) ($md -join ' / ')
    Test-Case 'the table holds a header, a rule and one line per row' ($table.Count -eq 3 -and $table[2] -like '| tabs | PASS | 1 |*')

    # The script of the ui-smoke job, from the part files to its exit code.
    $merge = Join-Path $ui 'ci\merge-shards.ps1'
    $joined = Join-Path $temp 'joined'
    foreach ($c in @(@(1, 'tabs', '01-tabs'), @(2, 'settings', '02-settings'))) {
        $folder = Join-Path $joined "ui-smoke-$($c[0])"
        $row = New-SampleRow $c[1]; $row.Tag = $c[2]
        Save-SuitePart $folder (New-SamplePart $c[0] 2 @($row))
        New-Item -ItemType Directory -Force (Join-Path $folder "app-logs\$($c[2])") | Out-Null
        Set-Content (Join-Path $folder "app-logs\$($c[2])\debug.log") '2026-01-01 10:00:00.000 [INFO ] {AAAAAAAA} PowerPane starting.'
    }
    function Invoke-SampleMerge([string]$Name, [string]$Shards) {
        $out = Join-Path $temp $Name
        $stepFile = Join-Path $temp "$Name-step.md"
        $said = @(& $merge -PartsDir $joined -OutDir $out -List $sampleCi -BuildResult 'success' -ShardResult $Shards -StepSummary $stepFile)
        $code = $LASTEXITCODE
        [pscustomobject]@{ Code = $code; Said = ($said -join "`n")
            Summary = [string](Get-Content (Join-Path $out 'summary.md') -Raw); Step = [string](Get-Content $stepFile -Raw) }
    }
    $m = Invoke-SampleMerge 'merge-good' 'success'
    Test-Case 'two good parts pass' ($m.Code -eq 0 -and $m.Said -like '*SUITE: PASS (2 jobs)*') "exit $($m.Code): $($m.Said)"
    Test-Case 'the joined summary holds the rows of every part' ($m.Summary -like '*| tabs | PASS |*| settings | PASS |*') $m.Summary
    # The counts are part of the pattern: a log that was not found still gets a row, 'no log collected'.
    $logRows = '| 01-tabs | 0 | n/a | 0 | 0 | 0 | 0 | 0 |*| 02-settings | 0 | n/a | 0 | 0 | 0 | 0 | 0 |'
    Test-Case 'the joined summary holds the app-log table of every part' ($m.Summary -like "*## What the app logged*$logRows*") $m.Summary
    Test-Case 'the workflow summary gets the same' ($m.Step -like "*| tabs | PASS |*| settings | PASS |*$logRows*") $m.Step
    $m = Invoke-SampleMerge 'merge-cancelled' 'cancelled'
    Test-Case 'a cancelled part gives exit code 1' ($m.Code -eq 1 -and $m.Said -like '*SUITE: FAIL*' -and $m.Summary -like '*cancelled*') "exit $($m.Code): $($m.Said)"
    Remove-Item (Join-Path $joined 'ui-smoke-2') -Recurse -Force
    $m = Invoke-SampleMerge 'merge-missing' 'success'
    Test-Case 'a missing part gives exit code 1 and is named' ($m.Code -eq 1 -and $m.Summary -like '*part 2 of 2*' -and $m.Summary -like '*settings has no row*') "exit $($m.Code): $($m.Said)"
}
finally {
    if (Test-Path $temp) { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($script:Misses.Count) {
    "selftest: $($script:Misses.Count) of $($script:Cases) cases failed"
    $script:Misses | ForEach-Object { "  $_" }
    exit 1
}
"selftest: $($script:Cases) cases passed"
exit 0
