using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using PowerPane.Models;
using PowerPane.Services;

namespace PowerPane.UI.Settings.Pages
{
    // Matched line by line against SettingsPanel.xaml.cs at commit 068301b (BuildProfileColumn,
    // BuildProfileGroupRow, OnGroupRowsDrop, CommitGroupOrder, OnProfileDrop, BuildAddProfileColumn,
    // BuildProfileFolderRow, SetProfileFolder/Recents/Width, ReloadIfActive), so every card here
    // carries over the same control-to-card mapping the old tab used.

    /// <summary>Lists every profile as a card, with an "Add a profile" card. Clicking a
    /// profile opens its own sub-page through <see cref="SettingsPageContext.OpenSubPage"/>: Rename,
    /// Activate, Remove, the group list (Move up/down, Move to profile, Delete, Add group), and the
    /// profile's own groups-folder, recents-count, and sidebar-width cards. Move to profile produces
    /// the same result on disk as the old drag, with or without Ctrl.
    ///
    /// Gestures that the old window handled by dragging become buttons here: double-click-to-rename
    /// becomes an inline Rename row instead of a dialog, drag-to-reorder becomes Move up/Move down,
    /// and dragging a group onto another profile's column becomes "Move to profile" with an inline
    /// destination picker and a "Copy instead of move" checkbox.
    ///
    /// This page's own cards show instantly with no folder listing; every call into
    /// <c>GroupStore.ListGroups</c> (a <c>Directory.GetDirectories</c> read) and every write
    /// (<c>CreateGroupFolder</c>, <c>DeleteGroupFolder</c>, <c>MoveGroupFolder</c>,
    /// <c>CopyGroupFolder</c>, <c>ReorderGroupFolders</c>) goes through <c>WorkQueue.Post</c>, with
    /// the UI-thread continuation through <c>WorkQueue.PostUI</c> checking
    /// <see cref="SettingsPageContext.IsCurrent"/> before touching the tree or calling
    /// <see cref="SettingsPageContext.OpenSubPage"/>/<see cref="SettingsPageContext.Rebuild"/>, since
    /// the user may have navigated away while the work was queued.</summary>
    internal sealed class GroupsPage : SettingsPage
    {
        public override string Id => "groups";
        public override string Title => "Groups & profiles";

        // Segoe Fluent Icons People
        public override string Glyph => "\uE716";

        private const string GlyphProfile = "\uE716";      // People
        private const string GlyphFolder = "\uE8B7";        // Folder
        private const string GlyphRecents = "\uE823";       // Recent (clock-ish)
        private const string GlyphWidth = "\uE740";         // Width/column
        private const string GlyphAdd = "\uE710";           // Add
        private const string GlyphTabs = "\uE890";          // View (an eye): which tabs the pane shows
        private const string AddProfileCardId = "add-profile";

        public override IEnumerable<SettingsSearchEntry> SearchEntries
        {
            get
            {
                // Only the page itself and the top-level "Add a profile" card are safe search
                // targets: SearchEntries runs with no SettingsStore, so it cannot enumerate
                // profiles, and a sub-page's cards cannot be reached anyway -- Navigate() (called by
                // CommitSearchSelection) always drops any open sub-page.
                yield return new SettingsSearchEntry(Id, null, Title, "Profiles, groups, and pinned folders.", "profile", "group", "pin");
                yield return new SettingsSearchEntry(Id, AddProfileCardId, "Add a profile", "Start another independent workspace.", "profile", "add", "new profile");
            }
        }

        public override UIElement Build(SettingsPageContext ctx)
        {
            var panel = new StackPanel();
            var profiles = ctx.Settings.Current.Profiles ?? new List<Profile>();

            for (int i = 0; i < profiles.Count; i++)
            {
                int index = i; // captured per-iteration
                var p = profiles[index];
                string root = ctx.Settings.ExpandedGroupsPathFor(p);
                var placeholder = ProfileCard(ctx, index, p, null);
                panel.Children.Add(placeholder);
                int rowSlot = panel.Children.Count - 1;

                LoadOnWorker(ctx, () => GroupStore.ListGroups(root), groups => ReplaceChild(panel, rowSlot, ProfileCard(ctx, index, p, groups.Count)));
            }

            var addButton = new Button { Content = "Add profile" };
            addButton.Click += (s, e) =>
            {
                var v = TextPrompt.Ask("New profile name", "");
                ctx.Settings.AddProfile(string.IsNullOrWhiteSpace(v) ? null : v);
                ctx.Rebuild();
            };
            panel.Children.Add(ctx.Cards.Card(AddProfileCardId, GlyphAdd, "Add a profile",
                "Start another independent workspace with its own groups.", addButton, "Add profile"));

            return panel;
        }

        /// <summary>Puts <paramref name="element"/> in place of the child at <paramref name="slot"/>,
        /// or does nothing when the slot is gone. Assigning through <c>Children[slot]</c> throws
        /// "Specified index is already in use" whenever the slot is occupied, which it always is
        /// here, so every Settings open logged a crash and left each profile at "Loading groups…"
        /// (#143). Removing first frees the slot.</summary>
        internal static void ReplaceChild(Panel panel, int slot, UIElement element)
        {
            if (slot < 0 || slot >= panel.Children.Count) return;
            panel.Children.RemoveAt(slot);
            panel.Children.Insert(slot, element);
        }

        /// <summary>One profile's row on the top-level page. <paramref name="groupCount"/> is null
        /// until the background listing finishes, matching the old column's "n group(s)" badge.</summary>
        private FrameworkElement ProfileCard(SettingsPageContext ctx, int index, Profile p, int? groupCount)
        {
            bool active = index == ctx.Settings.Current.ActiveProfileIndex;
            string count = groupCount.HasValue
                ? groupCount.Value + (groupCount.Value == 1 ? " group" : " groups")
                : "Loading groups…";
            string desc = count + (active ? " · Active profile" : "")
                + (p.HiddenFromRow ? " · Hidden from the profile row" : "");

            return ctx.Cards.ClickableCard("profile-" + index, GlyphProfile, p.Name, desc,
                () => ctx.OpenSubPage(p.Name, c => BuildProfile(c, index)),
                "Open profile " + p.Name);
        }

        // ---- profile sub-page ------------------------------------------------

        private FrameworkElement BuildProfile(SettingsPageContext ctx, int index)
        {
            var s = ctx.Settings.Current;
            var profiles = s.Profiles ?? new List<Profile>();
            if (index < 0 || index >= profiles.Count)
                return ctx.Cards.InfoBar("This profile is gone", "It was removed in another window.", InfoBarSeverity.Informational);

            var p = profiles[index];
            string root = ctx.Settings.ExpandedGroupsPathFor(p);

            var panel = new StackPanel();
            panel.Children.Add(BuildProfileHeaderCard(ctx, index, p));
            // Off keeps the profile's chip out of the pane's row unless it is active (#6). The
            // setting is saved per profile, so the switch reads that profile's own value.
            string rowName = "Show " + p.Name + " in the profile row";
            panel.Children.Add(ctx.Cards.Card("row-" + index, GlyphProfile, "Show in the profile row",
                "Off leaves this profile out of the pane's profile row, except while it is active. The tray menu still lists it.",
                ctx.Cards.Toggle(!p.HiddenFromRow, on => ctx.Settings.SetProfileHiddenFromRow(index, !on), rowName),
                rowName));

            panel.Children.Add(ctx.Cards.Subheader("Groups"));
            var expander = ctx.Cards.Expander("groups-" + index, GlyphProfile, "Groups", "The pinned-folder groups this profile shows.");
            var loadingRow = ctx.Cards.ChildRow("Loading…", new TextBlock());
            expander.AddChild(loadingRow);
            panel.Children.Add(expander.Root);

            LoadOnWorker(ctx, () => ListWithTabs(root), groups =>
            {
                // The expander built above is this render's own instance; a stale callback from a
                // page the user has since left is already filtered out by IsCurrent inside LoadOnWorker.
                expander.AddChild(BuildGroupRows(ctx, index, p, groups));
                loadingRow.Visibility = Visibility.Collapsed;
            });

            panel.Children.Add(ctx.Cards.Subheader("Folder and limits"));
            panel.Children.Add(BuildGroupsFolderCard(ctx, index, p));
            // Card() names whatever control it is given (its Tag box, for a NumberBox), falling back
            // to the bare title when no name is passed, so each per-profile name is passed again
            // here or it would be replaced by "Recents count" / "Sidebar width".
            string recentsName = "Recents count, " + p.Name;
            panel.Children.Add(ctx.Cards.Card("recents-" + index, GlyphRecents, "Recents count",
                "How many recent items the Recent section keeps.",
                ctx.Cards.NumberBox(p.RecentsMaxCount, 5, 50, 1,
                    v => SetProfileRecents(ctx, index, (int)v),
                    recentsName, "Increase recents count", "Decrease recents count"),
                recentsName));
            string widthName = "Sidebar width in pixels, " + p.Name;
            panel.Children.Add(ctx.Cards.Card("width-" + index, GlyphWidth, "Sidebar width",
                "Width of the pane in px.",
                ctx.Cards.NumberBox(p.SidebarWidthPx, 160, 400, 10,
                    v => SetProfileWidth(ctx, index, (int)v),
                    widthName, "Increase sidebar width", "Decrease sidebar width"),
                widthName));

            return panel;
        }

        /// <summary>The profile card: name, group count is irrelevant here so it just reads "Shown
        /// in the pane when active", Activate (or an "Active" label), Rename, and Remove (hidden
        /// when it is the only profile left, same as the old window's <c>s.Profiles.Count &gt; 1</c>
        /// guard) with an inline confirm row beneath the card.</summary>
        private FrameworkElement BuildProfileHeaderCard(SettingsPageContext ctx, int index, Profile p)
        {
            var host = new StackPanel();
            var renameSlot = new StackPanel();
            var duplicateSlot = new StackPanel();
            var removeSlot = new StackPanel();

            bool active = index == ctx.Settings.Current.ActiveProfileIndex;
            var actions = new StackPanel { Orientation = Orientation.Horizontal };

            if (active)
            {
                var activeLabel = new TextBlock { Text = "Active", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                activeLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                actions.Children.Add(activeLabel);
            }
            else
            {
                var activate = new Button { Content = "Activate" };
                AutomationProperties_SetName(activate, "Activate profile " + p.Name);
                activate.Click += (s, e) => { ctx.Settings.SwitchProfile(index); ctx.OpenSubPage(p.Name, c => BuildProfile(c, index)); };
                actions.Children.Add(activate);
            }

            var rename = ctx.Cards.IconButton("\uE70F", "Rename profile " + p.Name, () =>
            {
                removeSlot.Children.Clear();
                duplicateSlot.Children.Clear();
                renameSlot.Children.Clear();
                renameSlot.Children.Add(BuildRenameRow(ctx, index, p, renameSlot));
            });
            rename.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(rename);

            // Duplicate copies the profile's groups into a new profile at the end of the list (#300).
            var duplicate = ctx.Cards.IconButton("\uE8C8", "Duplicate profile " + p.Name, () =>
            {
                if (_duplicateRunning) return;   // one copy at a time, even from a reopened row
                removeSlot.Children.Clear();
                renameSlot.Children.Clear();
                duplicateSlot.Children.Clear();
                duplicateSlot.Children.Add(BuildDuplicateRow(ctx, index, p, duplicateSlot));
            });
            duplicate.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(duplicate);

            if ((ctx.Settings.Current.Profiles ?? new List<Profile>()).Count > 1)
            {
                var remove = ctx.Cards.IconButton("\uE74D", "Remove profile " + p.Name, () =>
                {
                    renameSlot.Children.Clear();
                    duplicateSlot.Children.Clear();
                    removeSlot.Children.Clear();
                    removeSlot.Children.Add(ctx.Cards.ConfirmRow(
                        "Remove profile \"" + p.Name + "\"? Its groups folder is left on disk.", "Remove",
                        onConfirm: () => { ctx.Settings.RemoveProfile(index); ctx.Rebuild(); },
                        onCancel: () => removeSlot.Children.Clear()));
                });
                remove.Margin = new Thickness(8, 0, 0, 0);
                actions.Children.Add(remove);
            }

            host.Children.Add(ctx.Cards.Card("profile-header-" + index, GlyphProfile, p.Name,
                "Shown in the pane when active.", actions));
            host.Children.Add(renameSlot);
            host.Children.Add(duplicateSlot);
            host.Children.Add(removeSlot);
            return host;
        }

        /// <summary>The inline row that names a duplicate of a profile (#300), built like the Rename
        /// row. The copy runs on the worker; the buttons stay disabled until it ends, and the page then
        /// opens the new profile. The active profile does not change.</summary>
        // True while a duplicate copies, across every rebuild of the page, so a second Duplicate
        // cannot start a second copy of the same name (#300 review).
        private static bool _duplicateRunning;

        private FrameworkElement BuildDuplicateRow(SettingsPageContext ctx, int index, Profile p, StackPanel slot)
        {
            var names = (ctx.Settings.Current.Profiles ?? new List<Profile>()).Select(x => x == null ? null : x.Name);
            var box = new TextBox { Text = SettingsStore.CopyName(p.Name, names), Width = 200, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties_SetName(box, "Name for the copy of profile " + p.Name);
            var go = new Button { Content = "Duplicate", Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties_SetName(go, "Duplicate");
            var cancel = new Button { Content = "Cancel" };
            var status = new TextBlock { Margin = new Thickness(16, 0, 0, 8), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Action<string> say = text =>
            {
                status.Text = text ?? string.Empty;
                status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties_SetName(status, status.Text);
            };
            bool running = false;

            Action commit = () =>
            {
                if (running || _duplicateRunning) return;
                var v = box.Text;
                if (string.IsNullOrWhiteSpace(v)) { slot.Children.Clear(); return; }
                if (SettingsStore.ProfileNameTaken(v, ctx.Settings.Current.Profiles))
                {
                    say("A profile is already called \"" + v.Trim() + "\". Choose another name.");
                    return;
                }
                var request = ctx.Settings.BeginProfileCopy(index, v);
                if (request == null) { slot.Children.Clear(); return; }
                running = true;
                _duplicateRunning = true;
                go.IsEnabled = false; cancel.IsEnabled = false; box.IsEnabled = false;
                say("Copying…");
                WorkQueue.Post("profile-copy", () =>
                {
                    string groupsPath = SettingsStore.CopyProfileGroups(request);
                    WorkQueue.PostUI(() =>
                    {
                        _duplicateRunning = false;
                        var added = groupsPath == null ? null : ctx.Settings.AddProfileCopy(request, groupsPath);
                        if (!ctx.IsCurrent) return;
                        if (added == null)
                        {
                            running = false;
                            go.IsEnabled = true; cancel.IsEnabled = true; box.IsEnabled = true;
                            say("The profile could not be copied. Nothing was added.");
                            return;
                        }
                        int newIndex = ctx.Settings.Current.Profiles.IndexOf(added);
                        ctx.OpenSubPage(added.Name, c => BuildProfile(c, newIndex));
                    });
                });
            };
            go.Click += (s, e) => commit();
            cancel.Click += (s, e) => slot.Children.Clear();
            box.KeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) commit();
                else if (e.Key == System.Windows.Input.Key.Escape)
                {
                    // Handled, so the Settings window does not close on the same key.
                    e.Handled = true;
                    if (!running) slot.Children.Clear();
                }
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 8, 0, 8) };
            row.Children.Add(box);
            row.Children.Add(go);
            row.Children.Add(cancel);
            var host = new StackPanel();
            host.Children.Add(row);
            host.Children.Add(status);
            box.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
            return host;
        }

        private FrameworkElement BuildRenameRow(SettingsPageContext ctx, int index, Profile p, StackPanel slot)
        {
            var box = new TextBox { Text = p.Name, Width = 200, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties_SetName(box, "New name for profile " + p.Name);
            var save = new Button { Content = "Save", Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel" };

            Action commit = () =>
            {
                var v = box.Text;
                if (!string.IsNullOrWhiteSpace(v))
                {
                    ctx.Settings.RenameProfile(index, v);
                    ctx.OpenSubPage(ctx.Settings.Current.Profiles[index].Name, c => BuildProfile(c, index));
                }
                else
                {
                    slot.Children.Clear();
                }
            };
            save.Click += (s, e) => commit();
            cancel.Click += (s, e) => slot.Children.Clear();
            box.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) commit(); };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 8, 0, 8) };
            row.Children.Add(box);
            row.Children.Add(save);
            row.Children.Add(cancel);
            return row;
        }

        private FrameworkElement BuildGroupsFolderCard(SettingsPageContext ctx, int index, Profile p)
        {
            // Not Cards.PathField: that helper makes the box read-only whenever a Browse handler is
            // given, but the old row (068301b lines 1202-1221) commits a typed-in path too, on Enter
            // or on losing focus. Built by hand here so that behavior survives unchanged.
            string boxName = "Groups folder, " + p.Name;
            var box = new TextBox { Text = p.GroupsPath, MinWidth = 160 };
            AutomationProperties_SetName(box, boxName);
            // A changed folder re-opens this sub-page so the Groups expander below lists the new
            // root's groups instead of the old one -- the old BuildUI() call at 068301b line 1243.
            box.LostKeyboardFocus += (s, e) => { if (SetProfileFolder(ctx, index, box.Text)) ctx.OpenSubPage(p.Name, c => BuildProfile(c, index)); };
            box.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter && SetProfileFolder(ctx, index, box.Text)) ctx.OpenSubPage(p.Name, c => BuildProfile(c, index)); };

            var browse = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties_SetName(browse, "Browse for groups folder, " + p.Name);
            browse.Click += (s, e) =>
            {
                var start = Environment.ExpandEnvironmentVariables(p.GroupsPath);
                var picked = FolderPicker.Pick("Pick a groups folder", start);
                if (!string.IsNullOrEmpty(picked))
                {
                    box.Text = picked;
                    if (SetProfileFolder(ctx, index, picked)) ctx.OpenSubPage(p.Name, c => BuildProfile(c, index));
                }
            };

            var row = new DockPanel { LastChildFill = true, Tag = box };
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(box);

            return ctx.Cards.Card("folder-" + index, GlyphFolder, "Groups folder",
                "Where this profile's pinned-folder groups are stored.", row, boxName);
        }

        // ---- group rows -------------------------------------------------

        // Internal for the page-build test (#120): BuildProfile adds these rows only once the
        // background listing comes back through WorkQueue.PostUI, which never runs in a test host.
        internal FrameworkElement BuildGroupRows(SettingsPageContext ctx, int index, Profile p, List<GroupListing> groups)
        {
            var host = new StackPanel();
            for (int i = 0; i < groups.Count; i++)
                host.Children.Add(BuildGroupRow(ctx, index, p, groups, i));

            var add = new Button { Content = "Add group" };
            AutomationProperties_SetName(add, "Add group to " + p.Name);
            add.Click += (s, e) =>
            {
                var v = TextPrompt.Ask("New group name", "");
                if (string.IsNullOrWhiteSpace(v)) return;
                string root = ctx.Settings.ExpandedGroupsPathFor(p);
                WorkQueue.Post("group-create", () =>
                {
                    GroupStore.CreateGroupFolder(root, v);
                    // GroupStore.Reload() is documented as UI-thread-only (raises Changed and touches
                    // the bound Groups collection synchronously before its own background rescan), so
                    // it runs from the PostUI continuation, never from this worker.
                    WorkQueue.PostUI(() =>
                    {
                        ReloadIfActive(ctx, index);
                        if (ctx.IsCurrent) ctx.OpenSubPage(p.Name, c => BuildProfile(c, index));
                    });
                });
            };
            host.Children.Add(ctx.Cards.TrailingChildRow(add));
            return host;
        }

        private FrameworkElement BuildGroupRow(SettingsPageContext ctx, int profileIndex, Profile p,
            List<GroupListing> groups, int groupIndex)
        {
            var listing = groups[groupIndex];
            string folder = listing.Folder;
            // The pane's name for the group, from its tabs, not the group folder's own name, which
            // goes stale as tabs change: a group made as "Archive" that gained two tabs in front
            // read "Archive" here while the pane showed "Drafts / Reports / Archive".
            string name = listing.Label;
            var tabs = listing.Tabs;
            string root = ctx.Settings.ExpandedGroupsPathFor(p);

            var slot = new StackPanel();
            // A switch for each tab. Open from the start when a tab is hidden, because this page is the
            // only place that shows a hidden tab (#420).
            var tabSwitches = new StackPanel { Margin = new Thickness(24, 0, 0, 0) };
            if (listing.Folders.Any(t => t.Hidden)) FillTabSwitches(ctx, profileIndex, p, name, listing, tabSwitches);

            var actions = new StackPanel { Orientation = Orientation.Horizontal };

            var showTabs = ctx.Cards.IconButton(GlyphTabs, "Show or hide the tabs of " + name, () =>
            {
                if (tabSwitches.Children.Count > 0) tabSwitches.Children.Clear();
                else FillTabSwitches(ctx, profileIndex, p, name, listing, tabSwitches);
            });
            showTabs.IsEnabled = listing.Folders.Count > 0; // a new, empty group has no tab folder yet
            showTabs.Margin = new Thickness(0, 0, 4, 0);
            actions.Children.Add(showTabs);

            var up = ctx.Cards.IconButton("\uE70E", "Move " + name + " up", () =>
            {
                var order = Reordered(groups.Select(g => g.Folder).ToList(), groupIndex, -1);
                CommitReorder(ctx, profileIndex, p, root, order);
            });
            up.IsEnabled = groupIndex > 0;
            actions.Children.Add(up);

            var down = ctx.Cards.IconButton("\uE70D", "Move " + name + " down", () =>
            {
                var order = Reordered(groups.Select(g => g.Folder).ToList(), groupIndex, 1);
                CommitReorder(ctx, profileIndex, p, root, order);
            });
            down.Margin = new Thickness(4, 0, 0, 0);
            down.IsEnabled = groupIndex < groups.Count - 1;
            actions.Children.Add(down);

            var others = (ctx.Settings.Current.Profiles ?? new List<Profile>())
                .Select((prof, i) => Tuple.Create(prof, i)).Where(x => x.Item2 != profileIndex).ToList();
            var move = ctx.Cards.IconButton("\uE8AB", "Move group " + name + " to another profile", () =>
            {
                slot.Children.Clear();
                if (others.Count == 0) return; // nowhere to move to; mirrors the old window having no other column to drop on
                slot.Children.Add(BuildMoveForm(ctx, profileIndex, p, folder, name, tabs, others, slot));
            });
            move.IsEnabled = others.Count > 0;
            move.Margin = new Thickness(4, 0, 0, 0);
            actions.Children.Add(move);

            var del = ctx.Cards.IconButton("\uE74D", "Delete group " + name, () =>
            {
                slot.Children.Clear();
                slot.Children.Add(ctx.Cards.ConfirmRow(DeleteQuestion(name, tabs), "Delete",
                    onConfirm: () =>
                    {
                        WorkQueue.Post("group-delete", () =>
                        {
                            GroupStore.DeleteGroupFolder(folder);
                            WorkQueue.PostUI(() =>
                            {
                                ReloadIfActive(ctx, profileIndex);
                                if (ctx.IsCurrent) ctx.OpenSubPage(p.Name, c => BuildProfile(c, profileIndex));
                            });
                        });
                    },
                    onCancel: () => slot.Children.Clear()));
            });
            del.Margin = new Thickness(4, 0, 0, 0);
            actions.Children.Add(del);

            var row = ctx.Cards.ChildRow(name, actions);
            // Every tab's name can run long, and ChildRow's label neither wraps nor trims, so the
            // label ends in an ellipsis and the tooltip holds the whole name.
            var label = row.Children.OfType<TextBlock>().FirstOrDefault();
            if (label != null)
            {
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.ToolTip = name;
            }

            var host = new StackPanel();
            host.Children.Add(row);
            host.Children.Add(tabSwitches);
            host.Children.Add(slot);
            return host;
        }

        /// <summary>One switch per tab of a group: on when the pane shows the tab (#420). The marker is
        /// written on the work lane. When that fails, the page is built again from the disk, so a switch
        /// never shows a state the tab does not have.</summary>
        private void FillTabSwitches(SettingsPageContext ctx, int profileIndex, Profile p, string groupName,
            GroupListing listing, StackPanel host)
        {
            foreach (var t in listing.Folders)
            {
                var tab = t;
                string name = "Show tab " + tab.Name + " of " + groupName;
                host.Children.Add(ctx.Cards.ChildRow(tab.Name, ctx.Cards.Toggle(!tab.Hidden, on =>
                {
                    tab.Hidden = !on; // for the next time the switches are opened
                    WorkQueue.Post("tab-hide", () =>
                    {
                        bool done = GroupStore.SetTabFolderHidden(tab.FolderPath, !on);
                        WorkQueue.PostUI(() =>
                        {
                            ReloadIfActive(ctx, profileIndex);
                            if (!done && ctx.IsCurrent) ctx.OpenSubPage(p.Name, c => BuildProfile(c, profileIndex));
                        });
                    });
                }, name), name));
            }
        }

        private void CommitReorder(SettingsPageContext ctx, int profileIndex, Profile p, string root, List<string> newOrder)
        {
            if (newOrder == null) return; // already at an end; the button should be disabled, but guard anyway
            WorkQueue.Post("group-order", () =>
            {
                Log.Info("group order in \"" + root + "\" is now " +
                         string.Join(", ", newOrder.Select(f => Path.GetFileName(f))) + ".");
                var moves = GroupStore.ReorderGroupFolders(root, newOrder);
                // For any profile: the open state is saved for the groups of every profile (#423).
                if (ctx.Groups != null) ctx.Groups.FollowMovedGroups(moves);
                WorkQueue.PostUI(() =>
                {
                    ReloadIfActive(ctx, profileIndex);
                    if (ctx.IsCurrent) ctx.OpenSubPage(p.Name, c => BuildProfile(c, profileIndex));
                });
            });
        }

        /// <summary>The inline destination picker that replaces dragging a group row onto another
        /// profile's column. Produces the same disk result as the old drag with or without Ctrl
        /// held: same-root without Copy checked is the only no-op, via
        /// <see cref="MoveOrCopy"/>.</summary>
        private FrameworkElement BuildMoveForm(SettingsPageContext ctx, int srcIndex, Profile srcProfile,
            string folder, string groupName, List<string> tabs, List<Tuple<Profile, int>> others, StackPanel slot)
        {
            // A group moves or copies whole, with every tab in it. The line says so and names the
            // tabs, so moving "Archive" is never a surprise when Archive is one of three tabs.
            var scope = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 8, 0, 0) };
            scope.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Action<bool> sayScope = isCopy =>
            {
                scope.Text = MoveScope(tabs, isCopy) ?? string.Empty;
                scope.Visibility = scope.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties_SetName(scope, scope.Text);
            };
            sayScope(false);

            var combo = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties_SetName(combo, "Destination profile for " + groupName);
            foreach (var o in others) combo.Items.Add(o.Item1.Name);
            combo.SelectedIndex = 0;

            var copy = new CheckBox { Content = "Copy instead of move", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };

            var go = new Button { Content = "Move", Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel" };
            // The button says what it will do, so a checked box never reads as a move.
            copy.Checked += (s, e) => { go.Content = "Copy"; sayScope(true); };
            copy.Unchecked += (s, e) => { go.Content = "Move"; sayScope(false); };
            var status = new TextBlock { Margin = new Thickness(16, 0, 0, 8), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            go.Click += (s, e) =>
            {
                var dest = others[combo.SelectedIndex];
                go.IsEnabled = false;
                status.Visibility = Visibility.Collapsed;
                bool doCopy = copy.IsChecked == true;
                string destRoot = ctx.Settings.ExpandedGroupsPathFor(dest.Item1);
                WorkQueue.Post("group-move", () =>
                {
                    bool did = MoveOrCopy(folder, destRoot, doCopy);
                    WorkQueue.PostUI(() =>
                    {
                        // Unconditional reload, like the old OnProfileDrop (068301b line 1173): either
                        // side of the move/copy may be the active profile's groups folder.
                        if (did) ReloadGroupsUnconditionally(ctx);
                        if (!ctx.IsCurrent) return;
                        if (did) { ctx.OpenSubPage(srcProfile.Name, c => BuildProfile(c, srcIndex)); return; }
                        go.IsEnabled = true;
                        status.Text = "The group could not be " + (doCopy ? "copied" : "moved") + ". It is still in " + srcProfile.Name + ", unchanged.";
                        AutomationProperties_SetName(status, status.Text);
                        status.Visibility = Visibility.Visible;
                    });
                });
            };
            cancel.Click += (s, e) => slot.Children.Clear();

            var moveToLabel = new TextBlock { Text = "Move to: ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            moveToLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 8, 0, 8) };
            row.Children.Add(moveToLabel);
            row.Children.Add(combo);
            row.Children.Add(copy);
            row.Children.Add(go);
            row.Children.Add(cancel);

            var form = new StackPanel();
            form.Children.Add(scope);
            form.Children.Add(row);
            form.Children.Add(status);
            return form;
        }

        // ---- setters (exact mirrors of SettingsPanel.xaml.cs at 068301b) ------

        /// <summary>Returns true when the folder actually changed and was saved, so the caller
        /// knows whether to re-render the sub-page (its Groups expander must now read the new
        /// root). Mirrors 068301b lines 1235-1244, which always called BuildUI() after saving.</summary>
        internal static bool SetProfileFolder(SettingsPageContext ctx, int index, string value)
        {
            if (!ctx.ShowsCurrentSettings) return false;
            var s = ctx.Settings.Current;
            if (index < 0 || index >= s.Profiles.Count || string.IsNullOrWhiteSpace(value)) return false;
            if (string.Equals(s.Profiles[index].GroupsPath, value.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            s.Profiles[index].GroupsPath = value.Trim();
            if (index == s.ActiveProfileIndex) s.GroupsPath = value.Trim();
            ctx.Settings.Save();
            return true;
        }

        private static void SetProfileRecents(SettingsPageContext ctx, int index, int v)
        {
            if (!ctx.ShowsCurrentSettings) return;
            var s = ctx.Settings.Current;
            if (index < 0 || index >= s.Profiles.Count) return;
            s.Profiles[index].RecentsMaxCount = v;
            if (index == s.ActiveProfileIndex) s.RecentsMaxCount = v;
            ctx.Settings.Save();
        }

        internal static void SetProfileWidth(SettingsPageContext ctx, int index, int v)
        {
            if (!ctx.ShowsCurrentSettings) return;
            var s = ctx.Settings.Current;
            if (index < 0 || index >= s.Profiles.Count) return;
            s.Profiles[index].SidebarWidthPx = v;
            if (index == s.ActiveProfileIndex) s.SidebarWidthPx = v;
            ctx.Settings.Save();
        }

        private static void ReloadIfActive(SettingsPageContext ctx, int profileIndex)
        {
            if (profileIndex == ctx.Settings.Current.ActiveProfileIndex && ctx.Groups != null)
                try { ctx.Groups.Reload(); } catch (Exception ex) { Log.Error("reload active groups", ex); }
        }

        private static void ReloadGroupsUnconditionally(SettingsPageContext ctx)
        {
            try { if (ctx.Groups != null) ctx.Groups.Reload(); } catch (Exception ex) { Log.Error("reload after profile move", ex); }
        }

        // ---- testable decisions (no FrameworkElement, no disk) ---------------

        /// <summary>One group as a Settings row shows it: its folder, the folder's own name, and its
        /// tabs in the pane's order.</summary>
        internal sealed class GroupListing
        {
            public string Folder;
            public string FolderName;
            public List<string> Tabs = new List<string>();

            /// <summary>The same tabs with their folders and whether each is hidden (#420).</summary>
            public List<PinnedTab> Folders = new List<PinnedTab>();

            /// <summary>The pane's name for the group, built from its tabs. Hidden tabs are named too,
            /// because the group's row is where they are found (#420).</summary>
            public string Label { get { return GroupStore.DisplayName(Tabs, FolderName); } }
        }

        /// <summary>The groups under <paramref name="expandedRoot"/>, in order, each with its tab
        /// names. Reads the disk, so it runs on the work lane.</summary>
        internal static List<GroupListing> ListWithTabs(string expandedRoot)
        {
            return GroupStore.ListGroups(expandedRoot)
                .Select(g =>
                {
                    var tabs = GroupStore.ListTabs(g.Item1);
                    return new GroupListing { Folder = g.Item1, FolderName = g.Item2, Tabs = tabs.Select(t => t.Name).ToList(), Folders = tabs };
                })
                .ToList();
        }

        /// <summary>The line above the Move form that says every tab goes with the group, or null
        /// for a group of one tab, whose row name already says everything that moves.</summary>
        internal static string MoveScope(IList<string> tabs, bool copy)
        {
            if (tabs == null || tabs.Count < 2) return null;
            return (copy ? "Copies " : "Moves ") + AllOf(tabs.Count) + " tabs in this group: " + Series(tabs) + ".";
        }

        /// <summary>The Delete confirmation. A group of several tabs says how many tabs go with it.</summary>
        internal static string DeleteQuestion(string name, IList<string> tabs)
        {
            if (tabs == null || tabs.Count < 2) return "Delete group \"" + name + "\"?";
            return "Delete group \"" + name + "\" and " + AllOf(tabs.Count) + " of its tabs?";
        }

        /// <summary>"both" for two, "all 3" for three or more.</summary>
        private static string AllOf(int count)
        {
            return count == 2 ? "both" : "all " + count;
        }

        /// <summary>"A and B", or "A, B and C".</summary>
        private static string Series(IList<string> items)
        {
            if (items.Count == 1) return items[0];
            return string.Join(", ", items.Take(items.Count - 1)) + " and " + items[items.Count - 1];
        }

        /// <summary>Swaps the folder at <paramref name="index"/> with its neighbour
        /// <paramref name="delta"/> away, or returns null when that would go past either end (the
        /// caller's Move up/down buttons are disabled at the ends, but this is checked again so a
        /// stale click can never run off the list). Mirrors the row order a drag-to-reorder would
        /// have produced in the old window.</summary>
        internal static List<string> Reordered(List<string> folders, int index, int delta)
        {
            if (folders == null) return null;
            int j = index + delta;
            if (index < 0 || index >= folders.Count || j < 0 || j >= folders.Count) return null;
            var list = new List<string>(folders);
            var tmp = list[index];
            list[index] = list[j];
            list[j] = tmp;
            return list;
        }

        /// <summary>Moves or copies a group folder into another profile's expanded groups root,
        /// exactly as the old OnProfileDrop (068301b lines 1155-1174) did for a drag with or without
        /// Ctrl held: a plain move onto the group's own profile is a no-op, a copy never is. Returns
        /// whether a change was made, so the caller knows whether a reload is worth doing.</summary>
        internal static bool MoveOrCopy(string srcFolder, string destExpandedRoot, bool copy)
        {
            if (string.IsNullOrEmpty(srcFolder) || string.IsNullOrEmpty(destExpandedRoot)) return false;
            string srcRoot = Path.GetDirectoryName(srcFolder);
            if (!copy && string.Equals(srcRoot, destExpandedRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return false; // same profile, plain move is a no-op here

            return copy ? GroupStore.CopyGroupFolder(srcFolder, destExpandedRoot) : GroupStore.MoveGroupFolder(srcFolder, destExpandedRoot);
        }

        private static void LoadOnWorker<T>(SettingsPageContext ctx, Func<T> read, Action<T> onLoaded)
        {
            WorkQueue.Post("settings-read", () =>
            {
                var result = read();
                WorkQueue.PostUI(() =>
                {
                    if (!ctx.IsCurrent) return;
                    onLoaded(result);
                });
            });
        }

        // AutomationProperties.SetName takes a DependencyObject; this local alias keeps every call
        // site above readable without an extra using for System.Windows.Automation everywhere.
        private static void AutomationProperties_SetName(System.Windows.DependencyObject element, string name)
        {
            System.Windows.Automation.AutomationProperties.SetName(element, name);
        }
    }
}
