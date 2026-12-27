---
status: accepted
date: 2026-12-26
decision-makers: maintainer
---

# Keep a tab's hidden state in a marker file inside the tab folder

## Context and Problem Statement

Issue [#420 (hide a tab without deleting it)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/420) lets a person take a tab out of the pane and show it again later, with its pins unchanged. Where should that state live, and what does the rest of the app see of a hidden tab?

## Decision Drivers

- **A tab's path changes often.** A rename or a reorder renames tab folders, so a list of paths in `settings.json` would go stale.
- **The state must go with the tab.** A move to another group or profile, a copy, a snapshot and a restore all work on folders.
- **Nothing may be lost.** A hidden tab's pins are out of sight, so an edit must never delete them without saying so.
- **Nothing is hidden until the person hides it.** No update, theme or import hides a tab.

## Considered Options

1. An empty `.pane-hidden` file in the tab folder, where only its presence counts.
2. A `hidden=1` line in the `.pane-style` marker.
3. A list in `settings.json`, keyed by the tab folder's path.

## Decision Outcome

Chosen option: **option 1**, the same shape as [0001 (tab sort mode)](0001-tab-sort-mode-in-a-marker-file.md) and [0003 (tab style)](0003-tab-style-in-a-marker-file.md). The scan finds the file in the listing it already makes, and reads nothing.

Hidden tabs stay in `PinnedGroup.Tabs`. Code that shows tabs reads `VisibleTabs` or `Active`, which never returns a hidden tab. Code that works on folders, such as a reorder or a delete, reads `Tabs`. A group whose tabs are all hidden is not drawn, and Settings still lists it.

- **Delete tab** counts hidden tabs, so deleting the last tab that shows leaves the hidden ones in place.
- **Delete group** deletes them with the group, and its question says so.
- **Hide tab** is in a tab's own menu. The menu of a group that shows one tab leaves it out, because it would hide the whole group in one step. Settings can hide that tab.

### Consequences

- Good, because the state survives a rename, a reorder, a move, a copy, a restart and a snapshot with no list to keep in step.
- Good, because an older build ignores the file and shows the tab.
- Bad, because 4.10 knows only the older markers. Its snapshots leave the hidden state out, and it refuses to restore over a group that holds this file.
- Bad, because the groups folder gets one more kind of file.

## Pros and Cons of the Options

### Option 2: a line in `.pane-style`

- Good, because it adds no new file.
- Bad, because the "Add to PowerPane" window scans without reading styles, and it must leave hidden tabs out.

### Option 3: a list in `settings.json`

- Bad, because every rename, reorder and move would have to rewrite the list, and a missed one would show a hidden tab or hide another one.
