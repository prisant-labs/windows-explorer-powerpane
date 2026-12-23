# Instructions for coding agents

This file is for AI coding agents working in this repository, such as Claude Code or Codex. People should start with [README.md](README.md) and [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md), which hold the same rules with more background.

## What this repository is

PowerPane is a Windows tray app in C# 7.3, .NET Framework 4.8, and WPF, built for x64 only. It embeds a pinned-folders pane inside File Explorer windows and Open/Save dialogs. The app is listed as Explorer PowerPane and called PowerPane inside Explorer. It began as a fork of `lso2/QuickPane` and was renamed in 4.0.0.0; `LICENSE`, the About page's credit line, and `lso2/QuickPane` citations keep the old name on purpose.

## Commands

| Task | Command |
|---|---|
| Build | `pwsh -File scripts/build.ps1` |
| Build and test | `pwsh -File scripts/test.ps1` |
| Test only | `pwsh -File scripts/test.ps1 -NoBuild` |
| Rules check only | `pwsh -File scripts/check-rules.ps1` |
| UI suite in Windows Sandbox (opens a window, about 35 minutes) | `pwsh -File tests/ui/sandbox/run-suite.ps1 -Dev` |

A change is not done until the build succeeds with no errors and every test passes. `scripts/test.ps1` runs `scripts/check-rules.ps1` first, which fails on the rules below that a compiler cannot see: a `.cs` file missing from the csproj, a direct `SetWinEventHook` call, a raw private-use icon character, `SettingsStore`'s default constructor in a test, and manual install scripts that kill the app or install different files from the installer. It also guards the UI suite: a script under `tests/ui/` without a byte-order mark, a `ci.txt` job that `suite.txt` does not have, a repeated job name, a known pattern on any job but the accepted ones, and any mention of `tests/ui` in `ci.yml`. It also fails on a lane post without a literal job name, and on code under `PowerPane/UI/` that starts a program, opens a new window or writes a shortcut directly. It fails too when the public `Open` or `StartProgram` of `Launcher` does not pass its launch-lane post, or when `Launcher` gains another public or internal method that takes no post.

## Hard rules

- **Never run `PowerPane.exe`** on a developer's desktop unless the developer asks. A single-instance mutex means a second copy, or `--exit`, acts on the developer's own running copy. Use an isolated environment such as Windows Sandbox for UI checks. For the same reason, never run `scripts/dev-run.ps1`: it is for people trying a build on their own desktop.
- **Run UI checks only through the UI suite's runners.** The kit in `tests/ui/` deletes PowerPane's data and drives the desktop, so `tests/ui/kit/guard.ps1` stops it outside Windows Sandbox or a GitHub-hosted runner. Never weaken or bypass the guard. Run the suite before every release and after any change in `Explorer/`, `Interop/`, a pane section, `GroupStore`, or the Settings window, and report a `SUITE: FAIL` instead of running it again until it passes. [tests/ui/AGENTS.md](tests/ui/AGENTS.md) has the rest of the rules.
- **`ui-smoke` stays optional.** The workflow that runs the UI suite on pull requests is not a required check. Never add UI steps to `build-and-test`, and never make `ui-smoke` required.
- **C# 7.3 only.** No switch expressions, `is not` patterns, nullable reference types, `using` declarations, ranges or indices, records, `init`, or target-typed `new()`.
- **Keep slow work off the UI thread.** In inside mode the UI thread shares Explorer's input queue, so a blocking call there stalls Explorer too. Post disk, network, and cross-process COM work with `WorkQueue.Post`. Post a folder navigation the user clicked with `WorkQueue.PostNavigation`, and put nothing else on that lane. `WorkQueue.PostExplorerQuery` is only for `RecentTracker`'s background question of which folder is in front, never for a click. Start a program the user clicked through `Launcher`, which alone posts with `WorkQueue.PostLaunch`. Under `PowerPane/UI/`, open a new window with `ExplorerNavigator.OpenNewWindowAsync`, and change a pin's target with `GroupStore.SetPinTarget` on the store that `PostEdit` passes in. When the UI must wait for an existence check, use `PathStatus.FolderExistsWithin`.
- **Name every lane post.** `WorkQueue.Post`, `PostNavigation`, `PostExplorerQuery`, `PostLaunch`, `PostSettingsWrite` and `WorkLane.Post` take a job name first: a fixed lower-case literal with hyphens, on the same line as the call, never built from a path or from anything a user typed. The log prints it for a slow or failed job (#375).
- **Flush settings before reading the file.** `SettingsStore.Save()` returns before `settings.json` is written. Call `Flush()` before anything reads `settings.json` from disk, never call it from a work-lane job, and never post the write yourself.
- **Hook window events through `WinEventHook`.** Never call `SetWinEventHook` directly, because `WinEventHook` shares one native hook per event range. Cap any cache keyed by path with `LruCache`, and write logs only through `Log`.
- **The pane and Settings follow different rules.** The pane matches Explorer's own navigation pane and takes no third-party UI code. Settings may follow the Windows 11 Settings app, including the ported Fluent styles under `PowerPane/Themes/Fluent/`, which stay in the Settings window's own resources and must never reach `Application.Current.Resources`. The pane matches Explorer's own background color by default; a pane color other than Default, picked from the Pane page's swatches, is the user's own opt-in, never a default a theme, profile, or release chooses for them.
- **A tab's icon and colour live in its `.pane-style` marker.** Never in `settings.json`, and only `GroupStore.SetTabStyle`, called from a menu choice, writes it, so no theme, profile, import or release picks one for anyone. A contrast theme ignores the colour. See [decision 0003](docs/internal/decisions/0003-tab-style-in-a-marker-file.md).
- **A new quick action starts off.** Pass `defaultEnabled: false` in `QuickActionLibrary`, so an update never adds a row to someone's pane. The original ten stay on.
- **Never give a custom command's values to a shell.** `CustomCommandTemplate` splits the template first, substitutes per token, quotes each value with `QuickActionLibrary.QuoteArgument`, and starts the program directly. A new way to run something must keep that order. A program that reads an argument as code belongs in `ShellRefusal`, and quoting does not make it safe.
- **Route a pane row's click through `RowClick`.** A folder or file row in the pane calls `RowClick.Track` and `RowClick.Run`, so it honours the click actions chosen in Settings and acts only on a press and release on the same row. A row that wires its own click handler ignores those choices, as the App Folders rows did until #269's review. Tabs and group headers are not rows: their double-click follows `HeaderClicks` (#368).
- **A failed read is not an empty answer.** A custom command falls back to the folder when nothing is selected, so `ExplorerNavigator.GetSelectedPaths` reports failure as `SelectionReadStatus.Failed`. Never turn that into an empty list.
- **The update check is PowerPane's only network request of its own.** A change to what it sends, when it runs, or a new request needs the README's privacy section changed in the same pull request.
- **Register new files.** `PowerPane/PowerPane.csproj` is a legacy project that lists every file. A new `.cs` file needs a `<Compile Include="..." />` line.
- **Write icon glyphs as escapes.** Segoe icon glyphs are private-use characters, which some tools drop without a trace. Write `"\uE713"` in C# and `&#xE713;` in XAML, never the raw character. The rules check reads every tracked text file, documentation included, because this rule's own example once held the raw character and showed as `""` (#277).
- **Keep the test project out of `PowerPane.sln`.** Visual Studio 2019's MSBuild cannot load it.
- **Tests touch only their own temporary directory.** Never use `SettingsStore`'s default constructor, never call `GroupStore.Recycle` or `DeleteTab` on real folders, never show a window, and pass an `onError` handler to `WorkLane` or `WinEventHub` when a test makes one fail, so the failure stays out of the log in the system temp folder.
- **No personal data** in code, comments, tests, commit messages, issues, or pull requests. Use invented examples such as `C:\Demo\Projects`. Never commit screenshots of a real desktop.
- **Never bypass git hooks** with `--no-verify`. If a hook blocks a commit, fix the content.
- **Never weaken branch protection.** `main` accepts changes only through a pull request whose `build-and-test` check passed. Work on a branch, and never change or remove that rule.
- **No new NuGet packages in the app project** without the maintainer's agreement.
- **Do not push, open pull requests, or file issues** unless the maintainer asks.

## How to make a change

1. Read the code around the change, and match its naming, idioms, and comment style. Comments explain why, often citing the bug that forced a choice.
2. Keep one change per commit, so it can be reviewed and reverted on its own.
3. Put testable decisions in `internal static` methods, and cover them in `tests/PowerPane.Tests`.
4. Run `scripts/test.ps1` before each commit.
5. Record user-visible changes in `CHANGELOG.md` under the next version.

## Where things are

| Folder | Contents |
|---|---|
| `PowerPane/Explorer/` | Attaching the pane to Explorer windows and file dialogs, and tracking recent folders. |
| `PowerPane/Interop/` | Win32 declarations, window-event hooks, and dialog and Explorer navigation. |
| `PowerPane/Services/` | Settings, groups and pins on disk, recent items, updates, hotkeys, logging, and SSH mounts. |
| `PowerPane/UI/` | The pane's sections, prompts, and the folder picker. |
| `PowerPane/UI/Settings/` | The native Settings window: its shell, shared card builders, search index, and one page per settings area. |
| `PowerPane/Themes/Fluent/` | A ported Microsoft Fluent theme, scoped to the Settings window only. See its `NOTICE.md`. |
| `PowerPane/Models/Models.cs` | The settings and group data model. |
| `tests/PowerPane.Tests/` | Unit tests. |
| `tests/ui/` | The UI regression suite: the demo world, the UI Automation helpers, the suite jobs, and the runners for Windows Sandbox and for the `ui-smoke` workflow. Its README, TECHNICAL.md and AGENTS.md explain it. |
| `scripts/` | Build, test, and packaging scripts, and `dev-run.ps1` for people trying a build on their own desktop. |
| `packaging/` | `Installer.iss`, the Inno Setup script that `scripts/package.ps1` compiles, and `Install.ps1` and `Uninstall.ps1`, which install a build by hand without the installer. The three must register the same "Add to PowerPane" keys and install the same files, the scripts must close the app with `--exit` and never kill it, and `scripts/check-rules.ps1` checks all of this. |

The "Traps in the code" table in [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) lists the behaviors that have caused bugs, such as Windows 11 tabs, keyboard focus, file dialogs, profile switches, and pane lifetime. Read it before changing anything in `Explorer/`, `Interop/`, a pane section, `GroupStore`, or the Settings window.

## Local-only notes

A developer may keep an untracked `CLAUDE.md` with machine-specific notes. It imports this file. Never commit it.
