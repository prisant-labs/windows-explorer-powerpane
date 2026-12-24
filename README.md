# Explorer PowerPane

![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6.svg?logo=windows&logoColor=white)
![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4.svg?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-7.3-239120.svg?logo=csharp&logoColor=white)
![UI](https://img.shields.io/badge/UI-WPF-1f6feb.svg)
![License](https://img.shields.io/badge/License-MIT-orange.svg)

A folder sidebar for Windows File Explorer. PowerPane embeds a pinned-folders pane inside every Explorer window, so your groups, recent locations, drives, network shares, and WSL distros travel with the window you are already using. Pin it inside the window, float it beside the window, or run it as a slim screen-edge dock. Everything runs locally as a single tray app, no code is ever injected into Explorer, and all data stays in plain files under your user profile.

## Download

**[Download the installer](https://github.com/prisant-labs/windows-explorer-powerpane/releases/latest/download/PowerPane-x64-setup.exe)** (always the newest version), or open the [latest release](https://github.com/prisant-labs/windows-explorer-powerpane/releases/latest) for the `.zip`, which holds only the program, its license, and `THIRD-PARTY-NOTICES.txt`, with no right-click verb or startup entry. [Installation](#installation) has the details.

[![Latest release](https://img.shields.io/github/v/release/prisant-labs/windows-explorer-powerpane?label=Latest%20release&style=for-the-badge&logo=windows&color=0078D6)](https://github.com/prisant-labs/windows-explorer-powerpane/releases/latest)

![PowerPane inside a File Explorer window, showing pinned groups with tabs, Recent, This PC, Network, Recent Apps, and Quick actions](docs/images/pane-inside-light.png)

PowerPane began as a fork of [QuickPane](https://github.com/lso2/QuickPane) by lso2 (PlexPixel), released under the MIT license. It is developed here under its own name, and [CHANGELOG.md](CHANGELOG.md) lists every version since. See [Author](#author) to support QuickPane's author.

## What's new

<!-- Keep the three newest releases here, one line each, and replace "Next release" with its version and date when tagging. CHANGELOG.md holds every version. -->

- **[4.10.0](https://github.com/prisant-labs/windows-explorer-powerpane/releases/tag/v4.10.0)** (2026-12-24): **Settings > Backup & restore** can save a snapshot of your settings, groups and pins inside PowerPane, and go back to it from a list ([#402, snapshots](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)). PowerPane also takes one by itself when a new version first starts and before you import a settings file. **Back up** and **Restore** for a file are now called **Export** and **Import**.
- **[4.9.0](https://github.com/prisant-labs/windows-explorer-powerpane/releases/tag/v4.9.0)** (2026-12-23): a folder click now works while another File Explorer window is hung ([#377, hung window](https://github.com/prisant-labs/windows-explorer-powerpane/issues/377)). It opens a new window when Explorer has lost track of yours ([#373, lost window](https://github.com/prisant-labs/windows-explorer-powerpane/issues/373)). With several tabs open, it reaches the tab in front ([#349, front tab](https://github.com/prisant-labs/windows-explorer-powerpane/issues/349)). A double-click on a tab or group name now expands or collapses the group, and Settings can make it rename instead ([#368, double-click choice](https://github.com/prisant-labs/windows-explorer-powerpane/issues/368)). A tab can have an icon and a colour ([#369, tab icons](https://github.com/prisant-labs/windows-explorer-powerpane/issues/369)). A file dialog keeps the pane while you move it just after it opens ([#376, dialog hand-offs](https://github.com/prisant-labs/windows-explorer-powerpane/issues/376)), and a dialog that refuses the pane is left alone ([#351, refusing dialogs](https://github.com/prisant-labs/windows-explorer-powerpane/issues/351)). With several windows waiting, panes appear one at a time ([#378, pane startup](https://github.com/prisant-labs/windows-explorer-powerpane/issues/378)). More slow work runs off the thread the pane shares with Explorer ([#379, background work](https://github.com/prisant-labs/windows-explorer-powerpane/issues/379)). **Mark a glitch** in the tray menu records a problem in the log ([#361, glitch marker](https://github.com/prisant-labs/windows-explorer-powerpane/issues/361)).
- **4.7.0** (2026-12-05): right-click a tab and choose **Move to profile** or **Copy to profile** to send that one tab, with its pins, to another profile as a group of its own ([#341](https://github.com/prisant-labs/windows-explorer-powerpane/issues/341)). **Settings > Groups & profiles** names each group by its tabs, joined with " / " as the pane shows them, and says that moving or deleting a group takes every tab ([#339](https://github.com/prisant-labs/windows-explorer-powerpane/issues/339)). **Settings > Keyboard and mouse** says when Windows refused the pane's shortcut or the quick switcher's ([#309](https://github.com/prisant-labs/windows-explorer-powerpane/issues/309)). Opening **Add to PowerPane** while the pane reorders tabs or pins no longer renames them "Recovered" while the reorder runs; a tab or pin stranded under a temporary name, as after a crash, still comes back as "Recovered", now about five seconds later, and can be renamed ([#338](https://github.com/prisant-labs/windows-explorer-powerpane/issues/338)).

[Full changelog](CHANGELOG.md)

## Summary

PowerPane puts your folders one click away inside Explorer itself, with:

- 📁 **Inside, beside, or dock**: embed the pane in each Explorer window and shift its content, float a follower pane at the window's edge, or run dock-only
- 🗂️ **Pinned folder groups**: organize folders into groups and tabs, backed by real folders and shortcuts on disk
- 🕘 **Real Recent**: it tracks the folders you actually browse in Explorer, not only the ones clicked inside the pane
- 🖥️ **This PC, Network, and Linux**: expandable drives and lazy folder trees, plus Network and WSL sections
- 🪟 **Stays at the window's z-level**: the beside pane is an owned window of its Explorer window, never forced above everything else
- 📌 **Desktop dock**: an optional screen-edge AppBar on the left or right edge of a display, with auto-hide and all-virtual-desktops pinning
- 💾 **Open and Save dialog support**: the pane attaches to file dialogs and navigates them too
- 🔎 **Search box**: filters every folder in the pane as you type
- 🚀 **Recent Apps**: the programs you have been using, where a row opens its app and browser rows open out into their profiles
- ⚡ **Quick actions**: copy a path in several formats, create a starter file, open a terminal, run your own commands, act on the files selected in Explorer, and flip Explorer's View > Show options
- 🎯 **Per-app folders**: set a folder as an app's starting point and its Save and Open dialogs land there
- 👤 **Profiles**: independent workspaces, each with its own groups, recents count, and width
- 🎨 **Native feel**: dark and light themes that blend into the Windows shell
- 🔒 **Local storage**: groups are folders of shortcuts and settings are a JSON file you can back up
- ⏪ **Snapshots**: save your settings, groups and pins under **Settings > Backup & restore**, and go back to them from a list

## Features

### Inside, beside, and dock modes

Three ways to show the pane, chosen in Settings:

- **Inside** reparents the pane into each Explorer window and shifts the file view to the right to make room, so the pane reads as part of the window.
- **Beside** floats a follower pane against the left edge of each window without shifting its content. The pane is an owned window of its Explorer window, so Windows keeps it at that window's z-level, on that window's virtual desktop, and hides it when the window is minimized.
- **Off** uses only the desktop dock and leaves Explorer windows untouched.

![Beside mode: the pane floats against the left edge of an Explorer window](docs/images/pane-beside.png)

### Pinned folder groups

Folders live in groups, and a group can hold several tabs.

- Add a folder or file with the **Add to PowerPane** context-menu verb on any folder, file, or drive, on a folder's background, or by dragging it into the pane. On Windows 11 the verb is under "Show more options", or press Shift+F10 on the item
- Create, rename, and delete groups, tabs, and pins
- Drag to reorder groups, tabs, and pins, with a visible drop line while reordering
- Drag one group onto another to merge their tabs, or drag a tab into empty space to make it a new group
- Sort a tab's pins A to Z or newest first, once or kept sorted, from **Sort pins** in its right-click menu
- Give a tab an icon, and the icon a colour, from **Icon** and **Icon colour** in its right-click menu
- Keep a pin above the rest of its tab, whatever the sort, with **Pin to top** in the pin's right-click menu
- A group with a single tab renders like a plain list; with several tabs it shows a horizontally scrollable tab row
- A seeded default group appears on first run so the pane is never empty

![The + menu on a group adds a tab, a group, a folder, or a file](docs/images/plus-menu.png)

![The Sort pins submenu on a tab](docs/images/sort-pins.png)

### Sections

The pane is a stack of sections you can show, hide, reorder, and rename:

- **Search box**: filters the rows already on screen as you type, so it stays instant however many groups are pinned
- **App Folders**: inside a file dialog, the folder you set as that app's starting point
- **Groups**: your pinned folder groups
- **Recent**: folders browsed directly in Explorer, captured through window activation, title changes, and a light periodic check, with a location-URL fallback when the shell returns nothing, and a configurable count from 5 to 50. Folders you choose never appear there, and Clear Recent empties it without touching Windows' own Recent list
- **This PC**: a This PC row that opens the folder and expands to the drives, each drive expanding into subtrees that enumerate lazily like the native Explorer tree
- **Network** and **Linux (WSL)**: each its own section with a proper icon and a visibility toggle
- **Recent Apps**: the programs you have been using, each opening its app

### Native file drag

Drag files or folders from Explorer into a group to pin them. A blue line with "Add to" and the group's name shows where the pin will go, and a drop on a group's header or tab bar outlines the whole group. By default a drop only ever adds a pin: nothing on disk moves.

To file items into a folder by dropping them on it, turn on **Drop onto folders** under Settings > Pane. A folder row that will take the drop turns amber, with a label that says what will happen, such as "Move into Reports". The top and bottom edges of a pinned folder's row still show the blue line, so you can pin beside a folder. **Ask before moving or copying**, on by default, opens a menu after each such drop: Move into, Copy into, Create shortcut inside, Pin to the group, or Cancel. With it off, the drop acts at once with Explorer's rules: it moves on the same drive and copies across drives, while Ctrl forces a copy, Shift forces a move, and Alt creates a shortcut. The operation runs through the shell, so progress, conflicts, and undo behave exactly as they do in Explorer.

### Desktop dock

An optional AppBar at the left or right screen edge, independent of the window pane.

- Auto-hide collapses it to a thin strip that slides out on hover
- A setting shows it on every virtual desktop instead of only the one it opened on
- On a multi-monitor computer, a Display setting picks which monitor it sits on; "Primary display" (the default) tracks whichever monitor Windows currently calls primary, and a specific choice falls back to Primary display if that monitor is ever disconnected ([#146](https://github.com/prisant-labs/windows-explorer-powerpane/issues/146))
- An Edge setting puts it on the left (the default) or right edge of its display. On an edge shared with another display, auto-hide waits briefly before opening, so crossing between displays does not open it ([#177](https://github.com/prisant-labs/windows-explorer-powerpane/issues/177))
- A Height setting makes the auto-hide dock shorter than its display. Turn on **Auto-hide** under **Settings > Pane > Desktop dock**, then pick **Height**: **Full height** (the default), **80 %**, **60 %** or **40 %**. The dock and the strip that opens it sit centred on the edge, never shorter than 320 pixels at 100 % scale. If Height is greyed out, turn on Auto-hide first: a dock that reserves its strip of screen takes that width from maximized windows over the display's whole height anyway. The choice is stored as `desktopDockHeightPercent` in `settings.json` ([#177](https://github.com/prisant-labs/windows-explorer-powerpane/issues/177))
- Clicking a folder navigates the active Explorer window and brings it forward, or opens a new window when none is open

![The desktop dock on the left edge of the screen](docs/images/desktop-dock.png)

### Open and Save dialog support

PowerPane attaches to file Open, Save As, and Select Folder common dialogs and honors the same pane mode as real windows. Inside mode shifts every one of the dialog's controls so nothing overlaps the pane. A dialog with room shares its own width with the pane, as an Explorer window does, and a dialog too narrow to share is widened instead. Beside mode floats a pane against the dialog's edge. Both the classic dialog and the modern common item dialog navigate to the clicked folder, including in a Select Folder dialog, where a click opens the folder rather than choosing it. If a dialog that picks folders cannot be steered safely, the click does nothing.

![The pane inside a Save As dialog](docs/images/save-dialog.png)

### Search

A box at the top of the pane filters every row beneath it as you type. Because it narrows what is already on screen rather than searching the disk, it stays instant however many groups are pinned.

- A heading disappears along with the rows beneath it
- A folder stays visible when something inside it matches
- Escape clears the box

### Recent Apps

The programs you have been using, where a row opens its app rather than a folder. An app reaches the list either by being brought to the front or by having its Save or Open dialog used, and a setting chooses which of the two count.

- Browser rows open out into that browser's profiles, which are read from the browser's own profile list
- Chromium-family browsers and Firefox are both read
- Programs carry the name and icon Windows shows for them, which tells side-by-side installs such as Chrome and Chrome Canary apart
- The folder an app's dialog was last sent to is on the row's right-click menu

### Per-app folders

Right-click a folder while an app's Save or Open dialog is open and choose "Always start {app} here". That app's dialogs then offer the folder from an App Folders section at the top of the pane, which appears only inside a dialog.

### Keyboard navigation

An optional shortcut moves focus into the pane, where the arrow keys move between folders and Enter opens one. It stays off until it is switched on under Settings, Keyboard and mouse, so no key combination is taken from the rest of the system by default. If another program already holds the key, the **Shortcut** card on that page says "Windows refused this key, because another program holds it". Type another combination in its box, such as ctrl+shift+Q, and the note goes away once Windows accepts the key.

### Click actions

Each way of clicking a folder or file in the pane can do its own thing, for anyone who wants a faster route than the right-click menu to a new window, a copied path, or a quick action. If you only ever left-click to open folders, leave this alone: nothing changes unless you choose.

To set it up, open Settings from the tray icon or the gear in the pane, choose **Keyboard and mouse**, and expand **Clicking a folder** or **Clicking a file**. Each card has a box for five gestures: left click, middle click, Ctrl + click, Shift + click, and Ctrl + Shift + click. A choice applies to the next click, with no restart and no button to press.

| Row | Actions a gesture can have |
|---|---|
| Folder | Open here, Open in new window, Open parent folder, a quick action such as **Copy path**, Same as left click, Do nothing |
| File | Open, Open containing folder, Copy path, Same as left click, Do nothing |

A double-click on a tab, or on the name of a group with one tab, expands or collapses the group. The **Double-clicking a tab or group name** card on the same page can make it rename the tab or group instead, or do nothing. Rename is also in each tab's and group's right-click menu, with **Expand group** or **Collapse group** beside it.

**Same as left click** and **Do nothing** are offered for every gesture except left click itself. The quick actions listed are every quick action except **Pin this folder**, the actions that work on files selected in Explorer, and the toggles for Explorer's view options such as **Show hidden items**, because none of those act on a single folder. An action that is off is listed with "(off)" after its name, and a click bound to it does nothing until it is on again. To copy a folder's path with a click, choose **Quick action: Copy path**; it needs the Quick actions section and that action switched on.

For example, set **Middle click** on a folder to **Open in new window**, then middle-click a pinned folder: a second Explorer window opens on it, and the window you were in stays where it was.

- **Nothing changes until you choose.** Left click and every modified click open, as they always have, and middle click does nothing. Left click cannot be set to Do nothing.
- **A click counts only when it starts and ends on the same row.** A press in empty space that is released over a row does nothing.
- **In an Open or Save dialog**, Open in new window opens the folder in the dialog instead, so the dialog keeps its place.
- **A quick action runs from a click only while it is on.** Its row on the Quick actions page and the Quick actions section must both be on. Otherwise the click does nothing, and `events.log` says why.
- **Rows that run something else keep their click.** A Recent Apps row still starts its program, and the This PC row still opens This PC.
- **Not offered:** opening a folder in a new Explorer tab, because Windows has no supported way to do it; Alt + click, which Explorer uses for its own keys; and keyboard versions of these gestures.

### Quick switcher

A second optional shortcut, Ctrl+Alt+Space unless you change it, opens a search box over the window in front. Type part of a pin, a Recent folder, a drive, or a quick action, and press Enter. The Explorer window or Open or Save dialog in front goes to that folder, or the action runs against that Explorer window. With neither in front, the folder opens in a new Explorer window. Escape closes the box. Pins rank above Recent folders when both match equally well. The shortcut also stays off until it is switched on under Settings, Keyboard and mouse. If another program holds the key, the **Quick switcher shortcut** card says Windows refused it; type another combination in its box.

![The quick switcher finding a pinned folder](docs/images/quick-switcher.png)

### Pin shortcuts

Up to nine pinned folders can each have their own key: Ctrl+Alt and a number from 1 to 9, unless you change the prefix. Pressing it sends the Explorer window or Open or Save dialog in front to that folder, the same way the quick switcher does, and with neither in front it opens a new Explorer window. Turn it on under Settings, Keyboard and mouse, Pin shortcuts, then give a folder pin its number with **Assign shortcut** in the pin's right-click menu. Each profile has its own numbers. A number stays with its folder when the pin is renamed, reordered, or moved to another tab or group, and follows the pin when Edit path points it at another folder. File pins get no number. The keys stay off until the switch is on, because each one is taken from every other program. On a keyboard where the right Alt key types extra characters, Ctrl+Alt and a number can be one of them, so choose another prefix, such as Ctrl+Shift, if you type those.

**Assign shortcut** appears in a folder pin's menu only while the switch is on. Its list holds None and the nine keys, with a check mark on the key the folder has now. A key another folder already has shows that folder's name in brackets, and choosing it moves the key to this folder.

To see every key, open **Assigned pin shortcuts** on the same Settings page. It lists the keys of the profile you are using, each with a button that removes it. When a key does nothing, look for one of these notes beside it:

- "Windows refused this key, because another program holds it": choose another number for the folder, or change the prefix in the **Pin shortcut prefix** box.
- "no longer pinned": the folder has no pin in this profile any more, so the key does nothing. Pin the folder again, or remove the key.

### Profiles

Each profile is an independent workspace with its own groups folder, recents count, and sidebar width.

- Switch profiles from the tray icon's right-click menu or from the profile tab row under the title
- The profile tab row can auto-hide, sliding out when the cursor is over the header
- A profile can stay out of the profile tab row: turn off "Show in the profile row" on its page under Groups & profiles. The row still shows the active profile, and the tray menu still lists every profile. A hidden profile leaves the row once you switch to another one. The row appears only when it would show two or more profiles
- Manage profiles on the Settings window's Groups & profiles page, with cards for add, rename, duplicate, and remove. To duplicate a profile, click its card to open its page, then press the copy button beside its name. A box offers a name such as "Work copy", and **Duplicate** makes the copy; a name another profile already has is refused with a note that says so. The copy is a new profile at the end of the list with every group, tab, and pin, in a groups folder of its own, and you stay on the profile you were using. Removing the profile you are using makes the next one in the list active, and removing any other profile keeps you where you are
- A new profile's groups live in `%APPDATA%\PowerPane\Profiles\<name>\Groups`. When that folder is already taken, by another profile or by a folder left on disk, the new profile gets a numbered folder such as `Profiles\Work 2`, while the profile itself keeps the name you typed. Removing or renaming a profile never deletes or moves its folder, so its groups stay on disk. Each profile's folder is its `groupsPath` in `settings.json`, so two profiles that show the same groups share one folder; give one of them a new `groupsPath` to separate them
- Move a group to another profile with a destination picker and a "Copy instead of move" checkbox, so one group can live in more than one profile
- Move or copy one tab to another profile: right-click the tab and choose **Move to profile** or **Copy to profile**, then the profile. The tab, with its pins in their order, becomes a group of its own at the end of that profile's groups. Moving a group's last tab removes the empty group. A pin's keyboard shortcut stays with the profile it was set in, as it does when a whole group moves. Choose Copy to keep the tab in this profile as well. With only one profile, the submenu shows "No other profile". If the move or copy fails, for example because a file in the tab is locked, the tab stays where it was and the error goes to PowerPane's log

### Remembered layout

Section headers, groups, and folder subtrees remember whether they are open, keyed by section type, group folder, and tree path. The state survives pane rebuilds, profile switches, window switches, and restarts.

### Collapsible pane and appearance

- A title header with the logo and a chevron collapses the pane to a thin strip, or toggles auto-hide on the desktop dock
- Dark and light themes, applied live
- Adjustable pane width from 160 to 400 px, dragged from the inner edge
- Settings apply live with no Apply button

![The pane in dark mode](docs/images/pane-inside-dark.png)

## Requirements

- **Windows 11 or Windows 10**, 64-bit. PowerPane is developed and tested on Windows 11, including in Windows Sandbox. Windows 10 is expected to work, but it is not tested regularly. See [Compatibility](#compatibility).
- **.NET Framework 4.8** runtime (preinstalled on current Windows)
- To build from source: **Visual Studio 2019/2022** with the .NET Framework 4.8 targeting pack
- To build the installer: **[Inno Setup](https://jrsoftware.org/isinfo.php)** 6+

## Installation

### Option A: Run a release build

1. Download `PowerPane-<version>-x64-setup.exe` from the [latest release](https://github.com/prisant-labs/windows-explorer-powerpane/releases/latest), or build it yourself below
2. Run the installer. It installs per-user with no administrator rights, registers the **Add to PowerPane** right-click verb, adds a startup entry, and launches PowerPane. Over an existing PowerPane, it upgrades that install in place.
3. Open any Explorer window and the pane appears inside it

The installer is not code-signed yet, so Windows SmartScreen may warn about it. Each release lists SHA-256 checksums and a build provenance attestation, so you can confirm the file came from this repository. To uninstall, use Settings, Apps. Your data stays in `%APPDATA%\PowerPane` until you delete it.

### Option B: Build from source

```bash
git clone https://github.com/prisant-labs/windows-explorer-powerpane.git
```

**Build the app**

1. Open `PowerPane.sln` in Visual Studio
2. Select the **Release | x64** configuration (x64 only)
3. Build the solution. The executable is produced at `PowerPane\bin\x64\Release\PowerPane.exe`
4. Run `PowerPane.exe`

**Build the installer (optional)**

1. Build the app first, then run `pwsh -File scripts/package.ps1`
2. The single-file `PowerPane-<version>-x64-setup.exe` is produced in `dist\`, beside the zip and `SHA256SUMS.txt`

> `package.ps1` passes the build's folder and version to `packaging/Installer.iss`, so it works for `-Configuration Debug` too. Opening `packaging/Installer.iss` in Inno Setup and pressing **Compile** packages the `Release\x64` build.

### Recommended: hide Explorer's own navigation pane

PowerPane sits alongside Windows' built-in navigation pane rather than replacing it, so the two will show side by side until you turn the native one off. In any Explorer window, open the **View** tab, click **Navigation pane**, and uncheck **Navigation pane** so PowerPane is the only tree on the left. The **Show navigation pane** quick action flips the same setting from the pane; see [Quick actions and custom commands](#quick-actions-and-custom-commands).

## Usage

### Pinning folders

- Right-click any folder or file in Explorer, or a drive in This PC, and choose **Add to PowerPane**, or right-click inside a folder's empty background, or drag a folder into the pane. On Windows 11 the verb is under "Show more options", or press Shift+F10 on the item
- Select several items and choose the verb once. One window opens for all of them
- The window asks for a group and a tab, with "New group..." and "New tab..." to make one on the spot, and remembers your last choice. The Add button pins the items into that tab
- Click a pinned folder to navigate the current Explorer window to it. A middle click or a click with Ctrl or Shift held can do something else, such as open a new window or copy the path; see [Click actions](#click-actions)

![The Add to PowerPane window, asking for a group and a tab](docs/images/add-picker.png)

### Groups and tabs

- Drag a group, tab, or pin to reorder it
- Drag one group onto another to merge their tabs
- Drag a tab into empty space to split it into a new group
- Right-click a tab and choose **Sort pins** to order its pins A to Z or by when they were added
- Right-click a pin and choose **Pin to top** to keep it above the tab's other pins. A pin mark shows at the right of its row. Drag a pin into or out of the pinned rows to pin or unpin it, or choose **Unpin from top**
- Right-click a group or section header to rename it

### Quick actions and custom commands

Turn on the **Quick actions** section under **Pane sections** in Settings. Then choose its rows on the **Quick actions** page, where you can also reorder them and reset them to their defaults.

![The Quick actions page in Settings](docs/images/settings-quick-actions.png)

A row acts on the folder on screen, unless its name says "selected". Those rows act on the files selected in Explorer, and say "Nothing selected" when there are none. **Copy path** and the other copy rows that have a form for each item copy the selected items, one per line, when anything is selected, and the folder otherwise. After you go up a level, Explorer selects the folder you came from by itself, and that one selection is ignored, so the folder you are in is copied.

Five rows flip Explorer's own **View > Show** options for every Explorer window: **Show hidden items**, **Show file name extensions**, **Show item check boxes**, **Compact view**, and **Show navigation pane**. Each row's check box shows whether the option is on now, including a change made from Explorer's own menu. An open window changes its navigation pane when it next opens another folder; new windows and tabs change at once. The other four change open windows at once.

To add your own row, give a command a name and a template on the same page. These are invented examples:

| Template | What the row does |
|---|---|
| `code {path}` | Opens the selected item in Visual Studio Code, or the folder when nothing is selected |
| `"C:\Program Files\Git\git-bash.exe" --cd={dir}` | Opens Git Bash in the folder on screen |
| `pwsh -File C:\Demo\tidy.ps1 {paths}` | Runs your script with each selected item as its own argument |
| `C:\Demo\stamp.exe --label={name}` | Runs your program with the selected item's name inside one argument |

The placeholders are `{path}`, `{paths}`, `{dir}`, and `{name}`. Write `{{` and `}}` for literal braces. PowerPane quotes each value, so a folder named `R&D notes` stays one argument.

A placeholder is refused for a program that would read a folder name as code: `cmd`, `wsl`, `wt`, a batch file, PowerShell without `-File`, or `bash -c`. Those programs still work with no placeholder. Quoting cannot make every program safe, so use a placeholder only where the program treats it as a file name, and not after something like `python -c`. Commands in an imported settings file arrive turned off. Restoring a snapshot brings them back as they were.

### Choosing a mode

- Open Settings and pick **Inside**, **Beside**, or **Off** under Pane mode
- Enable the **Desktop dock** for a screen-edge bar that works in any mode

### Profiles

- Switch from the tray menu or the profile tab row under the title
- Leave a profile out of the profile tab row with its "Show in the profile row" switch
- Add, rename, duplicate, remove, and move groups between profiles in the Settings window, and move or copy a single tab to another profile from its menu in the pane

### Settings

![The Pane page of the Settings window](docs/images/settings-pane.png)

- Open Settings from the tray icon or the gear in the pane
- A navigation pane lists the pages, and a search box jumps to a setting
- Adjust mode, theme, pane width, recents count, section visibility and order, the desktop dock and its options, the profile tab row, folders Recent never shows, which apps Recent Apps lists, the keyboard shortcuts, what each click on a folder or file does, and profiles
- The About page shows the running version and a short summary of what is new in it, and offers a download when a newer release is published
- Changes apply live

## Settings and data

All data is stored locally under your user profile:

```
%APPDATA%\PowerPane\
├── settings.json        # All settings, sections, dock options, and profiles
├── Groups\              # Groups, tabs, and pinned shortcuts on disk
├── Snapshots\           # Copies of the settings, groups and pins, from Backup & restore
├── uistate.txt          # Remembered open/closed state of sections, groups, and trees
└── Logs\                # debug.log and events.log, for diagnosis
```

Groups are stored as ordinary folders: a **group** is a folder under `Groups\`, a **tab** is a subfolder, and a **pin** is a `.lnk` shortcut. You can back up, edit, or rearrange the `Groups` tree directly and PowerPane reflects it.

**Snapshots** under **Settings > Backup & restore** are copies of your settings and of every profile's groups and pins, in the `Snapshots` folder beside `Groups`. Restoring one replaces all of them, and saves your current setup first unless you clear the box. The groups that were replaced go to the Recycle Bin, if their drive has one. PowerPane also takes a snapshot by itself when a new version first starts and before you import a settings file, and keeps the newest ten of those. A snapshot leaves out the passwords of remote drives and the folders set with **Always start here**. It is on the same disk as your setup, so it is not a backup against a failed disk.

### Privacy

- **No cloud sync**: everything stays on your computer
- **No accounts**: no login or registration
- **No telemetry**: PowerPane sends no usage data, crash reports, or analytics anywhere
- **Readable formats**: a JSON settings file and ordinary Windows shortcuts you can open and back up anywhere

PowerPane makes one network request of its own, an update check:

- **What it sends**: an HTTPS GET to `api.github.com` for the latest release of `prisant-labs/windows-explorer-powerpane`, with the header `User-Agent: PowerPane/<version>`. Like any web request, it shows GitHub your IP address. It sends nothing else.
- **When it runs**: at most once a day, a few minutes after PowerPane starts, and also when you open the About page in Settings or press "Check for updates" there. To stop the daily check, turn off "Check for updates automatically" on the About page. Opening About still checks.
- **What it does with the answer**: when a newer version exists, it shows one notice per version, adds an item to the tray menu, and puts a dot on About in Settings. It never downloads or installs anything. The notice opens the release page in your browser.

Two other features reach the network only when you use them:

- **Links**: the About page's links, including the link to support QuickPane's author, and the Remote drives page's download buttons open in your default browser when you click them.
- **Remote drives (SSH)**: `sshfs` connects to the servers you enter, when you connect a drive.

### settings.json format

```json
{
  "groupsPath": "%APPDATA%\\PowerPane\\Groups",
  "sections": [
    { "type": "groups",   "visible": true, "order": 0 },
    { "type": "recents",  "visible": true, "order": 1 },
    { "type": "computer", "visible": true, "order": 2 },
    { "type": "network",  "visible": true, "order": 3 },
    { "type": "linux",    "visible": true, "order": 4 }
  ],
  "recentsMaxCount": 15,
  "sidebarWidthPx": 220,
  "mode": "inside",
  "desktopDock": false,
  "desktopDockAutoHide": true,
  "desktopDockAllDesktops": false,
  "profiles": [
    { "name": "Profile 1", "groupsPath": "%APPDATA%\\PowerPane\\Groups", "recentsMaxCount": 15, "sidebarWidthPx": 220 }
  ],
  "activeProfile": 0,
  "showProfileTabs": true,
  "profileTabsAutoHide": false
}
```

A profile left out of the profile tab row carries `"hiddenFromRow": true`. A profile without the key is shown.

The file names only the click gestures you changed, under `clickActions`. A gesture that is missing uses its default, so a file without the key behaves as before:

```json
"clickActions": [
  { "gesture": "middle", "folder": "new-window", "file": "copy-path" },
  { "gesture": "ctrl", "folder": "quick:open-terminal" }
]
```

`gesture` is `left`, `middle`, `ctrl`, `shift`, or `ctrl-shift`. Each action id stands for one choice in Settings:

| Id | Folder row | File row |
|---|---|---|
| `open` | Open here | Open |
| `new-window` | Open in new window | Not allowed |
| `open-parent` | Open parent folder | Not allowed |
| `open-folder` | Not allowed | Open containing folder |
| `copy-path` | Copy path | Copy path |
| `quick:<action id>` | That quick action, such as `quick:open-terminal` | Not allowed |
| `same-as-left` | Same as left click | Same as left click |
| `none` | Do nothing | Do nothing |

An unknown gesture, an id a row does not allow, or `none` or `same-as-left` for `left` is dropped when the file loads, and that gesture keeps its default. Edit the file with PowerPane closed, because PowerPane rewrites it whenever a setting changes.

## Compatibility

| OS | Supported | Notes |
|----|-----------|-------|
| Windows 11 x64 | ✅ | Developed and tested on, including in Windows Sandbox |
| Windows 10 x64 (incl. LTSC) | ✅ | Expected to work. The original project was developed on Windows 10 LTSC, but PowerPane does not test Windows 10 regularly. Windows 11-only features, such as tabs, are skipped there. |
| Windows 11 on Arm | ⚠️ | The installer accepts it from 3.13.0.0, and Windows runs the x64 build through emulation. Nobody has run PowerPane on an Arm computer yet. |
| Windows 8.1 and Windows 7 | ❌ | Not supported. Both are past Microsoft's end of support, and the Explorer window classes differ. |
| macOS / Linux | ❌ | Windows-only (Win32 + WPF) |

## Troubleshooting

### The pane is not showing in Explorer windows

Make sure Pane mode is **Inside** or **Beside** rather than **Off** in Settings. A new window shows the pane the moment Windows has presented it and laid out its toolbar, so the pane appears on its own without you resizing the window. When several windows are waiting, such as when PowerPane starts with them open, their panes appear one at a time, the window in front first.

### A Save dialog saves to the wrong place when I click a folder

PowerPane navigates file dialogs through the address bar rather than the File name box, so clicking a folder changes the location without committing a save. If a third-party app runs its own custom dialog that fights the inside layout, PowerPane drops that dialog to the non-invasive beside pane automatically.

### A click on a folder copies it, opens a new window, or does nothing

A plain click also opens a new window when File Explorer has lost track of the window you clicked in. This can happen after Explorer restarts while a folder window stays open.

Otherwise, check whether that gesture has a click action. Open **Settings > Keyboard and mouse** and check the gesture under **Clicking a folder** or **Clicking a file**; **Same as left click** restores the usual behaviour. A gesture bound to a quick action does nothing while that action or the Quick actions section is off, and `events.log` in the `Logs` folder records a line beginning "a click on a row ran nothing" with the reason. A click also does nothing when the press started outside the row.

### The pane misbehaved and I cannot make it happen again

Right-click PowerPane's tray icon and choose **Troubleshooting > Mark a glitch** as soon as you see it. PowerPane writes a marker to its log, with the size and pane measurements of each Explorer window that has the pane inside it and is not minimized, and its own memory and handle counts. The lines hold numbers only, never a folder or file name, and nothing is sent anywhere. The logs are in `%APPDATA%\PowerPane\Logs`; attach `events.log` and `debug.log` to an issue and say what you saw.

### An Explorer window looks shifted after PowerPane closes

Closing PowerPane restores each window's content view to full width. If a window was mid-load when PowerPane exited, open a new window and it will be normal.

### Build errors about C# syntax

The project uses the C# 7.3 language version that is the default for .NET Framework 4.8. Build with the .NET Framework 4.8 toolchain rather than retargeting the project to a newer framework.

## How it works

PowerPane is a tray application built on WPF and documented Win32 interop only; it never injects code into `explorer.exe`, so a fault in PowerPane can never bring Explorer down. The core ideas:

- **SetWinEventHook** out of process discovers Explorer folder windows and tracks them as they are created, shown, moved, activated, and destroyed
- **Inside mode** reparents a WPF `HwndSource` as a `WS_CHILD` of the `CabinetWClass` window and shifts Explorer's content host (`ShellTabWindowClass`) to the right. A readiness gate holds the shift until the window is actually presented and its toolbar has laid out, so the pane never flashes blank or sits over the toolbar
- **A short burst, not a constant poll**, holds the split the moment a window opens or is activated, because those are the only times Explorer resets its content to full width. Resize is held purely from location events, so dragging the window edge stays smooth
- **Beside mode** makes the Explorer window the pane's owner via `GWLP_HWNDPARENT`, so Windows keeps the pane at that window's z-level and on its virtual desktop with no manual tracking
- **File dialogs** are detected as a `#32770` carrying a `ComboBoxEx32` (classic comdlg32) or a `SHELLDLL_DefView` (modern common item dialog). Requiring `#32770` is deliberate, because the desktop itself hosts a `SHELLDLL_DefView` and must never be matched
- **The desktop dock** reserves the screen edge with `SHAppBarMessage` and pins itself to every virtual desktop through `IVirtualDesktopManager`
- **Groups on disk** are folders of `.lnk` shortcuts, read and written through the shell `IShellLink`, so the model is just files you can see
- **Settings** serialize to JSON with `DataContractJsonSerializer` using atomic temp-then-replace writes, with migration that upgrades older files in place; remembered open/closed state lives in `uistate.txt`

## Project structure

```
PowerPane/
├── PowerPane.sln              # Visual Studio solution
├── packaging/                 # Inno Setup installer script, and Install.ps1 and Uninstall.ps1 for a build
├── CHANGELOG.md               # Version history
├── docs/images/               # Screenshots used in this README (taken in Windows Sandbox)
└── PowerPane/
    ├── PowerPane.csproj       # Project (.NET Framework 4.8, x64, WPF)
    ├── app.manifest           # Per-monitor DPI, runs without elevation
    ├── App.xaml(.cs)          # Tray host and service startup
    ├── Interop/
    │   ├── NativeMethods.cs   # All Win32 P/Invoke
    │   ├── WinEventHook.cs    # Out-of-process window-event hooks
    │   ├── ExplorerNavigator.cs # Navigate a real Explorer window
    │   ├── DialogNavigator.cs # Detect and navigate file dialogs
    │   └── VirtualDesktop.cs  # Virtual-desktop queries and pinning
    ├── Explorer/
    │   ├── ExplorerWatcher.cs # Discovers windows, drives layout, burst enforcer
    │   ├── ExplorerWindow.cs  # One embedded (inside) pane and its content shift
    │   ├── ExplorerFollowerWatcher.cs # Beside-mode follower panes
    │   ├── DialogPaneWatcher.cs # Panes for Open/Save dialogs
    │   ├── DialogInsidePane.cs # Inside-mode pane for a dialog
    │   ├── RecentTracker.cs   # Capture real Explorer navigation
    │   ├── AppBarHost.cs      # Desktop dock AppBar
    │   └── MonitorPicker.cs   # Lists and resolves monitors for the dock's Display setting
    ├── Models/
    │   └── Models.cs          # Settings, profiles, and pinned-folder models
    ├── Services/
    │   ├── SettingsStore.cs   # JSON load, save, migrate
    │   ├── GroupStore.cs      # Groups, tabs, and pins on disk
    │   ├── UiState.cs         # Persistent open/closed state
    │   ├── RecentFoldersService.cs # Recent list model
    │   ├── DriveService.cs    # Drive and tree enumeration
    │   ├── KnownFolders.cs    # Known-folder resolution
    │   ├── ShellLink.cs       # Read and write .lnk shortcuts
    │   ├── FileDropOps.cs     # Shell move/copy/shortcut drops
    │   ├── ThemeService.cs    # Dark / light theming
    │   ├── FluentThemeService.cs # Ported Fluent theme, scoped to the Settings window
    │   ├── ClickActions.cs    # Click gestures, their choices, and what each does on a row
    │   ├── QuickActionLibrary.cs # The built-in quick actions and their defaults
    │   ├── QuickActionRunner.cs  # Runs a quick action
    │   ├── CustomCommandTemplate.cs # Custom command templates: placeholders, quoting, refusals
    │   ├── UpdateService.cs   # Asks GitHub for the latest release
    │   ├── UpdateNotifier.cs  # The daily check and the one-time notice
    │   ├── WhatsNew.cs        # The version summary on the About page
    │   └── Log.cs
    ├── Themes/Fluent/         # Ported Microsoft WPF Fluent theme (see NOTICE.md below)
    └── UI/
        ├── SidebarControl.xaml(.cs)  # The pane shell
        ├── GroupSection.xaml(.cs)    # A group with its tabs
        ├── ComputerSection.xaml(.cs) # This PC, drives, trees
        ├── RecentsSection.xaml(.cs)  # Recent folders
        ├── ShellRootSection.cs       # Network and Linux roots
        ├── FolderItem.xaml(.cs)      # One folder row
        ├── FolderTreeNode.cs         # A lazy tree node
        ├── RowClick.cs               # Runs the click action chosen for a row's gesture
        ├── LazyContextMenu.cs        # Builds a pinned row's menu when it opens
        ├── Settings/                 # The native Settings window, its cards, and its pages
        ├── GroupPickerWindow.xaml(.cs) # The Add to PowerPane picker: group, tab, and items
        ├── TextPrompt.cs             # Top-level prompts for text entry
        ├── DropLineAdorner.cs        # Reorder drop line
        └── DragGhostAdorner.cs       # Drag ghost
```

## Contributing

1. Fork the repository
2. Create a feature branch (`git checkout -b feature/amazing-feature`)
3. Make your changes (keep to documented Win32 and the existing C# 7.3 / .NET Framework 4.8 target)
4. Build and test on Windows 10 or 11. A change to how the pane attaches, a pane section or the Settings window should also pass the UI suite in Windows Sandbox, which [tests/ui/README.md](tests/ui/README.md) explains
5. Commit your changes (`git commit -m 'Add amazing feature'`)
6. Push to the branch (`git push origin feature/amazing-feature`)
7. Open a Pull Request

## Author

QuickPane, the app PowerPane began from, was created by lso2 ([PlexPixel](https://plexpixel.com)). PowerPane would not exist without it.

### ☕ Support QuickPane's author

If PowerPane saves you time, consider supporting the person who created QuickPane. The About page in PowerPane's Settings has the same link.

[![Buy me a coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-FFDD00?style=for-the-badge&logo=buymeacoffee&logoColor=black)](https://plexpixel.com/donate)

## License

MIT, see the [LICENSE](LICENSE) file for details. The license keeps the original project's copyright notice, as MIT requires.

### Third-party code

The Settings window's visual style (`PowerPane/Themes/Fluent/`) is ported from Microsoft's WPF Fluent theme (`dotnet/wpf`, MIT), itself built from the open-source [WPF-UI](https://github.com/lepoco/wpfui) project. See [`PowerPane/Themes/Fluent/NOTICE.md`](PowerPane/Themes/Fluent/NOTICE.md) for the source commit, the ported files, and both copyright notices. The installer and the release zip carry the same notices and the full MIT text as [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt), installed beside `PowerPane.exe` in `%LOCALAPPDATA%\PowerPane`.

---

**⭐ If PowerPane made Explorer feel like home, please star the repository!**

---

*Made with ❤️ for people who live in File Explorer.*
