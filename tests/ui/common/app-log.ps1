# Shared by both runners: counts what PowerPane wrote to its own log during each job, and adds the counts
# to the run's summary as a table. It is a report only. Some jobs cause these events on purpose, so the
# table has no limits and never changes a verdict or an exit code. Use it to compare a branch with main.
# Works in PowerShell 7 and Windows PowerShell 5.1.

# Reads one job's app-log folder. Returns $null when there is no log to read, so a missing log can never
# look like a job in which nothing happened. Only debug.log and its rolled parts are read: Log.Event
# writes each event to events.log as well, and reading both would count it twice.
function Read-AppLog([string]$Folder) {
    if (-not (Test-Path $Folder)) { return $null }
    # debug.log.2 is older than debug.log.1, and a freeze can start in one part and end in the next.
    $files = @(Get-ChildItem $Folder -File | Where-Object { $_.Name -match '^debug\.log(\.\d+)?$' } |
        Sort-Object { if ($_.Name -match '\.(\d+)$') { -[int]$Matches[1] } else { 0 } })
    $slow = New-Object System.Collections.Generic.List[object]
    $freezes = New-Object System.Collections.Generic.List[object]
    $stuck = @{}      # a session's "so far" line that has no end line yet
    $dialogs = @{}    # session and window handle, because a build before 4.9.0 reports one hand-off twice
    $n = @{ Lines = 0; Appeared = 0; Gone = 0; Survived = 0; Failed = 0; Rescued = 0; Errors = 0; Crashes = 0 }
    $watchStarted = $false; $watchExited = $false
    $lineForm = [regex]'^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} \[(\w+)\s*\] \{([^}]*)\} (.*)$'
    $failedForms = 'no Explorer window matched', 'could not be read', 'closed before', 'Navigate2 failed', 'in-place navigation failed'
    foreach ($file in $files) {
        foreach ($line in [IO.File]::ReadAllLines($file.FullName)) {
            # The lines of a stack trace carry no time and level, so they are skipped here.
            $m = $lineForm.Match($line)
            if (-not $m.Success) { continue }
            $n.Lines++
            $level = $m.Groups[1].Value; $session = $m.Groups[2].Value
            # An exception's own text follows " :: ", and could hold any of the words below.
            $text = ($m.Groups[3].Value -split ' :: ', 2)[0]
            if ($level -ceq 'ERROR') { $n.Errors++; continue }
            if ($text -cmatch '^task on (\S+) ran (\d+) ms(?:.*; job (\S+))?') {
                $slow.Add([pscustomobject]@{ Ms = [int]$Matches[2]; Lane = $Matches[1]; Name = [string]$Matches[3] })
                continue
            }
            if ($text -cnotmatch '^\[(ui|strip|navigate|glitch|crash)\] (.*)$') { continue }
            $kind = $Matches[1]; $said = $Matches[2]
            if ($kind -ceq 'crash') { $n.Crashes++ }
            elseif ($kind -ceq 'strip') {
                if ($said -clike 'appeared*') { $n.Appeared++ }
                elseif ($said -clike 'gone*') { $n.Gone++ }
                elseif ($said -clike 'survived*') { $n.Survived++ }
            }
            elseif ($kind -ceq 'navigate') {
                # All five words: "opening ... in a new window failed" is no rescue.
                if ($said.Contains('in a new window instead')) { $n.Rescued++ }
                elseif (@($failedForms | Where-Object { $said.Contains($_) }).Count) { $n.Failed++ }
            }
            elseif ($kind -ceq 'glitch') {
                if ($said.Contains('handed to the beside follower') -and $said -cmatch '\bdialog ([0-9A-F]+)\b') { $dialogs["$session $($Matches[1])"] = $true }
            }
            elseif ($said -cmatch '^the UI thread did not answer for (\d+) ms(?:, step (\S+))?') {
                $freezes.Add([pscustomobject]@{ Ms = [int]$Matches[1]; Step = [string]$Matches[2]; Ended = $true })
                $stuck.Remove($session)
            }
            elseif ($said -cmatch '^the UI thread has not answered for (\d+) ms so far(?:, step (\S+))?') {
                # A hang that ends with the job leaves only this line, so it counts unless its end follows.
                if ($stuck.ContainsKey($session)) { $freezes.Add($stuck[$session]) }
                $stuck[$session] = [pscustomobject]@{ Ms = [int]$Matches[1]; Step = [string]$Matches[2]; Ended = $false }
            }
            elseif ($said -clike 'freeze watch started*') { $watchStarted = $true }
            elseif ($said -cmatch '^at exit:.*\bpings (\d+)' -and [long]$Matches[1] -gt 0) { $watchExited = $true }
        }
    }
    if ($n.Lines -eq 0) { return $null }
    foreach ($open in $stuck.Values) { $freezes.Add($open) }
    [pscustomobject]@{
        SlowJobs = $slow.ToArray(); Freezes = $freezes.ToArray(); FreezesMeasured = ($watchStarted -and $watchExited)
        StripsAppeared = $n.Appeared; StripsGone = $n.Gone; StripsSurvived = $n.Survived
        FailedNavigations = $n.Failed; RescuedClicks = $n.Rescued; HandOffs = $dialogs.Count
        Errors = $n.Errors; Crashes = $n.Crashes }
}

# One entry per job: its tag, and its counts or $null.
function Read-AppLogs([string]$RunDir, [string[]]$Tags) {
    foreach ($tag in $Tags) { [pscustomobject]@{ Tag = $tag; Log = (Read-AppLog (Join-Path $RunDir "app-logs\$tag")) } }
}

# Returns the table as Markdown lines.
function Format-AppLogSummary($Entries) {
    '', '## What the app logged', '',
    'A report only: it never changes a verdict, and some jobs cause these events on purpose. Compare it with a run of `main`. Under Freezes, n/a means that the log does not show the freeze watch ran to the end.', '',
    '| Job | Slow jobs | Freezes | Strips | Failed navigations | Rescued clicks | Dialog hand-offs | Errors and crashes |', '|---|---|---|---|---|---|---|---|'
    foreach ($entry in $Entries) {
        $log = $entry.Log
        if ($null -eq $log) { "| $($entry.Tag) | no log collected | - | - | - | - | - | - |"; continue }
        $slow = '0'
        if ($log.SlowJobs.Count) {
            # The three slowest are enough to know where to look. The job's log holds the rest.
            $worst = @($log.SlowJobs | Sort-Object Ms -Descending | Select-Object -First 3 | ForEach-Object {
                if ($_.Name) { "$($_.Ms) ms $($_.Name)" } else { "$($_.Ms) ms on $($_.Lane)" } })
            $slow = "$($log.SlowJobs.Count): $($worst -join ', ')"
            if ($log.SlowJobs.Count -gt $worst.Count) { $slow += ' and shorter ones' }
        }
        $freezes = 'n/a'
        if ($log.Freezes.Count) {
            $each = @($log.Freezes | ForEach-Object {
                "$($_.Ms) ms $(if ($_.Step) { $_.Step } else { 'none' })$(if (-not $_.Ended) { ', did not end' })" })
            $freezes = "$($log.Freezes.Count): $($each -join '; ')"
        } elseif ($log.FreezesMeasured) { $freezes = '0' }
        $strips = '0'
        if ($log.StripsAppeared + $log.StripsGone + $log.StripsSurvived) {
            $strips = "appeared $($log.StripsAppeared), gone $($log.StripsGone), survived $($log.StripsSurvived)"
        }
        $errors = '0'
        if ($log.Errors + $log.Crashes) { $errors = "errors $($log.Errors), crashes $($log.Crashes)" }
        "| $($entry.Tag) | $slow | $freezes | $strips | $($log.FailedNavigations) | $($log.RescuedClicks) | $($log.HandOffs) | $errors |"
    }
}

# Adds the table to each summary file. The reader is a script block, so the self-test can pass a broken
# one: whatever goes wrong in here costs one printed line, and the verdict was decided before.
function Add-AppLogSummary([scriptblock]$Reader, [string[]]$Path) {
    $ErrorActionPreference = 'Stop'
    try {
        $table = @(Format-AppLogSummary (& $Reader))
        foreach ($p in $Path) { if ($p) { $table | Add-Content $p -Encoding UTF8 } }
    } catch { "The app-log summary could not be made: $($_.Exception.Message -replace '\s+', ' ')" }
}
