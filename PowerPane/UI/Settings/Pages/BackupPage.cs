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
    /// group edits and scans, and comes back through <see cref="WorkQueue.PostUI"/>.
    ///
    /// By then the person may have left the page, or closed Settings and opened it again. So a job never
    /// belongs to the page that started it: it does its work whatever is on screen, and leaves its result
    /// in <see cref="_outcome"/>, which the page that is showing, or the next one built, puts up.
    ///
    /// <see cref="SettingsStore.ExportTo"/> stays on the UI thread. It waits, with a bounded
    /// <see cref="SettingsStore.Flush()"/>, for settings.json to be written before it copies the file,
    /// and throws if the write timed out or failed (#163).</summary>
    internal sealed class BackupPage : SettingsPage
    {
        internal const string SnapshotsCardId = "snapshots";
        private const string FileCardId = "backup-restore";
        private const string GlyphSnapshot = "\uE81C";   // Segoe Fluent Icons History

        /// <summary>What the last job has to say. Static, so that it outlives the page and the window.</summary>
        private sealed class Outcome
        {
            public string Title, Message, KeepName;
            public InfoBarSeverity Severity;
        }

        private static Outcome _outcome;

        // What the running job is doing, or null. Static for the same reason, and so that a second click
        // cannot start a restore on top of a running one.
        private static string _working;

        // The page on screen, for a job that ends.
        private static Tuple<SettingsPageContext, View> _shown;

        // Set while End builds the page again: the control that started the job is gone with the old page,
        // and the keyboard would otherwise start from nowhere.
        private static bool _refocus;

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
            public TextBox Name;
            public Button Take;
            public bool Off;   // switched off for a job; IsEnabled would also be false for a parent's sake
        }

        public override UIElement Build(SettingsPageContext ctx)
        {
            var view = new View
            {
                Body = new StackPanel(),
                Status = new ContentControl { Focusable = false },
                List = new StackPanel()
            };
            view.Body.Children.Add(view.Status);
            view.Body.Children.Add(BuildTakeCard(ctx, view));
            view.Body.Children.Add(view.List);
            view.Body.Children.Add(BuildFileCard(ctx, view));
            LoadList(ctx, view);

            var shown = Tuple.Create(ctx, view);
            _shown = shown;
            view.Body.Unloaded += (s, e) => { if (_shown == shown) _shown = null; };
            // A change of Windows theme unloads and loads the same page.
            view.Body.Loaded += (s, e) =>
            {
                if (!ctx.IsCurrent) return;
                _shown = shown;
                if (_working == null && view.Off) ctx.Rebuild();   // a job ended in between
            };
            bool refocus = _refocus;
            var outcome = _outcome;
            if (_working != null) ShowWorking(ctx, view);
            else if (outcome != null)
            {
                Say(ctx, view, outcome.Title, outcome.Message, outcome.Severity);
                view.Name.Text = outcome.KeepName ?? string.Empty;
                // Kept until it has really been on screen. A job can end after its window was closed.
                view.Body.Loaded += (s, e) =>
                {
                    if (_outcome == outcome) _outcome = null;
                    // Only in the window in front. The pane shares Explorer's input queue, and somebody who
                    // went back to Explorer must keep the keyboard there.
                    var window = Window.GetWindow(view.Take);
                    if (refocus && window != null && window.IsActive) view.Take.Focus();
                };
            }
            return view.Body;
        }

        // ---- a job ------------------------------------------------------------

        /// <summary>Marks a job as running. False when one already is.</summary>
        internal static bool Start(SettingsPageContext ctx, View view, string working)
        {
            if (_working != null) return false;
            _working = working;
            ShowWorking(ctx, view);
            return true;
        }

        private static void ShowWorking(SettingsPageContext ctx, View view)
        {
            Say(ctx, view, _working, "This can take a while when a groups folder is on a slow drive.", InfoBarSeverity.Informational);
            view.Body.IsEnabled = false;
            view.Off = true;
        }

        /// <summary>Ends a job on the UI thread. Builds the page again when it is the one on screen, and
        /// otherwise leaves the message for the next time it is built. Whether the page is visible is not
        /// asked: a page that was built a moment ago is not yet, and it would stay switched off.</summary>
        internal static void End(string title, string message, InfoBarSeverity severity, string keepName = null)
        {
            _working = null;
            _outcome = new Outcome { Title = title, Message = message, Severity = severity, KeepName = keepName };
            var shown = _shown;
            if (shown == null || !shown.Item1.IsCurrent) return;
            _refocus = true;
            try { shown.Item1.Rebuild(); }
            finally { _refocus = false; }
        }

        /// <summary>Forgets the last job, for a test.</summary>
        internal static void ResetJobs() { _working = null; _outcome = null; _shown = null; }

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

            view.Name = name;
            view.Take = take;

            Action go = () =>
            {
                if (_working != null) return;
                string typed = name.Text;
                var request = ctx.Settings.CaptureForSnapshot(typed, SnapshotInfo.Manual, WhatsNew.Version);
                var store = StoreFor(ctx.Settings);
                if (!Start(ctx, view, "Taking a snapshot")) return;
                WorkQueue.Post("snapshot-take", () =>
                {
                    SnapshotInfo taken = null;
                    string error = null;
                    try { taken = store.Create(request); }
                    catch (Exception ex) { error = MessageOf(ex); }
                    WorkQueue.PostUI(() =>
                    {
                        if (error != null) { End("No snapshot was taken", error, InfoBarSeverity.Error, typed); return; }
                        string gaps = UnreadableNote(taken);
                        End("Snapshot taken", Contents(taken) + "." + (gaps == null ? "" : " " + gaps), gaps == null ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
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
            string title = TitleOf(info), when = When(info);
            string gaps = UnreadableNote(info), none = MissingNote(info);
            var restore = new Button { Content = "Restore…", IsEnabled = info.CanRestore };
            AutomationProperties.SetName(restore, "Restore " + title + ", " + when);
            var slot = new StackPanel();
            var delete = ctx.Cards.IconButton("\uE74D", "Delete " + title + ", " + when, () =>   // Delete
            {
                if (_working != null) return;
                slot.Children.Clear();
                slot.Children.Add(ctx.Cards.ConfirmRow("Delete this snapshot? It goes to the Recycle Bin.", "Delete",
                    () => Delete(ctx, view, info), () => slot.Children.Clear()));
            });
            delete.Margin = new Thickness(8, 0, 0, 0);
            restore.Click += (s, e) =>
            {
                if (_working != null) return;
                slot.Children.Clear();
                slot.Children.Add(BuildRestoreRow(ctx, view, info, slot));
            };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Tag = restore };
            buttons.Children.Add(restore);
            buttons.Children.Add(delete);
            var description = when + " - " + Contents(info) + (gaps == null ? "" : ". " + gaps) + (none == null ? "" : ". " + none)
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

        private static void Restore(SettingsPageContext ctx, View view, SnapshotInfo info, bool saveFirst)
        {
            if (_working != null) return;
            var settings = ctx.Settings;
            var groups = ctx.Groups;
            var safety = saveFirst ? settings.CaptureForSnapshot(null, SnapshotInfo.BeforeRestore, WhatsNew.Version) : null;
            var store = StoreFor(settings);
            if (!Start(ctx, view, "Restoring the snapshot")) return;
            WorkQueue.Post("snapshot-restore", () =>
            {
                SnapshotRestoreResult result = null;
                string error = null;
                try { result = store.Restore(info, safety); }
                catch (Exception ex) { error = MessageOf(ex); }
                WorkQueue.PostUI(() =>
                {
                    if (error != null) { End("The snapshot was not restored", error, InfoBarSeverity.Error); return; }
                    // The groups are already back, and the settings must match them. Null when PowerPane is
                    // closing and the exit has applied them.
                    var owed = store.Gate.TakeOwed();
                    if (owed == null) return;
                    List<string> drives;
                    try
                    {
                        drives = settings.ApplySnapshot(owed);
                        groups.Reload();
                    }
                    catch (Exception ex)
                    {
                        End("The snapshot was only partly restored", "The groups are back, but applying the settings failed: " + MessageOf(ex) + " Start PowerPane again to see what it kept.", InfoBarSeverity.Error);
                        return;
                    }
                    bool careful = result.LeftAlone.Count > 0 || result.NotRemoved.Count > 0 || drives.Count > 0;
                    End("Snapshot restored", RestoredNote(result.Safety != null, result.LeftAlone, result.NotRemoved, drives),
                        careful ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
                });
            });
        }

        private static void Delete(SettingsPageContext ctx, View view, SnapshotInfo info)
        {
            var store = StoreFor(ctx.Settings);
            if (!Start(ctx, view, "Deleting the snapshot")) return;
            WorkQueue.Post("snapshot-delete", () =>
            {
                string error = null;
                try { store.Delete(info); }
                catch (Exception ex) { error = MessageOf(ex); }
                WorkQueue.PostUI(() =>
                {
                    if (error != null) End("The snapshot was not deleted", error, InfoBarSeverity.Error);
                    else End("Snapshot deleted", TitleOf(info) + ", " + When(info) + ".", InfoBarSeverity.Success);
                });
            });
        }

        // Always logged as well, because it may name the folder that a person's groups are in. Every job
        // catches everything, because one that threw would leave the page switched off.
        private static string MessageOf(Exception ex)
        {
            Log.Error("snapshot job", ex);
            return ex.Message;
        }

        private static void Say(SettingsPageContext ctx, View view, string title, string message, InfoBarSeverity severity)
        {
            var bar = ctx.Cards.InfoBar(title, message, severity, announce: true);
            bar.Margin = new Thickness(0, 0, 0, 8);
            view.Status.Content = bar;
            bar.Loaded += (s, e) => bar.BringIntoView();
        }

        // ---- what a snapshot is called ---------------------------------------

        private static string When(SnapshotInfo info) { return info.CreatedUtc.ToLocalTime().ToString("g"); }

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

        /// <summary>Which profiles had no groups folder at all, or null. Said plainly and not as a warning,
        /// because a profile that was never opened has none.</summary>
        internal static string MissingNote(SnapshotInfo info)
        {
            var names = info.Profiles.Where(p => p.Folder == null && !p.Unreadable && !p.Extra).Select(p => p.Name).ToList();
            return names.Count == 0 ? null : string.Join(", ", names) + " had no groups folder";
        }

        internal static string RestoredNote(bool savedFirst, List<string> leftAlone, List<string> notRemoved, List<string> drives)
        {
            var note = savedFirst ? "Your earlier setup is in the list as \"Before a restore\"."
                : notRemoved.Count == 0 ? "The groups that were replaced went to the Recycle Bin, if their drive has one."
                : "Your settings, groups and pins are back.";
            if (notRemoved.Count > 0) note += " The groups that were replaced could not be moved to the Recycle Bin and are still in: " + string.Join("; ", notRemoved) + ".";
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
                if (_working != null) return;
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

        private static void Import(SettingsPageContext ctx, View view, string path)
        {
            var settings = ctx.Settings;
            var request = settings.CaptureForSnapshot(null, SnapshotInfo.BeforeImport, WhatsNew.Version);
            var store = StoreFor(settings);
            if (!Start(ctx, view, "Importing the file")) return;
            WorkQueue.Post("snapshot-before-import", () =>
            {
                string error = SaveBeforeImport(store, path, request);
                WorkQueue.PostUI(() =>
                {
                    if (error == null && !settings.ImportFrom(path)) error = SettingsStore.UnreadableFileMessage;
                    if (error != null) End("Import failed", error + " Nothing was changed.", InfoBarSeverity.Error);
                    else End("Settings imported", ImportedMessageFor(settings.Current), InfoBarSeverity.Success);
                });
            });
        }

        /// <summary>An import replaces every setting, so the current ones are kept first, without asking.
        /// Returns why the import must not run, or null. A file that cannot be imported leaves no snapshot
        /// behind.</summary>
        internal static string SaveBeforeImport(SnapshotStore store, string path, SnapshotRequest request)
        {
            string error;
            if (!SettingsStore.CanImport(path, out error)) return error;
            try { store.Prune(store.Create(request)); return null; }
            catch (Exception ex) { return "Your current setup could not be saved first. " + MessageOf(ex); }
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
