# Changelog

## [4.11.0] - 2026-12-26

### Added
- **Hide tab**, in a tab's right-click menu, takes a tab out of the pane without deleting it. Its pins stay as they are. **Groups & profiles** in Settings has a switch for each tab, which shows a hidden tab again. A group whose tabs are all hidden is not shown in the pane. The quick switcher and the "Add to PowerPane" window leave hidden tabs out, and a shortcut key for a pin in a hidden tab keeps working ([#420](https://github.com/prisant-labs/windows-explorer-powerpane/issues/420)).
- **Duplicate tab** and **Duplicate group**, in the right-click menus of a tab and a group. The copy goes right after the original and keeps every pin, the order, the sort mode, the icon and the colour. It is named "Projects copy", then "Projects copy 2". A copied group with several tabs keeps their names, because the pane shows such a group by its tabs. A copy that fails partway leaves nothing behind ([#419](https://github.com/prisant-labs/windows-explorer-powerpane/issues/419)).

### Fixed
- A collapsed group stays collapsed, and a group keeps its selected tab, when groups are reordered. Before, moving, adding or duplicating a group could open the collapsed groups below it and take a group with several tabs back to its first tab ([#423](https://github.com/prisant-labs/windows-explorer-powerpane/issues/423)).
- Moving a group to a profile whose groups are on another drive now works. Before, it always failed, and the group stayed where it was. The original goes to the Recycle Bin once the whole group has been copied ([#418](https://github.com/prisant-labs/windows-explorer-powerpane/issues/418)).

## [4.10.2] - 2026-12-26

### Fixed
- A settings file that starts with a byte-order mark, which some editors and scripts add, is now read when PowerPane starts. Before, PowerPane started with the default settings instead, and the next change in Settings replaced the file ([#385](https://github.com/prisant-labs/windows-explorer-powerpane/issues/385)).
- A settings file that PowerPane cannot read is no longer lost. PowerPane still starts with the default settings, but it now says so, and it keeps the old file as `settings.json.unreadable` when it saves new settings ([#385](https://github.com/prisant-labs/windows-explorer-powerpane/issues/385)).
- PowerPane no longer stops answering while an Explorer window is hung with its content out of place. Before, every pane was frozen until that window recovered. The hung window is now left alone, and is put right once it answers ([#399](https://github.com/prisant-labs/windows-explorer-powerpane/issues/399)).
- On a very busy PC, the pane and the file list no longer cover a new Explorer window's tabs, address bar and command bar. The pane now waits for the toolbar, and a window that was placed too high is put right ([#403](https://github.com/prisant-labs/windows-explorer-powerpane/issues/403)).

## [4.10.1] - 2026-12-24

### Fixed
- **Duplicate profile** and copying a group to another profile no longer leave out groups and tabs that are in a cloud-synced folder. Before, a duplicated profile could come out empty. The originals were never changed ([#406](https://github.com/prisant-labs/windows-explorer-powerpane/issues/406)).
- Moving or copying a group to another profile in Settings now says so when it fails. A copy that fails partway no longer leaves half a group behind ([#406](https://github.com/prisant-labs/windows-explorer-powerpane/issues/406)).
- Signing out of Windows, or closing PowerPane, while a restored snapshot's old groups are still going to the Recycle Bin no longer risks losing the restored settings. They are now saved first ([#407](https://github.com/prisant-labs/windows-explorer-powerpane/issues/407)).

## [4.10.0] - 2026-12-24

### Added
- **Snapshots**, in **Settings > Backup & restore**. **Take a snapshot** saves your settings and every profile's groups, tabs, pins, sort modes, icons and colours inside PowerPane, with a name if you like. Each one in the list can be restored or deleted. A restore saves your current setup first, unless you clear the box. The groups that were replaced go to the Recycle Bin. Either everything is restored or nothing changes, and it stops if a group folder holds a file that is not PowerPane's. A snapshot leaves out the passwords of remote drives, and a restore keeps the password of a drive you still have ([#402](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)).
- PowerPane takes a snapshot by itself when a new version first starts on an existing setup, and before you import a settings file. It keeps the newest ten of its own and never removes one that you took ([#402](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)).

### Changed
- **Back up** and **Restore** for a settings file are now called **Export** and **Import**, in a card of their own. The card says that the file holds remote-drive passwords as plain text ([#402](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)).

### Fixed
- Importing a file that is not PowerPane's settings no longer replaces every setting with a default. Before, any JSON object was accepted, such as another program's `package.json` ([#402](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)).
- A damaged settings file no longer changes the running settings when its import fails ([#402](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)).
- A long message in Settings wraps instead of being cut off at the edge ([#402](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)).
- A settings file that starts with a byte-order mark, which some editors add, can now be imported ([#402](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402)).

## [4.9.0] - 2026-12-23

A release mostly about File Explorer being hung, restarted or slow. Two causes of a folder click doing nothing are fixed. More slow work is off the thread the pane shares with Explorer, and the log says more about a glitch. A tab can now have an icon and a colour, and a double-click on a tab expands or collapses its group. This is also the first published release with the changes of 4.7.1 and 4.8.0, listed under those headings. See the [release notes](docs/releases/4.9.0.md).

### Added
- A setting for what a double-click on a tab, or on the name of a group with one tab, does: **Expand or collapse**, **Rename**, or **Do nothing**. It is under Settings, Keyboard and mouse, and a change applies to the next double-click. The group and tab menus also gain **Expand group** or **Collapse group** ([#368](https://github.com/prisant-labs/windows-explorer-powerpane/issues/368)).
- An icon for a tab, and an optional colour for that icon, from **Icon** and **Icon colour** in the tab's right-click menu. A group with one tab shows its tab's icon and offers both submenus in its own menu. Thirteen icons and eight colours are offered, each colour readable on every pane colour. Nothing changes until you choose, a contrast theme keeps the icon's shape and ignores its colour, and the choice travels with the tab through renames, moves and profile copies. Each tab now reports itself to screen readers as a tab with its name, though a screen reader may read the name twice, and nobody has tried one yet ([#369](https://github.com/prisant-labs/windows-explorer-powerpane/issues/369)).

### Changed
- A double-click on a tab or a group's name now expands or collapses the group by default, instead of renaming it. Rename is still in each tab's and group's menu, and choosing **Rename** in the new setting brings the old gesture back ([#368](https://github.com/prisant-labs/windows-explorer-powerpane/issues/368)).
- When several Explorer windows are waiting for a pane, such as when PowerPane starts with them open, PowerPane now adds one pane at a time, to the window in front first. Before, it built them all in one run and could not respond until the last was done ([#378](https://github.com/prisant-labs/windows-explorer-powerpane/issues/378)).
- The log now says how long an Explorer window had been on screen before the pane inside it appeared, and how long before that moment PowerPane began building the pane. The lines hold a window's number and times only, never a title or a folder name ([#378](https://github.com/prisant-labs/windows-explorer-powerpane/issues/378)).
- The log now says which background job was slow or failed. The check for a job still running after five seconds now runs every second instead of every five, so a job of about six seconds is no longer missed while it runs ([#375](https://github.com/prisant-labs/windows-explorer-powerpane/issues/375)).
- The log now says when PowerPane itself stopped answering for half a second or more, for how long, and which known slow step it was in. The lines hold numbers and fixed words only, never a folder name ([#375](https://github.com/prisant-labs/windows-explorer-powerpane/issues/375)).
- The log now says when the blank strip beside the file list was still there after a window's width changed. Before, such a strip logged nothing until it went away ([#375](https://github.com/prisant-labs/windows-explorer-powerpane/issues/375)).
- The log now says more when a file dialog's pane moves to beside it: which check did it, with counts, sizes and times. The new fields hold numbers and fixed words only ([#376](https://github.com/prisant-labs/windows-explorer-powerpane/issues/376)).

### Fixed
- A click on a folder in the pane now opens it in a new window when File Explorer has lost track of the window you clicked in. This can happen after Explorer restarts while a folder window stays open. Before, every click in that window did nothing. A double-click opens one new window, not two. The log now also says when a click opened nothing because the window had closed or because Explorer's list of windows could not be read ([#373](https://github.com/prisant-labs/windows-explorer-powerpane/issues/373)).
- A click on a folder in the pane now works while another File Explorer window is hung. Before, it could do nothing until the hung window recovered. A folder click that cannot reach its own window now gives up after about five and a half seconds, so later clicks no longer wait behind it for as long as the hang lasts ([#377](https://github.com/prisant-labs/windows-explorer-powerpane/issues/377)).
- A file dialog is no longer handed to the beside pane for being moved, such as by a drag of its title bar just after it opened ([#376](https://github.com/prisant-labs/windows-explorer-powerpane/issues/376)).
- After Windows had run for about 25 days without a restart, the pane could leave a dialog that nobody had touched, about 19 seconds after it opened ([#376](https://github.com/prisant-labs/windows-explorer-powerpane/issues/376)).
- On a PC that had been running for between 25 and 50 days, PowerPane no longer checks for Explorer windows to hold in place every few milliseconds from the moment it starts until its first pane appears ([#378](https://github.com/prisant-labs/windows-explorer-powerpane/issues/378)).
- A double-click on the arrow of a group with several tabs toggles the group once. Before, it closed the group and opened it again ([#368](https://github.com/prisant-labs/windows-explorer-powerpane/issues/368)).
- Renaming a collapsed group with one tab keeps it collapsed. Before, the group opened again after the rename ([#368](https://github.com/prisant-labs/windows-explorer-powerpane/issues/368)).
- A quick double press on the "+" button in a group's name no longer starts a rename of the group ([#368](https://github.com/prisant-labs/windows-explorer-powerpane/issues/368)).
- Icons, group edits, drops and quick actions no longer queue behind PowerPane's background question of which folder Explorer shows. A slow Explorer could take many seconds to answer it, and everything behind it waited too ([#374](https://github.com/prisant-labs/windows-explorer-powerpane/issues/374)).
- A late answer about a folder that a window has since left no longer moves that folder to the top of Recent ([#374](https://github.com/prisant-labs/windows-explorer-powerpane/issues/374)).
- Opening a file or an app from the pane, and the download links on the SSH settings page, now starts the program off PowerPane's UI thread, on a background lane of its own. A pane inside Explorer shares Explorer's input through that thread ([#379](https://github.com/prisant-labs/windows-explorer-powerpane/issues/379)).
- A file opened from the quick switcher, the links on the About page and the release page from the update notice no longer wait behind a copy or a group edit that is still running ([#379](https://github.com/prisant-labs/windows-explorer-powerpane/issues/379)).
- **Open in new window** in the pane's menus now starts Explorer off PowerPane's UI thread, as a click set to open a new window already did ([#379](https://github.com/prisant-labs/windows-explorer-powerpane/issues/379)).
- **Edit path** on a pin now closes its prompt at once and writes the shortcut on a background lane, and the row changes when it is written. Before, the check of the new target and the write both ran on PowerPane's UI thread ([#379](https://github.com/prisant-labs/windows-explorer-powerpane/issues/379)).
- Writing a shortcut for a pin now waits at most a second to learn whether the target is a folder. Before, a share that did not answer held it for the network's own timeout ([#379](https://github.com/prisant-labs/windows-explorer-powerpane/issues/379)).
- A change you make to your groups, tabs or pins now rebuilds the pane's Groups section once. Before, most changes rebuilt it twice, the second time for nothing, and a change with several steps, such as renaming a group with one tab, rebuilt it once more for each step ([#381](https://github.com/prisant-labs/windows-explorer-powerpane/issues/381)).
- The copy actions in a pin's **Quick actions** menu now copy the path of a folder that is gone or on a share that does not answer. Before, they copied nothing, and a share that did not answer held up other background work until the network gave up ([#381](https://github.com/prisant-labs/windows-explorer-powerpane/issues/381)).

## [4.8.0] - 2026-12-19

Never published as a release. Its changes first ship in 4.9.0.

A release for finding and removing causes of an unsteady pane. One click in the tray now marks a glitch in the log, the log says more about what PowerPane was doing, and several small defects in how the pane attaches, listens and saves are fixed.

### Added
- **Mark a glitch** in the tray's Troubleshooting menu. One click writes a marker, the size and pane measurements of each Explorer window that has the pane inside it and is not minimized, and PowerPane's current memory and handle counts to its log, so a glitch you just saw can be matched to what PowerPane was doing ([#361](https://github.com/prisant-labs/windows-explorer-powerpane/issues/361)).
- The resource line in `debug.log` now also says how many panes are open, how many Explorer tabs PowerPane follows, and how busy each background lane is. A background job that runs longer than five seconds is written to `events.log` while it is still running, not only after it finishes ([#361](https://github.com/prisant-labs/windows-explorer-powerpane/issues/361)).
- PowerPane writes a `strip` line to `events.log` when the file list sits about a pane width to the right inside its own container, and another when that ends, to find the cause of the blank strip. It only measures and never moves a window ([#346](https://github.com/prisant-labs/windows-explorer-powerpane/issues/346), still open).

### Fixed
- A window that Windows 11 kept preloaded and hidden gets the same short settling time when it is first shown as a window opened normally. Before, that time had already run out while the window was hidden, so the pane could attach to a half-laid-out window ([#356](https://github.com/prisant-labs/windows-explorer-powerpane/issues/356)).
- With several tabs open, the check that hides the pane while you drag a window's border now reads the tab in front, as a click in the pane already does ([#357](https://github.com/prisant-labs/windows-explorer-powerpane/issues/357)).
- Expanding or collapsing a group, a section or a folder no longer rewrites the saved-state file on the thread the pane shares with Explorer. The file is written in the background and finished at sign-out and exit ([#359](https://github.com/prisant-labs/windows-explorer-powerpane/issues/359)).
- An Explorer tab that could not be followed no longer leaves a connection held, and a tab PowerPane has stopped following no longer records anything if Explorer sends it a late event ([#358](https://github.com/prisant-labs/windows-explorer-powerpane/issues/358)).
- A pane beside a window that fails while it is being built now lets go of what it had subscribed to ([#360](https://github.com/prisant-labs/windows-explorer-powerpane/issues/360)).

## [4.7.1] - 2026-12-18

Never published as a release. Its changes first ship in 4.9.0.

With several tabs open, a click in the pane now reaches the tab in front, and a file dialog that refuses the pane is left alone instead of being reshaped every second. PowerPane also records its own memory and handle use in its log, to help find the cause of slowdowns over a long uptime.

### Added
- PowerPane now writes one line to `debug.log` every 30 minutes with its own memory use, handle and thread counts, and GDI and USER object counts. A slow leak shows as a trend over days, and comparing the managed heap with private bytes tells managed growth from native growth ([#352](https://github.com/prisant-labs/windows-explorer-powerpane/issues/352)).

### Fixed
- With several tabs open in one File Explorer window, a click in the pane now opens the folder in the tab in front. Before, it could open it in a background tab, because Explorer does not always keep the front tab's window on top, which is how PowerPane told the tabs apart. PowerPane now finds the front tab by the name the window title starts with. The same fix applies to the folder Recent records and to the selection that selection actions read ([#349](https://github.com/prisant-labs/windows-explorer-powerpane/issues/349)).
- A file dialog that will not take the pane inside it, usually one from a program running as administrator, no longer shifts and snaps back about once a second while it is open. PowerPane now stops trying for that dialog, leaves it without a pane, and writes one line to its log naming the app, the step that failed and the Windows error ([#351](https://github.com/prisant-labs/windows-explorer-powerpane/issues/351)).

## [4.7.0] - 2026-12-05

A tab can now move or copy to another profile on its own, Settings names each group the way the pane does and says when Windows refuses a shortcut, and a reorder that is still running can no longer be renamed "Recovered".

### Added
- A tab can now move or copy to another profile on its own. Right-click the tab and choose **Move to profile** or **Copy to profile**, then the profile. The tab arrives as a group of its own at the end of that profile's list, with its pins and their order. Before, only a whole group could change profiles, from Settings ([#341](https://github.com/prisant-labs/windows-explorer-powerpane/issues/341)).

### Fixed
- Settings > Keyboard and mouse now says when Windows refused the shortcut that moves focus into the pane, or the quick switcher shortcut, because another program holds that combination. Before, the card showed the shortcut as if it worked, and pressing it did nothing. The note uses the same words as a refused pin shortcut and goes away once the key registers ([#309](https://github.com/prisant-labs/windows-explorer-powerpane/issues/309)).
- Settings > Groups & profiles now names each group the way the pane does, by its tabs, such as "Drafts / Reports / Archive". Before, it showed the name the group had when it was made, so a group could be listed under the name of one tab, often not the first, and moving or deleting it took tabs the row never mentioned. Moving or copying a group of several tabs now says that every tab goes with it and names them, and deleting one says how many tabs it holds ([#339](https://github.com/prisant-labs/windows-explorer-powerpane/issues/339)).
- Opening the "Add to PowerPane" picker while the pane was reordering tabs or pins can no longer rename the ones being moved to "Recovered". PowerPane now renames a tab or pin left under a temporary name only when it is still there a few seconds later, and hides it from the pane until then ([#338](https://github.com/prisant-labs/windows-explorer-powerpane/issues/338)).

## [4.6.1] - 2026-12-04

A fix release: a drive dragged into a tab keeps its name, and reordering tabs by drag keeps the selection and lands where the marker shows.

### Fixed
- A drive dragged into a tab, such as `D:\` from This PC, is now named for its drive letter. Before, a drive dropped at a place in a tab became a pin named "Recovered": its name kept the colon, which a file name cannot hold, so the pin's shortcut could not take its name. Pins already named "Recovered" still open the right drive, and renaming them fixes them ([#332](https://github.com/prisant-labs/windows-explorer-powerpane/issues/332)).
- Reordering tabs by drag no longer changes which tab is selected. Before, the selection stayed in the same place, so dropping a tab at the front of the row selected it and changed the folders shown below ([#333](https://github.com/prisant-labs/windows-explorer-powerpane/issues/333)).
- A tab dragged to the right now lands where the drop marker shows. Before, it landed one place further right, so the first of three tabs dragged between the other two ended up last ([#333](https://github.com/prisant-labs/windows-explorer-powerpane/issues/333)).
- The drop marker in the tab row now stays shown while a tab is dragged across the row. Before, it vanished and came back as the pointer crossed from one tab to the next ([#333](https://github.com/prisant-labs/windows-explorer-powerpane/issues/333)).

## [4.6.0] - 2026-12-01

Dropping files from Explorer onto a folder in the pane no longer moves or copies them unless you turn it on, and every drag from Explorer now says what the drop will do.

### Changed
- Dropping files from Explorer onto a folder in the pane no longer moves or copies them into that folder unless you turn it on. Before, a file dropped on a pinned folder, a Recent folder or a drive left its old place without a question, and the highlighted row looked like a place to add a pin. Now a drop only adds a pin. To file items into folders by dropping them, turn on **Drop onto folders** under Settings > Pane ([#328](https://github.com/prisant-labs/windows-explorer-powerpane/issues/328)).
- With **Drop onto folders** on, every drop onto a folder asks first, for files as well as folders: Move into, Copy into, Create shortcut inside, Pin to the group, or Cancel. The choice Explorer would have made is in bold. Turn off **Ask before moving or copying** under it to act at once with Explorer's rules ([#328](https://github.com/prisant-labs/windows-explorer-powerpane/issues/328)).

### Added
- A drag from Explorer now says what the drop will do. A blue line carries "Add to" and the group's name, a drag over a group's header or tab bar outlines the whole group, and with **Drop onto folders** on a folder that will receive the items turns amber with a label such as "Move into Reports". The top and bottom edges of a pinned folder's row show the line, so a pin can still go beside a folder ([#329](https://github.com/prisant-labs/windows-explorer-powerpane/issues/329)).

## [4.5.1] - 2026-12-01

A fix release: Escape closes a pane menu inside Explorer and inside a file dialog, and two Settings search results now leave keyboard focus where it is useful.

### Fixed
- Searching Settings for **Check for updates** now puts keyboard focus on that button, and pressing it with the keyboard keeps focus there. The button used to grey out while the About page's own update check ran, and a greyed-out button cannot hold focus, so focus fell back to the window. The button now stays available during a check, and a press while a check is running does nothing ([#317](https://github.com/prisant-labs/windows-explorer-powerpane/issues/317)).
- Choosing a Settings search result whose control is greyed out or hidden inside a collapsed section now leaves keyboard focus somewhere useful. Before, the right page opened and focus went nowhere. The collapsed section now opens, and a greyed-out row such as the desktop dock's Display, Edge or Height sends focus to the switch that turns it on ([#319](https://github.com/prisant-labs/windows-explorer-powerpane/issues/319)).
- Escape now closes a pane menu inside Explorer and inside a file dialog. Before, the menu stayed open, because Explorer's own file list still had the keyboard, and in a Save As or Open dialog the Escape cancelled the dialog instead. While one of its menus is open, the pane now borrows the keyboard, and it gives it back to the window that had it when the menu closes, or when a prompt opened from the menu closes. This covers right-click menus and the "+" menu, but not the menu that asks what to do with a dropped file ([#321](https://github.com/prisant-labs/windows-explorer-powerpane/issues/321)).

## [4.5.0] - 2026-11-28

Pinned folders can now have keyboard shortcuts and can stay at the top of their tab, a profile can be duplicated, and a narrow Save As or Open dialog keeps its address bar when the pane attaches.

### Added
- Pin shortcuts: up to nine pinned folders can each have a key, Ctrl+Alt and a number from 1 to 9 by default. The key sends the Explorer window or file dialog in front to that folder, or opens a new window when neither is in front. Turn it on under Settings > Keyboard and mouse > Pin shortcuts, where you can also change the prefix and see every assigned key, then use **Assign shortcut** in a folder pin's right-click menu. Each profile has its own keys, and a duplicated profile starts with a copy of them. A key follows its folder through renames, reorders and moves, and follows Edit path. It is off by default, and Settings says when Windows refuses a key because another program holds it ([#299](https://github.com/prisant-labs/windows-explorer-powerpane/issues/299)).
- A pin can stay at the top of its tab: right-click it and choose **Pin to top**. Pins pinned to top show a pin mark at the right of their row and stay above the tab's other pins in every sort order, including A to Z and newest first, and among themselves they follow the tab's order. **Unpin from top** puts the pin back; in a tab in your own order it returns to the place it had. Dragging a pin into the pinned rows pins it, and dragging it below them unpins it. Move up and Move down stay on their own side. A pin moved to another tab arrives unpinned, unless you drop it among that tab's pinned pins. The mark is a `!` after the number in the shortcut's file name, such as `003!_Apollo.lnk`, so it travels with the pin; an older version of PowerPane shows that pin under its file name ([#301](https://github.com/prisant-labs/windows-explorer-powerpane/issues/301)).
- A profile can be duplicated: open it under Settings > Groups & profiles, press the copy button beside its name (screen readers call it Duplicate profile), and confirm the name, which starts as "Work copy" for a profile called Work. The new profile goes at the end of the list with a copy of every group, tab and pin, the same order and sort modes, and the same Recents count and pane width. It starts shown in the profile row, and the profile you are using stays active. The copy has a groups folder of its own, so editing one profile never changes the other. A name another profile already has is refused ([#300](https://github.com/prisant-labs/windows-explorer-powerpane/issues/300)).

### Fixed
- A narrow Save As or Open dialog no longer loses its address bar or its Hide Folders button when the pane attaches. PowerPane could attach before the dialog was shown, while its controls were still at temporary places, and then kept putting them back there: the file list covered the address bar, and the Hide Folders button shrank to nothing. The pane now waits until the dialog is visible ([#311](https://github.com/prisant-labs/windows-explorer-powerpane/issues/311)).

### Changed
- The Backup & restore page now says that a backup holds your settings but not your groups and pins, which stay in each profile's groups folder.

## [4.4.0] - 2026-11-25

A profile can now stay out of the pane's profile row, and three fixes keep things readable and separate: open panes and Settings follow a live light or dark switch, every new profile gets its own groups folder, and removing a profile keeps you on the one you were using.

### Added
- A profile can stay out of the pane's profile row: turn off Show in the profile row on its page under Settings > Groups & profiles. The row still shows the active profile, hidden or not, and the tray menu still lists every profile. The row now appears only when it would show two or more profiles. Settings files without the new `hiddenFromRow` key show every profile, as before ([#6](https://github.com/prisant-labs/windows-explorer-powerpane/issues/6)).

### Fixed
- Switching Windows between light and dark mode while PowerPane runs no longer leaves the pane unreadable. An open pane used to keep its old background while its folder names took the new theme's text colour, so they all but disappeared until the Explorer window was closed. An open Settings window had the same problem, with a blank navigation column. Both now follow the switch in either direction ([#302](https://github.com/prisant-labs/windows-explorer-powerpane/issues/302)).
- A new profile always gets a groups folder of its own. Before, a profile with the same name as another, a name differing only in letter case, the name of a removed profile, or a renamed profile's old name moved into that folder, so both profiles showed the same groups. The profile keeps the name you typed, and its folder gets a number, such as `Work 2`. Profiles that already share a folder are not changed ([#303](https://github.com/prisant-labs/windows-explorer-powerpane/issues/303)).
- Removing a profile listed above the one you are using no longer switches you to a different profile. The profile you were on stays active, with its own groups and settings ([#6](https://github.com/prisant-labs/windows-explorer-powerpane/issues/6)).

## [4.3.0] - 2026-11-22

The auto-hide desktop dock can now be shorter than its display, and two fixes make the pane follow slow and missing folders more closely: a pinned folder that goes missing dims sooner, and rows on network drives get their real icons.

### Added
- The auto-hide desktop dock can be shorter than its display: Settings > Pane > Desktop dock > Height offers 80 %, 60 % and 40 % of the display's height, centred, never shorter than 320 px. The default stays full height. The choice is greyed out unless auto-hide is on, because a dock that reserves its strip of screen takes that width from maximized windows over the display's whole height anyway ([#177](https://github.com/prisant-labs/windows-explorer-powerpane/issues/177)).

### Fixed
- A pinned folder that goes missing, such as a folder on a network share that dropped, now dims the next time the pane is drawn, such as when another Explorer window opens, and comes back to normal the same way when the folder returns. Before, the row kept its old look until something made PowerPane read the groups again, such as a pin being added ([#136](https://github.com/prisant-labs/windows-explorer-powerpane/issues/136)).
- Network and removable drives under This PC, SSH drives, the Linux row, and folders listed under a pinned folder on a network share now show their real icons once the drive answers. Before, they could keep a plain folder icon for as long as PowerPane ran ([#139](https://github.com/prisant-labs/windows-explorer-powerpane/issues/139)).

## [4.2.4] - 2026-11-22

A fix release, mostly for resizing: Explorer's own navigation pane stays visible while you drag an Explorer window's border, file dialogs keep PowerPane inside when resized by their corner grip, and a beside pane stays up for a right-edge drag. The desktop dock also stays on its strip after a display scale change, and the manual install scripts close PowerPane the way the installer does. 4.2.3 was built as a draft and never published, so this is the first release with its fixes, and they are listed here.

### Fixed
- The desktop dock, with auto-hide off, now stays on the strip of screen it reserves when you change that display's scale in Windows Settings. Before, the dock could grow wider than its strip and cover part of a maximized window, or shrink and leave a gap, until PowerPane restarted ([#160](https://github.com/prisant-labs/windows-explorer-powerpane/issues/160)).
- Resizing an Explorer window by its border no longer slides Explorer's own navigation pane under PowerPane for the length of the drag. When the window shows Explorer's navigation pane, PowerPane steps aside as soon as the window starts changing size and comes back beside Explorer's navigation pane when you let go. With Explorer's navigation pane turned off, PowerPane stays up, so no empty strip appears. Moving a window by its title bar, or clicking its border without dragging, never hides it ([#285](https://github.com/prisant-labs/windows-explorer-powerpane/issues/285)).
- Resizing an Open or Save dialog by the dotted grip in its bottom-right corner, or with the keyboard, now keeps PowerPane inside the dialog, as dragging its border already did. A drag on the grip used to move the dialog's controls at every step and then move PowerPane out beside the dialog ([#234](https://github.com/prisant-labs/windows-explorer-powerpane/issues/234)).
- The manual install scripts in the source code, `packaging\Install.ps1` and `packaging\Uninstall.ps1`, now close PowerPane the way the installer does, by asking it to exit. Before, they killed it, so the watchdog could start it again partway through and Explorer windows kept PowerPane's layout. `Install.ps1` now finds every file before it closes a running copy, so a missing build no longer closes the app for nothing. It installs the same four files as the installer, including `PowerPane.exe.config`, which makes the pane follow each display's scale. `Uninstall.ps1` stops without removing anything when PowerPane does not close, and it now removes the Start menu shortcut. The installer and the release zip are unchanged ([#288](https://github.com/prisant-labs/windows-explorer-powerpane/issues/288)).
- With PowerPane beside a window or dialog, dragging that window's right edge no longer hides PowerPane, because it stays in the right place. Moving the window, or dragging its left, top, or bottom edge, still hides PowerPane until you let go ([#235](https://github.com/prisant-labs/windows-explorer-powerpane/issues/235)).

## [4.2.3] - 2026-11-20

Never published as a release. Its draft passed its checks, but its changes first ship in 4.2.4, together with a later fix, and are listed there.

## [4.2.2] - 2026-11-18

A small change to the click settings: folder clicks list one Copy path instead of two.

### Changed
- **Clicking a folder** under **Settings > Keyboard and mouse** no longer lists **Copy path** next to **Quick action: Copy path**, which did the same thing. A folder click set to **Copy path** in 4.2.0 or 4.2.1 becomes **Quick action: Copy path**. That quick action works only while it and the Quick actions section are on, and it does nothing on a pinned folder that no longer exists. **Clicking a file** keeps **Copy path** ([#282](https://github.com/prisant-labs/windows-explorer-powerpane/issues/282)).

## [4.2.1] - 2026-11-18

A small fix release: the Settings window's title lines up with its caption buttons, a maximized Settings window keeps its edges, and the installer and zip carry the third-party notices for the Settings window's styles.

### Fixed
- The icon and title at the top of the Settings window sat lower than the minimize, maximize, and close buttons, and the title was crowded against the icon. They now line up with those buttons, with the spacing Windows 11 uses: the icon 16 px from the edge and the title 16 px after it. A maximized Settings window also no longer cuts off a few pixels at its top and left edges ([#276](https://github.com/prisant-labs/windows-explorer-powerpane/issues/276)).
- The installer and the release zip now include `THIRD-PARTY-NOTICES.txt`, the licence and copyright notices of the Microsoft Fluent styles that the Settings window is built on. Only PowerPane's own licence shipped before. The installer puts it beside `PowerPane.exe` and `LICENSE.txt` in `%LOCALAPPDATA%\PowerPane`. The **Third-party notices** card under **Settings > About** names the file in PowerPane's install folder instead of a path that exists only in the source code ([#278](https://github.com/prisant-labs/windows-explorer-powerpane/issues/278)).

## [4.2.0] - 2026-11-17

Each click on a folder or file in the pane can do its own thing: middle click, Ctrl + click, Shift + click, and Ctrl + Shift + click can open a new window, open the parent folder, copy the path, or run a quick action. Three small fixes come with it: a sharp Settings icon, the gear at the bottom right of the pane, and an About page that says what QuickPane is.

### Added
- Each click gesture on a folder or file in the pane can do its own thing. Under **Settings > Keyboard and mouse**, the **Clicking a folder** and **Clicking a file** cards set left click, middle click, Ctrl + click, Shift + click, and Ctrl + Shift + click separately. A folder click can open the folder here, open it in a new window, open its parent folder, copy its path, or run a quick action that is switched on. A file click can open the file, open its containing folder, or copy its path. Nothing changes until you choose: left click and the modified clicks open, as before, and middle click does nothing. In an Open or Save dialog, a new window opens the folder in the dialog instead ([#269](https://github.com/prisant-labs/windows-explorer-powerpane/issues/269)).

### Changed
- The **Keyboard** page in Settings is now called **Keyboard and mouse**.
- The pane's Settings gear sits at the bottom right of an expanded pane, below the collapse button. A collapsed pane still shows it centred in its strip ([#272](https://github.com/prisant-labs/windows-explorer-powerpane/issues/272)).
- The About page says what QuickPane is. The Licence card says PowerPane began as a fork of QuickPane by lso2 (PlexPixel) and is developed under its own name, and the **Support QuickPane's author** link says it opens the donation page of QuickPane's creator ([#273](https://github.com/prisant-labs/windows-explorer-powerpane/issues/273)).

### Fixed
- The icon at the top left of the Settings window was the large icon shrunk to fit, so it looked blurred. It now uses the icon drawn for its size, matching the pane's own header at every display scale, and the taskbar and Alt+Tab get their own sizes too ([#271](https://github.com/prisant-labs/windows-explorer-powerpane/issues/271)).
- A click on a pane row counts only when the button is pressed and released on that same row. Pressing in empty space and releasing over a row used to open it, and now does nothing. This also applies to Recent Apps rows and the This PC row. The App Folders rows in an Open or Save dialog follow the click settings too ([#269](https://github.com/prisant-labs/windows-explorer-powerpane/issues/269)).

## [4.1.1] - 2026-11-17

A small release that restores credit to QuickPane's author: a support link on the About page and an Author section in the README. Nothing else changes.

### Added
- The About page in Settings has a **Support QuickPane's author** link, below the Licence card's credit. It opens the donation page of PlexPixel, who created QuickPane, the app PowerPane began from. The pane itself still has no donation link ([#266](https://github.com/prisant-labs/windows-explorer-powerpane/issues/266)).

### Changed
- The README has an **Author** section again. It names QuickPane's creator and links to their donation page, in place of the single line under the credit ([#266](https://github.com/prisant-labs/windows-explorer-powerpane/issues/266)).

## [4.1.0] - 2026-11-15

The first release numbered with Semantic Versioning. The right-click verb becomes "Add to PowerPane" and works on files and drives, each group gains a **+** menu and **Sort pins**, and the pane inside Open, Save As, and Select Folder dialogs gets several fixes. See the [release notes](docs/releases/4.1.0.md).

### Added
- Five quick actions flip Explorer's own **View > Show** options: **Show hidden items**, **Show file name extensions**, **Show item check boxes**, **Compact view**, and **Show navigation pane**. Each row shows a check box that matches the setting, including a change made from Explorer's own menu. The settings apply to every Explorer window. The first four change open windows at once; the navigation pane changes in an open window when it next opens another folder, and in new windows and tabs at once. They start off, under Settings > Quick actions.
- A **Sort pins** submenu on a tab's right-click menu, and on the header menu of a group that has one tab. **A to Z (keep sorted)** and **Recently added (keep sorted)** keep a tab ordered by themselves, so a pin added by any other route than a drop at a line lands in its place. **Sort A to Z once** reorders the tab one time, and **Manual order** turns keep-sorted off without moving anything. A tab stays in manual order until you choose otherwise. Dropping a pin, file, or folder at a line, or using Move up or Move down, puts a sorted tab back in manual order with the order you left on screen ([#241](https://github.com/prisant-labs/windows-explorer-powerpane/issues/241)).
- The right-click verb now appears on files and on drives as well as on folders and folder backgrounds ([#242](https://github.com/prisant-labs/windows-explorer-powerpane/issues/242)).
- The verb's window lets you choose a tab as well as a group, with "New group..." and "New tab..." entries, and remembers the group and tab you used last. It is reachable by keyboard and its controls are named for screen readers.
- Selecting several items and choosing the verb opens one window for all of them, however Explorer starts the verb, and an item whose launch arrives while the window is open joins it.
- The verb's window skips items already pinned in the chosen tab and says so before you confirm, such as "1 of 3 items is already in this tab and will be skipped." When every item is already there, **Add** is turned off, so you choose another tab or cancel. A path matches whatever its letter case, a trailing backslash, or a forward slash ([#252](https://github.com/prisant-labs/windows-explorer-powerpane/issues/252)).

### Changed
- Releases are numbered with [Semantic Versioning](https://semver.org) from this release on, with three-part tags such as v4.1.0. The program's own version still has four parts, such as 4.1.0.0, because Windows requires them, and the About page shows it as 4.1.0. The update check compares the two shapes correctly, so a copy of 4.0.0.1 is offered 4.1.0.
- When an app's file dialog rearranges itself over the pane, only that dialog moves the pane beside. The app's later dialogs move beside for the rest of the session only after a second dialog does the same, where one used to be enough, so dialogs from different apps look the same more often.
- **Copy path** and the other folder copy actions now copy the items selected in Explorer, one per line, when anything is selected, and the folder's path when nothing is. This covers the quoted, forward-slash, WSL, Markdown link, file URL, and folder name copies. **Copy parent folder path** and the PowerShell change-directory copy still always use the folder. After you go up a level, or back to a parent folder, Explorer selects the folder you came from by itself; that one selection is ignored, so Copy path copies the folder you are in. The **Copy selected...** actions are unchanged and still copy only a selection.
- The icon is the streamlined PowerPane logo, without the title bar the 4.0.0.0 icon had. The tray, the pane header, Settings, the Start menu, and Add or Remove Programs all show it.
- Each release now also carries the installer as `PowerPane-x64-setup.exe`, a name without the version, so [releases/latest/download/PowerPane-x64-setup.exe](https://github.com/prisant-labs/windows-explorer-powerpane/releases/latest/download/PowerPane-x64-setup.exe) always downloads the newest installer. The file is identical to `PowerPane-<version>-x64-setup.exe`, and `SHA256SUMS.txt` and the provenance attestation cover both names.
- The **+** at the end of a group's tab strip, and the **+** in a one-tab group's header, now open a menu to add a tab, a group below, a folder, or a file. Each entry names what it adds to, such as `Add tab to "Mira / Orion"...` for a group with the tabs Mira and Orion, and a folder or file goes into the tab that is selected when you click. The group's right-click menu builds the same entries, and a tab's right-click menu has the folder and file ones, aimed at that tab. A name's underscores now show in these menus ([#243](https://github.com/prisant-labs/windows-explorer-powerpane/issues/243)).
- After **Add tab** from a **+** menu or a group's right-click menu, the new tab is the selected one, so a following **Add folder** or **Add file** goes into it ([#253](https://github.com/prisant-labs/windows-explorer-powerpane/issues/253)). A tab made from the verb's window leaves the selection as it was.
- The right-click verb is renamed from "Pin to PowerPane" to "Add to PowerPane", because Explorer already uses "pin" for its own verbs. The window's title reads "Add to PowerPane" and its confirm button reads "Add". Inside the pane, pins are still called pins. On Windows 11 the verb is under "Show more options".

### Fixed
- An open Open, Save As, or Select Folder dialog with the pane inside no longer redraws itself about once a second while nothing changes. The redraw cost the app that owns the dialog about half a second of processor time per idle minute in Windows Sandbox, and could show as flicker.
- Clicking a pin in a **Select Folder** dialog opened in another app now opens that folder. It used to choose the folder and close the dialog, as if you had pressed Select Folder. If a dialog that picks folders cannot be steered safely, the click now does nothing instead.
- A Select Folder dialog no longer opens one pane width wider each time. The pane now takes its strip from inside a dialog that has room for it, the way it does in an Explorer window, so the dialog closes at the size it opened at. A dialog that had already grown wide also keeps its pane inside instead of moving it beside.
- The pane stays up while you drag an Explorer window's border. It used to hide until you released, which left an empty strip when Explorer's own navigation pane is turned off. During the drag, the left edge of Explorer's content sits behind the pane, and it moves over beside the pane when you release.
- A Quick actions row darkens when you click it or press Enter or Space on it, so a click shows it landed even for an action with nothing else to show, such as a copy.
- The name box for a new tab, a new group, a rename, or a pin's path now opens next to the control you used, on the pane's own monitor, instead of at the bottom of the screen. The box for a new tab says which group it goes into ([#243](https://github.com/prisant-labs/windows-explorer-powerpane/issues/243)).
- The name box for a new tab, a new group, a rename, or a pin's path now takes the pane's colours, including a pane colour chosen on the Pane page and a Windows contrast theme. In dark mode its text box is dark instead of white. Under a contrast theme its warning is drawn in the text colour, in semibold. The name boxes in the Settings window are unchanged ([#254](https://github.com/prisant-labs/windows-explorer-powerpane/issues/254)).
- A tab or group name is checked as you type. An invalid character, a trailing dot or space, or a tab name already in the group shows a message and turns off OK, where the name used to be changed without a word ([#243](https://github.com/prisant-labs/windows-explorer-powerpane/issues/243)).
- An item added from the right-click verb lands in the tab you choose. The old window offered groups only and pinned into the group's active tab as its separate process saw it.
- The verb's window opens fully on the monitor the pointer is on, sized for that monitor's scale.

## [4.0.0.1] - 2026-11-12

Two fixes for the pane inside Open, Save As, and Select Folder dialogs.

### Fixed
- An Open, Save As, or Select Folder dialog with the pane inside keeps its search box. Making room for the pane pushed the search box past the dialog's right edge, where it was cut off ([#238](https://github.com/prisant-labs/windows-explorer-powerpane/issues/238)).
- Dragging the pane's width grip inside a file dialog resizes that dialog's pane when the drag ends. It used to resize every Explorer window's pane but not the dialog's own. The dialog keeps its size, and its content gives up or takes back the difference. A pane beside a dialog follows the grip as it moves ([#239](https://github.com/prisant-labs/windows-explorer-powerpane/issues/239)).

## [4.0.0.0] - 2026-11-11

With this release, this fork of QuickPane was renamed Explorer PowerPane, to go its own way as a separate project. QuickPane itself continues under its original author. The release changes the name, the icon, and where the program and its data are stored, and it installs beside QuickPane rather than over it. See the [release notes](docs/releases/4.0.0.0.md), which describe moving your groups, pins, and settings across.

### Changed
- The app is Explorer PowerPane in the Start menu, Add/Remove Programs, the installer, and About, and PowerPane in the pane header, the tray, and window titles. The program lives in `%LOCALAPPDATA%\PowerPane`, settings and pins in `%APPDATA%\PowerPane`, and the folder verb is "Pin to PowerPane". The repository is now `prisant-labs/windows-explorer-powerpane`, and the old address redirects.
- A new icon, a window with a lightning bolt in its side pane, replaces QuickPane's star in the tray, the pane header, Settings, the Start menu, and Add/Remove Programs.
- The installer has its own Add/Remove Programs identity, and it stops with a message while QuickPane is still installed, because both running would attach two panes to every Explorer window.
- A groups folder inside QuickPane's old data folder, in copied settings or in a backup QuickPane made, is read as the same place inside `%APPDATA%\PowerPane`. A groups folder chosen anywhere else is left as it is.
- A pin's menu item "Remove Shortcut" is now "Remove pin", the word the rest of the app uses.

## [3.13.0.1] - 2026-11-09

Pins inside QuickPane's own pickers. See the [release notes](docs/releases/3.13.0.1.md).

### Changed
- QuickPane's own file and folder pickers, such as Browse in "Edit path", Add folder, and Restore settings, now list your pins in their own navigation pane, under a QuickPane heading, instead of getting a pane attached. The attached pane did not follow these pickers when they were moved or resized. The list shows what the pane shows: each expanded group's visible tab, folders only, in the same order. A pin on a drive or share that does not answer is left out rather than holding the picker. Other programs' Open and Save dialogs keep the pane ([#231](https://github.com/prisant-labs/windows-explorer-quickpane/issues/231)).

## [3.13.0.0] - 2026-11-09

A quick switcher, control over what Recent shows, and an installer that runs on Arm. See the [release notes](docs/releases/3.13.0.0.md).

### Added
- A quick switcher. An optional shortcut, Ctrl+Alt+Space unless you change it, opens a search box over the window in front that finds pins, Recent folders, drives, and quick actions together. Enter sends the Explorer window or Open or Save dialog in front to the folder, or runs the action against that Explorer window, and Escape closes the box. The shortcut is off until it is turned on under Settings, Keyboard ([#226](https://github.com/prisant-labs/windows-explorer-quickpane/issues/226)).
- Folders Recent never shows. A Recent row's right-click menu gains "Never show this folder", and the Recent page in Settings lists the hidden folders, adds one, and shows one again. Recent neither shows nor records a hidden folder or anything inside it, and the list is shared by every profile ([#224](https://github.com/prisant-labs/windows-explorer-quickpane/issues/224)).
- Clear Recent, on the Recent page in Settings, empties the Recent section. Windows' own Recent list and Quick Access keep their items, and a folder opened again shows again ([#224](https://github.com/prisant-labs/windows-explorer-quickpane/issues/224)).
- Trace events for diagnosing stalls. A performance trace started with Windows Performance Recorder or PerfView now shows when QuickPane's background jobs, pane rebuilds, and calls into Explorer start and end. QuickPane writes nothing until someone on the same computer starts a trace, sends nothing anywhere, and keeps folder and file names out of the events. `docs/DEVELOPMENT.md` describes how to record one ([#219](https://github.com/prisant-labs/windows-explorer-quickpane/issues/219)).

### Changed
- The "Recent apps" page in Settings is now "Recent", with the new Recent folders controls above the Recent apps choice ([#224](https://github.com/prisant-labs/windows-explorer-quickpane/issues/224)).
- Changing the Recents count refreshes Recent at once, instead of at its next scan ([#224](https://github.com/prisant-labs/windows-explorer-quickpane/issues/224)).

### Fixed
- A custom command whose program ended in a dot or a space, such as `cmd.exe.` or `run.bat.`, got past the check that refuses Command Prompt, batch files, and other programs that read a folder name as code. Windows drops those trailing characters when it opens the file, so the command still ran Command Prompt. The check now reads the program the way Windows opens it ([#222](https://github.com/prisant-labs/windows-explorer-quickpane/issues/222)).
- The installer runs on Windows 11 on Arm, which runs QuickPane's x64 build through emulation. It refused those computers before. Nobody has yet run QuickPane on an Arm computer, so how well it works there is untested ([#215](https://github.com/prisant-labs/windows-explorer-quickpane/issues/215)).

## [3.12.0.2] - 2026-11-06

A small precaution for the automatic update check.

### Fixed
- The automatic update check no longer gives way to mouse and keyboard input, which once delayed it until the cursor moved. That delay was seen once and could not be repeated, so this is a precaution ([#199](https://github.com/prisant-labs/windows-explorer-quickpane/issues/199)).

## [3.12.0.1] - 2026-11-05

Much lighter with many pinned folders, a What's new card on the About page, and clearer rows on two settings pages.

### Added
- The About page has a What's new card with a short summary of this version and a link to its full release notes. The summary ships inside the program, so it adds no network request. The row that opens the whole changelog is now called Changelog ([#208](https://github.com/prisant-labs/windows-explorer-quickpane/issues/208)).

### Changed
- A pinned folder's right-click menu is built when it opens, not when the pane builds. With many pins and several Explorer windows, QuickPane uses far less memory and rebuilds the pane far faster: in a test with 508 pins and three windows, private memory went from about 410 MB to 118 MB, and a rename stalled the pane for about 0.6 seconds instead of 3 to 4. The menu looks and works as before ([#210](https://github.com/prisant-labs/windows-explorer-quickpane/issues/210)).
- Each row on the Pane sections settings page has its own icon. They all shared one list icon, which looked like the drag grip beside it ([#207](https://github.com/prisant-labs/windows-explorer-quickpane/issues/207)).
- Rows on the Pane sections and Quick actions settings pages have an info button beside the label. Its tooltip says what the row is, and for a section, when it does not appear. Built-in quick actions move their description there, so their rows are shorter and more fit on screen. A custom command keeps its template on the row ([#205](https://github.com/prisant-labs/windows-explorer-quickpane/issues/205)).
- The SSH section is now called Remote drives on the Pane sections page, in the pane's section header, and in its row menu, the same as its Settings page. A header you renamed keeps your name ([#204](https://github.com/prisant-labs/windows-explorer-quickpane/issues/204)).

### Fixed
- The Backup & restore card in Settings stays at its own height. It stretched to fill the page, with its icon at the top and its buttons in the middle ([#201](https://github.com/prisant-labs/windows-explorer-quickpane/issues/201)).
- Rows on the Quick actions settings page show the same icon as their row in the pane, instead of a blank gap ([#202](https://github.com/prisant-labs/windows-explorer-quickpane/issues/202)).
- On the Pane sections and Quick actions settings pages, the on/off switch has more room from the Move buttons ([#203](https://github.com/prisant-labs/windows-explorer-quickpane/issues/203)).

## [3.12.0.0] - 2026-11-04

Quick actions you can extend: 18 more built-in actions, custom commands, and actions on the files selected in Explorer. QuickPane also tells you when a new version exists. See the [release notes](docs/releases/3.12.0.0.md).

### Added
- QuickPane tells you when a new version exists. At most once a day, it asks GitHub for the latest release. A newer version shows one notice per version, an item in the tray menu, and a dot on About in Settings. Nothing is downloaded or installed, and the notice opens the release page. Turn off "Check for updates automatically" on the About page to stop the daily check ([#176](https://github.com/prisant-labs/windows-explorer-quickpane/issues/176)).
- Ten more quick actions, each off until you turn it on: Copy folder name, Copy parent folder path, Copy as file URL, Copy PowerShell change-directory command, New PowerShell script, New README, New .gitignore, Open PowerShell here, Open WSL here, and Pin this folder ([#189](https://github.com/prisant-labs/windows-explorer-quickpane/issues/189)).
- Custom commands. On the Quick actions settings page, give a command a name and a template such as `code {path}`, and it becomes a row you can turn on, reorder, edit, and delete. The placeholders are `{path}`, `{paths}`, `{dir}`, and `{name}`, and QuickPane quotes each value, so names with spaces or symbols are safe. A program comes from PATH or a full path, starts directly in the folder, and never runs elevated. A placeholder is refused for a program that would read a folder name as code, such as `cmd` or a batch file. Commands in a restored backup arrive turned off ([#190](https://github.com/prisant-labs/windows-explorer-quickpane/issues/190)).
- Quick actions can act on the files selected in Explorer. Eight new actions, each off until you turn it on, copy the selected names, paths, quoted paths, forward-slash paths, WSL paths, file URLs, or Markdown links, one per line, or open the selection in Visual Studio Code. Custom command placeholders `{path}`, `{paths}`, and `{name}` also use the selection when there is one. "Copy path" and the other folder actions still act on the folder. When the selection cannot be read, an action says so in its row and stops, so a command never falls back to the folder by mistake ([#191](https://github.com/prisant-labs/windows-explorer-quickpane/issues/191)).

### Changed
- A quick action added in a new release now starts in its own default state, so an update does not add rows to your pane. Reset to default restores that same state ([#189](https://github.com/prisant-labs/windows-explorer-quickpane/issues/189)).

### Fixed
- With a window maximized, the width grip of a desktop dock with auto-hide off can be dragged again. The maximized window's invisible frame covered the whole grip, so the grip is now wider on that dock ([#185](https://github.com/prisant-labs/windows-explorer-quickpane/issues/185)).

## [3.11.0.2] - 2026-11-03

The first published release of the redesigned Settings window. 3.11.0.0 and 3.11.0.1 were built as drafts and never published, so this release also carries everything listed under both.

### Added
- The desktop dock can sit on the left or the right edge of its display. A new Edge row under the Desktop dock card on the Pane page picks the side; left stays the default, so existing settings keep today's placement. The width grip and the title chevron follow the edge ([#177](https://github.com/prisant-labs/windows-explorer-quickpane/issues/177)).
- On an edge that is shared with another display, auto-hide now waits about 300 ms before opening, so moving the pointer from one display to the other no longer flashes the dock open ([#177](https://github.com/prisant-labs/windows-explorer-quickpane/issues/177)).
- On the Pane sections and Quick actions Settings pages, drag a row by the dotted handle at its left edge to move it, with a line showing where it will land. Press Escape to cancel a drag. Move up and Move down stay for keyboard use ([#178](https://github.com/prisant-labs/windows-explorer-quickpane/issues/178)).
- Both pages now have a Reset to default button, after a confirmation, that restores the default order and the on/off state of every row. Section names you renamed are kept ([#178](https://github.com/prisant-labs/windows-explorer-quickpane/issues/178)).

### Changed
- Settings now opens on the Pane page. The navigation order is Pane, Pane sections, Groups & profiles, Quick actions, Recent apps, Keyboard, Remote drives, Backup & restore, and About ([#180](https://github.com/prisant-labs/windows-explorer-quickpane/issues/180)).
- The Settings page for SSH connections is now called Remote drives, which names what you get (a remote folder that shows up as a drive letter) rather than the protocol behind it. A search for "ssh" still finds it ([#175](https://github.com/prisant-labs/windows-explorer-quickpane/issues/175)).

### Fixed
- A long inline confirmation in Settings wraps its message and scrolls into view, so its buttons stay inside the window.

## [3.11.0.1] - 2026-11-02

Never published as a release. Its changes first ship in 3.11.0.2. 3.11.0.0 was built as a draft and never published, because a desktop test found the defects fixed below, so this version also carries everything listed under 3.11.0.0.

### Added
- A Quick actions section in the pane, off by default: one click to copy the current folder's path (plain, quoted, forward-slash, WSL, or a Markdown link), add a new text file, Markdown file, or dated folder, or open the folder in Windows Terminal (falling back to PowerShell) or Visual Studio Code. Turn it on from the new Quick actions Settings page, which also enables, disables, and reorders each action; a pinned folder's right-click menu offers the same actions against that folder. Inside a file dialog, or on the desktop dock, the section stays hidden, since neither has a current folder the way an Explorer window does.
- A Pane color card on the Settings Pane page offers a row of color swatches for the pane's background, matching Windows 11 Personalization > Colors. Default keeps Explorer's own color; any other choice is your own opt-in and applies to every open pane at once, with no restart ([#134](https://github.com/prisant-labs/windows-explorer-quickpane/issues/134)).
- On a multi-monitor computer, a new Display row under the Desktop dock card picks which monitor the dock sits on, by name and resolution. "Primary display" (the default) always tracks whichever monitor Windows currently calls primary; a specific choice is remembered by a stable device id and falls back to the primary display if that monitor is ever disconnected. The dock re-places itself when a display is connected, disconnected, rearranged, or changes resolution ([#146](https://github.com/prisant-labs/windows-explorer-quickpane/issues/146)).

### Changed
- When the groups folder changes in several bursts while background work is busy, QuickPane now rescans it once instead of once per burst. The log also notes when background work backs up or one task runs longer than 5 seconds ([#77](https://github.com/prisant-labs/windows-explorer-quickpane/issues/77)).
- Icons and drive details now load in the background. A pane appears at once with generic icons, and the real ones fill in a moment later, so a slow disk, a custom icon handler, or an expanded folder with thousands of subfolders no longer holds up Explorer. A finished icon now updates only the rows that show it, instead of rebuilding every pane section ([#76](https://github.com/prisant-labs/windows-explorer-quickpane/issues/76), [#78](https://github.com/prisant-labs/windows-explorer-quickpane/issues/78)).
- Changing a setting that does not affect what the pane shows, such as ending a drag of the pane's width or editing the keyboard shortcut, no longer rebuilds every open pane, so expanded folders stay open. Changes to sections, profiles, the groups folder, or SSH drives still rebuild the pane ([#51](https://github.com/prisant-labs/windows-explorer-quickpane/issues/51)).
- Renaming, moving, merging, adding, and deleting groups, tabs, and pins from the pane now happens in the background, so a groups folder on a slow or network disk no longer freezes Explorer during an edit. An edit started just before a profile switch is dropped instead of landing in the other profile, and checking whether a drop on the pane holds folders gives up after a short wait instead of the network timeout ([#75](https://github.com/prisant-labs/windows-explorer-quickpane/issues/75)).
- Each row on the Pane sections page is now a compact, single-line card instead of a full two-line one, since the On/Off switch already says whether the section shows ([#154](https://github.com/prisant-labs/windows-explorer-quickpane/issues/154)).
- About now sits as the last item in the navigation pane's own list, directly under Backup & restore, instead of pinned below it behind a divider ([#154](https://github.com/prisant-labs/windows-explorer-quickpane/issues/154)).
- Settings changes are now written to `settings.json` in the background, so a slow or redirected AppData folder no longer freezes the Settings window or stalls Explorer. QuickPane waits for the last write before it exits and before it makes a backup, and a backup now reports "Backup failed" if the settings could not be written, instead of saving an older copy ([#163](https://github.com/prisant-labs/windows-explorer-quickpane/issues/163)).

### Fixed
- A beside pane (a "Beside Explorer window" pane, or a dialog's pane after it was moved or forced beside) no longer trails behind the window it follows while that window is dragged. It now hides for the length of the drag and reappears in place once the drag ends ([#147](https://github.com/prisant-labs/windows-explorer-quickpane/issues/147)).
- Each Settings navigation item's icon now sits on the same line as its label, instead of slightly above it ([#154](https://github.com/prisant-labs/windows-explorer-quickpane/issues/154)).
- Keyboard focus on a Settings navigation item now draws a ring around the item's own rounded highlight, instead of thin lines above and below it across the full width of the column ([#150](https://github.com/prisant-labs/windows-explorer-quickpane/issues/150)).
- Turning on the desktop dock with auto-hide off no longer walks the dock across the screen and squeezes every maximized window into a narrow strip at the far edge. The dock now reserves one strip at the monitor's left edge and keeps it through settings changes and taskbar changes ([#145](https://github.com/prisant-labs/windows-explorer-quickpane/issues/145)).
- The icon at the left of each Settings card is now drawn in the theme's text color. In dark mode it was near-black on a dark card and almost invisible ([#149](https://github.com/prisant-labs/windows-explorer-quickpane/issues/149)).
- Auto-hide and Show on all virtual desktops, under the Desktop dock card, and Auto-hide under Profile tabs, now grey out while their own card's switch is off, instead of staying active controls that do nothing until the switch is back on ([#150](https://github.com/prisant-labs/windows-explorer-quickpane/issues/150)).
- The Settings Pane page shows its icons again, in the navigation pane and on the Pane mode, File dialogs, Desktop dock, and Profile tabs cards. An edit made for the pane color card had emptied them ([#134](https://github.com/prisant-labs/windows-explorer-quickpane/issues/134)).
- QuickPane now guards against a crash that could end it after Explorer restarts. When a window it draws into loses the window above it, QuickPane releases that window's content before Windows text input can trip over the dead handle ([#148](https://github.com/prisant-labs/windows-explorer-quickpane/issues/148)).
- Opening Settings no longer logs a "Specified index is already in use" crash, and each profile on the Groups page now shows its group count instead of staying at "Loading groups…" ([#143](https://github.com/prisant-labs/windows-explorer-quickpane/issues/143)).
- The guard against the crash after an Explorer restart now also checks whenever any window closes, and whenever one of QuickPane's own windows starts to move, so a pane whose host window vanished is released sooner. The once-a-second check also keeps running while QuickPane is busy, which it is during an Explorer restart ([#159](https://github.com/prisant-labs/windows-explorer-quickpane/issues/159), [#148](https://github.com/prisant-labs/windows-explorer-quickpane/issues/148)).
- A beside pane stays hidden for the whole of a keyboard move of the window it follows (Alt+Space, Move, then the arrow keys) and of a drag with the mouse buttons swapped, instead of reappearing after 4 seconds in the middle of the move ([#161](https://github.com/prisant-labs/windows-explorer-quickpane/issues/161)).
- When the display chosen for the desktop dock is disconnected, the Display row now shows "Saved display (not connected)" instead of pretending "Primary display" is chosen, so picking "Primary display" really switches the dock to it ([#162](https://github.com/prisant-labs/windows-explorer-quickpane/issues/162)).
- Choosing the Display result in Settings search now moves keyboard focus to the Display box, as every other result does ([#164](https://github.com/prisant-labs/windows-explorer-quickpane/issues/164)).
- In a high-contrast theme, a switch that is On but greyed out, such as Auto-hide while Desktop dock is off, keeps its outline instead of fading into the card behind it ([#165](https://github.com/prisant-labs/windows-explorer-quickpane/issues/165)).

## [3.11.0.0] - 2026-10-30

Never published as a release. A desktop test of its draft found defects, and its changes first ship in 3.11.0.2.

Settings is now a Windows 11 Settings-style window, with its own navigation pane, search box, and cards, in place of the old tabbed panel.

### Added
- The Settings window now has a navigation pane, a search box that jumps straight to a setting, a breadcrumb for sub-pages, and a Mica backdrop on Windows 11. Its visual style is ported from Microsoft's WPF Fluent theme and stays scoped to the Settings window, so the pane keeps its existing look ([#89](https://github.com/prisant-labs/windows-explorer-quickpane/issues/89), [#90](https://github.com/prisant-labs/windows-explorer-quickpane/issues/90)).
- Eight pages replace the old tabs: Groups & profiles, Pane, Pane sections, Recent apps, Keyboard, Backup & restore, SSH drives, and About ([#90](https://github.com/prisant-labs/windows-explorer-quickpane/issues/90), [#91](https://github.com/prisant-labs/windows-explorer-quickpane/issues/91), [#92](https://github.com/prisant-labs/windows-explorer-quickpane/issues/92), [#93](https://github.com/prisant-labs/windows-explorer-quickpane/issues/93), [#94](https://github.com/prisant-labs/windows-explorer-quickpane/issues/94), [#95](https://github.com/prisant-labs/windows-explorer-quickpane/issues/95)).
- Every Settings control now has an accessible name, and keyboard navigation moves through the navigation pane, then the open page, in reading order, with a visible focus ring throughout ([#96](https://github.com/prisant-labs/windows-explorer-quickpane/issues/96)).

### Changed
- The update check on the About page now runs only when that page opens or you press "Check for updates," not every time Settings opens ([#95](https://github.com/prisant-labs/windows-explorer-quickpane/issues/95)).
- Renaming a profile, reordering its groups, and moving a group to another profile now use buttons, such as Rename, Move up, Move down, and Move to profile, instead of drag and drop ([#91](https://github.com/prisant-labs/windows-explorer-quickpane/issues/91)).
- Reordering pane sections now uses Move up and Move down buttons instead of dragging a row ([#92](https://github.com/prisant-labs/windows-explorer-quickpane/issues/92)).
- Settings now writes how long it took to open, and how long it took to switch pages, to the log, to help decide whether it needs its own UI thread ([#97](https://github.com/prisant-labs/windows-explorer-quickpane/issues/97)).

## [3.10.0.11] - 2026-10-30

### Fixed
- While an Explorer window's border is dragged, the pane now steps aside, so Explorer's own navigation tree stays fully visible during the drag instead of sitting under the pane. The pane returns beside the tree on release. Moving a window by its title bar leaves the pane in place ([#102](https://github.com/prisant-labs/windows-explorer-quickpane/issues/102)).
- An Open or Save dialog with the pane inside no longer switches to the pane beside it. The common Save dialog applies its remembered size just after it appears, and that size change was read as the dialog fighting the pane, which sent that dialog and every later one from the same app beside. The pane is now fitted inside the size the dialog chose, and the dialog keeps one size from one open to the next. Dragging a dialog's border hides the pane until release, and a dialog dragged too narrow to share goes beside on its own without affecting the app's later dialogs ([#103](https://github.com/prisant-labs/windows-explorer-quickpane/issues/103)).
## [3.10.0.10] - 2026-10-30

Never published as a release. Its fix first shipped in 3.10.0.11.

### Fixed
- Dragging the border of an Explorer window that has the pane no longer makes the window flicker. Explorer puts its content back at full width on every step of a drag, and the pane moved it back each time, so Explorer's own navigation tree and the file list jumped under the pane and back about a hundred times in a two-second drag. The pane now leaves the window to Explorer until the mouse button is released, and then restores the layout once. During the drag, Explorer's navigation tree sits under the pane, and it returns beside the pane on release ([#99](https://github.com/prisant-labs/windows-explorer-quickpane/issues/99)).

## [3.10.0.9] - 2026-10-29

These fixes come from an independent review of 3.10.0.8.

### Fixed
- After a profile switch, an edit made before the new profile's groups finished loading was written into the previous profile's folder, and reordering groups could move the previous profile's group folders into the new one. The pane now drops the old groups at once, discards a scan that finished for the old folder, and refuses an edit on a group, tab, or pin outside the current groups folder. This was a regression in 3.10.0.8 ([#68](https://github.com/prisant-labs/windows-explorer-quickpane/issues/68)).
- A pane section closed while a rebuild was waiting could subscribe itself again, so it stayed in memory and kept rebuilding for the rest of the session. Closing a section is now final, and a closed pane ignores rebuilds that were already queued ([#69](https://github.com/prisant-labs/windows-explorer-quickpane/issues/69)).
- With several Windows 11 tabs, the tab in front was read before the list of Explorer windows, so a tab switch during a slow listing could send a click to the previous tab. The tab in front is now read again after the list ([#72](https://github.com/prisant-labs/windows-explorer-quickpane/issues/72)).

### Changed
- Loading settings at startup no longer creates the groups folder on the UI thread. A groups folder on a share that does not answer no longer holds up startup; the background scan creates the folder ([#70](https://github.com/prisant-labs/windows-explorer-quickpane/issues/70)).
- A pin click in an Open or Save dialog's pane goes to the navigation thread first. Recording the app for Recent Apps now happens afterwards in the background, and writes to `recentapps.txt` take turns ([#71](https://github.com/prisant-labs/windows-explorer-quickpane/issues/71)).
- The shared window event hook reports in the log when a hook cannot be removed, or is removed from the wrong thread ([#73](https://github.com/prisant-labs/windows-explorer-quickpane/issues/73)).
- `docs/DEVELOPMENT.md` records that the Recent check can miss a short visit to a folder with the same name as the one before ([#74](https://github.com/prisant-labs/windows-explorer-quickpane/issues/74)).

## [3.10.0.8] - 2026-10-29

### Fixed
- A folder click in the pane could wait for unrelated background work to finish first, such as the Recent check, a probe of an offline network path, or a large drag-and-drop copy. Folder clicks in Explorer windows, file dialogs, and the desktop dock now run on a thread of their own, so a click waits only for an earlier click ([#38](https://github.com/prisant-labs/windows-explorer-quickpane/issues/38)).
- Clicking Browse in Edit path, or opening any folder picker, froze the pane and Explorer for the network timeout, twice, when the starting folder was on a share that did not answer. A disconnected mapped drive timed out once for every level of the path. Each check now gives up after a second, and the picker opens without a starting folder ([#41](https://github.com/prisant-labs/windows-explorer-quickpane/issues/41)).

### Changed
- In an Explorer window with only one tab, a folder click and the Recent check stop at the first matching shell window instead of reading the list of every open tab on the desktop ([#40](https://github.com/prisant-labs/windows-explorer-quickpane/issues/40)).
- The Recent section's 2-second check of the Explorer window in front no longer queries every open Explorer window each time. It first compares the window's title and front tab with the last check, and runs the full query only when one of them changed, or every 30 seconds otherwise ([#39](https://github.com/prisant-labs/windows-explorer-quickpane/issues/39)).
- QuickPane reads the groups folder in the background at startup and when the groups folder setting changes. A groups folder on a slow or unreachable network share no longer holds up startup and the tray icon. Pins appear a moment after the pane does ([#42](https://github.com/prisant-labs/windows-explorer-quickpane/issues/42)).
- The log keeps its files open for the session instead of opening and closing a file for every line. Each line is still written to disk at once, the files can still be opened in an editor while QuickPane runs, and a log file deleted while open is created again ([#46](https://github.com/prisant-labs/windows-explorer-quickpane/issues/46)).
- When the shared icon cache is full, it drops only the icons used longest ago, instead of emptying completely and making every visible row load its icon again ([#47](https://github.com/prisant-labs/windows-explorer-quickpane/issues/47)).
- The record of which paths exist, used to dim offline pins, now holds at most 4,096 paths and forgets the ones used longest ago. It used to keep every path ever shown for as long as QuickPane ran ([#48](https://github.com/prisant-labs/windows-explorer-quickpane/issues/48)).
- The groups folder is rescanned only for changes that can alter the groups: a folder or shortcut added, removed, or renamed, or a shortcut edited in place. Write-time changes on folders and on files such as `desktop.ini` no longer each set off a rescan of every pin ([#49](https://github.com/prisant-labs/windows-explorer-quickpane/issues/49)).
- The crash guard's heartbeat file is rewritten when QuickPane's recorded activity changes, or once a minute when idle, instead of every 4 seconds all day ([#50](https://github.com/prisant-labs/windows-explorer-quickpane/issues/50)).
- Each layout pass on an Explorer window walks its tabs once instead of two or three times ([#45](https://github.com/prisant-labs/windows-explorer-quickpane/issues/45)).
- The once-a-second check for new Explorer windows asks Windows for Explorer windows directly, instead of reading the class name of every window on the desktop ([#44](https://github.com/prisant-labs/windows-explorer-quickpane/issues/44)).
- QuickPane installs each system-wide window event hook once and shares it among the parts that need it. Window moves and resizes anywhere on the desktop used to reach QuickPane twice, and focus changes three times ([#43](https://github.com/prisant-labs/windows-explorer-quickpane/issues/43)).

## [3.10.0.7] - 2026-10-29

Never published as a release. Its fix first shipped in 3.10.0.8.

### Fixed
- In a Windows 11 Explorer window with more than one tab, clicking a folder in the pane opened it in the first tab instead of the tab on screen, and the Recent section recorded the first tab's folder instead of the one being viewed. Both now follow the tab in front ([#35](https://github.com/prisant-labs/windows-explorer-quickpane/issues/35)).

## [3.10.0.6] - 2026-10-28

### Changed
- The settings gear now sits at the bottom left of the pane, under the QuickPane icon, instead of the bottom right. It stays in the same place when the pane collapses ([#33](https://github.com/prisant-labs/windows-explorer-quickpane/issues/33)).

### Fixed
- In the collapsed pane, the expand arrow sat to the right of the strip's centre. It now centres in the strip ([#33](https://github.com/prisant-labs/windows-explorer-quickpane/issues/33)).

## [3.10.0.5] - 2026-10-28

Never published as a release. Its changes first shipped in 3.10.0.6.

### Changed
- On Windows 11 the pane and Settings draw their icons with Segoe Fluent Icons, the shell's current icon set. Windows 10 keeps Segoe MDL2 Assets ([#24](https://github.com/prisant-labs/windows-explorer-quickpane/issues/24)).
- The settings gear stays at the bottom of the pane when the pane is collapsed to its narrow strip, so Settings opens in one click without expanding the pane first ([#22](https://github.com/prisant-labs/windows-explorer-quickpane/issues/22)).

### Fixed
- With a Windows contrast theme on, the pane and Settings kept their own light or dark colors. They now take the contrast theme's colors, and switch back when it is turned off, with no restart ([#30](https://github.com/prisant-labs/windows-explorer-quickpane/issues/30)).
- Screen readers and other accessibility tools could not see any control inside a Settings tab, and several buttons had no name, or only a symbol such as "+" or "✕" for one. Every Settings control is now reachable, and icon and symbol buttons, steppers, text boxes, and the section check boxes carry names that say what they do, such as "Delete group Work" or "Increase recents count" ([#28](https://github.com/prisant-labs/windows-explorer-quickpane/issues/28)).
- In dark mode, the Settings window had a white title bar over its dark content. The title bar now follows the Windows light or dark mode, including a switch made while Settings is open ([#26](https://github.com/prisant-labs/windows-explorer-quickpane/issues/26)).
- The pane always used the default blue instead of the Windows accent color, because it read the accent from a registry key that does not hold it. The active tab, the drag drop line, and the accent-colored Settings controls now follow the accent chosen in Windows, including changes made while QuickPane runs ([#20](https://github.com/prisant-labs/windows-explorer-quickpane/issues/20)).

## [3.10.0.4] - 2026-10-27

Never published as a release. Its changes first shipped in 3.10.0.6.

### Changed
- Add/Remove Programs names the app "QuickPane 3.10.0.4" instead of "QuickPane version 3.10.0.4" ([#18](https://github.com/prisant-labs/windows-explorer-quickpane/issues/18)).

### Removed
- The "Buy me a coffee" button, both at the bottom of the pane and in the Settings footer. It opened the original author's donation page, which does not fund this fork ([#18](https://github.com/prisant-labs/windows-explorer-quickpane/issues/18)).

## [3.10.0.3] - 2026-10-27

### Added
- Each release includes an installer, `QuickPane-<version>-x64-setup.exe`, built by the release workflow and covered by its checksums and attestation. Run over an existing QuickPane, including one from the original project's installer, it upgrades that install in place, so Add/Remove Programs keeps one entry and shows the new version.
- The installer puts `LICENSE.txt` beside the program.

### Changed
- Add/Remove Programs lists Prisant Labs as the publisher, and its links go to this fork.
- The installer reads its version from the built program, so a release no longer needs `Installer.iss` edited.

## [3.10.0.2] - 2026-10-27

This release includes every change listed under 3.10.0.1 in [CHANGELOG.md](https://github.com/prisant-labs/windows-explorer-quickpane/blob/main/CHANGELOG.md), plus the fixes below.

### Added
- Releases are built by a GitHub Actions workflow when a version tag is pushed, from exactly the tagged commit on `main`. Each release ships a zip, `SHA256SUMS.txt`, and a build provenance attestation that `gh attestation verify` checks.
- The release zip includes `LICENSE`.

### Fixed
- In a Windows 11 Explorer window with more than one tab, only one tab made room for the pane. Every other tab stayed at full width, so either the pane covered Explorer's navigation pane or the tab covered the pane. Every tab now makes room, including tabs opened later, and the layout keeps working after the first tab is closed ([#4](https://github.com/prisant-labs/windows-explorer-quickpane/issues/4), [lso2/QuickPane#3](https://github.com/lso2/QuickPane/issues/3)).
- The pane showed its profile row even with only one profile, as a lone "Profile 1" chip that switched nothing. The row now appears once a second profile exists ([#5](https://github.com/prisant-labs/windows-explorer-quickpane/issues/5)).

## [3.10.0.1] - 2026-10-21

Never published as a release. Its changes first shipped in 3.10.0.2, the first published release of the prisant-labs/windows-explorer-quickpane fork. Both build on upstream 3.10.0. Fork releases add a fourth version number to the upstream version they build on.

### Added
- A "File dialogs" setting on the Pane tab, so the pane in Open and Save dialogs can follow Explorer windows, sit beside the dialog, or stay off.
- A "Browse..." button in the "Edit path" prompt, which opens a folder or file picker at the pin's current target.
- A unit-test project in `tests/QuickPane.Tests`, run with `scripts/test.ps1`.
- Build and test scripts in `scripts/` that work with or without the .NET Framework 4.8 targeting pack installed.
- A GitHub Actions workflow that builds the app and runs the tests on every push and pull request.

### Changed
- "Add folder..." and the groups-folder "..." button open the modern Explorer-style folder picker instead of the legacy "Browse For Folder" tree ([lso2/QuickPane#2](https://github.com/lso2/QuickPane/issues/2)).
- The update notice in the Settings footer checks this fork's releases instead of upstream's, so it never offers an upstream installer that would replace the fork's fixes. Until the fork has a published release, the footer reads "Up to date" instead of "Update check failed".
- The update notice shows a fork release's full four-part version, such as 3.10.0.2, instead of dropping the fourth part.

### Fixed
- A group with more than one tab had no way to add a folder or file from a tab's menu. The tab menu now has "Add folder..." and "Add file...", and the pin lands in that tab ([lso2/QuickPane#1](https://github.com/lso2/QuickPane/issues/1)).
- "Delete tab" erased the tab and its pins immediately. It now asks first when the tab has pins, and sends the tab's folder to the Recycle Bin ([lso2/QuickPane#5](https://github.com/lso2/QuickPane/issues/5)).

## [3.10.0] - 2026-09-14

### Added
- Search box at the top of the pane that filters every folder as you type.
- App Folders section, which offers the folder you set for the app whose Save or Open dialog the pane is in.
- "Always start {app} here" on a folder's right-click menu inside a file dialog.
- Recent Apps section listing the applications you have been using, where a row opens its app and its right-click menu offers the folder that app's dialog was last sent to.
- Browser rows in Recent Apps open out into that browser's profiles, where each row opens its own window.
- Setting for which apps Recent Apps lists: the ones you open, the ones whose Save and Open dialogs you use, or both.
- Keyboard shortcut that moves focus into the pane, which stays off until it is turned on under Settings, Hotkeys.
- A This PC row inside the This PC section, which opens This PC and expands to the drives beneath it.
- Files dragged from Explorer onto a pane folder move, copy, or become shortcuts, under the same Ctrl, Shift and Alt rules Explorer uses.
- Settings footer showing the running version and a Download button when a newer release is published.
- Connections tab names both components an SSH mount needs, links each download, and offers the install commands to copy.

### Changed
- Settings are grouped into tabs: Groups, Pane, Hotkeys, Connections and Backup.
- The settings Pane tab is laid out in two columns.
- Search box, App Folders and Recent Apps each have a checkbox and a place in the section order.
- The magnifier sits on the right of the pane's search field, as it does in Explorer's.
- The active profile in settings is marked by a filled Active badge.
- Larger type and more spacing on the Pane, Hotkeys, Connections and Backup tabs.
- Section headers show their expand caret at all times.
- Recent folders open out into their subfolders and line up with every other folder row in the pane.
- Programs carry the name and icon Windows shows for them, which tells side-by-side installs such as Chrome and Chrome Canary apart.
- Deleting a group sends it to the Recycle Bin.
- The mouse wheel scrolls the pane.
- A sideways swipe, a tilt wheel, or Shift with the wheel scrolls the tab strips and the settings profile columns.

### Fixed
- The pane's search box takes the keyboard when it is clicked.
- The search box filters pinned folders and tree rows.
- A heading disappears along with the rows beneath it while a filter is active.

## [3.8.7] - 2026-09-14

### Fixed
- Save and Open dialogs lay out correctly, with the file list, filename box and Save and Cancel buttons in place.
- Save and Open dialogs open faster, with the pane following sooner behind them.
- The pane appears in Save and Open dialogs reliably, including after QuickPane has been running for days.
- Save and Open dialogs keep the size you left them at, instead of growing each time they open.
- The pane is reachable when a dialog opens against the left edge of the screen, and the dialog moves over to make room.
- Ordinary Windows Open and Save dialogs use the pane mode you chose in settings.
- The pane shows up for apps that use the older style of Save dialog, such as IrfanView and Photoshop, sitting against the dialog's left edge.
- Word's Save and Publish dialogs keep their file list and controls visible, with the pane moving to the dialog's left edge.
- Resizing a Save or Open dialog leaves its file list clean, with no leftover pane text painted across the rows.
- The Network section opens Network when you click it.
- Resizing a Save or Open dialog leaves its buttons and bottom row in place, with the pane moving to the dialog's edge.
- Clicking a drive letter in the pane navigates the dialog instead of closing it, and the pane keeps working in that app afterwards.
- Panes sit in the right place and at the right size on a second monitor and on screens at a different scale.
- The group picker opens on the screen you are working on.
- Clicking a folder reaches an Explorer window that is mid-operation.
- QuickPane keeps noticing dialogs and Explorer windows for the whole session.
- Memory use stays steady over a long session.
- The log keeps a month of history without filling up with one repeated line.

## [3.7.0] - 2026-08-13

### Added
- Crash detection with automatic restart, capped at three restarts in ten minutes.
- Start menu shortcut, an optional desktop shortcut, and a "Create desktop shortcut" tray item.
- Troubleshooting submenu in the tray menu, with "Open log folder" and "Restart QuickPane".
- `events.log`, a journal of crashes, restarts, and dialog problems that accumulates across sessions in `%APPDATA%\QuickPane\Logs`.
- Background thread and unobserved task exceptions are recorded.

### Fixed
- Closing QuickPane from the tray menu counted as a crash.
- Save As navigation could report success when the dialog had not moved.
- Clicking a folder did nothing in a Save or Open dialog that exposes no address bar.

## [3.5.1] - 2026-07-11

### Fixed
- Groups could not be reordered within a profile's own list on the settings page, in either the tray window or the sidebar's embedded copy. Dragging a group's grip picked it up and showed a valid drop cursor, but dropping it back into the same list did nothing, because the drop handler only ever moved a group to a different profile column and silently ignored a same-profile drop. Each group row now accepts the drop itself and reorders in place; moving a group to another profile column is unchanged.

### Changed
- The sidebar's gear button now opens the same Settings window the tray icon opens, instead of sliding a second, cramped copy of the settings UI into the sidebar itself. The compact single-column settings layout introduced in 3.1.0 for that embedded copy is removed along with it, since nothing uses it anymore.

## [3.4.1] - 2026-07-06

### Fixed
- System-wide input lag while navigating. Everything that can touch a slow disk, the network, or cross-process COM now runs on one background worker (`WorkQueue`) instead of the UI thread, which shares Explorer's input queue in Inside mode, so a dead network target or a busy Explorer can no longer freeze input across the desktop while CPU sits idle. This covers shortcut resolution, Shell.Application navigation and path queries, the Windows Recent scan, drive detail queries, existence probes, shell file operations from drops, and slow icon extraction.
- Recent tracking no longer installs a global NAMECHANGE hook. That hook fired for nearly every control text change on the desktop and answered each with a cross-process COM enumeration; activation events plus a slow poll now do the same job for a fraction of the cost.
- The Windows Recent folder is scanned newest-first with a resolution budget, so a Recent folder holding hundreds of shortcuts costs only as much as the visible list.
- Pin, group, and recent rows never probe the disk while building. Existence and file-vs-folder facts come from a background probe cache (`PathStatus`); unknown targets render optimistically and correct themselves moments later, dimming exactly like Explorer does when a share is gone.
- Save/Open dialog panes no longer glitch after the dialog is dragged. A pure move fires a location event per pixel but needs no relayout (controls live in client coordinates), and those events used to trip the relayout back-off and permanently stop pane maintenance for that dialog. Back-off now also resets when the dialog really resizes.
- Dialog detection results are cached per window. Foreground changes and sweep passes no longer re-enumerate the child tree of every open dialog in every app (Photoshop's dialogs were enumerated on every focus change), and an unfamiliar picker is logged once instead of every time it takes focus.
- Every message sent into another app's dialog (navigation text, Enter, OK clicks) uses a timeout, so a host app that is busy saving can never hang QuickPane and, through the shared input queue, the shell.
- Unhandled exceptions are now logged to debug.log and dispatcher exceptions are contained, so crashes are visible and one bad event no longer silently kills the tray app. Missed window-destroy events are swept up, so lost hooks no longer leak panes.
- Group reorders are crash-safe. A reorder interrupted midway (locked folder, antivirus, crash) rolls back instead of stranding groups under temp names, and any temp names left by a hard crash are recovered on the next scan.
- Recents and groups change events always arrive on the UI thread, removing a race between the FileSystemWatcher thread and the pane.
- A navigation no longer rebuilds every section of every open sidebar; each section rebuilds only on its own data, coalesced to one rebuild per change burst.
- Settings saves no longer reload the group store (and its FileSystemWatcher) unless the groups folder actually changed.
- Drag-over highlight sticks no more: rows track the active drop target centrally, so highlight always clears when the drag moves on, drops, or leaves the pane.

### Added
- File pins. Files can be pinned everywhere folders can: drop a file on a group, between pins, or on empty section space, or use the new "Add file..." menu item. File pins open the file on click, offer "Open containing folder", and show the file's own icon; recent files can be pinned directly as file pins.
- Drop-intent menu. Dropping a folder (no modifier) onto a pinned folder now asks: Move into, Copy into, Create shortcut inside, Pin to the group, or Cancel, because a silent default was moving folders people meant to pin. Files keep Explorer's silent semantics (move on same drive, copy across), and modifiers always act silently exactly like Explorer: Ctrl copies, Shift moves, Alt or Ctrl+Shift links.
- Dropping files or folders on empty Groups-section space pins them to the last group (creating a "Pinned" group when none exists), and the drag cursor shows the shortcut arrow wherever a drop will pin rather than move.

### Changed
- Drive details (labels, free space, readiness) load from a cached snapshot and refresh in the background on device changes, so an unreachable mapped drive cannot stall pane rebuilds.
- Expanding a folder row enumerates its children on the worker and fills the subtree when ready, so expanding a slow or dead folder cannot freeze input.

## [3.2.15] - 2026-07-05

### Fixed
- White pane on load and toolbar overlap, fixed with a readiness gate: nothing is shifted and the pane stays hidden until the Explorer window is genuinely presented and its toolbar has laid out, with a five-second fallback for windows that never report one.
- Resize lag, fixed by replacing the perpetual 250 Hz enforcer poll with short bursts triggered only when a window first shows its strip, is activated, or attaches; resizes are held purely by location events with nothing polling against them.
- Two regressions were reverted along the way: hand-driving Measure/Arrange/UpdateLayout on the pane's visual root (corrupted the host's layout pipeline), and `SWP_ASYNCWINDOWPOS` on content-host moves (ignored because the reparent attaches input queues, and it broke the move dedup guards).

## [3.1.1] - 2026-06-01

### Added
- Persistent expand/collapse memory. Section headers, groups, and folder subtrees now remember whether they are open, keyed by section type, group folder, and tree path, so the state survives pane rebuilds, profile switches, window switches, and restarts. State is stored in `uistate.txt` in the QuickPane data folder.
- Horizontal scrolling for the profile tab row, so extra profiles stay reachable instead of clipping, using the same wheel handling as the group tabs.

## [3.1.0] - 2026-06-01

### Fixed
- Critical stability fix. File dialog detection now requires the dialog window class (`#32770`). The Windows desktop (Progman/WorkerW) also hosts a `SHELLDLL_DefView`, so the earlier broad match reparented and resized the desktop, which corrupted explorer.exe and took down every Explorer window at once.
- Empty profile columns accept dropped groups, because the card now has a solid fill and is a valid drop target.
- Group rows in the settings page drag from anywhere on the row rather than only the small grip, and the row's delete button is excluded from the drag.

### Added
- Profile tab row beneath the QuickPane title that switches the shown profile, with a "Show profiles tab row" setting and an "Auto-hide (slide out on hover)" setting that mirrors the desktop dock behavior.
- Compact single-column settings layout for the narrow embedded pane, kept separate from the wide multi-column layout used in the tray settings window.
- Profile columns drawn as cards a step lighter than the panel, each with a clear Activate button and an Active label on the shown profile.

## [3.0.0] - 2026-05-31

### Added
- Profiles. Each profile is an independent workspace with its own groups folder, recents count, and sidebar width, and the active profile's values mirror into the live settings the rest of the app reads.
- Profile switching from the tray icon's right-click menu, with a check on the active profile.
- Multi-column profile management in the settings window, with add, remove, and rename for each profile.
- Dragging a group between profile columns to move it, with Ctrl held to drop a copy so the same group can live in more than one profile.
- Resizable settings window.

### Changed
- A settings file from before profiles migrates automatically into "Profile 1" on first load.

## [2.4.0] - 2026-05-30

### Added
- QuickPane attaches to file Open and Save dialogs and honors the selected pane mode. Inside mode shifts every one of the dialog's controls and widens the dialog so nothing overlaps the pane, and beside mode floats a pane against the dialog's edge.
- Dialog navigation by writing the folder path into the File name box and submitting, working with both the classic dialog and the modern common item dialog.

## [2.3.0] - 2026-05-28

### Changed
- The beside-window pane is now an owned window of its Explorer window, so Windows keeps it at that window's z-level, on that window's virtual desktop, and never forces it above other windows. It stays visible when the window loses focus and hides only when the window is minimized or moves to another desktop.

### Added
- Horizontal wheel input scrolls a tab row left and right, while the vertical wheel only ever scrolls the pane.
- All-desktops dock pinning retries after the window has rendered so the pin reliably takes effect.

### Fixed
- Recent reflects folders browsed directly in Explorer, captured through window activation, title changes, and a light periodic check, with a location-URL fallback when the shell folder object returns nothing.

## [2.2.0] - 2026-05-25

### Added
- Native file drag operations. Dragging files from Explorer onto a folder moves on the same drive and copies across drives, with Ctrl to copy, Shift to move, and Alt to create a shortcut, using the shell so progress, conflicts, and undo behave normally.
- Title header with the QuickPane logo and a chevron that collapses or expands the pane in the window modes and toggles auto-hide on the desktop dock.

### Changed
- Helper windows and the dock are tool windows, so QuickPane no longer appears as a blank entry in Alt+Tab.
- The support button reads "Buy me a coffee".

## [2.1.0] - 2026-05-23

### Added
- Optional desktop dock at the left screen edge, registered as an AppBar and independent of the window pane.
- Dock auto-hide that collapses to a thin strip and slides out on hover.
- Setting to show the dock on every virtual desktop.
- Dock clicks navigate the active Explorer window and bring it forward, or open a new window when none is open.

## [2.0.0] - 2026-05-21

### Added
- Beside-window mode that floats a follower pane at the left of each Explorer window without shifting its content, alongside the original inside mode that reparents the pane.
- Off mode for dock-only use.
- Pane mode selector in settings.

## [1.2.0] - 2026-05-18

### Added
- Network and Linux (WSL) as their own sections, each with a visibility checkbox and a proper icon.
- Expandable drives under This PC and expandable folder subtrees throughout, enumerated lazily like the native Explorer tree.

## [1.1.0] - 2026-05-15

### Added
- Group, tab, and pin management with create, rename, and delete.
- Drag to reorder groups, tabs, and pins with a visible drop line, plus a semi-transparent placeholder when reordering tabs.
- Dragging a group onto another merges its tabs, and dragging a tab to empty space makes it a new group.
- A seeded default group on first run so the pane is never empty.

### Changed
- All text entry goes through top-level prompt windows, because the embedded pane cannot take keyboard focus.

## [1.0.0] - 2026-05-12

### Added
- First usable version. A sidebar that reparents into each Explorer window and shifts the window's content to make room.
- Pinned folder groups with horizontally scrollable tabs, where a single-tab group renders like a plain group.
- This PC and Recent sections.
- Settings panel, tray icon, and a "Pin to Quick Pane" folder context-menu verb.
- One-click Inno Setup installer that runs without administrator rights.
