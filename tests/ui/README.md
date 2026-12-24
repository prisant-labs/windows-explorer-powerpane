# PowerPane UI tests

This folder holds PowerPane's UI regression suite. The suite starts the real app, opens real Explorer windows and file dialogs, and clicks through them the way a person would. It then reports one verdict: the build passed, or it did not.

This page is the plain-English guide. [TECHNICAL.md](TECHNICAL.md) is the reference for people who change the suite. [AGENTS.md](AGENTS.md) holds the rules for coding agents.

## Why these tests exist

PowerPane lives inside other programs. It attaches a pane to File Explorer windows and to Open and Save dialogs, and it has to follow those windows as they open, resize, change tabs and close. The unit tests in `tests/PowerPane.Tests` check the app's decisions, but they cannot see any of that. Only a real desktop shows whether the pane actually appears in the right place.

Before this suite, the UI checks were separate scripts that someone ran by hand, one at a time. Each fix got its own check, and older checks were rarely run again. The fix for #311 (a narrow file dialog loses its address bar) shipped that way: the checks for file-dialog width and for the Select Folder dialog were not run again before the release. The suite closes that gap, because one command now runs every check.

## What the suite checks

The suite is a list of jobs. The runner runs most of them. [TECHNICAL.md](TECHNICAL.md) lists the others under "Where each check runs", with the reason for each. Each job covers one area and makes many separate checks.

| Area | What a person would notice if it broke |
|---|---|
| File dialogs | The pane is missing from an Open or Save dialog, sits outside it, or makes the dialog grow a little every time it opens. A narrow Save As loses its address bar. |
| Windows 11 tabs | A new or closed Explorer tab covers the pane. |
| Settings | A Settings page is missing, search finds nothing, the keyboard cannot reach a control, or the window opens slowly. |
| Pins | A pin's menu, its "pin to top" order, or its Ctrl+Alt+number shortcut stops working. |
| Reordering tabs | A tab dragged to a new place lands somewhere other than where the marker showed, a different tab ends up selected, or the drop marker blinks while you drag. |
| Profiles | Duplicating a profile, or hiding one from the profile row, goes wrong. |
| Clicks and quick actions | A click, middle-click or Ctrl+click on a pinned folder does the wrong thing, or a quick action or custom command fails. |
| Themes | The pane's colour does not follow dark mode or high contrast. |
| A lost window | Explorer restarts while a folder window stays open, and a click in that window's pane does nothing. |
| A hung window | One Explorer window stops responding, and a click in the pane of another window does nothing until it recovers. |
| Freezes | PowerPane stops answering for a moment and its log does not say so, or the log reports a freeze that nobody had. |
| The beside pane | The pane that sits beside a window falls behind while the window is dragged. |

## Where it runs

The suite never runs on your own desktop. It needs a desktop it is allowed to wreck, because it deletes PowerPane's settings, closes every Explorer window and moves the mouse. It runs in one of two throwaway places.

```mermaid
flowchart LR
    Build["A PowerPane build"] --> Choice{"Where?"}
    Choice -->|"On your PC, by hand"| Sandbox["Windows Sandbox<br/>a disposable copy of Windows<br/>every job, about an hour"]
    Choice -->|"On every pull request"| Runner["GitHub-hosted runner<br/>a disposable cloud machine<br/>the jobs in ci.txt, the ui-smoke workflow"]
    Sandbox --> Verdict["One verdict:<br/>SUITE: PASS or SUITE: FAIL"]
    Runner --> Verdict
```

- **Windows Sandbox** is a feature of Windows 10 and 11 Pro and Enterprise. It starts a clean, empty copy of Windows in a window, and it throws everything away when the window closes. The suite gives the Sandbox invented folders such as `Projects\Apollo` and `Clients\Contoso`, so nothing in it is yours. Networking and the shared clipboard are turned off.
- **A GitHub-hosted runner** is a fresh Windows Server machine that GitHub lends for one job of a workflow and then deletes. The `ui-smoke` workflow builds the app, splits the jobs into parts, and runs each part on the desktop of its own runner, side by side. A probe on 2026-11-29 showed that the pane attaches to Explorer and to a Save As dialog there. [TECHNICAL.md](TECHNICAL.md#where-each-check-runs) says how each job was calibrated there.

Two scripts in `kit/`, `helpers.ps1` and `world.ps1`, check where they are before they do anything. Every job, and every other kit script that acts, loads one of those two from the staged kit in `C:\PowerPaneKit`. Anywhere other than those two places, the check stops with an error. Start the files in `kit/` and `jobs/` only through a runner, never on their own: without the staged kit, all but those two cannot load the check, and they carry on. The scripts in `sandbox/` run on your PC, and they only start the Sandbox, give it work and close it. `common/selftest.ps1` runs anywhere, because it checks the suite's own rules on sample text and touches no desktop.

## How the tests fit with the others

```mermaid
flowchart TB
    subgraph PR ["Every pull request"]
        Rules["Rules check<br/>seconds"] --> Unit["Unit tests<br/>about 900, a minute or two"]
        Unit --> Package["Installer build"]
        Smoke["ui-smoke<br/>the UI jobs on a runner<br/>not required"]
    end
    subgraph Release ["Before a release"]
        Suite["The full UI suite<br/>in Windows Sandbox"]
    end
    Package --> Merge["Merge allowed"]
```

The first three steps are the `build-and-test` check, which must pass before anything merges. The `ui-smoke` workflow runs beside it, but a failure there does not block a merge yet. A UI test on a shared machine can fail for reasons that have nothing to do with the change, so its false failures are being counted first.

## How to run it

You need Windows 10 or 11 Pro or Enterprise, with the **Windows Sandbox** feature turned on. Turn it on in "Turn Windows features on or off". You also need the build tools that [docs/DEVELOPMENT.md](../../docs/DEVELOPMENT.md) lists.

1. Build the app:

   ```powershell
   pwsh -File scripts/build.ps1
   ```

2. Run the suite:

   ```powershell
   pwsh -File tests/ui/sandbox/run-suite.ps1 -Dev
   ```

A Sandbox window opens and runs for about an hour. You can keep working, but keep the mouse off the Sandbox window, because a mouse that only crosses it can make a job fail. Cover it with another window, and do not minimize it or lock the PC. Only one Sandbox can run at a time, so the suite refuses to start while another one is open.

To run only some jobs, name them: `-Only tabs,settings`. To test a different build, pass `-Exe <path to PowerPane.exe>` instead of `-Dev`.

## How to read the result

The run ends with one line, such as `SUITE: PASS (16 jobs) in 33.2 min.` Above it is a table with one row per job. The same table is saved as `summary.md` in the run's folder under `tests/ui/out/runs/`, with every job's log and screenshots beside it.

A second table in `summary.md` counts what PowerPane wrote to its own log during each job, such as slow work, freezes and errors. It never changes the verdict. The logs themselves are in the run folder under `app-logs/`.

| A job's verdict | What it means |
|---|---|
| PASS | Every check in the job held. |
| FAIL | At least one check failed. The table shows the first failure. Open that job's log for the rest. |
| ERRORS | The checks passed, but the script itself hit an error, so some checks may not have run. Treat it as a failure. |
| NO VERDICT | The job printed no result at all. Something stopped it early. |
| TIMEOUT | The job ran longer than its time limit. The suite restarted the Sandbox and went on. |

A row can also show a **known** failure. A known failure is understood, written down in the suite list with the reason, and narrow enough that a worse version of the same problem still fails. There is one today: one sample of the beside pane lags by a few pixels at the start of a left-edge drag, which has been true since v4.2.4. The Settings open time used to be the second, until #325 moved its 500 ms budget to a later open, because the first open after start varies by about 200 ms in the Sandbox without any code change.

## What the suite cannot tell you

- **That a check would catch its bug.** Only one job has been proven against an older build that has its bug: `dialog-narrow-311` fails on the build before the #311 fix, as it should. The other jobs pass on good builds, but nobody has yet shown that each one fails on a bad one.
- **How a real Windows 11 desktop behaves.** The Sandbox is close to a real desktop, and the runner is Windows Server. A display scale above 100 %, several monitors, or a third-party shell extension can still behave differently.
- **How stable each job is.** Each job has run a handful of times. A job that fails now and then may not have shown itself yet.

## Where to go next

- [TECHNICAL.md](TECHNICAL.md): how a run works, the result format, the suite lists, the evidence so far, and how to add a job.
- [AGENTS.md](AGENTS.md): what a coding agent must and must not do with this folder.
- [docs/DEVELOPMENT.md](../../docs/DEVELOPMENT.md): building, unit tests, CI and releasing.
