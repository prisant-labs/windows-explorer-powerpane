# UI suite: technical reference

This page is for people who run, change or extend the UI suite. [README.md](README.md) explains what the suite is for in plain English, and [AGENTS.md](AGENTS.md) holds the rules for coding agents.

## Layout

| Path | What it holds | Runs where |
|---|---|---|
| `suite.txt` | The Sandbox suite list: the jobs, in order, with their timeouts and patterns | Read by `sandbox/run-suite.ps1` |
| `ci.txt` | The runner suite list, calibrated separately | Read by `ci/run-on-runner.ps1` and `ci/merge-shards.ps1` |
| `kit/guard.ps1` | The check that stops every kit script outside Windows Sandbox or a GitHub-hosted runner | Everywhere the kit runs |
| `kit/world.ps1` | The demo world: invented folders, two PowerPane groups, the running app, one Explorer window, and `Reset-DemoWorld` | Sandbox and runner |
| `kit/inside.ps1` | The Sandbox's logon script: builds the world, then runs jobs from the inbox one at a time | Sandbox |
| `kit/wait-pane.ps1` | `Wait-PaneShown`: waits up to 40 s until the pane shows a named element. The reset, `Start-Pane` and the jobs that start the app themselves use it | Sandbox and runner |
| `kit/build-world.ps1`, `kit/reset-world.ps1` | Build the world once, or put it back between jobs | Sandbox and runner |
| `kit/save-app-logs.ps1` | Closes the app and saves its logs after the last job, which no reset follows | Sandbox and runner |
| `kit/helpers.ps1` | UI Automation and Win32 helpers: `Invoke-ClickName`, `Open-SaveDialog`, `Get-DialogPaneKind`, `Get-TabLayout`, `Save-Screen` and more | Inside jobs |
| `kit/suite-lib.ps1` | `Check` and `Write-Result`, the result contract for new jobs | Inside jobs |
| `lib/pane.ps1`, `lib/ux-audit.ps1` | Libraries that several jobs dot-source from `C:\PowerPaneIO\lib` | Inside jobs |
| `jobs/*.ps1` | The suite jobs, one file per suite-list name | Inside jobs |
| `common/suite-list.ps1` | Reading a suite list, scoring a log (`Get-Verdict`), splitting a list into parts and judging them, and writing the summary | Host and runner |
| `common/app-log.ps1` | Counting what the app logged during each job, for the table in the summary | Host and runner |
| `common/selftest.ps1` | Checks the rules in `common/` on sample text. It starts no app and reads no desktop, so it is safe anywhere. `run-suite.ps1`, `ui-smoke` and `ui-probe` run it first | Host and runner |
| `sandbox/start.ps1`, `job.ps1`, `stop.ps1` | Start a Sandbox, run one job in it, close it | Developer's PC |
| `sandbox/run-suite.ps1` | The Sandbox suite runner | Developer's PC |
| `ci/run-on-runner.ps1` | The runner suite runner, for `.github/workflows/ui-smoke.yml` and `ui-probe.yml` | GitHub-hosted runner |
| `ci/merge-shards.ps1` | Joins the parts of a `ui-smoke` run and decides it. It only reads files, so it is safe anywhere | GitHub-hosted runner |
| `out/` | Staged kit, exchange folder, run folders and screenshots. Git ignores it. | Developer's PC |

Jobs run under Windows PowerShell 5.1, because that is the PowerShell a clean Windows ships with. The host scripts run under PowerShell 7 (`pwsh`). Job files are saved as UTF-8 with a byte-order mark, because Windows PowerShell 5.1 reads a file without one as ANSI.

## The safety guard

`kit/guard.ps1` throws unless one of these holds:

- The user is `WDAGUtilityAccount`, the account Windows Sandbox always signs in with.
- `GITHUB_ACTIONS` is `true` and `RUNNER_ENVIRONMENT` is `github-hosted`. GitHub sets the second variable only on the throwaway machines it provides. A self-hosted runner is somebody's real computer, so the guard refuses it too.

`helpers.ps1` and `world.ps1` dot-source the guard first, and every job and every other kit script that acts loads one of those two from `C:\PowerPaneKit`, so a job started on a developer's desktop stops before it touches anything. That holds only where `C:\PowerPaneKit` exists: without it, the dot-source fails and the script carries on, so never start a file in `kit/` or `jobs/` directly. `inside.ps1` also creates its exchange folders and starts its log before it loads the guard. `ci/run-on-runner.ps1` dot-sources the guard as well. The host-side scripts in `sandbox/` do not need it, because they only start and talk to a Sandbox.

The guard exists because `Reset-DemoWorld` deletes `%APPDATA%\PowerPane` and `%LOCALAPPDATA%\PowerPane`, stops every PowerPane process, and closes every Explorer window. On a real desktop that wipes the user's pins and settings. The repository's hard rule against running `PowerPane.exe` on a developer's desktop applies here too.

## How a Sandbox run works

```mermaid
sequenceDiagram
    participant H as run-suite.ps1 (your PC)
    participant S as start.ps1
    participant L as inside.ps1 (in the Sandbox)
    participant J as A job (Windows PowerShell 5.1)
    H->>S: stage kit, lib and the exe in tests/ui/out/stage
    S->>L: start Windows Sandbox, logon command
    L->>L: New-DemoWorld: folders, groups, app, Explorer
    L-->>H: out/ready.txt
    loop each job in suite.txt
        H->>L: reset-world.ps1 into the inbox (not before the first job)
        L-->>H: NN-name-reset.done
        H->>H: move the app's logs to app-logs/, for the job before this one
        H->>L: the job into the inbox
        L->>J: run it, every stream to out/NN-name.log
        J-->>L: PASS and FAIL lines, maybe RESULT
        L-->>H: NN-name.done
        H->>H: Get-Verdict, move log and screenshots to the run folder
    end
    H->>L: save-app-logs.ps1, for the last job
    H->>S: stop.ps1
    H->>H: summary.md with the app-log table, then SUITE: PASS or FAIL
```

The Sandbox maps two folders. `C:\PowerPaneKit` is read-only and holds the kit scripts and the app. `C:\PowerPaneIO` is writable and holds `inbox`, `out` and `lib`. The host drops a job into `inbox`, and the Sandbox's loop moves it to `out`, runs it, and writes `<name>.done` when it ends. When the host still holds the file and the move fails, the loop leaves the job in `inbox` and tries again half a second later, and the job's log starts with a note that says so.

The loop runs one job at a time, so a hung job would block every job after it. When a job passes its timeout, the runner records `TIMEOUT`, stops the Sandbox, starts a fresh one and goes on. `start.ps1` retries three times, ten seconds apart, because Windows can hold the staged folder for a few seconds after a Sandbox closes. `stop.ps1` returns only when no `WindowsSandbox*` process is left, or after 120 seconds: a Sandbox opened while the last one is still closing only shows "only one instance", and `start.ps1` then waits its whole 240 seconds for nothing.

### How a runner run differs

`ci/run-on-runner.ps1` has no host and guest. It stages the same `C:\PowerPaneKit` and `C:\PowerPaneIO` folders on the runner itself, so every job and library path works unchanged. It builds the world with `kit/build-world.ps1`, then starts each job as its own `powershell.exe` process with every output stream redirected to its log, as the Sandbox loop does. A job that passes its timeout has its whole process tree killed with `taskkill /T /F`, because there is no Sandbox to restart. The runner keeps job logs as UTF-8. It writes `summary.md`, adds the same table to the workflow's run summary, and the workflow uploads the run folder as an artifact.

### The parts of a ui-smoke run

`ui-smoke` runs `ci.txt` in parts, side by side, to shorten the wait. The Sandbox suite stays in one piece, because only one Sandbox can run at a time.

```mermaid
flowchart LR
    B["build<br/>self-test, app build"] --> S1["ui-shard 1<br/>artifact ui-smoke-1"]
    B --> S2["ui-shard 2<br/>artifact ui-smoke-2"]
    B --> S3["ui-shard 3<br/>artifact ui-smoke-3"]
    S1 --> M["ui-smoke<br/>joins the parts<br/>artifact ui-smoke"]
    S2 --> M
    S3 --> M
```

- **One build.** The `build` job uploads the app as the `ui-app` artifact, so every part tests the same file.
- **The split.** `run-on-runner.ps1 -Shard <k> -Of <n>` cuts the list into `n` unbroken parts, balanced by the timeout column: a job belongs to the part that holds the middle of its timeout range. No job name appears in the workflow, so a new job lands in a part by itself. The number of parts is the workflow's matrix.
- **Order and resets.** Each part keeps the order of the list and runs on its own machine, so its first job needs no reset. A job keeps its number from the whole list, such as `14-profile-row`, in its file names.
- **What a part leaves.** Its job logs, screenshots, app logs and `summary.md`, and `part.json` with its rows. The runner writes `part.json` before the first job and after each one, so a part that is stopped still leaves the rows it had. Its last line reads `PART <k> of <n>:`, because `SUITE:` stands for the whole list.
- **The verdict.** The `ui-smoke` job runs `ci/merge-shards.ps1`. It fails unless the `build` job and every part succeeded, every part left a finished result for the same build, and every job of `ci.txt` has exactly one row, a `PASS`. The rows are judged by the verdict rules below, so an accepted known failure still passes. It has `if: always()`, because GitHub reports a skipped job as a success. A commit without a `ui-smoke` result has not been tested.
- **The joined summary.** The `ui-smoke` artifact holds one `summary.md`, with every row, the reasons for a failure, and the app-log table of every part. The logs and screenshots stay in `ui-smoke-1` and the other part artifacts.

### The app's own logs

Every job's app log is kept in `app-logs/<NN-name>/` in the run folder, or in the workflow's artifact for that part. The reset deletes the app's data, so it first closes the app and copies the logs to `C:\PowerPaneIO\out\app-logs-latest`. The runner then moves that copy to the folder of the job that just **ended**. After the last job, `kit/save-app-logs.ps1` does the same. With `-Keep`, the app stays open, so that last log has no shutdown lines.

A job that times out in the Sandbox loses its app log, because the Sandbox is restarted without a reset. So does the job before a reset that timed out. So does a job when the reset after it could not delete logs saved earlier. All three read "no log collected". The hosted runner is never restarted, so a job that timed out keeps its log there.

`common/app-log.ps1` counts the lines in each `debug.log` and adds a table to `summary.md`, and to the workflow's run summary. The table is a report only: it has no limits, and it never changes a verdict or an exit code. Some jobs cause these events on purpose, so compare a branch with a run of `main` instead of reading one run alone.

| Column | What it counts |
|---|---|
| Slow jobs | Background jobs that the app logged as slow, with the three slowest by name or by lane |
| Freezes | Times the UI thread did not answer, each with its step. "did not end" means the log stops during the freeze. `n/a` means that no freeze was logged, and that the log does not show the freeze watch ran to the end. A build without the freeze watch always reads `n/a` |
| Strips | `[strip]` events: appeared, gone and survived |
| Failed navigations | `[navigate]` events for a click that did not open its folder in place |
| Rescued clicks | `[navigate]` events for a folder that opened in a new window instead |
| Dialog hand-offs | File dialogs that lost the inside pane to the beside pane, once per dialog |
| Errors and crashes | `[ERROR]` lines and `[crash]` events |

## The demo world and the reset

`kit/world.ps1` builds the same world at the first start and after every reset:

- Folders under `C:\Demo` with invented names, such as `Projects\Apollo` and `Clients\Contoso`.
- Two PowerPane groups: "Work", with the tabs Projects and Clients, and "Reference", with the tab Docs.
- PowerPane, copied to `C:\PowerPane` and started from there, and one Explorer window on `C:\Demo\Projects`.

`Reset-DemoWorld` runs these steps in order:

1. Closes PowerPane with `--exit`, and stops it only if it has not exited after 20 seconds.
2. Stops any other PowerPane or QuickPane copy a job started, and saves the app's logs for the runner.
3. Closes the file dialogs and small tools that jobs open, and every Explorer window. A window that is still there after Explorer's own `Quit` is closed by its handle, and the runners print a line when one stays open even then. It moves the mouse pointer to an empty place, so that a tooltip of the next pane cannot open under it. It restarts the Explorer shell if a job killed it.
4. Puts back the theme the machine started with.
5. Deletes the remembered file-dialog sizes (`ComDlg32\CIDSizeMRU`). A job that sizes a dialog narrow would otherwise change which attach path the next job's dialog takes.
6. Deletes `%APPDATA%\PowerPane`, `%LOCALAPPDATA%\PowerPane` and `C:\Demo`, then builds the world again.

The reset does not undo every change. High contrast, display scaling and registered hotkeys are left alone, so a job that changes one of them must undo it itself. The jobs that leave the most behind run last.

## The result contract

New jobs dot-source `C:\PowerPaneKit\suite-lib.ps1` and use its two functions:

```powershell
. C:\PowerPaneKit\suite-lib.ps1
Check 'Save dialog has the inside pane' ($kind -eq 'inside') "kind=$kind"
Write-Result
```

- `Check` prints `PASS  <what>` or `FAIL  <what>`, with the detail in brackets.
- `Write-Result` prints exactly one last line: `RESULT: PASS`, `RESULT: FAIL <count>`, or `RESULT: FAIL 1 (no checks ran)`.

Older jobs print their own `PASS` and `FAIL` lines, and the jobs built on `lib/pane.ps1` end with `RESULT: fails=<count>`. The runner accepts all of these.

## The verdict

`Get-Verdict` in `common/suite-list.ps1` reads a job's log and decides:

```mermaid
flowchart TD
    Log["The job's log"] --> R{"A RESULT line?"}
    R -->|"RESULT: PASS or fails=0"| P["PASS"]
    R -->|"RESULT: FAIL"| K{"Only known failures?"}
    K -->|yes| P
    K -->|no| F["FAIL"]
    R -->|none| L{"Any FAIL line that is not known?"}
    L -->|yes| F
    L -->|no| A{"Any PASS line, or a known failure?"}
    A -->|yes| P
    A -->|no| N["NO VERDICT"]
    P --> E{"PowerShell error records in the log?"}
    E -->|yes| ER["ERRORS"]
    E -->|no| OK["PASS"]
```

- `RESULT:` is matched case-sensitively, because PowerShell's `-match` ignores case and would read `RESULT: fails=0` as a failure.
- A `FAIL` line is a line that starts with `FAIL`, or one that matches the job's fail pattern.
- A known failure is a `FAIL` line that matches the job's known pattern. It is counted and listed, but it does not fail the job on its own.
- Error records are counted from their `+ CategoryInfo` and `+ FullyQualifiedErrorId` lines. A pass with errors becomes `ERRORS`, because a job that stopped on an error may already have printed some `PASS` lines.
- The runner adds `TIMEOUT` for a job that never finished, and `-Rescore` adds `MISSING` for a job with no log.

The suite passes only when every job's verdict is `PASS`. `run-suite.ps1` and `run-on-runner.ps1` exit 1 otherwise. A `ui-smoke` run also has to satisfy the rules under "The parts of a ui-smoke run".

## The suite lists

`suite.txt` and `ci.txt` list one job per line, in the order the jobs run:

```text
name | script, relative to tests\ui | timeout in seconds | fail pattern | pass pattern | known pattern
```

- Columns are separated by `|` with a space on each side, so a pattern can use `|` without spaces for alternation.
- A `-` leaves a column empty, so a later column can still be given.
- The fail and pass patterns are for jobs that predate `PASS` and `FAIL` lines. The dialog matrix is the one job that uses them.
- Every known pattern needs a note in the list's header that says what it is, when it was first seen, and why it is accepted. Keep each pattern as narrow as the failure, so a worse version of the same failure still fails.
- Lines that start with `#` are notes.
- `-Only` stops the run when it names a job that the list does not have.
- `scripts/check-rules.ps1` checks that every job in `ci.txt` is in `suite.txt` with the same script, that names are unique, and that a known pattern appears only on the jobs where one was accepted.

The two lists are calibrated separately. The runner is Windows Server 2025 with a 1024x768 screen and a network, and the Sandbox is Windows 11 with no network. A timing or a pixel offset measured in one does not carry over to the other, so `ci.txt` copies no known pattern from `suite.txt`.

## The jobs

| Job | What it covers |
|---|---|
| dialog-matrix | Each kind of file dialog under each File dialogs setting: the pane kind, the width across three opens, and a pin click opening its folder |
| dialog-creep | A Save dialog with the inside pane keeps its width across four opens (#103) |
| select-folder | The Select Folder dialog with the pane |
| dialog-resize | Resizing a dialog that hosts the pane |
| dialog-early-drag | A dialog keeps its inside pane through a title-bar drag begun within 300 ms of a border drag's release, and still goes beside when it undoes the pane's layout (#376). The job plays the hostile app: once it moves every control back, and once it moves two buttons back, nudges the dialog by 1 px and waits, round after round, until the pane gives up. Each of those hand-offs must end its log line with the route (`position`, then `count`), the counts, the sizes and the time since attach. On a build before the fix, the early drag and both line checks fail, and both "goes beside" checks pass ([run 51247223720](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51247223720)). The job restarts PowerPane before each case. The clock half of #376 cannot show in a Sandbox, whose tick count starts near zero. Sandbox only until it passes on the runner |
| dialog-narrow-311 | A narrow Save As keeps its address bar and bottom toolbar when the pane attaches (#311) |
| tabs | Windows 11 tabs never cover the pane, through new, switched, closed, restored and maximized tabs |
| attach-when-shown | The `pane shown` line (#378): a window that `explorer.exe` opens, and one made hidden through COM and shown later, each write one line for their own handle with `shownToPane` and `attachToPane` as numbers, and an `attach pass=` line names each. The hidden one writes no `pane shown` line before it is shown. It notes how long each pane took as seen from outside the app, and judges neither time. Then PowerPane restarts with six windows open: no two `attach pass=` lines may share a number, all six windows must have a pane, and each must show within 5 s of `ExplorerWatcher started`. The window in front must get the first pane, even though the job has moved it to the bottom of the Z-order, where it keeps the foreground and is queued last. Two setup checks fail when that could not be arranged or did not last. Sandbox only until it passes on the runner |
| toolbar-cover | A tab that was moved over Explorer's toolbar goes back below it within 5 seconds, with the pane (#403), three times. In full screen, where Explorer hides the toolbar, both start at the top, and afterwards both are below the toolbar again. The job makes the wrong place itself, because the busy PC that caused it cannot be repeated reliably. Sandbox only until it passes on the runner |
| settings | Every Settings page, search, the keyboard walk, themes, the minimum size, and the open time (AC-24: a later open within 500 ms, the first open within 1000 ms) |
| pin-menus | Pin menus for folders, files and dialogs, and the submenu, whose copy actions also work on a pin whose folder is gone (#381) |
| pin-to-top | Pin to top, sorting, drags, moving to a group, and a restart (#301) |
| tab-drag | Reordering a group's tabs by drag: a tab moved right lands where the marker showed, the selected tab stays selected, a tab dropped on its own place renames nothing, the drop marker goes away when a tab is dragged off the row onto a pin, and a restart keeps the order (#333). It notes how often the drop marker showed during the drag |
| tab-to-profile | Moving and copying one tab to another profile from its menu: a move takes the tab out of its group and makes it a group of one tab in the other profile with its pins in order, a copy leaves the tab in place, and the other profile shows both after a switch (#341) |
| duplicate-tab-group | Duplicate tab and Duplicate group from their menus (#419): each copy lands right after its original with its pins in order and its `.pane-sort` and `.pane-style` markers, a second copy is named "copy 2", the selected tab stays selected, a copied one-tab group shows the new name, a collapsed group below it stays collapsed (#423), and a restart keeps the order. Groups of several tabs are covered by the unit tests only |
| hide-tab | Hide tab from a tab's menu and the switches in Settings (#420): the tab leaves the row with its folder and pin kept, the tab beside it becomes the selected one, a move steps over a hidden tab, a group that shows one tab has a plain header whose menu has no Hide tab, a restart keeps it, a switch shows the tab again, and a group with its only tab hidden is not drawn. A drop past a hidden tab, a move to another profile and a snapshot are covered by the unit tests only |
| header-double-click | A double-click on a tab or a group's name under each choice (#368): Expand or collapse by default on an open and a collapsed group, a fast and a 300 ms pair on a single-tab header, one toggle from a double-click on a multi-tab arrow, the Expand group and Collapse group menu entries, the rename prompt with Rename chosen, a collapsed group that stays collapsed through a rename and a restart, a double press on a header's "+" that never renames, Do nothing, and a press after a tab drag. Sandbox only until it passes on the runner |
| tab-style | A tab's icon and colour (#369): the Icon and Icon colour submenus on a tab and on a single-tab header write the `.pane-style` marker, the colour submenu is disabled until there is an icon, the current choice is checked, the style follows a tab moved right and survives a restart, choosing no icon deletes the marker, no temporary file is left, and each tab is one UI Automation tab item named after the tab, with the selected one marked Selected. The icon has no automation peer, so the job reads the marker on disk and saves screenshots. A contrast theme is covered by unit tests. Sandbox only until it passes on the runner |
| pin-hotkeys | Pin shortcuts Ctrl+Alt+1 to 9 (#299) |
| duplicate-profile | Duplicate a profile (#300) |
| profile-row | Hiding a profile from the profile row (#296) |
| snapshots | Snapshots in Settings (#402): the one a new version takes at its first start, taking one by name, restoring two profiles after groups were deleted and a profile was renamed, the snapshot saved first, a restore with the box cleared, an export and an import of the changed file, a restore refused because a group folder holds another file, deleting one, and no second snapshot at the next start |
| settings-unreadable | A `settings.json` that PowerPane could not read before (#385): one that starts with a byte-order mark loads, and its choices survive a save, and one that is cut short is kept as `settings.json.unreadable` when a change in Settings replaces it. The log must say that the user was told. Whether Windows showed the notice is only in the screenshot. Sandbox only until it passes on the runner |
| click-actions | The click actions chosen in Settings (#269) |
| open-from-pane | What the pane opens comes to the front (#379): a file opened by a click on its pin, by the pin's **Open file** and by a Recent row's **Open file** is in front within 5 s with no Windows prompt, and **Open in new window** on a folder pin and on This PC opens one new window, in front. The files have an invented extension whose command opens a console with a known title. It is a baseline and a guard, so it should pass on the build before the change too, and it cannot show that a freeze is gone. Sandbox only until it passes on the runner |
| quick-actions | Quick actions, custom commands and selection actions (#189 to #191) |
| ui-freeze | The freeze watch's `[ui]` lines (#375): a 1.2 s stop of PowerPane's UI thread is logged once with its length, in both logs, and a 3 s stop of the whole process while a ping is open, a menu held open for 4 s and a tab drag held still for 4 s after several moves are not logged. A stop inside the menu and inside the drag is logged, which shows that the watch was measuring there and not only silent. The line of the stop inside the drag must end with `step drag`. The exit line must count the same freezes, at least 40 pings and a voided one. The job runs a clock of its own beside each 1.2 s stop. When a stop gives no line and that clock paused for 450 ms or more, the PC stood still and the watch may have been right to void the ping, so the job tries that stop again, at most four times in all. A stop that gives no line while the clock is steady fails at once. Its freezes in the app-log table are on purpose. Sandbox only until it passes on the runner |
| theme-regress | A pane colour repaints live, follows dark mode, and survives high contrast (#134) |
| beside-edges | The beside pane during edge, corner and title-bar drags of an Explorer window and a Save dialog (#235) |
| hung-window | A pin click in one Explorer window while another one is hung (#377). The job opens windows A and B, takes the one that comes first in Explorer's list as A, and suspends A's thread for at least 3 seconds around each click in B. The click must land within 2 seconds, with one tab in B and with two, where the front tab must move and the other must keep its folder. The log must say that an entry answered late and that no lookup thread is left, and no click may open a window. The job checks before the click and just before the resume that A is silent, and that it answers again afterwards, so a run in which A was not hung fails its setup check. A second process resumes A after 20 seconds in case the job cannot. A click in the hung window's own pane is not judged: Windows holds it until the window recovers, so PowerPane cannot see it during the hang. Unit tests cover the read that gives up. Sandbox only until it passes on the runner |
| hung-layout | PowerPane keeps answering while a hung Explorer window has its tab out of place (#399). The job suspends the thread of window A for 8 seconds, puts A's tab at the left edge, where Explorer puts it on every resize, and reads the freeze watch's `[ui]` lines. There must be none, A's pane must not move while its tab cannot, and both must be right within 5 seconds after A recovers. The build before the fix logs a freeze of 8,203 ms, step `layout`. The job nudges the mouse, because the watch measures only while there is input, and the exit line must show at least 20 pings. Sandbox only until it passes on the runner |
| orphan-window | A click in a folder window that Explorer no longer lists (#373). The job opens a window in a second Explorer process, checks that a pin click navigates it, then stops only the process that owns the taskbar. The window stays open and Explorer's list no longer has it. A pin click must then show its folder in exactly one new window within 10 seconds, a double click must open exactly one, and the log must say both that the window is not listed and that the folder opened in a new window. A setup that did not come about fails with "setup not reproduced". The job restarts Explorer, so it runs last, and it closes the unlisted window itself. Its failed navigations and rescued clicks in the app-log table are on purpose. Sandbox only until it passes on the runner |

Two details matter when a job fails:

- **tabs.** When a tab opens or closes, Explorer lays every tab out at full width over the pane for about 15 to 30 ms, and PowerPane then moves them back. A tab change therefore passes when no tab covers the pane later than 600 ms after the key, and the layout ends clear.
- **beside-edges.** The app and its watchdog are both processes named PowerPane, so the job looks for the pane under every PowerPane process.

Left out on purpose: the Explorer-restart check for #148 needs an older build staged first, and the manual-install check needs `packaging/Install.ps1` copied in. Both stay manual.

## Evidence so far

All runs below were on 2026-11-29 in Windows Sandbox unless the row says otherwise.

| Run | Build | Result |
|---|---|---|
| Baseline, from the untracked kit this folder was copied from | v4.5.0 (main at ec9fd46) | `SUITE: PASS (16 jobs)` in 33.2 minutes, with the two known failures |
| Control | c095d6a, the commit before the #311 fix | `dialog-narrow-311` fails, as it must: the dialog's bottom toolbar stayed 0x0 |
| Timeout self-test | v4.5.0 | A job that slept past its timeout scored `TIMEOUT`, the Sandbox restarted, and the next job passed |
| Runner probe, [run 46313181214](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46313181214) | v4.5.0 | A hosted runner has an interactive session with Explorer as its shell, a 1024x768 screen and Windows 11 style tabs. The pane attached to Explorer and inside a WinForms Save As. |
| Tracked copy, from this folder | v4.5.0 | `SUITE: PASS (16 jobs)` in 35.5 minutes, with the same two known failures as the baseline |
| First `ui-smoke` run on the runner, [run 46342889092](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46342889092) | v4.5.0 | `SUITE: FAIL (4 of 16 jobs)` in 28.6 minutes. Twelve jobs passed. The four that failed are listed under "Where each check runs". |
| Second `ui-smoke` run, [run 46361017044](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46361017044), with the 12 jobs that passed in the first | v4.5.0 | `SUITE: FAIL (2 of 12 jobs)` in 20.6 minutes: `pin-to-top` and `click-actions`, which had passed in the first run. Both causes are under "Where each check runs". |
| The small-screen fixes in the Sandbox | v4.5.0 with the [#317 (Check for updates loses focus)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/317) fix | `SUITE: PASS (16 jobs)` in 33.3 minutes with the two known failures, then `pin-to-top` and `click-actions` alone after their fixes, both PASS. The fixes change nothing on the Sandbox's large screen. |
| Third `ui-smoke` run, [run 46366557189](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46366557189), with 15 jobs | v4.5.0 | `SUITE: FAIL (2 of 15 jobs)`: `quick-actions` and `beside-edges`. `pin-menus`, `pin-to-top` and `click-actions` passed. |
| Fourth `ui-smoke` run, [run 46372777890](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46372777890), with 15 jobs | v4.5.0 | `SUITE: FAIL (1 of 15 jobs)`: `beside-edges` failed its dialog left-edge case and passed its other 11 checks. The other 14 jobs passed, so `beside-edges` left `ci.txt` until that case was diagnosed (the dialog's minimum width, fixed for #320). |
| The hit test and the drag setting in the Sandbox | v4.5.0 with the #317 fix | `SUITE: PASS (16 jobs)` in 34.2 minutes, with the two known failures. |
| `tab-drag` control, 2026-12-04 | v4.6.0 as released | `tab-drag` fails 8 checks, as it must: Alpha moved right landed last, the selection moved to whichever tab took the selected tab's place, a tab dropped on its own place moved one step right, and the marker count dropped to 1 in 5 of 12 samples during the drag |
| `tab-drag` on a first version of the fix, 2026-12-04 | The branch before the drop-order fix | `SUITE: FAIL (1 of 17 jobs)`: the marker stayed shown, but a tab dragged right did not move, because the drop read its position after removing the placeholder it landed on. The job caught a bug the unit tests could not |
| The tab-drag and drive-name fixes, 2026-12-04 | The branch with the drop-order fix | `SUITE: PASS (17 jobs)` in 40.4 minutes, with the known `beside-edges` sample |
| `tab-drag` joins the runner, [run 47473167317](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/47473167317), 2026-12-05 | v4.6.1 with `tab-drag` added to `ci.txt` | `SUITE: PASS (17 jobs)` in 30.4 minutes. `tab-drag` passed 17 of 17. `beside-edges` passed 12 of 12; neither its title-bar case nor its left-edge cases read a misplaced sample |
| `tab-to-profile` control, 2026-12-09 | v4.6.1 as released, which has no tab-to-profile feature | `tab-to-profile` fails 12 checks, as it must: the tab menu has no "Move to profile" or "Copy to profile" submenu, so Bravo stays in the group, Charlie is not copied, and the other profile shows none of their pins. The two checks that pass are the starting tabs and that Apple stayed behind |
| `duplicate-tab-group` control, 2026-12-26 | The merge of the duplicate feature, before the #423 fix | `duplicate-tab-group` fails 2 of 19 checks. "Last is still collapsed with its new number" fails, as it must. The order after the restart also fails, because the pane had not come back after 40 s on a busy PC, so this run proves nothing about the check that Last stays collapsed after a restart |

Only `dialog-narrow-311`, `tab-drag`, `tab-to-profile` and the first #423 check of `duplicate-tab-group` have a proven control. The other jobs pass on good builds, but nobody has yet shown that each one fails on a build with its bug. Confidence that `dialog-narrow-311` guards #311: medium, from one control run. The bug is a timing race, and in that run only the toolbar half of it showed. Confidence that `tab-drag` guards the tab reorder: high for the order and the selection, which failed on every check in the control; medium for the marker check, which samples UI Automation during the drag. Confidence that `tab-to-profile` guards #341: high that it fails when the submenu is missing, which is what the control showed; it has not been run against a build where the submenu exists but the move loses pins.

### Known failures

| Job | Known pattern | Why it is accepted |
|---|---|---|
| beside-edges | One sample 1 to 8 px off at the start of a left-edge drag, with the pane back in place after the drag | Seen in every run since the v4.2.4 runs for #235, so it is older than 4.5.0. Anything more than one sample fails. |
| settings, runner only (`ci.txt`) | AC-24 at any measured time | The runner measured the first open at 426 ms in [run 46372777890](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46372777890), 535 ms in [run 46382701450](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46382701450) and 3305 ms in [run 46399174132](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46399174132), and nothing in Settings changed between them. With no stable baseline there, the runner only reports both open times (#325), and the Sandbox judges them. Confidence: high that the spread is the runner's, from three samples of the same code. |
| beside-edges, runner (`ci.txt`) | The same one sample 1 to 8 px off at the start of the dialog's left-edge drag | Once the dialog started above its minimum width (#320), [run 46415743995](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46415743995) moved it by 120 px, hid the pane for 29 of 30 samples, and read one sample 4 px off, the pattern the Sandbox has shown since v4.2.4. By [run 47473167317](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/47473167317) the dialog's left edge had shown it in 11 of 18 runner runs, and never more than one sample in a run. Confidence: high that it is the delayed hide that "The first sample of a hide case" describes. |
| beside-edges, runner only (`ci.txt`) | Exactly one sample one step off, `dx=-5,dy=-2`, at step 1 of the Explorer title-bar move, with the other 29 samples hidden and the pane back in place after | Seen in [run 47439437580](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/47439437580), [run 48487335848](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/48487335848) and [run 50519324223](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/50519324223), each time with the same offset, on pull requests that did not change the beside pane. The third run carried the step field and read `step 1, vis2=visible`, so the pane really was one step behind the window for that sample. The maintainer accepted it on 2026-12-19 in [#336 (beside-edges title-bar sample)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/336). A second sample, a later step, another offset, or the same sample on the dialog's title bar still fails. Confidence: high that the three are one cause, from the identical offset; medium that the cause is the delayed hide, which fits but has not been traced. |

### The first sample of a hide case

In a `beside-edges` case where the pane should hide, the job's first sample can read three ways. The pane hides only after PowerPane hears that an edge it follows has moved, and that news crosses from Explorer's process to PowerPane's.

- **Flush:** the sample ran before the window moved, so the pane is still in the right place.
- **Hidden:** the window moved, and PowerPane hid the pane before the sample.
- **Misplaced:** the window moved one step, and the sample ran before PowerPane's hide landed. The offset then equals one drag step, such as `dx=-4` for the 120 px left-edge drag in 30 steps.

[#336 (beside-edges title-bar sample)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/336) collected every runner log from [run 46415743995](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46415743995) to [run 47473167317](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/47473167317), 18 runs with a `beside-edges` log:

| Case | One flush, 29 hidden | All 30 hidden | One misplaced, 29 hidden |
|---|---:|---:|---:|
| Explorer title bar | 13 | 4 | 1 |
| Explorer left edge | 3 | 15 | 0 |
| Dialog title bar | 17 | 1 | 0 |
| Dialog left edge | 3 | 4 | 11 |

The first Explorer title-bar miss, in [run 47439437580](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/47439437580), read `dx=-5,dy=-2`, one step of that case's 150 by 60 px move. It fits the same delayed hide as the accepted left-edge sample. The second, in [run 48487335848](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/48487335848), read the same `dx=-5,dy=-2` with 29 hidden samples. The third, in [run 50519324223](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/50519324223), read the same offset again, and was the first with the step field: `first misplaced at step 1, vis2=visible`. After that third miss the maintainer accepted a known failure for this one case on the runner, on 2026-12-19. #336 stays open for the lag itself: an earlier hide would repair it, but hiding when the move loop starts made the pane blink on a plain title-bar click, as the work on [#147 (beside pane falls behind a dragged dialog)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/147) found.

Two limits of the job matter here. `State` reads visibility, then the window's rectangle, then the pane's, so a hide that lands between those reads can still count as misplaced. And `Summ` prints the first misplaced sample, not its step number. Since #336, a case with a misplaced sample ends its line with `first misplaced at step N, vis2=hidden` or `vis2=visible`: the step number of that sample, and a second visibility read taken after the rectangle reads. Both are evidence only. A `vis2=hidden` sample still counts as misplaced. The fields sit after `moved`, outside the text the left-edge pattern matches. The title-bar pattern in `ci.txt` reads the step field, and requires step 1, but accepts either `vis2` value. The known-failure patterns match `left edge` for either window, Explorer or the dialog, even though the evidence above comes from the dialog. The title-bar pattern is narrower: it names the Explorer case, the exact one-step offset and step 1, so the dialog's title bar and any later or second miss still fail. The first two misses predate the step field, so their logs would not match it; only a log written since #348 can.

### How AC-24 is judged

AC-24 gives Settings a 500 ms budget to open. Since #325 the Sandbox judges that budget on a later open: the `settings` job closes Settings, opens it again from the gear, and reads both times from the app's log. The first open after start fails only at 1000 ms or more, which still catches a gross slowdown such as the runner's 3305 ms.

- **Why not the first open.** The first open carries start-up work, and it varies by about 200 ms in the Sandbox with no code change. On 2026-11-30 the published v4.5.0 build measured 656 to 798 ms across six fresh starts, and `main` with four fixes on top measured 671 to 753 ms, 1 ms slower on the mean. The suite's earlier line at 650 ms therefore failed good builds, as it did in the release check on 2026-11-30 (673 ms). Confidence: medium, from two runs of six samples per build.
- **Why 500 ms is fair for a later open.** A real Windows 11 desktop logged 110 to 238 ms for later opens, and 469 and 597 ms for a first open.
- **The stale tooltip.** The same measurement found that `Find-Element` could return the gear's tooltip, also named "Settings", after the pointer had rested on the gear; the click then landed on whatever lay under the tooltip. `Find-Element` now skips ToolTip elements.

## Where each check runs

| Job | Sandbox (`suite.txt`) | Runner (`ci.txt`) |
|---|---|---|
| dialog-matrix, dialog-creep, select-folder, dialog-resize, dialog-narrow-311, tabs, pin-hotkeys, duplicate-profile, profile-row, theme-regress | Yes | Yes, passed in the first two runs |
| pin-to-top | Yes | Yes. It failed only in run 2, where it counted one more pin mark than the pane showed. Runs 3 and 4 counted correctly and logged no mark that was not on screen, so the cause is unknown (low confidence). The job counts only marks that are shown, and logs any other one with its window, so a repeat says where it lives. |
| click-actions | Yes | Yes. It failed only in run 2, where a left click after a press in blank pane space did not open. That press was 120 px below the last section header, which is off a 768 px screen, so Windows moved it onto the taskbar. This is the likely cause, not a proven one, because run 1 made the same off-screen press and passed. The press now stays inside the screen's work area, and runs 3 and 4 passed. |
| open-from-pane | Yes | Not in `ci.txt` yet, so `ui-smoke` does not test where an opened file or window lands. It passed three times in a row in [run 51260646728](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51260646728), and on the build before the change in [run 51247498627](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51247498627), so it may join |
| settings | Yes | Yes, since the fix for [#317 (Check for updates loses focus)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/317). In the first run, a search for "version" landed on the About page with focus on the window. The cause was in PowerPane: the page's own update check disabled Check for updates until it returned, and a disabled button cannot take focus. The Sandbox has no network, so its check failed at once and hid the bug. The button now stays enabled during a check. |
| pin-menus | Yes | Yes, since the small-screen fix. In the first run, the job closed a menu with a click at (1400, 900), which is off a 1024x768 screen. Windows moved the click into the corner, onto the taskbar's Show desktop button, and every later step met a minimized Explorer. The job now clicks inside the screen's work area. |
| quick-actions | Yes | Yes, since run 4. The Missing demo row was below the pane's visible area on the short screen. WPF still gives such a row its full rectangle, so a click at its centre landed on whatever covered that point; runs 1 to 3 failed this way. `Invoke-ClickName` now hit-tests the centre and, when something else is there, scrolls the row into view through the pane's scroll pattern. |
| beside-edges | Yes | Yes. Back on `ci.txt` for [#320 (beside-edges dialog case on the runner)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/320), and passing since [run 46421633541](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/46421633541), except twice on the Explorer title-bar move; "The first sample of a hide case" above explains that failure. Three runner causes are fixed: in runs 1 and 2 the fixed 1300x800 rectangle ran off the screen and the corner press hit Show desktop, so the job now fits the rectangle to the screen; in run 3 every sample read flush because the runner has "Show window contents while dragging" off, so Windows dragged an outline, and the job now turns that setting on for its run. In run 4 every Explorer case and five of the six dialog cases passed, but the dialog left-edge drag did not move the dialog. The cause was the dialog's minimum width on the small screen, a harness cause and not a PowerPane bug: the fitted 597 px rectangle was already at the Save dialog's minimum, so the dialog could not get narrower. The job now measures that minimum and sizes the dialog at least 150 px above it, on a small screen only. |
| tab-drag | Yes | Yes, since [run 47473167317](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/47473167317), its first on the runner: 17 of 17 checks passed, and the drop marker showed in 12 of 12 samples on the 1024x768 screen. No runner cause needed a fix |
| tab-to-profile | Yes | Yes, since [run 48487335848](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/48487335848), its first on the runner: 14 of 14 checks passed in 45 s on the 1024x768 screen. No runner cause needed a fix. That run's suite failed on `beside-edges`, on the Explorer title-bar sample described under "The first sample of a hide case" |
| attach-when-shown | Yes | No. Explorer refuses to make the hidden window (`E_FAIL`) in the job's first run on each runner machine, and makes it in later runs, as in [run 51241667438](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51241667438). `ui-smoke` would only ever have that first run. The time each pane takes, as seen from outside, is reported and never judged, but the restart check does judge a 5 s limit |
| dialog-early-drag | Yes | Not in `ci.txt` yet. It passed three times in a row in [run 51247219669](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51247219669), so it may join. The runner has "Show window contents while dragging" off, so the job turns it on while it runs |
| ui-freeze | Yes | Not yet. It may join `ci.txt` after three passes in a row through the `ui-probe` workflow, and only when the runner's own stalls do not show up in the times where it expects no freeze line. If they do, it stays in the Sandbox only. A measurement of 240 stops there on 2026-12-22 (run 51255249313) had no pause over 40 ms, and the watch counted all 240 |
| snapshots, settings-unreadable | Yes | Not in `ci.txt` yet, because they have not run on the runner |
| hung-window | Yes | Not in `ci.txt` yet, so `ui-smoke` does not test a click while another Explorer window is hung. It passed three times in a row in [run 51253039636](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51253039636), so it may join. `main`'s app before the fix failed four checks in [run 51246176313](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51246176313), where the click waited nine seconds |
| duplicate-tab-group, hung-layout, toolbar-cover | Yes | Not in `ci.txt` yet, because they have not run on the runner |
| orphan-window | Yes | No, so `ui-smoke` does not test a click in a window that Explorer does not list. On the runner, the setup held only at a machine's first Explorer restart: in later repeats Explorer still listed the window, and the job failed with "setup not reproduced". It passed each time the setup held, for example in [run 51244746740](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51244746740). `main`'s app before the fix failed four checks in [run 51243005950](https://github.com/prisant-labs/windows-explorer-powerpane/actions/runs/51243005950). To probe it, start one `ui-probe` run for each repeat |

A job stays out of `ci.txt` when it fails on the runner and passes in the Sandbox on the same build, and its row here then says what failed. When the cause is found, the row says whether the runner or PowerPane caused it. A job comes back into `ci.txt` after it passes on the runner. Most of the runner failures came from the runner's small screen or its display settings, not from PowerPane, so a job that uses fixed screen positions should take them from `[System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea`. The fourth was a PowerPane bug that only a machine with a network shows.

## Trying a job on the runner

The `ui-probe` workflow runs chosen jobs on the runner by hand, one, three or five times each, with a reset between them. Use it to see whether a new job passes there before it joins `ci.txt`.

```powershell
gh workflow run ui-probe.yml --ref <branch> -f jobs=tab-style,tabs -f repeat=3
```

- A job in `ci.txt` runs as that list describes it. Any other job comes from `suite.txt` without its known pattern, because a failure that is accepted in the Sandbox must not pass on the runner.
- Each repeat is a row of its own, such as `tabs #2`, and one failed repeat fails the run. The last line starts with `PROBE:`, because `SUITE:` stands for the whole list.
- Its artifact is `ui-probe`. It never cancels another run, and it stops after 120 minutes.
- GitHub may list its result among the checks of a pull request on the same commit. Run a job that may fail, such as a control, on a branch without an open pull request.

## Adding a job

1. Write the job in `jobs/<name>.ps1`, in Windows PowerShell 5.1 syntax, saved as UTF-8 with a byte-order mark. Start with `. C:\PowerPaneKit\suite-lib.ps1`, make each check with `Check`, and end with `Write-Result`.
2. Close a file dialog with `Close-StandardDialogs`, and wait for one with `Wait-NewDialog`, so a dialog that failed to close is reported instead of being read as the next one.
3. Use only the demo world's invented folders and names. A screenshot from a job is uploaded as a public artifact.
4. Run it alone first: `pwsh -File tests/ui/sandbox/start.ps1 -Dev`, then `pwsh -File tests/ui/sandbox/job.ps1 -Name <name> -File tests/ui/jobs/<name>.ps1 -TimeoutSec 300`, then `stop.ps1`.
5. Add a line to `suite.txt`, with a timeout about twice the job's usual run time. Put a job that changes the theme or leaves windows behind near the end.
6. If you can, prove the job against a build that has its bug, and record that control in the "Evidence so far" table.
7. Run the whole suite, because a job can pass alone and fail after another job.
8. Add the job to `ci.txt` only after it has passed on the runner. "Trying a job on the runner" above says how to run it there first. The workflow needs no change, because the split reads the list's timeouts.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| "A Windows Sandbox is already running" | Only one Sandbox can run at a time, and another person or session may own it. Wait, or close your own with `sandbox/stop.ps1`. |
| "runs only inside Windows Sandbox or on a GitHub-hosted runner" | The guard stopped a kit script on a real desktop. Run the suite with `sandbox/run-suite.ps1`, which starts a Sandbox. |
| "start attempt 1 failed", and then a pass | Windows held the staged folder for a few seconds after the last Sandbox closed. The runner retries. |
| Every job scores `NO VERDICT` | The suite list could not be read, or the jobs printed nothing. Open a job's log. |
| One job scores `TIMEOUT`, and later jobs pass | The job hung, and the runner restarted the Sandbox or killed the job. Its partial log is in the run folder. |
| A job passes alone but fails in the suite | An earlier job left state the reset does not cover. Move the job earlier, or make the earlier job undo its change. |
| "Windows refused the foreground" in a log | Another window held the foreground, such as the hidden Search window on Sandbox build 26100.10022. The kit then clicks the target's title bar, so the note alone is harmless. "was not sent" after it means the click did not help either. |
| "stayed open after Escape" | Escape did not close a file dialog. Without a "was not sent" note, the dialog was in front and ignored the key, so suspect the app. With one, suspect the Sandbox. |
| "the pointer was moved from outside" | A real mouse crossed the Sandbox window, and that moves the pointer inside it. "just before a button went down" and "during a drag" mean that the click or drag may have hit something else, so a failure of that action, or of a check that depends on it, says nothing about the app. Report it, and run the job again with the mouse kept off the window. "between two actions" is weaker, because no button was down and the next action put the pointer back. It is printed only once per job. The note never changes a verdict, and only Sandbox runs have it: the hosted runner does not log it. |
| "waited N s more for the pane" | The app started slowly, and the job waited for its pane, for at most 40 s. The job can still pass, so this line is the only sign of the slow start. Expect it on a busy PC. On a quiet one, or in several runs, treat it as a slowdown in the app and look at the start times in its log. |
| "the job file was still in use" | Another program held the job's file when the Sandbox first tried to take it, so the job started a little late. It then ran in full, so the note is harmless. The late start counts toward the job's timeout. |
| A job scores `ERRORS` | The job's script hit a PowerShell error. The error records are in its log, usually near the end. |
| A scored run needs a second look with a changed pattern | `pwsh -File tests/ui/sandbox/run-suite.ps1 -Rescore tests/ui/out/runs/<run folder>` re-reads the logs without starting a Sandbox. |
