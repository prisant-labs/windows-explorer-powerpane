using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers TriggersRescan, the filter that stops writes the groups scan never reads from setting off
    /// a full rescan (#49). Paths are invented; no folder is watched.
    /// </summary>
    [TestFixture]
    public class GroupStoreTests
    {
        private const string Tab = @"C:\Demo\Groups\01_Work\01_Projects";

        [Test]
        public void TriggersRescan_PinEditedInPlace_Rescans()
        {
            // A shortcut's target changed in its Properties dialog raises only a write-time change.
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Changed, Tab + @"\001_Reports.lnk"), Is.True);
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Changed, Tab + @"\002_Archive.LNK"), Is.True);
        }

        [Test]
        public void TriggersRescan_FolderWriteTime_Ignored()
        {
            // Fires whenever a file inside the tab is added or removed, which raises its own event.
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Changed, Tab), Is.False);
        }

        [Test]
        public void TriggersRescan_OtherFileWritten_Ignored()
        {
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Changed, Tab + @"\desktop.ini"), Is.False);
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Changed, Tab + @"\Thumbs.db"), Is.False);
        }

        [Test]
        public void TriggersRescan_CreateDeleteRename_AlwaysRescan()
        {
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Created, Tab + @"\003_New.lnk"), Is.True);
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Deleted, Tab), Is.True);
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Renamed, Tab + @"\desktop.ini"), Is.True);
        }

        [Test]
        public void TriggersRescan_NullPath_IgnoredForChanges()
        {
            Assert.That(GroupStore.TriggersRescan(WatcherChangeTypes.Changed, null), Is.False);
        }
    
        // ---- profile ownership (#68) -----------------------------------------
        // A profile switch points the store at another groups folder while panes may still hold groups
        // from the old one. The folders the store touches live in the test's own temp directory.

        private const string Root = @"C:\Demo\Profiles\Work\Groups";

        [TestCase(@"C:\Demo\Profiles\Work\Groups\01_Projects")]
        [TestCase(@"C:\Demo\Profiles\Work\Groups\01_Projects\01_Main\001_Reports.lnk")]
        [TestCase(@"c:\demo\profiles\work\groups\01_Projects")]
        public void BelongsTo_InsideTheRoot_IsTrue(string path)
        {
            Assert.That(GroupStore.BelongsTo(path, Root), Is.True);
            Assert.That(GroupStore.BelongsTo(path, Root + @"\"), Is.True);
        }

        [Test]
        public void BelongsTo_TheRootItself_IsTrue()
        {
            // The root can arrive with or without a trailing separator.
            Assert.That(GroupStore.BelongsTo(Root, Root + @"\"), Is.True);
            Assert.That(GroupStore.BelongsTo(Root + @"\", Root), Is.True);
        }

        [TestCase(@"C:\Demo\Profiles\Home\Groups\01_Projects")]
        [TestCase(@"C:\Demo\Profiles\Work\Groups2\01_Projects")]   // shares the root as a prefix
        [TestCase(@"C:\Demo\Profiles\Work")]
        [TestCase("")]
        [TestCase(null)]
        public void BelongsTo_OutsideTheRoot_IsFalse(string path)
        {
            Assert.That(GroupStore.BelongsTo(path, Root), Is.False);
        }

        [Test]
        public void BelongsTo_NoRoot_IsFalse()
        {
            Assert.That(GroupStore.BelongsTo(Root + @"\01_Projects", null), Is.False);
            Assert.That(GroupStore.BelongsTo(Root + @"\01_Projects", @"\"), Is.False);
        }

        [Test]
        public void SameRoot_IgnoresCaseAndTrailingSeparator()
        {
            Assert.That(GroupStore.SameRoot(Root, Root.ToUpperInvariant() + @"\"), Is.True);
            Assert.That(GroupStore.SameRoot(Root, @"C:\Demo\Profiles\Home\Groups"), Is.False);
            Assert.That(GroupStore.SameRoot(null, Root), Is.False);
        }

        private sealed class TwoProfiles : System.IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly string RootA, RootB, GroupA;
            public readonly SettingsStore Settings;
            public readonly GroupStore Store;
            public readonly List<string> Notes = new List<string>();

            public TwoProfiles() : this(null) { }

            /// <summary>post is the seam PostEdit runs a posted edit through. A synchronous fake
            /// (action => action()) applies a posted edit at once; a queuing fake collects it so the
            /// test can run it after a profile switch (#75).</summary>
            public TwoProfiles(System.Action<System.Action> post)
            {
                RootA = Path.Combine(Temp.Path, "ProfileA");
                RootB = Path.Combine(Temp.Path, "ProfileB");
                GroupA = Path.Combine(RootA, "01_Alpha");
                Directory.CreateDirectory(Path.Combine(GroupA, "01_Main"));
                Directory.CreateDirectory(Path.Combine(GroupA, "02_Second"));
                Directory.CreateDirectory(Path.Combine(RootA, "02_Gamma", "01_Main"));
                Directory.CreateDirectory(Path.Combine(RootB, "01_Beta", "01_Main"));

                var config = AppSettings.CreateDefault();
                config.GroupsPath = RootA;
                config.Profiles = new List<Profile>
                {
                    new Profile { Name = "Profile 1", GroupsPath = RootA, RecentsMaxCount = 15, SidebarWidthPx = 220 }
                };
                using (var fs = File.Create(Path.Combine(Temp.Path, "settings.json")))
                    new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(fs, config);
                Settings = new SettingsStore(Temp.Path);
                Settings.Load();
                Store = new GroupStore(Settings, Notes.Add, post);
            }

            public void SwitchToB() { Settings.Current.GroupsPath = RootB; }

            public string[] Tree()
            {
                return Directory.GetFileSystemEntries(Temp.Path, "*", SearchOption.AllDirectories)
                    .Where(p => !p.EndsWith("settings.json")).OrderBy(p => p).ToArray();
            }

            public void Dispose() { Store.Dispose(); Temp.Dispose(); }
        }

        [Test]
        public void ScanOnce_PublishesTheCurrentRootsGroups()
        {
            using (var f = new TwoProfiles())
            {
                Assert.That(f.Store.ScanOnce(), Is.True);
                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Alpha", "Gamma" }));

                f.SwitchToB();
                Assert.That(f.Store.ScanOnce(), Is.True);
                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Beta" }));
            }
        }

        [Test]
        public void EditsOnTheOldProfilesGroups_AfterASwitch_ChangeNothing()
        {
            // The reviewer's reproduction: AddTab on a group still showing from profile A created the
            // tab in A. ReorderGroups would also have moved A's group folders into B's root.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups[0];
                var gamma = f.Store.Groups[1];
                var before = f.Tree();

                f.SwitchToB();
                Assert.That(f.Store.AddTab(alpha, "DuringReload"), Is.Null);
                f.Store.RenameTab(alpha.Tabs[0], "Renamed");
                f.Store.RenameGroup(alpha, "Renamed");
                f.Store.ReorderGroups(new List<PinnedGroup> { gamma, alpha });
                f.Store.ReorderTabs(alpha, new List<PinnedTab> { alpha.Tabs[1], alpha.Tabs[0] });
                f.Store.MoveTabToGroup(alpha.Tabs[1], gamma);
                f.Store.MergeGroups(gamma, alpha);
                f.Store.AddPin(alpha, f.Temp.Path);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Notes.Count, Is.EqualTo(8));
            }
        }

        [Test]
        public void EditsOnTheCurrentProfilesGroups_StillApply()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var tab = f.Store.AddTab(f.Store.Groups[0], "Third");

                Assert.That(tab, Is.Not.Null);
                Assert.That(Directory.Exists(Path.Combine(f.GroupA, "03_Third")), Is.True);
                Assert.That(f.Notes, Is.Empty);
            }
        }
    
        [TestCase(@"C:\Demo\Profiles\Work\Groups\01_Projects", @"C:\Demo\Profiles\Work\Groups", true)]
        [TestCase(@"C:\Demo\Profiles\Work\Groups\01_Projects\", @"C:\Demo\Profiles\Work\Groups\", true)]
        [TestCase(@"D:\01_Projects", @"D:\", true)]
        [TestCase(@"C:\Demo\Profiles\Work\Groups\01_Projects\01_Main", @"C:\Demo\Profiles\Work\Groups", false)]
        [TestCase(@"C:\Demo\Profiles\Work\Groups", @"C:\Demo\Profiles\Work\Groups", false)]
        [TestCase(null, @"C:\Demo\Profiles\Work\Groups", false)]
        public void IsGroupIn_OnlyDirectChildren(string path, string root, bool expected)
        {
            // A group from a profile whose folder lies inside this one would pass BelongsTo, and a
            // reorder would move it here.
            Assert.That(GroupStore.IsGroupIn(path, root), Is.EqualTo(expected));
        }

        [Test]
        public void DropIfRootChanged_SameRoot_KeepsTheGroups()
        {
            // A reload of the same folder, such as after a pin's path is edited, must not blank the
            // Groups section for the length of the scan.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                Assert.That(f.Store.DropIfRootChanged(), Is.False);
                Assert.That(f.Store.Groups.Count, Is.EqualTo(2));
            }
        }

        [Test]
        public void DropIfRootChanged_AfterASwitch_DropsTheOldGroups()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                f.SwitchToB();
                Assert.That(f.Store.DropIfRootChanged(), Is.True);
                Assert.That(f.Store.Groups, Is.Empty);
            }
        }

        [Test]
        public void Publish_ScanOfTheOldRoot_IsDiscarded()
        {
            // A scan of profile A that finishes after the switch to B.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var shown = f.Store.Groups;
                f.SwitchToB();

                Assert.That(f.Store.Publish(f.RootA, new List<PinnedGroup>()), Is.False);
                Assert.That(f.Store.Groups, Is.SameAs(shown));
                Assert.That(f.Store.Publish(f.RootB, new List<PinnedGroup>()), Is.True);
                Assert.That(f.Store.Groups, Is.Empty);
            }
        }

        [Test]
        public void SeedDefaults_AfterASwitch_WritesNothing()
        {
            // The list is empty because it was dropped, not because profile B is empty.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var before = f.Tree();
                f.SwitchToB();
                f.Store.DropIfRootChanged();

                f.Store.SeedDefaultsIfEmpty();

                Assert.That(f.Tree(), Is.EqualTo(before));
            }
        }

        [Test]
        public void CreateGroupAfter_AGroupFromTheOldProfile_CreatesNothing()
        {
            // The "New group below" prompt can stay open across a profile switch (#243).
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups[0];
                f.SwitchToB();
                f.Store.ScanOnce();
                var before = f.Tree();

                var created = f.Store.CreateGroupAfter(alpha, "Hermes");

                Assert.That(created, Is.Null);
                Assert.That(f.Tree(), Is.EqualTo(before));
            }
        }

        [Test]
        public void IsCurrent_RefusesAPinFromTheOldProfile()
        {
            using (var f = new TwoProfiles())
            {
                var pin = Path.Combine(f.GroupA, "01_Main", "001_Reports.lnk");
                Assert.That(f.Store.IsCurrent(pin), Is.True);
                f.SwitchToB();
                Assert.That(f.Store.IsCurrent(pin), Is.False);
                Assert.That(f.Notes.Count, Is.EqualTo(1));
            }
        }

        // ---- PostEdit (#75) ---------------------------------------------------
        // PostEdit runs an edit through the post seam instead of in line, so a UI handler that
        // renames, reorders, or pins something never waits on the scan lock on the calling thread.

        [Test]
        public void PostEdit_SynchronousPost_AppliesTheEdit()
        {
            using (var f = new TwoProfiles(action => action()))
            {
                f.Store.ScanOnce();
                var gamma = f.Store.Groups[1]; // the single-tab group; DisplayName follows its tab

                f.Store.PostEdit(s => s.RenameGroup(gamma, "Renamed"));

                Assert.That(GroupStore.DisplayName(f.Store.Groups[1]), Is.EqualTo("Renamed"));
                Assert.That(f.Notes, Is.Empty);
            }
        }

        [Test]
        public void PostEdit_QueuedEditRunAfterASwitch_LeavesTheTreeUnchanged()
        {
            var queued = new List<System.Action>();
            using (var f = new TwoProfiles(queued.Add))
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups[0];
                var before = f.Tree();

                // Root is captured when PostEdit is called, on this (the caller's) thread.
                f.Store.PostEdit(s => s.RenameGroup(alpha, "Renamed"));
                Assert.That(queued.Count, Is.EqualTo(1));

                f.SwitchToB();
                queued[0](); // the posted action, running as if on the worker after the switch

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Notes.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void MoveGroup_WithAGroupObjectFromBeforeARescan_StillMovesIt()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups[0]; // 01_Alpha

                // A watcher rescan between the click and this call replaces every group with a new
                // object for the same folder; nothing changed on disk.
                f.Store.ScanOnce();

                f.Store.MoveGroup(alpha, +1); // move the OLD alpha object past gamma

                f.Store.ScanOnce();
                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Gamma", "Alpha" }));
            }
        }

        [Test]
        public void MergeGroups_AlsoMovesATabThatArrivedAfterTheClick()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var gammaAtClick = f.Store.Groups[1];   // 02_Gamma, one tab
                var alpha = f.Store.Groups[0];          // 01_Alpha: Main, Second

                // An edit queued before the merge moves Alpha's "Second" tab into Gamma.
                f.Store.MoveTabToGroup(alpha.Tabs[1], gammaAtClick);

                // The merge still carries the one-tab Gamma the drag captured. Merging it into Alpha
                // must bring "Second" back too, never delete it with Gamma's folder.
                f.Store.MergeGroups(gammaAtClick, f.Store.Groups.First(g => g.Name == "Alpha"));

                f.Store.ScanOnce();
                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Alpha" }));
                Assert.That(f.Store.Groups[0].Tabs.Select(t => t.Name), Is.EquivalentTo(new[] { "Main", "Main", "Second" }));
                Assert.That(Directory.Exists(Path.Combine(f.RootA, "02_Gamma")), Is.False);
            }
        }

        // ---- AddPins into a chosen tab (#242) --------------------------------
        // The "Add to PowerPane" picker pins into the tab the user chose, not the group's active tab.
        // Targets are invented folders and files created inside the test's own temporary folder.

        private static string MakeFolder(TempDir temp, string name)
        {
            var dir = Path.Combine(temp.Path, "Targets", name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string MakeFile(TempDir temp, string name)
        {
            var dir = Path.Combine(temp.Path, "Targets");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, name);
            File.WriteAllText(file, "demo");
            return file;
        }

        [Test]
        public void AddPins_IntoTheSecondTabOfATwoTabGroup_LeavesTheFirstTabAlone()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(alpha.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Main", "Second" }));
                Assert.That(alpha.ActiveTab, Is.EqualTo(0), "the group's visible tab is the first one");

                var apollo = MakeFolder(f.Temp, "Apollo");
                var zephyr = MakeFolder(f.Temp, "Zephyr");
                f.Store.AddPins(alpha.Tabs[1], new[] { apollo, zephyr });

                var after = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(after.Tabs[0].Items, Is.Empty);
                Assert.That(after.Tabs[1].Items.Select(i => Path.GetFileName(i.TargetPath)),
                    Is.EqualTo(new[] { "Apollo", "Zephyr" }));
                Assert.That(Directory.GetFiles(Path.Combine(f.GroupA, "01_Main"), "*.lnk"), Is.Empty);
            }
        }

        [Test]
        public void AddPins_AFileAndAFolderInOneCall_BothArePinnedInOrder()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");

                var folder = MakeFolder(f.Temp, "Borealis");
                var file = MakeFile(f.Temp, "notes.txt");
                f.Store.AddPins(alpha.Tabs[0], new[] { file, folder });

                var items = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[0].Items;
                Assert.That(items.Select(i => Path.GetFileName(i.TargetPath)), Is.EqualTo(new[] { "notes.txt", "Borealis" }));
                Assert.That(Directory.GetFiles(Path.Combine(f.GroupA, "01_Main"), "*.lnk").Length, Is.EqualTo(2));
            }
        }

        [Test]
        public void AddPins_AppendsAfterTheExistingPins()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var tab = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[1];
                var first = MakeFolder(f.Temp, "Apollo");
                var second = MakeFolder(f.Temp, "Zephyr");
                var third = MakeFile(f.Temp, "plan.txt");

                f.Store.AddPins(tab, new[] { first });
                tab = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[1];
                f.Store.AddPins(tab, new[] { second, third });

                var items = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[1].Items;
                Assert.That(items.Select(i => Path.GetFileName(i.TargetPath)), Is.EqualTo(new[] { "Apollo", "Zephyr", "plan.txt" }));
            }
        }

        [Test]
        public void AddTab_ThenAddPins_PinsIntoTheNewTab()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");

                var created = f.Store.AddTab(alpha, "Ideas");
                Assert.That(created, Is.Not.Null);

                var apollo = MakeFolder(f.Temp, "Apollo");
                var file = MakeFile(f.Temp, "sketch.txt");
                f.Store.AddPins(created, new[] { apollo, file });

                var after = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(after.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Main", "Second", "Ideas" }));
                Assert.That(after.Tabs[2].Items.Select(i => Path.GetFileName(i.TargetPath)), Is.EqualTo(new[] { "Apollo", "sketch.txt" }));
                Assert.That(after.Tabs[0].Items, Is.Empty);
                Assert.That(after.Tabs[1].Items, Is.Empty);
            }
        }

        // ---- selecting the new tab (#253) -------------------------------------
        // "Add tab" from the pane's "+" menu asks the scan to select the tab it made. The paths in the
        // helper tests are invented; the store tests work in the test's own temp directory.

        private static readonly System.DateTime At = new System.DateTime(2026, 1, 1, 12, 0, 0, System.DateTimeKind.Utc);

        private static readonly string[] AlphaTabs =
        {
            @"C:\Demo\Groups\01_Alpha\01_Mira", @"C:\Demo\Groups\01_Alpha\02_Orion", @"C:\Demo\Groups\01_Alpha\03_Vega"
        };

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void PendingSelectionIndex_TabPresent_ReturnsItsIndex(int index)
        {
            var pending = new Dictionary<string, System.DateTime> { { AlphaTabs[index], At } };
            Assert.That(GroupStore.PendingSelectionIndex(AlphaTabs, pending), Is.EqualTo(index));
        }

        [Test]
        public void PendingSelectionIndex_PathCaseDiffers_StillMatches()
        {
            // Compared ignoring case, like the _activeTabs keys, whatever comparer the map was built with.
            var pending = new Dictionary<string, System.DateTime> { { AlphaTabs[1].ToUpperInvariant(), At } };
            Assert.That(GroupStore.PendingSelectionIndex(AlphaTabs, pending), Is.EqualTo(1));
        }

        [Test]
        public void PendingSelectionIndex_NoMatch_ReturnsMinusOne()
        {
            var other = new Dictionary<string, System.DateTime> { { @"C:\Demo\Groups\02_Gamma\01_Main", At } };
            Assert.That(GroupStore.PendingSelectionIndex(AlphaTabs, other), Is.EqualTo(-1));
            Assert.That(GroupStore.PendingSelectionIndex(AlphaTabs, new Dictionary<string, System.DateTime>()), Is.EqualTo(-1));
            Assert.That(GroupStore.PendingSelectionIndex(AlphaTabs, null), Is.EqualTo(-1));
        }

        [Test]
        public void PendingSelectionIndex_TwoRequestsInOneGroup_TheLaterWins()
        {
            // Two quick "Add tab" edits whose tabs one scan finds together.
            var pending = new Dictionary<string, System.DateTime>
            {
                { AlphaTabs[2], At.AddSeconds(1) },
                { AlphaTabs[1], At },
            };
            Assert.That(GroupStore.PendingSelectionIndex(AlphaTabs, pending), Is.EqualTo(2));
        }

        [Test]
        public void ExpirePending_DropsOnlyOldEntries()
        {
            var pending = new Dictionary<string, System.DateTime>
            {
                { AlphaTabs[0], At.AddSeconds(-9) },
                { AlphaTabs[1], At.AddSeconds(-11) },
                { AlphaTabs[2], At },
            };

            GroupStore.ExpirePending(pending, At);

            Assert.That(pending.Keys, Is.EquivalentTo(new[] { AlphaTabs[0], AlphaTabs[2] }));
        }

        [Test]
        public void AddTab_SelectTrue_NewTabIsActive()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");

                Assert.That(f.Store.AddTab(alpha, "Ideas", true), Is.Not.Null);

                var after = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(after.ActiveTab, Is.EqualTo(2));
                Assert.That(after.Active.Name, Is.EqualTo("Ideas"));
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
            }
        }

        [Test]
        public void AddTab_SelectFalse_KeepsTheSelection()
        {
            // The pin picker's new tab, which pins into the tab it made and leaves the pane alone.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");
                f.Store.SetActiveTab(alpha, 1);

                Assert.That(f.Store.AddTab(alpha, "Ideas"), Is.Not.Null);

                var after = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(after.Tabs.Count, Is.EqualTo(3));
                Assert.That(after.ActiveTab, Is.EqualTo(1));
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
            }
        }

        // ---- a reorder keeps the selected tab (#333) ------------------------------------------

        [Test]
        public void ReorderTabs_TheSelectedTabStaysSelected()
        {
            // Before the fix the selection stayed at index 0, so moving Second to the front selected it.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");
                f.Store.SetActiveTab(alpha, 0);

                f.Store.ReorderTabs(alpha, new List<PinnedTab> { alpha.Tabs[1], alpha.Tabs[0] });

                var after = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(after.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Second", "Main" }));
                Assert.That(after.Active.Name, Is.EqualTo("Main"));
                Assert.That(after.ActiveTab, Is.EqualTo(1));
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
            }
        }

        [Test]
        public void ReorderTabs_MovingTheSelectedTab_KeepsItSelected()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");
                f.Store.SetActiveTab(alpha, 1);

                f.Store.ReorderTabs(alpha, new List<PinnedTab> { alpha.Tabs[1], alpha.Tabs[0] });

                var after = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(after.Active.Name, Is.EqualTo("Second"));
                Assert.That(after.ActiveTab, Is.EqualTo(0));
            }
        }

        [Test]
        public void SelectedTabDestination_NoMatchOrNoGroup_IsNull()
        {
            var group = new PinnedGroup
            {
                FolderPath = @"C:\Demo\Groups\01_Alpha",
                Tabs = new List<PinnedTab> { new PinnedTab { Name = "Mira", FolderPath = AlphaTabs[0] } }
            };
            var other = new List<System.Tuple<string, string, string>>
            {
                System.Tuple.Create(AlphaTabs[1], @"C:\Demo\Groups\01_Alpha\~ord~1", AlphaTabs[0])
            };
            Assert.That(GroupStore.SelectedTabDestination(group, other), Is.Null);
            Assert.That(GroupStore.SelectedTabDestination(null, other), Is.Null);
            Assert.That(GroupStore.SelectedTabDestination(group, null), Is.Null);
        }

        // ---- a new pin's name (#332) ------------------------------------------------------------
        // A drive root has no last path part. Its name kept the colon, which no file name may hold, so a
        // drive dropped at a position in a tab became a pin named "Recovered".

        [TestCase(@"D:\", "D")]
        [TestCase(@"D:", "D")]
        [TestCase(@"C:\Demo\Projects", "Projects")]
        [TestCase(@"C:\Demo\Projects\", "Projects")]
        [TestCase(@"\\demo-server\share\", "share")]
        [TestCase(@"C:\Demo\notes.txt", "notes.txt")]
        [TestCase("", "Folder")]
        [TestCase(null, "Folder")]
        public void SafeLeaf_GivesANameAFileCanHold(string target, string expected)
        {
            Assert.That(GroupStore.SafeLeaf(target), Is.EqualTo(expected));
        }

        [Test]
        public void AddPinAtIndex_ADriveRoot_IsNamedForTheDrive()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var tab = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[0];
                var first = MakeFolder(f.Temp, "Apollo");
                f.Store.AddPins(tab, new[] { first });
                tab = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[0];

                // The drive the test's own folder is on. Only a shortcut to it is written, in the
                // test's folder; the drive itself is not touched.
                var root = Path.GetPathRoot(f.Temp.Path);
                f.Store.AddPinAtIndex(tab, root, 0);

                var names = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[0].Items.Select(i => i.DisplayName).ToList();
                var drive = root.TrimEnd('\\').TrimEnd(':');
                Assert.That(names, Is.EqualTo(new[] { drive, "Apollo" }));
                Assert.That(Directory.GetFiles(Path.Combine(f.GroupA, "01_Main"), "~*"), Is.Empty, "no shortcut is left under a temporary name");
            }
        }

        [Test]
        public void AddTab_SelectTrue_ThenAddPin_LandsInNewTab()
        {
            // GroupAddMenu.Open aims "Add folder" at group.Active, read from the published groups.
            using (var f = new TwoProfiles(action => action()))
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.First(g => g.Name == "Alpha");
                f.Store.PostEdit(s => s.AddTab(alpha, "Ideas", select: true));

                var apollo = MakeFolder(f.Temp, "Apollo");
                var shown = f.Store.Groups.First(g => g.Name == "Alpha");
                f.Store.PostEdit(s => s.AddPins(shown.Active, new[] { apollo }));

                var after = f.Store.Groups.First(g => g.Name == "Alpha");
                Assert.That(after.Tabs[2].Items.Select(i => Path.GetFileName(i.TargetPath)), Is.EqualTo(new[] { "Apollo" }));
                Assert.That(after.Tabs[0].Items, Is.Empty);
                Assert.That(after.Tabs[1].Items, Is.Empty);
            }
        }

        [Test]
        public void AddTab_SelectTrue_ProfileSwitchedBeforeEdit_Refused()
        {
            var queued = new List<System.Action>();
            using (var f = new TwoProfiles(queued.Add))
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups[0];
                var before = f.Tree();

                f.Store.PostEdit(s => s.AddTab(alpha, "Ideas", select: true));
                f.SwitchToB();
                queued[0]();
                // A direct call with a group from the old profile is refused the same way.
                Assert.That(f.Store.AddTab(alpha, "Ideas", true), Is.Null);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Notes.Count, Is.EqualTo(2));
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));

                f.Store.ScanOnce();
                Assert.That(f.Store.Groups.Single().ActiveTab, Is.EqualTo(0));
            }
        }

        [Test]
        public void AddTab_SelectTrue_SingleTabGroup_SelectsSecondTab()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var gamma = f.Store.Groups.First(g => g.Name == "Gamma");
                Assert.That(gamma.Tabs.Count, Is.EqualTo(1));

                f.Store.AddTab(gamma, "Ideas", true);

                var after = f.Store.Groups.First(g => g.Name == "Gamma");
                Assert.That(after.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Main", "Ideas" }));
                Assert.That(after.ActiveTab, Is.EqualTo(1));
            }
        }

        [Test]
        public void AddTab_SelectTrue_ImplicitTabGroup_LeavesOnlyTheNewTabSelected()
        {
            // A group folder with no tab folder shows one implicit tab pointing at the group folder.
            // The new tab's folder is then the group's only subfolder, so the implicit tab is gone and
            // the group has one tab, the new one, at index 0.
            using (var f = new TwoProfiles())
            {
                var delta = Path.Combine(f.RootA, "03_Delta");
                Directory.CreateDirectory(delta);
                f.Store.ScanOnce();
                var group = f.Store.Groups.First(g => g.Name == "Delta");
                Assert.That(group.Tabs.Single().FolderPath, Is.EqualTo(delta));

                var created = f.Store.AddTab(group, "Ideas", true);

                var after = f.Store.Groups.First(g => g.Name == "Delta");
                Assert.That(created, Is.Not.Null);
                Assert.That(after.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Ideas" }));
                Assert.That(after.ActiveTab, Is.EqualTo(0));
                Assert.That(after.Active.FolderPath, Is.EqualTo(Path.Combine(delta, "01_Ideas")));
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
            }
        }

        [Test]
        public void ScanOnce_AfterAConsumedSelection_KeepsTheNewIndex()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                f.Store.AddTab(f.Store.Groups[0], "Ideas", true);

                f.Store.ScanOnce();

                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(2));
            }
        }

        [Test]
        public void ScanOnce_NoRequest_RestoresTheSelectionAsBefore()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                f.Store.SetActiveTab(f.Store.Groups[0], 1);

                f.Store.ScanOnce();

                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(1));
            }
        }

        [Test]
        public void ScanOnce_RequestForAFolderNotThereYet_WaitsForTheScanThatFindsIt()
        {
            // A watcher scan that runs before the new folder exists must not drop the request.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var third = Path.Combine(f.GroupA, "03_Third");
                f.Store.RequestSelect(third, System.DateTime.MaxValue);   // never expires during the test

                f.Store.ScanOnce();
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(1));
                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(0));

                Directory.CreateDirectory(third);
                f.Store.ScanOnce();
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(2));
            }
        }

        [Test]
        public void ScanOnce_ExpiredRequest_IsDroppedAndSelectsNothing()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                f.Store.RequestSelect(Path.Combine(f.GroupA, "02_Second"), System.DateTime.MinValue);   // long expired

                f.Store.ScanOnce();

                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(0));
            }
        }

        [Test]
        public void RequestSelect_AfterAProfileSwitch_IsRefused()
        {
            // AddTab for profile A records its request only after creating the folder; a switch to B
            // in between must not leave A's folder waiting (#253 review).
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                f.SwitchToB();
                f.Store.RequestSelect(Path.Combine(f.GroupA, "02_Second"), System.DateTime.MaxValue);
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));
            }
        }

        [TestCase(@"C:\Demo\Groups\01_Alpha\02_Ideas", @"C:\Demo\Groups", true)]
        [TestCase(@"c:\demo\groups\01_Alpha", @"C:\Demo\Groups\", true)]
        [TestCase(@"C:\Demo\GroupsOther\01_Alpha", @"C:\Demo\Groups", false)]
        [TestCase(@"C:\Demo\Groups", @"C:\Demo\Groups", false)]
        [TestCase(null, @"C:\Demo\Groups", false)]
        [TestCase(@"C:\Demo\Groups\01_Alpha", null, false)]
        public void IsUnderRoot_MatchesOnlyFoldersInsideTheRoot(string path, string root, bool expected)
        {
            Assert.That(GroupStore.IsUnderRoot(path, root), Is.EqualTo(expected));
        }

        [Test]
        public void Publish_DiscardedScan_CommitsNoSelection()
        {
            // A scan of profile A that found a requested tab, finishing after the switch to B.
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var second = Path.Combine(f.GroupA, "02_Second");
                f.Store.RequestSelect(second, System.DateTime.MaxValue);
                f.SwitchToB();

                var selections = new Dictionary<string, int> { { f.GroupA, 1 } };
                Assert.That(f.Store.Publish(f.RootA, new List<PinnedGroup>(), selections, new List<string> { second }), Is.False);
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(1));

                // Reload's drop clears the request, so nothing is left to select when A comes back.
                Assert.That(f.Store.DropIfRootChanged(), Is.True);
                Assert.That(f.Store.PendingSelectCount, Is.EqualTo(0));

                f.Settings.Current.GroupsPath = f.RootA;
                f.Store.ScanOnce();
                Assert.That(f.Store.Groups.First(g => g.Name == "Alpha").ActiveTab, Is.EqualTo(0));
            }
        }

        [Test]
        public void CreateGroup_ThenAddPinsToItsFirstTab_PinsIntoTheNewGroup()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var created = f.Store.CreateGroup("Borealis");
                Assert.That(created, Is.Not.Null);
                Assert.That(created.Tabs.Count, Is.EqualTo(1));

                var file = MakeFile(f.Temp, "brief.txt");
                f.Store.AddPins(created.Active, new[] { file });

                var after = f.Store.Groups.First(g => g.Name == "Borealis");
                Assert.That(after.Tabs[0].Items.Select(i => Path.GetFileName(i.TargetPath)), Is.EqualTo(new[] { "brief.txt" }));
            }
        }

        [Test]
        public void MoveTab_WithAGroupObjectFromBeforeATabWasAdded_KeepsEveryTab()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alphaAtClick = f.Store.Groups[0];   // Main, Second
                var secondAtClick = alphaAtClick.Tabs[1];

                // An edit queued before the move adds a third tab.
                f.Store.AddTab(alphaAtClick, "Third");

                f.Store.MoveTab(alphaAtClick, secondAtClick, -1);

                f.Store.ScanOnce();
                Assert.That(f.Store.Groups[0].Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Second", "Main", "Third" }));
            }
        }

        // ---- tab auto-sort (#241) ---------------------------------------------
        // Pins here are real shortcuts to a folder inside the test's own temp directory, so loading
        // one never fails and never writes to the log in the system temp folder.

        private static string MainDir(TwoProfiles f) { return Path.Combine(f.GroupA, "01_Main"); }
        private static string SecondDir(TwoProfiles f) { return Path.Combine(f.GroupA, "02_Second"); }

        private static string Touch(string dir, string fileName, System.DateTime? createdUtc = null)
        {
            var path = Path.Combine(dir, fileName);
            ShellLink.Create(path, Path.GetDirectoryName(dir));
            if (createdUtc.HasValue) File.SetCreationTimeUtc(path, createdUtc.Value);
            return path;
        }

        private static void Mark(string dir, string text)
        {
            File.WriteAllText(Path.Combine(dir, PinSorter.MarkerFileName), text);
        }

        private static string[] Names(PinnedTab tab) { return tab.Items.Select(p => p.DisplayName).ToArray(); }

        private static string[] FileNames(string dir)
        {
            return Directory.GetFiles(dir, "*.lnk").Select(Path.GetFileName).OrderBy(n => n).ToArray();
        }

        private static bool HasMarker(string dir) { return File.Exists(Path.Combine(dir, PinSorter.MarkerFileName)); }

        private static PinnedTab MainTab(TwoProfiles f) { f.Store.ScanOnce(); return f.Store.Groups[0].Tabs[0]; }

        // ---- Edit path as a group edit (#379) ---------------------------------

        [Test]
        public void SetPinTarget_ChangesOnlyTheTarget()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002!_Apollo.lnk");
                Touch(MainDir(f), "003_Borealis.lnk");
                var pin = MainTab(f).Items.Single(p => p.DisplayName == "Apollo");
                var before = FileNames(MainDir(f));
                // A missing folder inside the test's own directory: the target is taken as typed.
                var missing = Path.Combine(f.Temp.Path, "Not there");

                Assert.That(f.Store.SetPinTarget(pin, missing, out _), Is.True);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(before));
                Assert.That(ShellLink.ResolveTarget(pin.LinkPath), Is.EqualTo(missing));
                var tab = f.Store.Groups[0].Tabs[0];
                Assert.That(Names(tab), Is.EqualTo(new[] { "Apollo", "Zephyr", "Borealis" }));
                Assert.That(tab.Items[0].PinnedToTop, Is.True);
                Assert.That(tab.Items[0].TargetPath, Is.EqualTo(missing), "the store has published the new target");
                Assert.That(f.Notes, Is.Empty);
            }
        }

        [TestCase(null)]
        [TestCase("  ")]
        public void SetPinTarget_BlankTarget_IsRefused(string target)
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Apollo.lnk");
                var pin = MainTab(f).Items[0];
                var old = ShellLink.ResolveTarget(pin.LinkPath);

                Assert.That(f.Store.SetPinTarget(pin, target, out _), Is.False);
                Assert.That(ShellLink.ResolveTarget(pin.LinkPath), Is.EqualTo(old));
            }
        }

        [Test]
        public void SetPinTarget_LinkGoneOrStale_CreatesNothing()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Apollo.lnk");
                var pin = MainTab(f).Items[0];
                // A rename that ran first changed the file name. Writing the old one would add a second pin.
                f.Store.RenamePin(pin, "Borealis");
                var before = f.Tree();

                Assert.That(f.Store.SetPinTarget(pin, f.Temp.Path, out _), Is.False);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Notes, Is.EqualTo(new[]
                {
                    "edit path: the pin was renamed, moved or removed before the edit ran, so its target was not changed"
                }));

                // After a profile switch the shortcut is still there, and is left as it was.
                var renamed = MainTab(f).Items[0];
                var old = ShellLink.ResolveTarget(renamed.LinkPath);
                f.Notes.Clear();
                f.SwitchToB();

                Assert.That(f.Store.SetPinTarget(renamed, f.Temp.Path, out _), Is.False);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(ShellLink.ResolveTarget(renamed.LinkPath), Is.EqualTo(old));
                Assert.That(f.Notes.Count, Is.EqualTo(1));
            }
        }

        // Runs each edit with the row's own PinnedFolder, which keeps the target it was drawn with, and
        // then moves the key as the UI thread does. uiLate lets every edit finish before the first key
        // move, which is what a busy UI thread does.
        private static string KeyAfterEdits(TwoProfiles f, string keyOn, bool uiLate, params KeyValuePair<PinnedFolder, string>[] edits)
        {
            var keys = PinHotkeyModel.Assign(null, 1, keyOn);
            var moves = new List<System.Action>();
            foreach (var edit in edits)
            {
                string left;
                if (f.Store.SetPinTarget(edit.Key, edit.Value, out left))
                    moves.Add(() => keys = PinHotkeyModel.MigrateTarget(keys, left, edit.Value));
                if (uiLate) continue;
                moves.ForEach(m => m());
                moves.Clear();
            }
            moves.ForEach(m => m());
            return PinHotkeyModel.TargetOf(keys, 1);
        }

        private static KeyValuePair<PinnedFolder, string> Edit(PinnedFolder pin, string target)
        {
            return new KeyValuePair<PinnedFolder, string>(pin, target);
        }

        private static string Folder(TwoProfiles f, string name)
        {
            return Directory.CreateDirectory(Path.Combine(f.Temp.Path, name)).FullName;
        }

        private static PinnedFolder Pin(TwoProfiles f, string fileName, string target)
        {
            var link = Path.Combine(MainDir(f), fileName);
            ShellLink.Create(link, target);
            return MainTab(f).Items.Single(p => p.LinkPath == link);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SetPinTarget_SecondEditFromTheSameRow_TakesTheKeyAlong(bool uiLate)
        {
            using (var f = new TwoProfiles())
            {
                string a = Folder(f, "Apollo"), b = Folder(f, "Borealis"), c = Folder(f, "Contoso");
                var pin = Pin(f, "001_Pin.lnk", a);

                var key = KeyAfterEdits(f, a, uiLate, Edit(pin, b), Edit(pin, c));

                Assert.That(ShellLink.ResolveTarget(pin.LinkPath), Is.EqualTo(c));
                Assert.That(key, Is.EqualTo(c), "the key follows the pin to its last folder");
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SetPinTarget_CorrectedBackFromTheSameRow_IsNotDropped(bool uiLate)
        {
            using (var f = new TwoProfiles())
            {
                string a = Folder(f, "Apollo"), b = Folder(f, "Borealis");
                var pin = Pin(f, "001_Pin.lnk", a);

                var key = KeyAfterEdits(f, a, uiLate, Edit(pin, b), Edit(pin, a));

                Assert.That(ShellLink.ResolveTarget(pin.LinkPath), Is.EqualTo(a), "the row still says a, but the shortcut said b");
                Assert.That(key, Is.EqualTo(a));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SetPinTarget_TwoPinsOnOneFolder_TheKeyLeavesWithTheLastOne(bool uiLate)
        {
            using (var f = new TwoProfiles())
            {
                string a = Folder(f, "Apollo"), b = Folder(f, "Borealis"), c = Folder(f, "Contoso");
                Pin(f, "001_First.lnk", a);
                Pin(f, "002_Second.lnk", a);
                var rows = MainTab(f).Items.ToList();

                Assert.That(KeyAfterEdits(f, a, uiLate, Edit(rows[0], b)), Is.EqualTo(a), "the other pin is still on a");

                Assert.That(f.Store.SetPinTarget(rows[0], a, out _), Is.True);
                Assert.That(KeyAfterEdits(f, a, uiLate, Edit(rows[0], b), Edit(rows[1], c)), Is.EqualTo(c));
            }
        }

        // A sync or antivirus program can hold a shortcut open for a moment, and the scan then lists that
        // pin with no target. One such scan must not make the key leave a folder that is still pinned.
        [Test]
        public void SetPinTarget_OtherPinUnreadableDuringTheScan_LeavesTheKey()
        {
            using (var f = new TwoProfiles())
            {
                string a = Folder(f, "Apollo"), b = Folder(f, "Borealis");
                var first = Pin(f, "001_First.lnk", a);
                var second = Pin(f, "002_Second.lnk", a);
                f.Store.ReadTarget = link => link == second.LinkPath ? null : ShellLink.ResolveTarget(link);

                string left;
                Assert.That(f.Store.SetPinTarget(first, b, out left), Is.True);

                Assert.That(MainTab(f).Items.Single(p => p.LinkPath == second.LinkPath).TargetPath, Is.Empty, "the scan could not read it");
                Assert.That(left, Is.Null, "the other pin is still on a");
            }
        }

        [Test]
        public void SetPinTarget_OtherPinUnreadableInTheScanBefore_LeavesTheKey()
        {
            using (var f = new TwoProfiles())
            {
                string a = Folder(f, "Apollo"), b = Folder(f, "Borealis");
                var first = Pin(f, "001_First.lnk", a);
                var second = Pin(f, "002_Second.lnk", a);
                f.Store.ReadTarget = link => link == second.LinkPath ? null : ShellLink.ResolveTarget(link);
                f.Store.ScanOnce();
                f.Store.ReadTarget = ShellLink.ResolveTarget;

                string left;
                Assert.That(f.Store.SetPinTarget(first, b, out left), Is.True);

                Assert.That(left, Is.Null, "the edit's own scan read the other pin on a");
            }
        }

        [TestCase(null)]
        [TestCase("")]
        public void SetPinTarget_OldTargetUnreadable_StillWritesAndMovesNoKey(string read)
        {
            using (var f = new TwoProfiles())
            {
                string a = Folder(f, "Apollo"), b = Folder(f, "Borealis");
                var pin = Pin(f, "001_Pin.lnk", a);
                f.Store.ReadTarget = link => read;

                string left;
                Assert.That(f.Store.SetPinTarget(pin, b, out left), Is.True, "Edit path is how a broken pin is repaired");

                Assert.That(ShellLink.ResolveTarget(pin.LinkPath), Is.EqualTo(b));
                Assert.That(left, Is.Null);
            }
        }

        [Test]
        public void SetPinTarget_SameTargetAsTheShortcut_WritesNothing()
        {
            using (var f = new TwoProfiles())
            {
                var a = Folder(f, "Apollo");
                var pin = Pin(f, "001_Pin.lnk", a);
                var stamp = new System.DateTime(2026, 1, 2, 3, 4, 5, System.DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(pin.LinkPath, stamp);

                string left;
                Assert.That(f.Store.SetPinTarget(pin, a.ToUpperInvariant(), out left), Is.False);

                Assert.That(left, Is.Null);
                Assert.That(File.GetLastWriteTimeUtc(pin.LinkPath), Is.EqualTo(stamp));
            }
        }

        [Test]
        public void Scan_WithoutAMarker_ShowsTheStoredOrder()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Item 10.lnk");
                Touch(MainDir(f), "003_Item 2.lnk");

                var tab = MainTab(f);

                Assert.That(tab.SortMode, Is.EqualTo(PinSortMode.Manual));
                Assert.That(Names(tab), Is.EqualTo(new[] { "Zephyr", "Item 10", "Item 2" }));
            }
        }

        [Test]
        public void Scan_NameMarker_ShowsNaturalCaseInsensitiveOrder()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Item 10.lnk");
                Touch(MainDir(f), "003_apollo.lnk");
                Touch(MainDir(f), "004_Item 2.lnk");
                Mark(MainDir(f), "name");

                var tab = MainTab(f);

                Assert.That(tab.SortMode, Is.EqualTo(PinSortMode.Name));
                Assert.That(Names(tab), Is.EqualTo(new[] { "apollo", "Item 2", "Item 10", "Zephyr" }));
                // The scan never rewrites the stored names.
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Zephyr.lnk", "002_Item 10.lnk", "003_apollo.lnk", "004_Item 2.lnk" }));
            }
        }

        [Test]
        public void Scan_RecentMarker_ShowsNewestFirstByCreationTime()
        {
            using (var f = new TwoProfiles())
            {
                var t = new System.DateTime(2026, 3, 1, 0, 0, 0, System.DateTimeKind.Utc);
                Touch(MainDir(f), "001_Apollo.lnk", t.AddDays(2));
                Touch(MainDir(f), "002_Zephyr.lnk", t);
                Touch(MainDir(f), "003_Item 2.lnk", t.AddDays(5));
                Mark(MainDir(f), "recent");

                var tab = MainTab(f);

                Assert.That(tab.SortMode, Is.EqualTo(PinSortMode.Recent));
                Assert.That(Names(tab), Is.EqualTo(new[] { "Item 2", "Apollo", "Zephyr" }));
            }
        }

        [Test]
        public void Scan_UnknownMarker_ReadsAsManualAndDoesNotThrow()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Apollo.lnk");
                Mark(MainDir(f), "sideways");

                var tab = MainTab(f);

                Assert.That(tab.SortMode, Is.EqualTo(PinSortMode.Manual));
                Assert.That(Names(tab), Is.EqualTo(new[] { "Zephyr", "Apollo" }));
            }
        }

        [Test]
        public void CopyGroupFolder_KeepsEachShortcutsCreationTime_SoARecentTabKeepsItsOrder()
        {
            using (var f = new TwoProfiles())
            {
                var t = new System.DateTime(2026, 3, 1, 12, 0, 0, System.DateTimeKind.Utc);
                Touch(MainDir(f), "001_Apollo.lnk", t);
                Touch(MainDir(f), "002_Zephyr.lnk", t.AddDays(3));
                Mark(MainDir(f), "recent");
                var destRoot = Path.Combine(f.Temp.Path, "CopyTarget");

                GroupStore.CopyGroupFolder(f.GroupA, destRoot);

                var copied = Directory.GetDirectories(destRoot).Single();
                var main = Path.Combine(copied, "01_Main");
                Assert.That(File.GetCreationTimeUtc(Path.Combine(main, "001_Apollo.lnk")), Is.EqualTo(t));
                Assert.That(File.GetCreationTimeUtc(Path.Combine(main, "002_Zephyr.lnk")), Is.EqualTo(t.AddDays(3)));
                Assert.That(HasMarker(main), Is.True);
            }
        }

        [Test]
        public void Touch_CreatesAShortcutThatResolvesToItsTargetFolder()
        {
            using (var f = new TwoProfiles())
            {
                var path = Touch(MainDir(f), "001_Apollo.lnk");
                Assert.That(ShellLink.ResolveTarget(path), Is.EqualTo(Path.GetDirectoryName(MainDir(f))).IgnoreCase);
            }
        }

        [Test]
        public void InsertMovedPinAt_WhenTheRenameFails_PutsThePinBackUnderItsOwnName()
        {
            using (var f = new TwoProfiles())
            {
                var original = Touch(SecondDir(f), "001_Mango.lnk");
                var other = Touch(MainDir(f), "001_Apollo.lnk");
                var tmpNew = Path.Combine(MainDir(f), "~new~abc.lnk");
                File.Move(original, tmpNew);

                // An open handle with no sharing makes the rename of Apollo throw, as a lock would.
                using (new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.Throws<IOException>(() => GroupStore.InsertMovedPinAt(MainDir(f), tmpNew, original, "Mango", 1));
                }

                Assert.That(File.Exists(original), Is.True);
                Assert.That(File.Exists(tmpNew), Is.False);
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Apollo.lnk" }));
            }
        }

        [Test]
        public void ScanOnce_HidesWaitingTemporaryNames_AndRecoversThemOnTheRecheck()
        {
            // A scan in the pin picker's process could find the tray's reorder halfway through (#338).
            using (var f = new TwoProfiles())
            {
                var now = new System.DateTime(2026, 12, 5, 12, 0, 0, System.DateTimeKind.Utc);
                var rechecks = new List<System.TimeSpan>();
                f.Store.Clock = () => now;
                f.Store.ScheduleRecheck = rechecks.Add;
                Directory.CreateDirectory(Path.Combine(f.GroupA, "~ord~tab"));
                Touch(MainDir(f), "~new~pin.lnk");

                f.Store.ScanOnce();

                var alpha = f.Store.Groups[0];
                Assert.That(alpha.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Main", "Second" }));
                Assert.That(alpha.Tabs[0].Items, Is.Empty);
                Assert.That(rechecks.Count, Is.EqualTo(1));
                Assert.That(rechecks[0], Is.GreaterThan(GroupStore.TempGrace));

                now += GroupStore.TempGrace;
                f.Store.ScanOnce();

                alpha = f.Store.Groups[0];
                Assert.That(alpha.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Main", "Second", "Recovered" }));
                Assert.That(alpha.Tabs[0].Items.Select(p => p.DisplayName), Is.EqualTo(new[] { "Recovered" }));
                Assert.That(rechecks.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void ScanOnce_SkipsAGroupWhoseEveryTabIsWaiting_WithoutGivingItAnImplicitTab()
        {
            // Read as an empty group, it would show an implicit tab, and a first write would create a
            // second tab folder beside the one being renamed (#338).
            using (var f = new TwoProfiles())
            {
                var now = new System.DateTime(2026, 12, 5, 12, 0, 0, System.DateTimeKind.Utc);
                f.Store.Clock = () => now;
                f.Store.ScheduleRecheck = _ => { };
                var gamma = Path.Combine(f.RootA, "02_Gamma");
                Directory.Move(Path.Combine(gamma, "01_Main"), Path.Combine(gamma, "~ord~tab"));

                f.Store.ScanOnce();

                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Alpha" }));
                Assert.That(Directory.GetDirectories(gamma).Select(Path.GetFileName), Is.EqualTo(new[] { "~ord~tab" }));

                now += GroupStore.TempGrace;
                f.Store.ScanOnce();

                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Alpha", "Gamma" }));
                Assert.That(f.Store.Groups[1].Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Recovered" }));
            }
        }

        [Test]
        public void SetPinSort_Name_WritesTheMarkerAndLeavesFileNames()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Apollo.lnk");
                var tab = MainTab(f);

                f.Store.SetPinSort(tab, PinSortMode.Name);

                Assert.That(HasMarker(MainDir(f)), Is.True);
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Zephyr.lnk", "002_Apollo.lnk" }));
                var after = f.Store.Groups[0].Tabs[0];
                Assert.That(after.SortMode, Is.EqualTo(PinSortMode.Name));
                Assert.That(Names(after), Is.EqualTo(new[] { "Apollo", "Zephyr" }));
            }
        }

        [Test]
        public void SetPinSort_Manual_FreezesTheDisplayedOrderAndRemovesTheMarker()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Item 10.lnk");
                Touch(MainDir(f), "003_Item 2.lnk");
                Mark(MainDir(f), "name");
                var tab = MainTab(f);

                f.Store.SetPinSort(tab, PinSortMode.Manual);

                Assert.That(HasMarker(MainDir(f)), Is.False);
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Item 2.lnk", "002_Item 10.lnk", "003_Zephyr.lnk" }));
                var after = f.Store.Groups[0].Tabs[0];
                Assert.That(after.SortMode, Is.EqualTo(PinSortMode.Manual));
                Assert.That(Names(after), Is.EqualTo(new[] { "Item 2", "Item 10", "Zephyr" }));
            }
        }

        [Test]
        public void SetPinSort_Manual_OnAManualTab_ChangesNothing()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "005_Zephyr.lnk");
                Touch(MainDir(f), "009_Apollo.lnk");
                var tab = MainTab(f);

                f.Store.SetPinSort(tab, PinSortMode.Manual);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "005_Zephyr.lnk", "009_Apollo.lnk" }));
            }
        }

        [Test]
        public void ReorderPins_OnASortedTab_RemovesTheMarkerAndWritesTheOrderGiven()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Apollo.lnk");
                Mark(MainDir(f), "name");
                var tab = MainTab(f);
                var moved = tab.Items.ToList();   // on screen: Apollo, Zephyr
                moved.Reverse();                   // the person leaves Zephyr first

                f.Store.ReorderPins(tab, moved);

                Assert.That(HasMarker(MainDir(f)), Is.False);
                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Zephyr", "Apollo" }));
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Zephyr.lnk", "002_Apollo.lnk" }));
            }
        }

        [Test]
        public void MovePin_OnASortedTab_UsesTheDisplayedOrderAndLeavesTheTabManual()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Mango.lnk");
                Touch(MainDir(f), "003_Apollo.lnk");
                Mark(MainDir(f), "name");
                var tab = MainTab(f);   // on screen: Apollo, Mango, Zephyr

                f.Store.MovePin(tab, tab.Items[0], +1);   // Apollo down one

                Assert.That(HasMarker(MainDir(f)), Is.False);
                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Mango", "Apollo", "Zephyr" }));
            }
        }

        [Test]
        public void SortPinsOnce_WritesAToZAndLeavesNoMarker()
        {
            using (var f = new TwoProfiles())
            {
                var t = new System.DateTime(2026, 3, 1, 0, 0, 0, System.DateTimeKind.Utc);
                Touch(MainDir(f), "001_Zephyr.lnk", t);
                Touch(MainDir(f), "002_Item 10.lnk", t.AddDays(1));
                Touch(MainDir(f), "003_Item 2.lnk", t.AddDays(2));
                Mark(MainDir(f), "recent");
                var tab = MainTab(f);

                f.Store.SortPinsOnce(tab);

                Assert.That(HasMarker(MainDir(f)), Is.False);
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Item 2.lnk", "002_Item 10.lnk", "003_Zephyr.lnk" }));
                Assert.That(f.Store.Groups[0].Tabs[0].SortMode, Is.EqualTo(PinSortMode.Manual));
            }
        }

        [Test]
        public void SetPinSort_OnAnImplicitEmptyTab_CreatesTheTabFolderWithTheMarker()
        {
            using (var f = new TwoProfiles())
            {
                var empty = Path.Combine(f.RootA, "03_Empty");
                Directory.CreateDirectory(empty);
                f.Store.ScanOnce();
                var tab = f.Store.Groups.First(g => g.Name == "Empty").Tabs[0];
                Assert.That(tab.FolderPath, Is.EqualTo(empty));

                f.Store.SetPinSort(tab, PinSortMode.Name);

                var created = Path.Combine(empty, "01_Empty");
                Assert.That(HasMarker(created), Is.True);
                Assert.That(HasMarker(empty), Is.False);
                Assert.That(f.Store.Groups.First(g => g.Name == "Empty").Tabs[0].SortMode, Is.EqualTo(PinSortMode.Name));
            }
        }

        [Test]
        public void SetPinSort_Manual_OnAnImplicitEmptyTab_CreatesNothing()
        {
            using (var f = new TwoProfiles())
            {
                var empty = Path.Combine(f.RootA, "03_Empty");
                Directory.CreateDirectory(empty);
                f.Store.ScanOnce();
                var tab = f.Store.Groups.First(g => g.Name == "Empty").Tabs[0];
                var before = f.Tree();

                f.Store.SetPinSort(tab, PinSortMode.Manual);

                Assert.That(f.Tree(), Is.EqualTo(before));
            }
        }

        [Test]
        public void SortEdits_AfterAProfileSwitch_ChangeNothing()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Apollo.lnk");
                Mark(SecondDir(f), "name");
                f.Store.ScanOnce();
                var main = f.Store.Groups[0].Tabs[0];
                var second = f.Store.Groups[0].Tabs[1];
                var pin = main.Items[0];
                var before = f.Tree();

                f.SwitchToB();
                f.Store.SetPinSort(main, PinSortMode.Recent);
                f.Store.SetPinSort(second, PinSortMode.Manual);
                f.Store.SortPinsOnce(main);
                f.Store.MovePinToTabAt(pin, second, 0);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Notes.Count, Is.EqualTo(4));
            }
        }

        [Test]
        public void MoveTabToGroup_KeepsTheSortMode()
        {
            using (var f = new TwoProfiles())
            {
                Mark(SecondDir(f), "recent");
                f.Store.ScanOnce();
                var second = f.Store.Groups[0].Tabs[1];
                var gamma = f.Store.Groups[1];

                f.Store.MoveTabToGroup(second, gamma);

                f.Store.ScanOnce();
                var moved = f.Store.Groups.First(g => g.Name == "Gamma").Tabs.First(t => t.Name == "Second");
                Assert.That(moved.SortMode, Is.EqualTo(PinSortMode.Recent));
            }
        }

        [Test]
        public void MovePinToTabAt_IntoASortedTab_InsertsAtTheLineInScreenOrderAndClearsTheMarker()
        {
            using (var f = new TwoProfiles())
            {
                // Stored order is Zephyr, Apollo; the sorted tab shows Apollo, Zephyr.
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Apollo.lnk");
                Mark(MainDir(f), "name");
                Touch(SecondDir(f), "001_Mango.lnk");
                f.Store.ScanOnce();
                var main = f.Store.Groups[0].Tabs[0];
                var mango = f.Store.Groups[0].Tabs[1].Items[0];

                f.Store.MovePinToTabAt(mango, main, 1);   // the line between Apollo and Zephyr

                Assert.That(HasMarker(MainDir(f)), Is.False);
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Apollo.lnk", "002_Mango.lnk", "003_Zephyr.lnk" }));
                Assert.That(FileNames(SecondDir(f)), Is.Empty);
            }
        }

        [Test]
        public void MovePinToTab_IntoASortedTab_LandsSortedAndKeepsTheMarker()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Apollo.lnk");
                Mark(MainDir(f), "name");
                Touch(SecondDir(f), "001_Mango.lnk");
                f.Store.ScanOnce();
                var main = f.Store.Groups[0].Tabs[0];
                var mango = f.Store.Groups[0].Tabs[1].Items[0];

                f.Store.MovePinToTab(mango, main);

                Assert.That(HasMarker(MainDir(f)), Is.True);
                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Apollo", "Mango", "Zephyr" }));
            }
        }

        [Test]
        public void AddPins_IntoASortedTab_LandsSortedAndKeepsTheMarker()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Mark(MainDir(f), "name");
                var tab = MainTab(f);
                var target = Path.Combine(f.Temp.Path, "Apollo");
                Directory.CreateDirectory(target);

                f.Store.AddPins(tab, new[] { target });

                Assert.That(HasMarker(MainDir(f)), Is.True);
                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Apollo", "Zephyr" }));
            }
        }

        [Test]
        public void AddPinAtIndex_OnASortedTab_InsertsInScreenOrderAndClearsTheMarker()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002_Apollo.lnk");
                Mark(MainDir(f), "name");
                var tab = MainTab(f);   // on screen: Apollo, Zephyr
                var target = Path.Combine(f.Temp.Path, "Mango");
                Directory.CreateDirectory(target);

                f.Store.AddPinAtIndex(tab, target, 1);

                Assert.That(HasMarker(MainDir(f)), Is.False);
                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Apollo", "Mango", "Zephyr" }));
            }
        }

        // ---- pin to top (#301) ------------------------------------------------

        private static bool[] Flags(PinnedTab tab) { return tab.Items.Select(p => p.PinnedToTop).ToArray(); }

        [TestCase("003!_Apollo", 3, true, "Apollo")]
        [TestCase("003_Apollo", 3, false, "Apollo")]
        [TestCase("003_!Apollo", 3, false, "!Apollo")]
        [TestCase("004!_!Apollo", 4, true, "!Apollo")]
        [TestCase("005_3D_Models", 5, false, "3D_Models")]
        [TestCase("Apollo", int.MaxValue, false, "Apollo")]
        [TestCase("12!Apollo", int.MaxValue, false, "12!Apollo")]
        public void SplitPin_ReadsTheOrderTheFlagAndTheName(string raw, int order, bool top, string name)
        {
            int o; bool t; string n;
            GroupStore.SplitPin(raw, out o, out t, out n);
            Assert.That(o, Is.EqualTo(order));
            Assert.That(t, Is.EqualTo(top));
            Assert.That(n, Is.EqualTo(name));
        }

        [TestCase(3, true, "Apollo", "003!_Apollo")]
        [TestCase(3, false, "Apollo", "003_Apollo")]
        [TestCase(12, true, "!Apollo", "012!_!Apollo")]
        public void PinStem_WritesWhatSplitPinReads(int order, bool top, string name, string expected)
        {
            var stem = GroupStore.PinStem(order, top, name);
            Assert.That(stem, Is.EqualTo(expected));
            int o; bool t; string n;
            GroupStore.SplitPin(stem, out o, out t, out n);
            Assert.That(new object[] { o, t, n }, Is.EqualTo(new object[] { order, top, name }));
        }

        [Test]
        public void Scan_AFlaggedFileReadsAsPinnedToTop_AndAnOldNameAsOrdinary()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Apollo.lnk");
                Touch(MainDir(f), "002!_Borealis.lnk");
                var tab = MainTab(f);

                Assert.That(Names(tab), Is.EqualTo(new[] { "Borealis", "Apollo" }));
                Assert.That(Flags(tab), Is.EqualTo(new[] { true, false }));
                Assert.That(tab.Items[0].Order, Is.EqualTo(2));
            }
        }

        [TestCase(null)]
        [TestCase("name")]
        [TestCase("recent")]
        public void SetPinTop_RenamesOnlyTheFlag_KeepsTheMarker_AndShowsThePinFirst(string marker)
        {
            using (var f = new TwoProfiles())
            {
                var t = new System.DateTime(2026, 3, 1, 0, 0, 0, System.DateTimeKind.Utc);
                Touch(MainDir(f), "001_Apollo.lnk", t.AddDays(2));
                Touch(MainDir(f), "002_Borealis.lnk", t.AddDays(1));
                Touch(MainDir(f), "003_Contoso.lnk", t);
                if (marker != null) Mark(MainDir(f), marker);
                var tab = MainTab(f);
                var contoso = tab.Items.Single(p => p.DisplayName == "Contoso");

                f.Store.SetPinTop(contoso, true);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Apollo.lnk", "002_Borealis.lnk", "003!_Contoso.lnk" }));
                Assert.That(HasMarker(MainDir(f)), Is.EqualTo(marker != null));
                var after = f.Store.Groups[0].Tabs[0];
                Assert.That(after.Items[0].DisplayName, Is.EqualTo("Contoso"));
                Assert.That(after.Items[0].PinnedToTop, Is.True);
            }
        }

        [Test]
        public void SetPinTop_Off_OnAManualTab_PutsThePinBackInItsStoredPlace()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Apollo.lnk");
                Touch(MainDir(f), "002!_Borealis.lnk");
                Touch(MainDir(f), "003_Contoso.lnk");
                var tab = MainTab(f);   // on screen: Borealis, Apollo, Contoso

                f.Store.SetPinTop(tab.Items[0], false);

                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Apollo", "Borealis", "Contoso" }));
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Apollo.lnk", "002_Borealis.lnk", "003_Contoso.lnk" }));
            }
        }

        [Test]
        public void ReorderPins_KeepsEveryFlagItIsGiven_AndWritesNoOther()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001!_Apollo.lnk");
                Touch(MainDir(f), "002_Borealis.lnk");
                Touch(MainDir(f), "003_Contoso.lnk");
                var tab = MainTab(f);
                var ordered = new List<PinnedFolder> { tab.Items[0], tab.Items[2], tab.Items[1] };

                f.Store.ReorderPins(tab, ordered);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001!_Apollo.lnk", "002_Contoso.lnk", "003_Borealis.lnk" }));
            }
        }

        [Test]
        public void ReorderPins_WithACopyCarryingANewFlag_WritesThatFlag()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001!_Apollo.lnk");
                Touch(MainDir(f), "002_Borealis.lnk");
                var tab = MainTab(f);   // on screen: Apollo*, Borealis
                var ordered = PinSorter.PlaceAtLineInBands(tab.Items, tab.Items[1], 0);   // Borealis into the band

                f.Store.ReorderPins(tab, ordered);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001!_Borealis.lnk", "002!_Apollo.lnk" }));
            }
        }

        [Test]
        public void SetPinSort_Manual_OnANameTab_FreezesThePinnedPinFirst()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Apollo.lnk");
                Touch(MainDir(f), "002!_Zephyr.lnk");
                Touch(MainDir(f), "003_Mango.lnk");
                Mark(MainDir(f), "name");
                var tab = MainTab(f);   // on screen: Zephyr*, Apollo, Mango

                f.Store.SetPinSort(tab, PinSortMode.Manual);

                Assert.That(HasMarker(MainDir(f)), Is.False);
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001!_Zephyr.lnk", "002_Apollo.lnk", "003_Mango.lnk" }));
            }
        }

        [Test]
        public void SortPinsOnce_KeepsTheBandFirstAndSortsEachPartAToZ()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Zephyr.lnk");
                Touch(MainDir(f), "002!_Mango.lnk");
                Touch(MainDir(f), "003_Apollo.lnk");
                Touch(MainDir(f), "004!_Delta.lnk");
                var tab = MainTab(f);

                f.Store.SortPinsOnce(tab);

                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Delta", "Mango", "Apollo", "Zephyr" }));
                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001!_Delta.lnk", "002!_Mango.lnk", "003_Apollo.lnk", "004_Zephyr.lnk" }));
            }
        }

        [Test]
        public void AddPinAtIndex_InsideTheBandIsPinned_BelowItIsNot_AndOtherFlagsSurvive()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001!_Apollo.lnk");
                Touch(MainDir(f), "002_Borealis.lnk");
                var mango = Path.Combine(f.Temp.Path, "Mango");
                var delta = Path.Combine(f.Temp.Path, "Delta");
                Directory.CreateDirectory(mango);
                Directory.CreateDirectory(delta);

                f.Store.AddPinAtIndex(MainTab(f), mango, 0);   // above Apollo, inside the band
                f.Store.AddPinAtIndex(MainTab(f), delta, 2);   // the edge between the band and Borealis

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001!_Mango.lnk", "002!_Apollo.lnk", "003_Delta.lnk", "004_Borealis.lnk" }));
            }
        }

        [Test]
        public void MovePinToTab_ArrivesOrdinary()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Apollo.lnk");
                Touch(SecondDir(f), "001!_Mango.lnk");
                f.Store.ScanOnce();
                var main = f.Store.Groups[0].Tabs[0];
                var mango = f.Store.Groups[0].Tabs[1].Items[0];

                f.Store.MovePinToTab(mango, main);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001_Apollo.lnk", "002_Mango.lnk" }));
            }
        }

        [Test]
        public void MovePinToTabAt_IntoTheDestinationsBand_IsPinnedThere()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001!_Apollo.lnk");
                Touch(MainDir(f), "002_Borealis.lnk");
                Touch(SecondDir(f), "001_Mango.lnk");
                f.Store.ScanOnce();
                var main = f.Store.Groups[0].Tabs[0];
                var mango = f.Store.Groups[0].Tabs[1].Items[0];

                f.Store.MovePinToTabAt(mango, main, 0);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "001!_Mango.lnk", "002!_Apollo.lnk", "003_Borealis.lnk" }));
            }
        }

        [TestCase(null)]
        [TestCase("name")]
        [TestCase("recent")]
        public void AddPins_TheVerbPath_LandsBelowTheBandWithANumberAboveEveryPinnedPin(string marker)
        {
            using (var f = new TwoProfiles())
            {
                var t = new System.DateTime(2026, 3, 1, 0, 0, 0, System.DateTimeKind.Utc);
                Touch(MainDir(f), "001_Borealis.lnk", t);
                Touch(MainDir(f), "007!_Zephyr.lnk", t);
                if (marker != null) Mark(MainDir(f), marker);
                var target = Path.Combine(f.Temp.Path, "Apollo");
                Directory.CreateDirectory(target);

                f.Store.AddPins(MainTab(f), new[] { target });

                var after = f.Store.Groups[0].Tabs[0];
                Assert.That(after.Items[0].DisplayName, Is.EqualTo("Zephyr"));
                Assert.That(after.Items.Single(p => p.DisplayName == "Apollo").PinnedToTop, Is.False);
                Assert.That(FileNames(MainDir(f)), Does.Contain("008_Apollo.lnk"));
            }
        }

        [Test]
        public void MovePin_NeverCrossesTheEdgeOfTheBand()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001!_Apollo.lnk");
                Touch(MainDir(f), "002_Borealis.lnk");
                var before = FileNames(MainDir(f));
                var tab = MainTab(f);

                f.Store.MovePin(tab, tab.Items[1], -1);   // Move up on the first ordinary pin
                f.Store.MovePin(MainTab(f), MainTab(f).Items[0], +1);   // Move down on the last pinned pin

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(before));
            }
        }

        [Test]
        public void RenamePin_KeepsTheFlag()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "004!_Apollo.lnk");
                var tab = MainTab(f);

                f.Store.RenamePin(tab.Items[0], "Apollo Reports");

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "004!_Apollo Reports.lnk" }));
            }
        }

        [Test]
        public void CopyGroupFolder_KeepsTheFlags()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001_Apollo.lnk");
                Touch(MainDir(f), "002!_Borealis.lnk");
                var destRoot = Path.Combine(f.Temp.Path, "Copied");
                Directory.CreateDirectory(destRoot);

                GroupStore.CopyGroupFolder(f.GroupA, destRoot);

                var main = Path.Combine(Directory.GetDirectories(destRoot).Single(), "01_Main");
                Assert.That(FileNames(main), Is.EqualTo(new[] { "001_Apollo.lnk", "002!_Borealis.lnk" }));
            }
        }

        [Test]
        public void RemovePin_OfAPinnedPin_LeavesTheOthersAsTheyWere()
        {
            using (var f = new TwoProfiles())
            {
                Touch(MainDir(f), "001!_Apollo.lnk");
                Touch(MainDir(f), "002!_Borealis.lnk");
                Touch(MainDir(f), "003_Contoso.lnk");
                var tab = MainTab(f);

                f.Store.RemovePin(tab.Items[0]);

                Assert.That(FileNames(MainDir(f)), Is.EqualTo(new[] { "002!_Borealis.lnk", "003_Contoso.lnk" }));
            }
        }

        // ---- a tab sent to another profile (#341) ------------------------------

        [Test]
        public void SendTabToProfile_Move_TakesTheTabOutOfThisProfile()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.Single(g => g.Name == "Alpha");
                var second = alpha.Tabs.Single(t => t.Name == "Second");

                f.Store.SendTabToProfile(alpha, second, f.RootB, copy: false);

                Assert.That(f.Store.Groups.Single(g => g.Name == "Alpha").Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Main" }));
                Assert.That(Directory.Exists(Path.Combine(f.RootB, "02_Second", "01_Second")), Is.True);
            }
        }

        [Test]
        public void SendTabToProfile_Copy_KeepsTheTabHere()
        {
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.Single(g => g.Name == "Alpha");
                var second = alpha.Tabs.Single(t => t.Name == "Second");

                f.Store.SendTabToProfile(alpha, second, f.RootB, copy: true);

                Assert.That(f.Store.Groups.Single(g => g.Name == "Alpha").Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Main", "Second" }));
                Assert.That(Directory.Exists(Path.Combine(f.RootB, "02_Second", "01_Second")), Is.True);
            }
        }

        [Test]
        public void SendTabToProfile_AfterAProfileSwitch_DoesNothing()
        {
            // The tab was read from profile A; once B is active it is stale and must not move (#75).
            using (var f = new TwoProfiles())
            {
                f.Store.ScanOnce();
                var alpha = f.Store.Groups.Single(g => g.Name == "Alpha");
                var second = alpha.Tabs.Single(t => t.Name == "Second");
                f.SwitchToB();
                var before = f.Tree();

                f.Store.SendTabToProfile(alpha, second, Path.Combine(f.Temp.Path, "ProfileC"), copy: false);

                Assert.That(f.Tree(), Is.EqualTo(before));
            }
        }

        // ---- one scan and one event for each edit (#381) -----------------------
        // RescanIfChanged is what the watcher's timer runs. These tests call it by hand, so no test needs a
        // real watcher, and every scan runs on the test's own thread.

        // The store with synchronous edits, one pin in Main, and a first scan done.
        private static TwoProfiles Edited()
        {
            var f = new TwoProfiles(action => action());
            Touch(MainDir(f), "001_Apollo.lnk");
            Touch(MainDir(f), "002_Borealis.lnk");
            Touch(SecondDir(f), "001_Cascade.lnk");
            f.Store.ScanOnce();
            return f;
        }

        // Runs UI work at once and notes each GroupsChanged in the list it returns.
        private static List<string> NoteEvents(TwoProfiles f)
        {
            var events = new List<string>();
            f.Store.PostUi = action => action();
            f.Store.GroupsChanged += () => events.Add("changed");
            return events;
        }

        private static PinnedFolder Apollo(GroupStore s) { return s.Groups[0].Tabs[0].Items.Single(p => p.DisplayName == "Apollo"); }

        private static readonly Dictionary<string, System.Action<TwoProfiles, GroupStore>> OneStepEdits =
            new Dictionary<string, System.Action<TwoProfiles, GroupStore>>
            {
                { "rename a pin", (f, s) => s.RenamePin(Apollo(s), "Zephyr") },
                { "remove a pin", (f, s) => s.RemovePin(Apollo(s)) },
                { "add two pins", (f, s) => s.AddPins(s.Groups[0].Tabs[0], new[] { f.RootA, f.RootB }) },
                { "add a pin at a line", (f, s) => s.AddPinAtIndex(s.Groups[0].Tabs[0], f.RootB, 0) },
                { "pin to top", (f, s) => s.SetPinTop(Apollo(s), true) },
                { "edit path", (f, s) => { string left; s.SetPinTarget(Apollo(s), f.RootB, out left); } },
                { "move a pin to a tab", (f, s) => s.MovePinToTab(Apollo(s), s.Groups[0].Tabs[1]) },
                { "reorder pins", (f, s) => s.ReorderPins(s.Groups[0].Tabs[0], s.Groups[0].Tabs[0].Items.AsEnumerable().Reverse().ToList()) },
                { "sort a tab", (f, s) => s.SetPinSort(s.Groups[0].Tabs[0], PinSortMode.Name) },
                { "give a tab an icon", (f, s) => s.SetTabStyle(s.Groups[0].Tabs[0], TabStyleField.Icon, "folder") },
                { "hide a tab", (f, s) => s.SetTabHidden(s.Groups[0], s.Groups[0].Tabs[0], true) },
                { "add a tab", (f, s) => s.AddTab(s.Groups[0], "New", select: true) },
                { "duplicate a tab", (f, s) => s.DuplicateTab(s.Groups[0], s.Groups[0].Tabs[0]) },
                { "duplicate a group", (f, s) => s.DuplicateGroup(s.Groups[0]) },
                { "reorder tabs", (f, s) => s.ReorderTabs(s.Groups[0], s.Groups[0].Tabs.AsEnumerable().Reverse().ToList()) },
                { "reorder groups", (f, s) => s.ReorderGroups(s.Groups.Reverse().ToList()) },
                { "merge groups", (f, s) => s.MergeGroups(s.Groups[1], s.Groups[0]) }
            };

        private static IEnumerable<string> OneStepEditNames() { return OneStepEdits.Keys; }

        [TestCaseSource(nameof(OneStepEditNames))]
        public void RescanIfChanged_AfterAnEdit_DoesNothing(string edit)
        {
            using (var f = Edited())
            {
                var events = NoteEvents(f);
                var before = f.Tree();
                int scans = f.Store.ScanCount;

                f.Store.PostEdit(s => OneStepEdits[edit](f, s));

                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1), "the edit scanned");
                Assert.That(events.Count, Is.EqualTo(1));
                if (edit != "edit path") Assert.That(f.Tree(), Is.Not.EqualTo(before), "the edit changed the folder");

                f.Store.RescanIfChanged();

                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1), "the pane already shows what is on disk");
                Assert.That(events.Count, Is.EqualTo(1));
            }
        }

        // What the store publishes, as one text: each group, its tabs with their sort and icon, and the pins.
        private static string Shown(GroupStore store)
        {
            return string.Join("; ", store.Groups.Select(g => g.Name + ": " + string.Join(", ", g.Tabs.Select(t =>
                t.Name + " " + t.SortMode + " " + (t.IconId ?? "plain") + " (" + string.Join(" ", t.Items.Select(p =>
                    p.DisplayName + ">" + Path.GetFileName(p.TargetPath))) + ")"))));
        }

        private static readonly Dictionary<string, KeyValuePair<System.Action<TwoProfiles>, string>> OutsideChanges =
            new Dictionary<string, KeyValuePair<System.Action<TwoProfiles>, string>>
            {
                { "rename a pin", Outside(f => File.Move(Path.Combine(MainDir(f), "002_Borealis.lnk"), Path.Combine(MainDir(f), "002_Contoso.lnk")), "Contoso>") },
                { "add a pin", Outside(f => Touch(MainDir(f), "003_Fabrikam.lnk"), "Fabrikam>") },
                { "remove a pin", Outside(f => File.Delete(Path.Combine(SecondDir(f), "001_Cascade.lnk")), "Second Manual plain ()") },
                { "point a pin elsewhere", Outside(f => ShellLink.Create(Path.Combine(MainDir(f), "002_Borealis.lnk"), Folder(f, "A longer folder name")), "Borealis>A longer folder name") },
                { "add a tab", Outside(f => Directory.CreateDirectory(Path.Combine(f.GroupA, "03_Third")), "Third Manual") },
                { "rename a group", Outside(f => Directory.Move(Path.Combine(f.RootA, "02_Gamma"), Path.Combine(f.RootA, "02_Delta")), "Delta: ") },
                { "sort a tab", Outside(f => Mark(SecondDir(f), "name"), "Second Name") },
                { "give a tab an icon", Outside(f => File.WriteAllText(Path.Combine(SecondDir(f), TabStyle.MarkerFileName), TabStyle.Merge(null, TabStyleField.Icon, "folder")), "Second Manual folder") }
            };

        private static KeyValuePair<System.Action<TwoProfiles>, string> Outside(System.Action<TwoProfiles> change, string shown)
        {
            return new KeyValuePair<System.Action<TwoProfiles>, string>(change, shown);
        }

        private static IEnumerable<string> OutsideChangeNames() { return OutsideChanges.Keys; }

        [TestCaseSource(nameof(OutsideChangeNames))]
        public void RescanIfChanged_OutsideChangeAfterAnEdit_Scans(string change)
        {
            using (var f = Edited())
            {
                var events = NoteEvents(f);
                f.Store.PostEdit(s => s.RenamePin(Apollo(s), "Zephyr"));
                int scans = f.Store.ScanCount;
                Assert.That(Shown(f.Store), Does.Not.Contain(OutsideChanges[change].Value));

                OutsideChanges[change].Key(f);
                f.Store.RescanIfChanged();

                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1));
                Assert.That(events.Count, Is.EqualTo(2), "one for the edit and one for the outside change");
                Assert.That(Shown(f.Store), Does.Contain(OutsideChanges[change].Value));
                Assert.That(Shown(f.Store), Does.Contain("Zephyr>"));
            }
        }

        // The rule these cases hold is that the print comes before the scan. Taken after it, a change that
        // lands between the two is in the print and not in the groups, and nothing would ever show it.
        [TestCase("just before the print")]
        [TestCase("just after the print")]
        [TestCase("while the pins are read")]
        public void RescanIfChanged_OutsideChangeDuringAScan_IsNeverLost(string when)
        {
            using (var f = Edited())
            {
                bool made = false;
                System.Action<string> outside = at =>
                {
                    if (made || at != when) return;
                    made = true;
                    Touch(MainDir(f), "003_Fabrikam.lnk");
                };
                f.Store.TakePrint = root =>
                {
                    outside("just before the print");
                    var print = GroupStore.ReadPrint(root);
                    outside("just after the print");
                    return print;
                };
                f.Store.ReadTarget = link => { outside("while the pins are read"); return ShellLink.ResolveTarget(link); };

                f.Store.PostEdit(s => s.RenamePin(Apollo(s), "Zephyr"));
                Assert.That(made, Is.True, "the change landed during the edit's own scan");
                f.Store.RescanIfChanged();

                Assert.That(Names(f.Store.Groups[0].Tabs[0]), Is.EqualTo(new[] { "Zephyr", "Borealis", "Fabrikam" }));
            }
        }

        [TestCase("no scan yet")]
        [TestCase("the scan failed")]
        [TestCase("a shortcut could not be read")]
        [TestCase("a marker could not be read")]
        [TestCase("a loose shortcut could not be moved")]
        [TestCase("a temporary name is waiting")]
        [TestCase("the scan's print failed")]
        [TestCase("the new print failed")]
        [TestCase("both prints failed")]
        [TestCase("the scan left out the styles")]
        [TestCase("the profile changed")]
        [TestCase("the profile changed and both look the same")]
        [TestCase("the profile changed and changed back")]
        public void RescanIfChanged_NothingToCompare_Scans(string why)
        {
            using (var f = new TwoProfiles())
            {
                var errors = new List<string>();
                f.Store.OnError = (what, ex) => errors.Add(what);
                f.Store.ScheduleRecheck = _ => { };
                var pin = Touch(MainDir(f), "001_Apollo.lnk");
                Mark(MainDir(f), "name");
                int expectedErrors = 0;

                if (why == "the scan failed")
                {
                    f.Store.ReadTarget = link => { throw new IOException("made by the test"); };
                    Assert.That(f.Store.ScanOnce(), Is.False);
                    f.Store.ReadTarget = ShellLink.ResolveTarget;
                    expectedErrors = 1;
                }
                else if (why == "a shortcut could not be read")
                {
                    // Another program can hold a shortcut open for a moment, and the pin then has no target.
                    f.Store.ReadTarget = link => null;
                    f.Store.ScanOnce();
                    f.Store.ReadTarget = ShellLink.ResolveTarget;
                }
                else if (why == "a marker could not be read")
                {
                    using (Locked(Path.Combine(MainDir(f), PinSorter.MarkerFileName))) f.Store.ScanOnce();
                    expectedErrors = 1;
                }
                else if (why == "a loose shortcut could not be moved")
                {
                    // The tab the loose shortcut goes to exists, so the failed move changes nothing on disk.
                    Directory.Move(MainDir(f), Path.Combine(f.GroupA, "01_Alpha"));
                    using (Locked(Touch(f.GroupA, "002_Loose.lnk"))) f.Store.ScanOnce();
                    expectedErrors = 1;
                }
                else if (why == "a temporary name is waiting")
                {
                    Directory.CreateDirectory(Path.Combine(f.GroupA, "~ord~tab"));
                    f.Store.ScanOnce();
                }
                else if (why == "the scan's print failed")
                {
                    f.Store.TakePrint = root => null;
                    f.Store.ScanOnce();
                    f.Store.TakePrint = GroupStore.ReadPrint;
                }
                else if (why == "both prints failed")
                {
                    // Two folders that could not be read are not two folders that are equal.
                    f.Store.TakePrint = root => null;
                    f.Store.ScanOnce();
                }
                else if (why == "the profile changed and both look the same")
                {
                    // As when a new profile starts as a copy of this one.
                    f.Store.TakePrint = root => "same";
                    f.Store.ScanOnce();
                }
                else if (why == "the scan left out the styles") f.Store.ScanOnce(false);
                else if (why != "no scan yet") f.Store.ScanOnce();

                if (why == "the new print failed") f.Store.TakePrint = root => null;
                if (why.StartsWith("the profile changed")) f.SwitchToB();
                if (why == "the profile changed and changed back")
                {
                    f.Store.DropIfRootChanged();
                    f.Settings.Current.GroupsPath = f.RootA;
                }
                int scans = f.Store.ScanCount;

                f.Store.RescanIfChanged();

                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1));
                Assert.That(errors.Count, Is.EqualTo(expectedErrors), string.Join("; ", errors));
                if (why == "the profile changed" || why == "the profile changed and both look the same") Assert.That(Shown(f.Store), Does.StartWith("Beta: "));
                else if (why == "a loose shortcut could not be moved") Assert.That(Directory.GetFiles(f.GroupA), Is.Empty);
                else Assert.That(Shown(f.Store), Does.Contain("Main Name plain (Apollo>01_Alpha)"));
                Assert.That(File.Exists(pin) || why == "a loose shortcut could not be moved", Is.True);
            }
        }

        [Test]
        public void RescanIfChanged_TheSearchForTemporaryNamesFailed_Scans()
        {
            using (var f = Edited())
            {
                // The scan leaves this pin out. Only the search for temporary names knows that it waits.
                Touch(MainDir(f), "~new~waiting.lnk");
                var away = f.RootA + " away";
                var errors = new List<string>();
                int rechecks = 0;
                f.Store.ScheduleRecheck = _ => rechecks++;
                // The clock is read after the print and just before the search, so the folder is gone for the
                // search alone and back for the rest of the scan.
                f.Store.Clock = () => { Directory.Move(f.RootA, away); return System.DateTime.UtcNow; };
                f.Store.OnError = (what, ex) => { errors.Add(what); Directory.Move(away, f.RootA); };
                Assert.That(f.Store.ScanOnce(), Is.True, "the scan itself read everything");
                Assert.That(errors, Is.EqualTo(new[] { "recover temps" }));
                Assert.That(rechecks, Is.EqualTo(0), "nothing else would look for the name again");
                f.Store.Clock = () => System.DateTime.UtcNow;
                int scans = f.Store.ScanCount;

                f.Store.RescanIfChanged();

                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1));
                Assert.That(rechecks, Is.EqualTo(1), "the waiting name was found");
            }
        }

        // Open with no sharing, as another program may hold a file for a moment.
        private static FileStream Locked(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        // The selected tab is the one thing a scan takes from memory, so the print cannot show that it changed.
        // A second scan used to put a click right, and an edit no longer has one.
        [TestCase("while the edit scans")]
        [TestCase("before the pane rebuilds")]
        public void SetActiveTab_ClickNearAnEditsScan_IsKept(string when)
        {
            using (var f = Edited())
            {
                Touch(Path.Combine(f.RootA, "02_Gamma", "01_Main"), "001_Delta.lnk");
                f.Store.ScanOnce();
                // The pane keeps the objects it was built from until it rebuilds, so a click passes those.
                var shown = f.Store.Groups[0];
                bool clicked = false;
                System.Action<string> click = at =>
                {
                    if (clicked || at != when) return;
                    clicked = true;
                    f.Store.SetActiveTab(shown, 1);
                };
                // Alpha is read before Gamma, so its tab has been chosen by the time this runs.
                f.Store.ReadTarget = link =>
                {
                    if (link.Contains("02_Gamma")) click("while the edit scans");
                    return ShellLink.ResolveTarget(link);
                };
                int scans = f.Store.ScanCount;

                f.Store.PostEdit(s => s.AddPin(s.Groups[1].Tabs[0], f.RootB));
                click("before the pane rebuilds");
                f.Store.RescanIfChanged();

                Assert.That(clicked, Is.True);
                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1), "nothing on disk asks for a second scan");
                Assert.That(f.Store.Groups[0], Is.Not.SameAs(shown));
                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(1));
                f.Store.ScanOnce();
                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(1));
            }
        }

        [Test]
        public void SetActiveTab_TheClickedTabWentWithTheEdit_ShowsATabThatExists()
        {
            using (var f = Edited())
            {
                var shown = f.Store.Groups[0];
                Directory.Delete(SecondDir(f), true);
                f.Store.ScanOnce();

                f.Store.SetActiveTab(shown, 1);

                Assert.That(f.Store.Groups[0].ActiveTab, Is.EqualTo(0));
            }
        }

        [Test]
        public void RescanIfChanged_AfterLooseFilesWereMoved_Scans()
        {
            using (var f = Edited())
            {
                // A scan moves loose shortcuts beside the tabs into a tab, and leaves showing them to the next.
                Touch(f.GroupA, "001_Loose.lnk");
                f.Store.ScanOnce();
                Assert.That(Shown(f.Store), Does.Not.Contain("Loose>"));

                f.Store.RescanIfChanged();

                Assert.That(Shown(f.Store), Does.Contain("(Loose>"));
                int scans = f.Store.ScanCount;
                f.Store.RescanIfChanged();
                Assert.That(f.Store.ScanCount, Is.EqualTo(scans), "nothing is left to move");
            }
        }

        // Runs the one job that a timer posts, on this thread.
        private static void RunPostedRescan(GroupStore store, System.Action start)
        {
            using (var jobs = new System.Collections.Concurrent.BlockingCollection<System.Action>())
            {
                store.RescanPost = jobs.Add;
                start();
                System.Action job;
                Assert.That(jobs.TryTake(out job, 10000), Is.True, "a rescan was posted");
                job();
            }
        }

        [Test]
        public void RecheckLater_UsesTheForcedRescan()
        {
            // Only time has passed for a stranded temporary name, so the folder looks the same (#338).
            using (var f = Edited())
            {
                int scans = f.Store.ScanCount;

                RunPostedRescan(f.Store, () => f.Store.ScheduleRecheck(System.TimeSpan.Zero));

                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1));
            }
        }

        [Test]
        public void OnFsEvent_UsesTheRescanThatCompares()
        {
            using (var f = Edited())
            {
                var events = NoteEvents(f);
                int scans = f.Store.ScanCount;
                var own = new FileSystemEventArgs(WatcherChangeTypes.Created, MainDir(f), "001_Apollo.lnk");

                RunPostedRescan(f.Store, () => f.Store.OnFsEvent(null, own));
                Assert.That(f.Store.ScanCount, Is.EqualTo(scans), "the store has read that file already");

                Touch(MainDir(f), "003_Fabrikam.lnk");
                RunPostedRescan(f.Store, () => f.Store.OnFsEvent(null, own));
                Assert.That(f.Store.ScanCount, Is.EqualTo(scans + 1));
                Assert.That(events.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void PostEdit_EditWithSeveralSteps_RaisesOnce(
            [Values("rename a group with one tab", "new group below another", "delete a group's last tab", "drop three folders at a line")] string edit)
        {
            using (var f = Edited())
            {
                var gamma = f.Store.Groups[1];
                // Nothing may reach the developer's Recycle Bin, so the group's folder is gone before the
                // delete runs. The delete then has nothing to recycle, and still takes its two steps.
                if (edit == "delete a group's last tab")
                {
                    Directory.Delete(gamma.FolderPath, true);
                    Assert.That(Directory.Exists(gamma.FolderPath), Is.False, "DeleteTab must have nothing to recycle");
                }
                var events = NoteEvents(f);
                int scans = f.Store.ScanCount;

                f.Store.PostEdit(s =>
                {
                    if (edit == "rename a group with one tab") s.RenameGroup(gamma, "Renamed");
                    else if (edit == "new group below another") s.CreateGroupAfter(s.Groups[0], "New");
                    else if (edit == "delete a group's last tab") s.DeleteTab(gamma, gamma.Tabs[0]);
                    else for (int i = 0; i < 3; i++) s.AddPinAtIndex(s.Groups[0].Tabs[0], f.RootB, i);
                    Assert.That(events, Is.Empty, "held until the edit ends");
                });

                Assert.That(f.Store.ScanCount, Is.GreaterThan(scans + 1), "the edit has several steps");
                Assert.That(events.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void PostEdit_EditThrows_NextEditStillRaises()
        {
            using (var f = Edited())
            {
                var errors = new List<string>();
                f.Store.OnError = (what, ex) => errors.Add(what + ": " + ex.Message);
                var events = NoteEvents(f);

                f.Store.PostEdit(s => { throw new System.InvalidOperationException("made by the test"); });
                Assert.That(events, Is.Empty, "nothing changed");

                f.Store.PostEdit(s => { s.AddTab(s.Groups[0], "New"); throw new System.InvalidOperationException("made by the test"); });
                Assert.That(events.Count, Is.EqualTo(1), "the tab was added before the edit failed");

                f.Store.PostEdit(s => s.RenamePin(Apollo(s), "Zephyr"));
                Assert.That(events.Count, Is.EqualTo(2));

                f.Store.AddTab(f.Store.Groups[0], "Outside any posted edit");
                Assert.That(events.Count, Is.EqualTo(3));
                Assert.That(errors, Is.EqualTo(new[] { "posted group edit failed: made by the test", "posted group edit failed: made by the test" }));
            }
        }

        [Test]
        public void PostEdit_AChangeOnAnotherThreadMeanwhile_RaisesAtOnce()
        {
            // Reload runs on the UI thread and must empty the pane straight away after a profile switch.
            using (var f = new TwoProfiles(action => action()))
            {
                f.Store.ScanOnce();
                var events = NoteEvents(f);

                f.Store.PostEdit(s =>
                {
                    s.AddTab(s.Groups[0], "New");
                    Assert.That(events, Is.Empty);
                    var other = new System.Threading.Thread(() => s.AddTab(s.Groups[0], "From another thread"));
                    other.Start();
                    other.Join();
                    Assert.That(events.Count, Is.EqualTo(1));
                });

                Assert.That(events.Count, Is.EqualTo(2));
            }
        }

        // Edit path posts the key's move to the UI thread from inside the edit, so since #381 it runs before
        // that edit's GroupsChanged. The key must follow the pin whether the UI thread keeps up or is late.
        [TestCase(false)]
        [TestCase(true)]
        public void PostEdit_TwoQuickEditsOfOnePin_TheKeyFollowsAheadOfTheEvent(bool uiLate)
        {
            using (var f = new TwoProfiles(action => action()))
            {
                string a = Folder(f, "Apollo"), b = Folder(f, "Borealis"), c = Folder(f, "Contoso");
                var pin = Pin(f, "001_Pin.lnk", a);
                var keys = PinHotkeyModel.Assign(null, 1, a);
                var log = new List<string>();
                var ui = new Queue<System.Action>();
                System.Action runUi = () => { while (ui.Count > 0) ui.Dequeue()(); };
                f.Store.PostUi = ui.Enqueue;
                // What a press of the key opens at the moment the pane hears of the change.
                f.Store.GroupsChanged += () => log.Add("changed, key opens "
                    + (Path.GetFileName(PinHotkeyModel.Resolve(keys, 1, PinHotkeyModel.FolderPinTargets(f.Store.Groups))) ?? "nothing"));

                foreach (var target in new[] { b, c })
                {
                    f.Store.PostEdit(s =>
                    {
                        string left;
                        if (!s.SetPinTarget(pin, target, out left)) return;
                        s.PostUi(() =>
                        {
                            log.Add("key moves to " + Path.GetFileName(target));
                            keys = PinHotkeyModel.MigrateTarget(keys, left, target);
                        });
                    });
                    if (!uiLate) runUi();
                }
                runUi();

                Assert.That(log, Is.EqualTo(new[]
                {
                    "key moves to Borealis",
                    // With a late UI thread the pin is on Contoso already, and the second move follows at once.
                    uiLate ? "changed, key opens nothing" : "changed, key opens Borealis",
                    "key moves to Contoso", "changed, key opens Contoso"
                }));
            }
        }

        [Test]
        public void ReadPrint_SeesAWriteWhileTheFileIsStillOpen()
        {
            using (var f = Edited())
            {
                var link = Path.Combine(MainDir(f), "001_Apollo.lnk");
                File.SetLastWriteTimeUtc(link, new System.DateTime(2026, 1, 2, 3, 4, 5, System.DateTimeKind.Utc));
                var bytes = File.ReadAllBytes(link);
                var before = GroupStore.ReadPrint(f.RootA);
                using (var open = new FileStream(link, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    open.Write(bytes, 0, bytes.Length);
                    open.Flush();

                    Assert.That(GroupStore.ReadPrint(f.RootA), Is.Not.EqualTo(before), "same name and length, new write time");
                }
            }
        }

        [Test]
        public void ReadPrint_SeesANewCreationTime()
        {
            // A tab sorted by Recently added orders its pins by creation time, which a copy put in a pin's place
            // changes even when it keeps the name, the length and the write time.
            using (var f = Edited())
            {
                var link = Path.Combine(MainDir(f), "001_Apollo.lnk");
                var written = File.GetLastWriteTimeUtc(link);
                var before = GroupStore.ReadPrint(f.RootA);

                File.SetCreationTimeUtc(link, new System.DateTime(2026, 1, 2, 3, 4, 5, System.DateTimeKind.Utc));

                Assert.That(File.GetLastWriteTimeUtc(link), Is.EqualTo(written));
                Assert.That(GroupStore.ReadPrint(f.RootA), Is.Not.EqualTo(before));
            }
        }

        [Test]
        public void ReadPrint_ListsWhatAScanReadsAndNothingElse()
        {
            using (var f = Edited())
            {
                var before = GroupStore.ReadPrint(f.RootA);
                Assert.That(before, Is.Not.Null);

                File.WriteAllText(Path.Combine(MainDir(f), "desktop.ini"), "[ViewState]");
                File.WriteAllText(Path.Combine(f.GroupA, "desktop.ini"), "[ViewState]");
                File.WriteAllText(Path.Combine(MainDir(f), "readme.txt"), "not a pin");
                Assert.That(GroupStore.ReadPrint(f.RootA), Is.EqualTo(before));

                foreach (var name in new[] { "003_Upper.LNK", "~new~waiting.lnk", PinSorter.MarkerFileName, TabStyle.MarkerFileName, GroupStore.HiddenMarkerFileName })
                {
                    File.WriteAllText(Path.Combine(MainDir(f), name), "x");
                    var after = GroupStore.ReadPrint(f.RootA);
                    Assert.That(after, Is.Not.EqualTo(before), name);
                    before = after;
                }
                Touch(f.GroupA, "001_Loose.lnk");
                Assert.That(GroupStore.ReadPrint(f.RootA), Is.Not.EqualTo(before));
            }
        }

        [TestCase(null)]
        [TestCase("Not there")]
        public void ReadPrint_AFolderItCannotRead_IsNull(string name)
        {
            using (var temp = new TempDir())
                Assert.That(GroupStore.ReadPrint(name == null ? null : Path.Combine(temp.Path, name)), Is.Null);
        }
    }
}
