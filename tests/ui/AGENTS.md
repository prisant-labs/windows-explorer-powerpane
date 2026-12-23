# Instructions for coding agents: the UI suite

These rules add to the repository's [AGENTS.md](../../AGENTS.md) for work in `tests/ui/`. [README.md](README.md) explains the suite, and [TECHNICAL.md](TECHNICAL.md) is the full reference.

## Hard rules

- **Never run a kit script or a job on a developer's desktop.** `kit/guard.ps1` stops them outside Windows Sandbox or a GitHub-hosted runner. Never weaken, bypass or remove the guard, and never set `RUNNER_ENVIRONMENT` or `GITHUB_ACTIONS` yourself to get past it. The kit deletes PowerPane's data folders, stops every PowerPane process and closes every Explorer window.
- **Run jobs only through the runners.** On a developer's PC, use `sandbox/run-suite.ps1`, or `sandbox/start.ps1` with `sandbox/job.ps1`. Never call a file in `kit/`, `lib/` or `jobs/` directly.
- **Check for a running Sandbox first.** Run `Get-Process WindowsSandbox*`. Only one Sandbox can run at a time, and another person or session may own it. Never stop a Sandbox you did not start.
- **Say that a window will open.** Starting a Sandbox opens a window on the developer's screen for the length of the run, about 35 minutes for the whole suite. Tell the developer before you start it.
- **Ask for the mouse to stay off that window.** A real mouse that crosses it moves the pointer inside the Sandbox and can send a job's click somewhere else. The kit prints "the pointer was moved from outside" when that happens.
- **Keep `ui-smoke` optional.** Never add UI steps to `ci.yml`'s `build-and-test` job, never make `ui-smoke` a required check, and never change branch protection. Making it required is the maintainer's decision.
- **Use only the demo world.** Jobs use the invented folders under `C:\Demo` and the demo groups. Screenshots from a run are uploaded as public artifacts, so a job must never capture or name anything from a real desktop.
- **Never widen a known pattern to make a run pass.** A known failure needs evidence from more than one run, a note in the suite list that says why it is accepted, and a pattern as narrow as the failure. A new known failure in `suite.txt` or `ci.txt` is the maintainer's decision.

## When to run the suite

- Before every release.
- After any change in `PowerPane/Explorer/`, `PowerPane/Interop/`, a pane section, `GroupStore`, or the Settings window.
- After a change to the kit or to a job that the suite runs.

The suite passes only when its last line reads `SUITE: PASS`. A run that ends in `SUITE: FAIL` is a result to report, with the failing job, its first failure and the run folder, not a run to repeat until it passes. If a job fails once and passes on a second run, report both runs.

## Commands

| Task | Command |
|---|---|
| Whole suite on the dev build | `pwsh -File tests/ui/sandbox/run-suite.ps1 -Dev` |
| Whole suite on another build | `pwsh -File tests/ui/sandbox/run-suite.ps1 -Exe <path to PowerPane.exe> -Label <label>` |
| Some jobs | `pwsh -File tests/ui/sandbox/run-suite.ps1 -Dev -Only tabs,settings` |
| Re-score a run's logs without a Sandbox | `pwsh -File tests/ui/sandbox/run-suite.ps1 -Rescore tests/ui/out/runs/<run folder>` |
| Chosen jobs on the runner, before they join `ci.txt` | `gh workflow run ui-probe.yml --ref <branch> -f jobs=<names> -f repeat=3`. Only when the maintainer asked for it, and never for a job that may fail on a branch with an open pull request |
| The suite's own rules, safe on any machine | `pwsh -File tests/ui/common/selftest.ps1` |
| One job by hand | `start.ps1 -Dev`, then `job.ps1 -Name <name> -File tests/ui/jobs/<name>.ps1 -TimeoutSec 300`, then `stop.ps1`, all in `tests/ui/sandbox/` |

`-Exe` accepts a build from a worktree. The app's name comes from the exe's file name.

## Changing a job or the kit

- Jobs and everything in `kit/` and `lib/` are Windows PowerShell 5.1, saved as UTF-8 with a byte-order mark. The rest of the repository's C# 7.3 rule does not apply here, but PowerShell 7 syntax does not work either.
- Keep the `C:\PowerPaneKit` and `C:\PowerPaneIO` paths. Both runners stage those exact folders.
- A new job uses `suite-lib.ps1`'s `Check` and `Write-Result`. TECHNICAL.md's "Adding a job" lists the steps.
- A job that fails because the app changed is out of date, not proof of a bug. Read the app's change first. When the job is wrong, fix the job and say in its header what changed and why.
- `common/suite-list.ps1` holds the verdict rules for both runners. Change them there, never in one runner only, and add a case to `common/selftest.ps1`.
- `ui-smoke` runs `ci.txt` in parts, and the split and the merge rules are in the same file. Never name a job or count the jobs in `ui-smoke.yml` or in the split, because a new job must land in a part by itself. The job that carries the check must stay named `ui-smoke` and keep `if: always()`, since GitHub reports a skipped job as a success.
- `common/app-log.ps1` matches the app's log lines by their text. A change to one of those lines needs the same change there and in `common/selftest.ps1`.
- Write icon glyphs as escapes, as everywhere in the repository. `scripts/check-rules.ps1` reads these files too.

## Reporting a run

Give the build (file version and the SHA-256 prefix from `summary.md`), the `SUITE:` line, every job that did not pass with its first failure, every known failure that appeared, and the run folder. Say which claims you checked in the logs and which you took from the summary.

For a `beside-edges` miss, give the case, the offset, and whether the offset equals one drag step. A one-step offset is the delayed hide that TECHNICAL.md's "The first sample of a hide case" explains. A `ui-smoke` run's verdict is in its `ui-smoke` artifact, and its logs and screenshots are in `ui-smoke-1` and the other part artifacts. Both runners keep job logs as UTF-8, so a plain search works. In a runner artifact from before v4.9.0 the job logs are UTF-16, so convert those first, for example with `iconv -f UTF-16 -t UTF-8`.
