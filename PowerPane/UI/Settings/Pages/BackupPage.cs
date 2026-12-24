using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PowerPane.Models;
using PowerPane.Services;

namespace PowerPane.UI.Settings.Pages
{
    /// <summary>Two cards. Snapshots (#402) are copies of the settings, groups and pins that PowerPane
    /// keeps itself, in a list to restore from. Export or import a file carries the settings alone to
    /// another PC.
    ///
    /// The settings belong to the UI thread, so this page captures and applies them there. Everything
    /// that touches a groups folder or the Snapshots folder runs on the general work lane, in turn with
    /// group edits and scans, and comes back through <see cref="WorkQueue.PostUI"/>. A restore finishes
    /// even when the person has left the page meanwhile, because its groups are already back on disk by
    /// then; only the message needs the page.
    ///
    /// <see cref="SettingsStore.ExportTo"/> stays on the UI thread. It waits, with a bounded
    /// <see cref="SettingsStore.Flush()"/>, for settings.json to be written before it copies the file,
    /// and throws if the write timed out or failed (#163).</summary>
    internal sealed class BackupPage : SettingsPage
    {
        internal const string SnapshotsCardId = "snapshots";
        private const string FileCardId = "backup-restore";
        private const string GlyphSnapshot = "\uE81C";   // Segoe Fluent Icons History

        // One-shot: set just before ctx.Rebuild(), so the fresh Build() that follows can say what
        // happened. Cleared as soon as it is read.
        private Tuple<string, string, InfoBarSeverity> _pending;

        // True while a snapshot is taken, restored or deleted, across every rebuild of the page, so a
        // second click cannot start a restore on top of a running one.
        private static bool _busy;

        public override string Id => "backup";
        public override string Title => "Backup & restore";
        public override string Glyph => "\uE777";   // Segoe Fluent Icons UpdateRestore

        public override IEnumerable<SettingsSearchEntry> SearchEntries
        {
            get
            {
                yield return new SettingsSearchEntry(Id, SnapshotsCardId, "Snapshots", "Save your settings, groups and pins, and go back to them.", "backup", "restore", "snapshot", "undo", "groups", "pins");
                yield return new SettingsSearchEntry(Id, FileCardId, "Export or import a file", "Save every setting to one file, or load them from one.", "backup", "restore", "export", "import");
            }
        }

        /// <summary>Where the snapshots of a settings folder are. The store keeps no state, so the page
        /// and the app's startup each make their own.</summary>
        internal static SnapshotStore StoreFor(SettingsStore settings)
        {
            return new SnapshotStore(Path.Combine(settings.DataFolder, "Snapshots"));
        }

        /// <summary>The parts of one build that its callbacks change.</summary>
        internal sealed class View
        {
            public StackPanel Body;
            public ContentControl Status;
            public StackPanel List;
        }

        public override UIElement Build(SettingsPageContext ctx)
        {
            var view = new View
            {
                Body = new StackPanel(),
                Status = new ContentControl { Focusable = false },
                List = new StackPanel()
            };
            if (_pending != null) { Say(ctx, view, _pending.Item1, _pending.Item2, _pending.Item3); _pending = null; }

            view.Body.Children.Add(view.Status);
            view.Body.Children.Add(BuildTakeCard(ctx, view));
            view.Body.Children.Add(view.List);
            view.Body.Children.Add(BuildFileCard(ctx, view));
            LoadList(ctx, view);
            return view.Body;
        }

        // ---- snapshots -------------------------------------------------------

        private FrameworkElement BuildTakeCard(SettingsPageContext ctx, View view)
        {
            var name = new TextBox { Width = 180, MaxLength = 60 };
            AutomationProperties.SetName(name, "Name for the snapshot, optional");
            // WPF's TextBox has no placeholder, so a hint sits over the empty box, as in the search box.
            var hint = new TextBlock { Text = "Name (optional)", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 11, 0) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            name.TextChanged += (s, e) => hint.Visibility = name.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var nameHost = new Grid { Margin = new Thickness(0, 0, 8, 0) };
            nameHost.Children.Add(name);
            nameHost.Children.Add(hint);
            var take = new Button { Content = "Take a snapshot" };
            AutomationProperties.SetName(take, "Take a snapshot");

            Action go = () =>
            {
                if (_busy) return;
                var request = ctx.Settings.CaptureForSnapshot(name.Text, SnapshotInfo.Manual, WhatsNew.Version);
                _busy = true;
                view.Body.IsEnabled = false;
                var store = StoreFor(ctx.Settings);
                WorkQueue.Post("snapshot-take", () =>
                {
                    SnapshotInfo taken = null;
                    string error = null;
                    try { taken = store.Create(request); }
                    catch (Exception ex) { error = MessageOf(ex); }
                    Finish(ctx, view, () =>
                    {
                        if (error != null) Say(ctx, view, "No snapshot was taken", error, InfoBarSeverity.Error);
                        else
                        {
                            name.Text = string.Empty;
                            string gaps = UnreadableNote(taken);
                            Say(ctx, view, "Snapshot taken", Contents(taken) + "." + (gaps == null ? "" : " " + gaps),
                                gaps == null ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                        }
                        LoadList(ctx, view);
                    });
                });
            };
            take.Click += (s, e) => go();
            name.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; go(); } };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Tag = take };
            row.Children.Add(nameHost);
            row.Children.Add(take);
            return ctx.Cards.Card(SnapshotsCardId, GlyphSnapshot, "Snapshots",
                "Save your settings, groups and pins here, and go back to them later. Snapshots stay on this PC, so they do not replace a backup of your disk.",
                row, "Take a snapshot");
        }

        private void LoadList(SettingsPageContext ctx, View view)
        {
            var store = StoreFor(ctx.Settings);
            WorkQueue.Post("snapshot-list", () =>
            {
                List<SnapshotInfo> found;
                try { found = store.List(); }
                catch (Exception ex) { Log.Error("list the snapshots", ex); found = null; }
                WorkQueue.PostUI(() => { if (ctx.IsCurrent) ShowList(ctx, view, found); });
            });
        }

        /// <summary>Fills in the list. Internal because WorkQueue.PostUI drops work with no running
        /// application, so a test calls this instead of waiting for it.</summary>
        internal void ShowList(SettingsPageContext ctx, View view, List<SnapshotInfo> found)
        {
            view.List.Children.Clear();
            if (found == null)
            {
                view.List.Children.Add(ctx.Cards.InfoBar("The snapshots could not be listed", "See debug.log in the log folder.", InfoBarSeverity.Error));
                return;
            }
            foreach (var info in found) view.List.Children.Add(BuildRow(ctx, view, info));
        }

        private FrameworkElement BuildRow(SettingsPageContext ctx, View view, SnapshotInfo info)
        {
            string title = TitleOf(info), when = info.CreatedUtc.ToLocalTime().ToString("g");
            string gaps = UnreadableNote(info);
            var restore = new Button { Content = "Restore…", IsEnabled = info.CanRestore };
            AutomationProperties.SetName(restore, "Restore " + title + ", " + when);
            var slot = new StackPanel();
            var delete = ctx.Cards.IconButton("\uE74D", "Delete " + title + ", " + when, () =>   // Delete
            {
                if (_busy) return;
                slot.Children.Clear();
                slot.Children.Add(ctx.Cards.ConfirmRow("Delete this snapshot? It goes to the Recycle Bin.", "Delete",
                    () => Delete(ctx, view, info), () => slot.Children.Clear()));
            });
            delete.Margin = new Thickness(8, 0, 0, 0);
            restore.Click += (s, e) =>
            {
                if (_busy) return;
                slot.Children.Clear();
                slot.Children.Add(BuildRestoreRow(ctx, view, info, slot));
            };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Tag = restore };
            buttons.Children.Add(restore);
            buttons.Children.Add(delete);
            var description = when + " - " + Contents(info) + (gaps == null ? "" : ". " + gaps)
                + (info.CanRestore ? "" : ". Made by a newer version of PowerPane");
            var host = new StackPanel();
            host.Children.Add(ctx.Cards.Card(null, GlyphSnapshot, title, description, buttons, "Restore " + title + ", " + when));
            host.Children.Add(slot);
            return host;
        }

        /// <summary>The question before a restore, with the choice to save the current setup first, which
        /// is ticked every time it opens.</summary>
        internal FrameworkElement BuildRestoreRow(SettingsPageContext ctx, View view, SnapshotInfo info, StackPanel slot)
        {
            var first = new CheckBox { Content = "Save a snapshot of my current setup first", IsChecked = true, Margin = new Thickness(16, 8, 0, 0) };
            AutomationProperties.SetName(first, "Save a snapshot of my current setup first");
            var row = new StackPanel();
            row.Children.Add(first);
            row.Children.Add(ctx.Cards.ConfirmRow(RestoreQuestion, "Restore",
                () => Restore(ctx, view, info, first.IsChecked == true), () => slot.Children.Clear()));
            return row;
        }

        internal const string RestoreQuestion =
            "Replace your settings, groups and pins with the ones in this snapshot? The folders that your pins open are not changed.";

        private void Restore(SettingsPageContext ctx, View view, SnapshotInfo info, bool saveFirst)
        {
            if (_busy) return;
            var safety = saveFirst ? ctx.Settings.CaptureForSnapshot(null, SnapshotInfo.BeforeRestore, WhatsNew.Version) : null;
            _busy = true;
            view.Body.IsEnabled = false;
            var store = StoreFor(ctx.Settings);
            WorkQueue.Post("snapshot-restore", () =>
            {
                SnapshotRestoreResult result = null;
                string error = null;
                try { result = store.Restore(info, safety); }
                catch (Exception ex) { error = MessageOf(ex); }
                WorkQueue.PostUI(() =>
                {
                    _busy = false;
                    if (error != null)
                    {
                        if (!ctx.IsCurrent) return;
                        view.Body.IsEnabled = true;
                        Say(ctx, view, "The snapshot was not restored", error, InfoBarSeverity.Error);
                        LoadList(ctx, view);
                        return;
                    }
                    // Not behind IsCurrent: the groups are already back, and the settings must match them.
                    var drives = ctx.Settings.ApplySnapshot(result.Settings);
                    ctx.Groups.Reload();
                    string note = RestoredNote(result.Safety != null, result.LeftAlone, drives);
                    if (!ctx.IsCurrent) return;
                    _pending = Tuple.Create("Snapshot restored", note,
                        result.LeftAlone.Count > 0 || drives.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
                    ctx.Rebuild();
                });
            });
        }

        private void Delete(SettingsPageContext ctx, View view, SnapshotInfo info)
        {
            if (_busy) return;
            _busy = true;
            view.Body.IsEnabled = false;
            var store = StoreFor(ctx.Settings);
            WorkQueue.Post("snapshot-delete", () =>
            {
                string error = null;
                try { store.Delete(info); }
                catch (Exception ex) { error = MessageOf(ex); }
                Finish(ctx, view, () =>
                {
                    if (error != null) Say(ctx, view, "The snapshot was not deleted", error, InfoBarSeverity.Error);
                    else view.Status.Content = null;
                    LoadList(ctx, view);
                });
            });
        }

        // A SnapshotException is written for the person. Anything else is a surprise, so it is logged too.
        // Every job catches everything, because one that threw would leave the page switched off.
        private static string MessageOf(Exception ex)
        {
            if (!(ex is SnapshotException)) Log.Error("snapshot job", ex);
            return ex.Message;
        }

        private static void Finish(SettingsPageContext ctx, View view, Action done)
        {
            WorkQueue.PostUI(() =>
            {
                _busy = false;
                if (!ctx.IsCurrent) return;
                view.Body.IsEnabled = true;
                done();
            });
        }

        private static void Say(SettingsPageContext ctx, View view, string title, string message, InfoBarSeverity severity)
        {
            var bar = ctx.Cards.InfoBar(title, message, severity);
            bar.Margin = new Thickness(0, 0, 0, 8);
            view.Status.Content = bar;
            bar.Loaded += (s, e) => bar.BringIntoView();
        }

        // ---- what a snapshot is called ---------------------------------------

        internal static string TitleOf(SnapshotInfo info)
        {
            if (!string.IsNullOrWhiteSpace(info.Name)) return info.Name;
            switch (info.Reason)
            {
                case SnapshotInfo.BeforeRestore: return "Before a restore";
                case SnapshotInfo.BeforeImport: return "Before importing a file";
                case SnapshotInfo.BeforeUpdate: return "Before version " + info.AppVersion + " first ran";
                default: return "Snapshot";
            }
        }

        /// <summary>"2 profiles, 5 groups, 82 pins". Profiles that share a groups folder count its groups
        /// once, and a folder that no profile used is not counted as a profile.</summary>
        internal static string Contents(SnapshotInfo info)
        {
            var mine = info.Profiles.Where(p => !p.Extra).ToList();
            var folders = mine.Where(p => p.Folder != null).GroupBy(p => p.Folder).Select(g => g.First()).ToList();
            return Count(mine.Count, "profile") + ", " + Count(folders.Sum(p => p.Groups), "group") + ", " + Count(folders.Sum(p => p.Pins), "pin");
        }

        private static string Count(int n, string noun) { return n + " " + noun + (n == 1 ? "" : "s"); }

        /// <summary>Which profiles' groups are missing because their folder did not answer, or null.</summary>
        internal static string UnreadableNote(SnapshotInfo info)
        {
            var names = info.Profiles.Where(p => p.Unreadable && !p.Extra).Select(p => p.Name).ToList();
            return names.Count == 0 ? null : "The groups of " + string.Join(", ", names) + " could not be read, so they are not in it.";
        }

        internal static string RestoredNote(bool savedFirst, List<string> leftAlone, List<string> drives)
        {
            var note = savedFirst ? "Your earlier setup is in the list as \"Before a restore\"." : "Your settings, groups and pins are back.";
            if (leftAlone.Count > 0) note += " The groups of " + string.Join(", ", leftAlone) + " were not in the snapshot and stay as they were.";
            if (drives.Count > 0) note += " Type the password again for: " + string.Join(", ", drives) + ".";
            return note;
        }

        // ---- export and import -----------------------------------------------

        private FrameworkElement BuildFileCard(SettingsPageContext ctx, View view)
        {
            var export = new Button { Content = "Export…" };
            AutomationProperties.SetName(export, "Export settings to a file");
            var import = new Button { Content = "Import…", Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(import, "Import settings from a file");

            export.Click += (s, e) =>
            {
                var dlg = new SaveFileDialog { FileName = "PowerPane-settings.json", Filter = "JSON file (*.json)|*.json|All files (*.*)|*.*" };
                PickerPlaces.AddTo(dlg);
                if (dlg.ShowDialog() != true) return;
                try
                {
                    ctx.Settings.ExportTo(dlg.FileName);
                    Say(ctx, view, "Exported", ExportedMessage(dlg.FileName), InfoBarSeverity.Success);
                }
                catch (Exception ex) { Say(ctx, view, "Export failed", ExportFailedMessage(ex.Message), InfoBarSeverity.Error); }
            };

            import.Click += (s, e) =>
            {
                if (_busy) return;
                var dlg = new OpenFileDialog { Filter = "JSON file (*.json)|*.json|All files (*.*)|*.*" };
                PickerPlaces.AddTo(dlg);
                if (dlg.ShowDialog() == true) Import(ctx, view, dlg.FileName);
            };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Tag = export };
            buttons.Children.Add(export);
            buttons.Children.Add(import);
            var card = ctx.Cards.Card(FileCardId, Glyph, "Export or import a file",
                "Save every setting to one file, or replace them all from one, such as on another PC. The file does not hold your groups and pins. It does hold the passwords of remote drives, as plain text.",
                buttons, "Export settings to a file");
            card.Margin = new Thickness(card.Margin.Left, 16, card.Margin.Right, card.Margin.Bottom);
            return card;
        }

        // An import replaces every setting, so the current ones are kept first, without asking. If that
        // fails, the import does not run.
        private void Import(SettingsPageContext ctx, View view, string path)
        {
            var request = ctx.Settings.CaptureForSnapshot(null, SnapshotInfo.BeforeImport, WhatsNew.Version);
            _busy = true;
            view.Body.IsEnabled = false;
            var store = StoreFor(ctx.Settings);
            WorkQueue.Post("snapshot-before-import", () =>
            {
                string error = null;
                SnapshotInfo saved;
                try
                {
                    // A file that cannot be imported should not leave a snapshot behind.
                    if (SettingsStore.CanImport(path, out error)) { saved = store.Create(request); store.Prune(saved); }
                }
                catch (Exception ex) { error = "Your current setup could not be saved first. " + MessageOf(ex); }
                Finish(ctx, view, () =>
                {
                    if (error == null && !ctx.Settings.ImportFrom(path)) error = SettingsStore.UnreadableFileMessage;
                    if (error != null) { Say(ctx, view, "Import failed", error + " Nothing was changed.", InfoBarSeverity.Error); return; }
                    _pending = Tuple.Create("Settings imported", ImportedMessageFor(ctx.Settings.Current), InfoBarSeverity.Success);
                    ctx.Rebuild();
                });
            });
        }

        internal static string ExportedMessage(string path) => "Exported to " + path;

        internal static string ExportFailedMessage(string exceptionMessage) => "Export failed: " + exceptionMessage;

        internal const string ImportedMessage = "Your earlier setup is in the list as \"Before importing a file\".";

        /// <summary>An import turns custom commands off (#190). The message says so, because otherwise
        /// the rows would seem to have vanished from the pane for no reason.</summary>
        internal static string ImportedMessageFor(AppSettings settings)
        {
            bool anyCommands = settings != null && settings.CustomCommands != null && settings.CustomCommands.Count > 0;
            return anyCommands
                ? ImportedMessage + " Custom commands are turned off until you review them on the Quick actions page."
                : ImportedMessage;
        }
    }
}
