---
status: accepted
date: 2026-12-24
decision-makers: maintainer
---

# Keep snapshots as folder copies in PowerPane's own data folder

## Context and Problem Statement

Issue [#402 (snapshots of settings, groups and pins)](https://github.com/prisant-labs/windows-explorer-powerpane/issues/402) lets a person save the whole setup in Settings and go back to it from a list, with no file to name or find. What does a snapshot hold, where is it, and how does a restore avoid losing groups?

The settings are one JSON file. The groups are folders of shortcuts, and each profile's groups folder can be any folder on the PC, a share included. It can also hold files that have nothing to do with PowerPane.

## Decision Drivers

- **A restore must not lose anything.** The groups are the person's own work.
- **A restore must not touch files that are not PowerPane's.**
- **A snapshot must work after the original is gone**, so it cannot refer to it.
- **`settings.json` holds remote-drive passwords as plain text**, and every copy of it is one more place to read them.
- **The UI thread shares Explorer's input**, so nothing here may wait on the disk there.

## Considered Options

1. A folder per snapshot, holding plain copies of the files.
2. A `.zip` per snapshot.
3. A list of references to pins and groups inside `settings.json`.
4. Restoring into a new groups folder and pointing the profile at it.

## Decision Outcome

Chosen option: **option 1, a folder per snapshot in `%APPDATA%\PowerPane\Snapshots`**. Each holds `snapshot.json` (the format number, name, reason, time, version and one entry per profile), `settings.json` without passwords, and one folder per different groups folder. `SnapshotStore` is the only code that writes there.

- **Only PowerPane's own files are copied**: shortcuts, `.pane-sort` and `.pane-style`, at the two levels that a scan reads.
- **A groups folder that is missing or does not answer is recorded, never saved as empty.** An unplugged drive looks like a deleted folder, and restoring an empty copy would wipe the real groups. A restore leaves such a profile's groups alone.
- **A restore moves group folders, never the groups folder.** The file watcher keeps its handle, and loose files beside the groups stay.
- **A restore stops before it changes anything** if a group folder holds a file that is not PowerPane's, a third level of folders, or a link. The link attribute alone does not decide that, because OneDrive sets it on every folder it syncs: only a tag with the name-surrogate bit is a link. A restore also stops if one groups folder is inside another.
- **Every replacement is staged beside its groups folder first**, so each move is a rename on one volume. Each move is recorded, and a failure undoes them in reverse order. The settings are applied only after every move worked. An exit waits up to five seconds for a restore that is moving groups, and applies the settings itself.
- **The replaced groups go to the Recycle Bin, with or without a safety snapshot.** Another program, such as a sync client or the "Add to PowerPane" picker, can add a pin after that snapshot was taken. If the shell refuses, the folder stays where it is and the page names it, because `GroupStore.Recycle` would delete it instead. The same goes for a path longer than 259 characters: the shell deletes such a folder for good and reports success. A share has no Recycle Bin, so there the replaced groups are deleted, and the safety snapshot is the way back.
- **The current setup is saved first** unless the person clears the box. If that fails, or misses a folder about to be replaced, nothing is restored.
- **All of it runs on the general work lane**, in turn with group edits and scans. Only capturing and applying the settings run on the UI thread, which owns them.
- **PowerPane removes only the snapshots it took by itself**, after the newest ten.

### Consequences

- Good, because a person can open a snapshot in Explorer and take one shortcut out of it by hand.
- Good, because an older version ignores the folder.
- Bad, because a snapshot is on the same disk as the setup it protects. The page says so, and exporting a file stays.
- Bad, because a person must type a remote drive's password again if the drive was removed since the snapshot.
- Bad, because a power cut between two renames leaves the old groups in a folder beside the groups folder, with `.~old~` and an id after its name. Nothing puts them back by itself, but PowerPane does not add its default groups while such a folder is there. The safety snapshot covers this.
- Bad, because a groups folder that is the top of a drive or share cannot be restored: there is no folder beside it to stage in.

### Confirmation

`SnapshotStoreTests` breaks every move of a two-profile restore in turn and compares the whole tree afterwards. It also covers the missing and silent folders, the foreign file, links, one folder under two names, an exit in the middle, the password, a path longer than 260 characters and the pruning. The UI suite's `snapshots` job runs the page.

## Pros and Cons of the Other Options

- **A `.zip`** is one file, but a restore must unpack it first, so it adds a failure point and saves nothing at about 60 KB.
- **References** take no room, but a pin deleted since has nothing left to restore, which is the main reason to have a snapshot.
- **A new groups folder** makes a restore one settings change, but it moves the person's groups. A folder they chose, such as a synced one, would silently stop being used.
