---
status: accepted
date: 2026-12-21
decision-makers: maintainer
---

# Keep a tab's icon and colour in a marker file inside the tab folder

## Context and Problem Statement

Issue [#369 (icons and colours for tabs and single-tab groups)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/369) lets a tab carry an optional icon and an optional icon colour. A group with one tab shows its tab's icon. Where should that style live?

On disk, a group is a folder, a tab is a subfolder named `NN_Name` inside it, and a pin is a `NNN_Name.lnk` shortcut inside the tab. The `NN_` prefix holds the tab's order, and a tab has no other identity than its folder path.

## Decision Drivers

- **A tab's path changes often.** `GroupStore.RenameTab` renames the folder, and `GroupStore.ReorderTabs` renames every tab folder in the group.
- **Tabs move as whole folders.** Moving a tab to another group, making a tab its own group, and copying a group to another profile all move or copy the folder with everything in it.
- **Profiles must stay separate.** A style set in one profile must not appear in another.
- **An older build must not break.** Someone may go back to an earlier release, or run two versions during an update.
- **Nothing may appear until the person sets it.** Seeding, adding a tab, and copying a profile must not invent a style.

## Considered Options

1. A `.pane-style` marker file inside the tab folder, beside `.pane-sort`.
2. Extra lines in the existing `.pane-sort` marker.
3. A dictionary in `settings.json`, keyed by the tab folder's path.
4. The style encoded in the tab folder's name.
5. A `desktop.ini` file in the tab folder.
6. A marker file in the group folder instead of the tab folder.

## Decision Outcome

Chosen option: **option 1, a `.pane-style` marker file inside the tab folder**, the same shape as [0001 (tab sort mode in a marker file)](0001-tab-sort-mode-in-a-marker-file.md), and for the same reasons. The file holds at most two lines, `icon=<id>` and `color=<name>`. Keys and values ignore case. An unknown key, an unknown id, an unknown colour, or an unreadable file reads as none for that field. The last duplicate line wins. A build that writes the file keeps any line it does not know when it changes one field, so a later build's extra keys survive.

`settings.json` gains nothing, and `AppSettings` has no new property.

The style belongs to the tab only. A group has no marker of its own: a group with one tab shows that tab's icon, and a group with several tabs shows each tab's icon on its tab.

A colour tints the icon only, and a colour needs an icon. A marker that holds a colour and no icon draws nothing. Choosing no icon clears the colour in the same write, and an icon chosen later starts with no colour. Colour alone is still possible through the plain filled circle in the icon catalogue, so a person who only wants a coloured tag picks the circle.

Under a high contrast theme the stored colour is ignored, and the icon uses the label colour, because the person's high contrast palette must win over a stored preference. The palette's eight colours each have a light-theme and a dark-theme value, and a test requires each to keep 3:1 contrast against the pane's default background and every pane colour.

### Consequences

- Good, because a tab rename, reorder, move to another group, and copy to another profile keep the style with no new code. `CopyDir` copies every file in the folder.
- Good, because `AppSettings` is unchanged, so `PaneShapeKey` and its reflection test are untouched.
- Good, because the scan already lists the tab folder for its pins and the sort marker. A tab with no style marker costs no extra file system call, and a tab with one costs one small read.
- Good, because an older build ignores the file, so going back is safe.
- Bad, because a person who browses the groups folder in Explorer sees one more file. The name starts with a dot, like `.pane-sort`.
- Bad, because the style is not in `settings.json`, so a settings export or reset does not carry or clear it.
- Neutral: the folder watcher does not rescan when the marker's contents change, because `GroupStore.TriggersRescan` rescans a content change only for `.lnk` files. The store scans after its own edits, so the pane updates. A hand edit shows on the next scan.

### Confirmation

Tests in `tests/PowerPane.Tests` cover the cases that matter. They read a hand-made marker, keep the style through rename, reorder, move, make-own-group and profile copy, keep unknown lines through a one-field edit, refuse an edit for a tab whose folder is gone, and check that seeding and adding a tab write no marker. A reflection-free test also checks that `settings.json` is byte-identical after the feature runs. A code review should reject any later change that stores a tab's style in `settings.json` or in the folder name.

## Pros and Cons of the Options

### Option 1: a `.pane-style` marker in the tab folder

- Good, because the style travels with the folder through every operation that moves or copies it.
- Good, because each profile carries its own styles with no extra code.
- Bad, because it adds a visible file in the groups folder.

### Option 2: extra lines in `.pane-sort`

- Good, because it adds no new file.
- Bad, because an older build's `PinSorter.ParseMarker` reads the whole trimmed text, so extra lines would turn `name` into unknown text and silently reset the person's sort mode to Manual.
- Bad, because it ties two unrelated settings to one file, so clearing a sort mode would have to rewrite the style.

### Option 3: a dictionary in `settings.json`, keyed by folder path

- Good, because all of PowerPane's other preferences already live there.
- Bad, because every tab rename, reorder, move and merge would need to rewrite the keys, and a missed path loses the style without a trace.
- Bad, because it adds an `AppSettings` property that `PaneShapeKey` must classify.

### Option 4: the style in the tab folder's name

- Good, because it needs no extra file.
- Bad, because an older build shows the extra text as part of the tab's name.
- Bad, because every style change renames the folder, which races with a reorder and with the folder watcher.

### Option 5: a `desktop.ini` file in the tab folder

- Good, because Windows already knows the file.
- Bad, because `desktop.ini` changes the folder's icon in Explorer, which would show a PowerPane preference in the person's own file browser, and it needs the folder's system attribute.

### Option 6: a marker in the group folder

- Good, because a single-tab group has one natural place for its icon.
- Bad, because a group merge folds one group's tabs into another, which strands the first group's marker, and a tab moved to another group loses the icon it showed.

## More Information

The maintainer chose option 1, tab state only, and the colour-needs-an-icon rule when issue #369 was specified. The "Pin sort modes" row of the "Traps in the code" table in [docs/DEVELOPMENT.md](../../DEVELOPMENT.md) describes the sibling marker.
