using System;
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
    /// Duplicating a tab or a group (#419): the place, the name and the contents of the copy, and that a
    /// copy that fails leaves nothing behind. Every folder is in the test's own temporary directory.
    /// </summary>
    [TestFixture]
    public class DuplicateTabGroupTests
    {
        private static readonly DateTime Added = new DateTime(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);

        /// <summary>Projects has one tab, Archive has the tabs Drafts and Reports, and Zephyr has no tab
        /// folder yet, so the scan shows one implicit tab for it.</summary>
        private sealed class Fixture : IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly string Root;
            public readonly SettingsStore Settings;
            public readonly GroupStore Store;
            public readonly List<string> Errors = new List<string>();

            public Fixture()
            {
                Root = Path.Combine(Temp.Path, "Groups");
                Pin(@"01_Projects\01_Projects", "001_Apollo.lnk", Added);
                Pin(@"02_Archive\01_Drafts", "001_Banana.lnk", Added.AddDays(1));
                Pin(@"02_Archive\01_Drafts", "002!_Apple.lnk", Added);
                File.WriteAllText(In(@"02_Archive\01_Drafts\" + PinSorter.MarkerFileName), "recent");
                File.WriteAllText(In(@"02_Archive\01_Drafts\.pane-style"), "icon=folder\r\ncolor=blue\r\n");
                Pin(@"02_Archive\02_Reports", "001_Cherry.lnk", Added);
                Directory.CreateDirectory(In("03_Zephyr"));

                var config = AppSettings.CreateDefault();
                config.GroupsPath = Root;
                config.Profiles = new List<Profile>
                {
                    new Profile { Name = "Profile 1", GroupsPath = Root, RecentsMaxCount = 15, SidebarWidthPx = 220 }
                };
                using (var fs = File.Create(Path.Combine(Temp.Path, "settings.json")))
                    new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(fs, config);
                Settings = new SettingsStore(Temp.Path);
                Settings.Load();
                Store = new GroupStore(Settings, s => { }, action => action());
                Store.OnError = (what, ex) => Errors.Add(what);
                Store.ScanOnce();
            }

            public string In(string relative) { return Path.Combine(Root, relative); }

            private void Pin(string tab, string name, DateTime created)
            {
                Directory.CreateDirectory(In(tab));
                var path = Path.Combine(In(tab), name);
                ShellLink.Create(path, Temp.Path);
                File.SetCreationTimeUtc(path, created);
            }

            public PinnedGroup Group(string name) { return Store.Groups.First(g => g.Name == name); }
            public PinnedTab Tab(string group, string tab) { return Group(group).Tabs.First(t => t.Name == tab); }
            public string[] Shown() { return Store.Groups.Select(GroupStore.DisplayName).ToArray(); }
            public string[] Folders(string relative)
            {
                return Directory.GetDirectories(In(relative)).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }
            public string[] Tree()
            {
                return Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            }

            public void Dispose() { Store.Dispose(); Temp.Dispose(); }
        }

        private static string[] Names(string folder)
        {
            return Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        // ---- a tab -------------------------------------------------------------

        [Test]
        public void DuplicateTab_PutsTheCopyRightAfterTheOriginal()
        {
            using (var f = new Fixture())
            {
                var copy = f.Store.DuplicateTab(f.Group("Archive"), f.Tab("Archive", "Drafts"));

                Assert.That(copy, Is.Not.Null);
                Assert.That(copy.Name, Is.EqualTo("Drafts copy"));
                Assert.That(f.Group("Archive").Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Drafts", "Drafts copy", "Reports" }));
                Assert.That(f.Folders("02_Archive"), Is.EqualTo(new[] { "01_Drafts", "02_Drafts copy", "03_Reports" }));
                Assert.That(f.Errors, Is.Empty);
            }
        }

        [Test]
        public void DuplicateTab_KeepsPinsOrderSortModeAndStyle()
        {
            using (var f = new Fixture())
            {
                var before = f.Tab("Archive", "Drafts");
                var copy = f.Store.DuplicateTab(f.Group("Archive"), before);

                var from = f.In(@"02_Archive\01_Drafts");
                Assert.That(Names(copy.FolderPath), Is.EqualTo(Names(from)));
                foreach (var file in Directory.GetFiles(from))
                {
                    var copied = Path.Combine(copy.FolderPath, Path.GetFileName(file));
                    Assert.That(File.ReadAllBytes(copied), Is.EqualTo(File.ReadAllBytes(file)), file);
                    Assert.That(File.GetCreationTimeUtc(copied), Is.EqualTo(File.GetCreationTimeUtc(file)), file);
                }
                Assert.That(copy.Items.Select(p => p.DisplayName), Is.EqualTo(before.Items.Select(p => p.DisplayName)));
                Assert.That(copy.Items.Select(p => p.DisplayName), Is.EqualTo(new[] { "Apple", "Banana" }), "Apple is pinned to top");
            }
        }

        [Test]
        public void DuplicateTab_NumbersTheNextCopy_AlsoWhenBothClicksHeldTheSameTab()
        {
            using (var f = new Fixture())
            {
                // The menu keeps the objects it was built with, so a second click passes the same ones.
                var group = f.Group("Archive");
                var tab = f.Tab("Archive", "Drafts");
                f.Store.PostEdit(s => s.DuplicateTab(group, tab));
                f.Store.PostEdit(s => s.DuplicateTab(group, tab));

                Assert.That(f.Group("Archive").Tabs.Select(t => t.Name),
                    Is.EqualTo(new[] { "Drafts", "Drafts copy 2", "Drafts copy", "Reports" }));
            }
        }

        [Test]
        public void DuplicateTab_KeepsTheSelectedTabSelected()
        {
            using (var f = new Fixture())
            {
                f.Store.SetActiveTab(f.Group("Archive"), 1);

                f.Store.DuplicateTab(f.Group("Archive"), f.Tab("Archive", "Drafts"));

                Assert.That(f.Group("Archive").Active.Name, Is.EqualTo("Reports"));
            }
        }

        [Test]
        public void DuplicateTab_AnImplicitTab_IsNotCopiedIntoItself()
        {
            using (var f = new Fixture())
            {
                var before = f.Tree();

                Assert.That(f.Store.DuplicateTab(f.Group("Zephyr"), f.Group("Zephyr").Tabs[0]), Is.Null);

                Assert.That(f.Tree(), Is.EqualTo(before));
            }
        }

        [Test]
        public void DuplicateTab_AFileThatCannotBeRead_LeavesNothingBehind()
        {
            using (var f = new Fixture())
            {
                var before = f.Tree();
                using (new FileStream(f.In(@"02_Archive\01_Drafts\002!_Apple.lnk"), FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.That(f.Store.DuplicateTab(f.Group("Archive"), f.Tab("Archive", "Drafts")), Is.Null);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Errors, Is.EqualTo(new[] { "duplicate a tab" }));
            }
        }

        // ---- a group -----------------------------------------------------------

        [Test]
        public void DuplicateGroup_WithOneTab_ShowsTheNewNameRightAfterTheOriginal()
        {
            using (var f = new Fixture())
            {
                var copy = f.Store.DuplicateGroup(f.Group("Projects"));

                Assert.That(copy, Is.Not.Null);
                Assert.That(f.Shown(), Is.EqualTo(new[] { "Projects", "Projects copy", "Drafts / Reports", "Zephyr" }));
                Assert.That(f.Folders(""), Is.EqualTo(new[] { "01_Projects", "02_Projects copy", "03_Archive", "04_Zephyr" }));
                Assert.That(f.Folders("02_Projects copy"), Is.EqualTo(new[] { "01_Projects copy" }));
                Assert.That(copy.Tabs[0].Items.Select(p => p.DisplayName), Is.EqualTo(new[] { "Apollo" }));
                Assert.That(f.Errors, Is.Empty);
            }
        }

        [Test]
        public void DuplicateGroup_WithSeveralTabs_KeepsTheTabNamesAndEveryFile()
        {
            using (var f = new Fixture())
            {
                var copy = f.Store.DuplicateGroup(f.Group("Archive"));

                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Projects", "Archive", "Archive copy", "Zephyr" }));
                Assert.That(copy.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Drafts", "Reports" }));
                foreach (var tab in new[] { "01_Drafts", "02_Reports" })
                    Assert.That(Names(Path.Combine(copy.FolderPath, tab)), Is.EqualTo(Names(f.In(@"02_Archive\" + tab))));
            }
        }

        [Test]
        public void DuplicateGroup_NumbersTheNextCopy_AlsoWhenBothClicksHeldTheSameGroup()
        {
            using (var f = new Fixture())
            {
                var group = f.Group("Projects");
                f.Store.PostEdit(s => s.DuplicateGroup(group));
                f.Store.PostEdit(s => s.DuplicateGroup(group));

                Assert.That(f.Shown(), Is.EqualTo(new[] { "Projects", "Projects copy 2", "Projects copy", "Drafts / Reports", "Zephyr" }));
            }
        }

        [Test]
        public void DuplicateGroup_NamesTheCopyFromTheTabThePaneShows()
        {
            // A group's folder keeps an old name when its last remaining tab has another one.
            using (var f = new Fixture())
            {
                Directory.Move(f.In(@"01_Projects\01_Projects"), f.In(@"01_Projects\01_Orion"));
                f.Store.ScanOnce();

                f.Store.DuplicateGroup(f.Group("Projects"));

                Assert.That(f.Shown().Take(2), Is.EqualTo(new[] { "Orion", "Orion copy" }));
            }
        }

        [Test]
        public void DuplicateGroup_WithNoTabFolder_CopiesTheEmptyGroup()
        {
            using (var f = new Fixture())
            {
                f.Store.DuplicateGroup(f.Group("Zephyr"));

                Assert.That(f.Shown(), Is.EqualTo(new[] { "Projects", "Drafts / Reports", "Zephyr", "Zephyr copy" }));
                Assert.That(f.Folders("04_Zephyr copy"), Is.Empty);
            }
        }

        [Test]
        public void DuplicateGroup_AFileThatCannotBeRead_LeavesNothingBehind()
        {
            using (var f = new Fixture())
            {
                var before = f.Tree();
                using (new FileStream(f.In(@"02_Archive\02_Reports\001_Cherry.lnk"), FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.That(f.Store.DuplicateGroup(f.Group("Archive")), Is.Null);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Errors, Is.EqualTo(new[] { "duplicate a group" }));
            }
        }

        // ---- what a reorder keeps (#423) -----------------------------------------

        [Test]
        public void ReorderingGroups_KeepsTheSelectedTab_AndReportsEveryMove()
        {
            using (var f = new Fixture())
            {
                var moves = new List<KeyValuePair<string, string>>();
                f.Store.GroupFoldersMoved = m => moves.AddRange(m);
                f.Store.SetActiveTab(f.Group("Archive"), 1);

                f.Store.DuplicateGroup(f.Group("Projects"));

                Assert.That(f.Group("Archive").Active.Name, Is.EqualTo("Reports"), "after a duplicate above it");
                Assert.That(moves, Does.Contain(new KeyValuePair<string, string>(f.In("02_Archive"), f.In("03_Archive"))));
                Assert.That(moves, Does.Contain(new KeyValuePair<string, string>(f.In("03_Zephyr"), f.In("04_Zephyr"))));

                f.Store.MoveGroup(f.Group("Archive"), -1);
                Assert.That(f.Group("Archive").Active.Name, Is.EqualTo("Reports"), "after a move");

                f.Store.CreateGroupAfter(f.Group("Projects"), "Hermes");
                Assert.That(f.Group("Archive").Active.Name, Is.EqualTo("Reports"), "after a new group above it");
            }
        }

        [Test]
        public void ReorderGroupFolders_ReturnsTheMoves_ForTheStoreToFollow()
        {
            using (var f = new Fixture())
            {
                f.Store.SetActiveTab(f.Group("Archive"), 1);

                f.Store.FollowMovedGroups(GroupStore.ReorderGroupFolders(f.Root,
                    new List<string> { f.In("02_Archive"), f.In("01_Projects"), f.In("03_Zephyr") }));
                f.Store.ScanOnce();

                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Archive", "Projects", "Zephyr" }));
                Assert.That(f.Group("Archive").Active.Name, Is.EqualTo("Reports"));
            }
        }

        [Test]
        public void Duplicate_AfterAProfileSwitch_CopiesNothing()
        {
            using (var f = new Fixture())
            {
                var group = f.Group("Archive");
                var other = Path.Combine(f.Temp.Path, "Other");
                Directory.CreateDirectory(other);
                var before = f.Tree();
                f.Settings.Current.GroupsPath = other;

                Assert.That(f.Store.DuplicateTab(group, group.Tabs[0]), Is.Null);
                Assert.That(f.Store.DuplicateGroup(group), Is.Null);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(Directory.GetFileSystemEntries(other), Is.Empty);
            }
        }
    }
}
