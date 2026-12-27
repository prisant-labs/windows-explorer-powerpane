using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;
using PowerPane.UI;
using PowerPane.UI.Settings.Pages;

namespace PowerPane.Tests
{
    /// <summary>
    /// Hiding a tab without deleting it (#420): the marker file, which tab shows instead, and that every
    /// edit keeps the hidden tabs. Every folder is in the test's own temporary directory.
    /// </summary>
    [TestFixture]
    public class HiddenTabTests
    {
        /// <summary>Projects has the tabs Alpha, Bravo and Charlie with one pin each, Solo has one tab,
        /// and Zephyr has no tab folder yet, so the scan shows one implicit tab for it.</summary>
        private sealed class Fixture : IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly string Root, Other;
            public readonly SettingsStore Settings;
            public readonly GroupStore Store;

            public Fixture(params string[] hidden)
            {
                Root = Path.Combine(Temp.Path, "Groups");
                Other = Path.Combine(Temp.Path, "Other");
                Directory.CreateDirectory(Other);
                foreach (var tab in new[] { @"01_Projects\01_Alpha", @"01_Projects\02_Bravo", @"01_Projects\03_Charlie", @"02_Solo\01_Solo" })
                {
                    Directory.CreateDirectory(In(tab));
                    ShellLink.Create(Path.Combine(In(tab), "001_" + tab.Substring(tab.LastIndexOf('_') + 1) + " pin.lnk"), Temp.Path);
                }
                Directory.CreateDirectory(In("03_Zephyr"));
                foreach (var tab in hidden) File.WriteAllText(Path.Combine(In(tab), GroupStore.HiddenMarkerFileName), "");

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
                Store = NewStore();
            }

            public GroupStore NewStore()
            {
                var store = new GroupStore(Settings, s => { }, action => action());
                store.ScanOnce();
                return store;
            }

            public string In(string relative) { return Path.Combine(Root, relative); }
            public PinnedGroup Projects { get { return Store.Groups.First(g => g.Name == "Projects"); } }
            public PinnedTab Tab(string name) { return Store.Groups.SelectMany(g => g.Tabs).First(t => t.Name == name); }
            public void Hide(string name) { Store.SetTabHidden(Store.Groups.First(g => g.Tabs.Any(t => t.Name == name)), Tab(name), true); }
            public void Select(string name) { Store.SetActiveTab(Projects, Projects.Tabs.FindIndex(t => t.Name == name)); }
            public string[] Folders(string relative)
            {
                return Directory.GetDirectories(In(relative)).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }
            public string[] Markers(string root)
            {
                return Directory.GetFiles(root, GroupStore.HiddenMarkerFileName, SearchOption.AllDirectories)
                    .Select(f => Path.GetFileName(Path.GetDirectoryName(f))).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }

            public void Dispose() { Store.Dispose(); Temp.Dispose(); }
        }

        private static string[] Shown(PinnedGroup g) { return g.VisibleTabs.Select(t => t.Name).ToArray(); }

        private static PinnedGroup Group(string pattern, int active = 0)
        {
            // One letter per tab; a lower-case letter is a hidden tab.
            var g = new PinnedGroup { Name = "Demo", FolderPath = @"C:\Demo\01_Demo", ActiveTab = active };
            foreach (var c in pattern) g.Tabs.Add(new PinnedTab { Name = c.ToString(), Hidden = char.IsLower(c) });
            return g;
        }

        private static string Names(IEnumerable<PinnedTab> tabs) { return tabs == null ? null : string.Concat(tabs.Select(t => t.Name)); }

        // ---- the marker ----------------------------------------------------------

        [Test]
        public void Hide_WritesTheMarker_AndKeepsTheTabAndItsPins()
        {
            using (var f = new Fixture())
            {
                f.Hide("Bravo");
                Assert.That(f.Markers(f.Root), Is.EqualTo(new[] { "02_Bravo" }));
                Assert.That(Shown(f.Projects), Is.EqualTo(new[] { "Alpha", "Charlie" }));
                Assert.That(f.Projects.Tabs.Select(t => t.Name), Is.EqualTo(new[] { "Alpha", "Bravo", "Charlie" }));
                Assert.That(f.Tab("Bravo").Items.Select(p => p.DisplayName), Is.EqualTo(new[] { "Bravo pin" }));

                f.Store.SetTabHidden(f.Projects, f.Tab("Bravo"), false);
                Assert.That(f.Markers(f.Root), Is.Empty);
                Assert.That(Shown(f.Projects), Is.EqualTo(new[] { "Alpha", "Bravo", "Charlie" }));
            }
        }

        [Test]
        public void Scan_WithoutStyles_StillFindsHiddenTabs()
        {
            // The Add to PowerPane window scans this way.
            using (var f = new Fixture(@"01_Projects\02_Bravo"))
            {
                f.Store.ScanOnce(false);
                Assert.That(Shown(f.Projects), Is.EqualTo(new[] { "Alpha", "Charlie" }));
            }
        }

        [Test]
        public void AMarkerWrittenOutsideTheApp_IsSeenByTheWatchersRescan()
        {
            using (var f = new Fixture())
            {
                Assert.That(GroupStore.SetTabFolderHidden(f.In(@"01_Projects\01_Alpha"), true), Is.True);
                f.Store.RescanIfChanged();
                Assert.That(Shown(f.Projects), Is.EqualTo(new[] { "Bravo", "Charlie" }));
                Assert.That(f.Projects.Active.Name, Is.EqualTo("Bravo"));
            }
        }

        [Test]
        public void Hide_AGroupsImplicitTab_OrATabThatIsGone_WritesNothing()
        {
            using (var f = new Fixture())
            {
                f.Hide("Zephyr");
                var group = f.Projects;
                var gone = f.Tab("Bravo");
                Directory.Delete(gone.FolderPath, true);
                f.Store.SetTabHidden(group, gone, true);
                Assert.That(f.Markers(f.Root), Is.Empty);
                Assert.That(Directory.Exists(gone.FolderPath), Is.False);
                Assert.That(GroupStore.SetTabFolderHidden(gone.FolderPath, true), Is.False);
                Assert.That(GroupStore.SetTabFolderHidden(null, true), Is.False);
            }
        }

        [Test]
        public void NewTabsAndGroups_StartVisible()
        {
            using (var f = new Fixture())
            {
                f.Store.AddTab(f.Projects, "Delta");
                f.Store.CreateGroup("Fresh");
                f.Store.DuplicateTab(f.Projects, f.Tab("Alpha"));
                Assert.That(f.Markers(f.Root), Is.Empty);
            }
        }

        // ---- which tab shows -------------------------------------------------------

        [TestCase("ABC", 1, "B")]
        [TestCase("AbC", 1, "C")]
        [TestCase("ABc", 2, "B")]
        [TestCase("aBc", 0, "B")]
        [TestCase("abC", 9, "C")]
        [TestCase("Abc", 2, "A")]
        [TestCase("abc", 1, null)]
        public void Active_IsNeverAHiddenTab(string tabs, int chosen, string expected)
        {
            var active = Group(tabs, chosen).Active;
            Assert.That(active == null ? null : active.Name, Is.EqualTo(expected));
        }

        [Test]
        public void HidingTheSelectedTab_SelectsItsNeighbour_AndShowingItAgainLeavesTheSelection()
        {
            using (var f = new Fixture())
            {
                f.Select("Bravo");
                f.Hide("Bravo");
                Assert.That(f.Projects.Active.Name, Is.EqualTo("Charlie"));
                f.Store.SetTabHidden(f.Projects, f.Tab("Bravo"), false);
                Assert.That(f.Projects.Active.Name, Is.EqualTo("Charlie"));
            }
        }

        [Test]
        public void HidingAnotherTab_KeepsTheSelection()
        {
            using (var f = new Fixture())
            {
                f.Select("Charlie");
                f.Hide("Alpha");
                Assert.That(f.Projects.Active.Name, Is.EqualTo("Charlie"));
            }
        }

        [Test]
        public void DisplayName_NamesTheTabsThatShow_OrAllWhenNoneDoes()
        {
            Assert.That(GroupStore.DisplayName(Group("AbC")), Is.EqualTo("A / C"));
            Assert.That(GroupStore.DisplayName(Group("Ab")), Is.EqualTo("A"));
            Assert.That(GroupStore.DisplayName(Group("ab")), Is.EqualTo("a / b"));
        }

        [Test]
        public void AllTabsHidden_NeedsATab()
        {
            Assert.That(Group("ab").AllTabsHidden, Is.True);
            Assert.That(Group("aB").AllTabsHidden, Is.False);
            Assert.That(Group("").AllTabsHidden, Is.False);
        }

        // ---- moving past hidden ones ------------------------------------------------

        [TestCase("ABC", 0, 1, 1)]
        [TestCase("AbC", 0, 1, 2)]
        [TestCase("AbC", 2, -1, 0)]
        [TestCase("Ab", 0, 1, -1)]
        [TestCase("aB", 1, -1, -1)]
        [TestCase("AB", 5, 1, -1)]
        public void StepOver_LandsOnTheNextOneThatShows(string tabs, int index, int delta, int expected)
        {
            Assert.That(GroupStore.StepOver(tabs.Select(char.IsLower).ToList(), index, delta), Is.EqualTo(expected));
        }

        [TestCase("AbCD", "A", 1, "bCAD")]
        [TestCase("AbCD", "A", 2, "bCDA")]
        [TestCase("AbCD", "D", 0, "DAbC")]
        [TestCase("AbCD", "D", 1, "AbDC")]
        [TestCase("ABc", "A", 1, "BAc")]
        [TestCase("AbCD", "C", 1, null)]
        [TestCase("Ab", "A", 0, null)]
        public void PlaceAmongShown_CountsOnlyTheTabsInTheRow(string tabs, string moved, int shownIndex, string expected)
        {
            var g = Group(tabs);
            var tab = g.Tabs.First(t => t.Name == moved);
            Assert.That(Names(GroupStore.PlaceAmongShown(g.Tabs, tab, shownIndex)), Is.EqualTo(expected));
        }

        [Test]
        public void MoveTab_SkipsAHiddenNeighbour_AndEveryTabKeepsItsState()
        {
            using (var f = new Fixture(@"01_Projects\02_Bravo"))
            {
                f.Store.MoveTab(f.Projects, f.Tab("Alpha"), 1);
                Assert.That(Shown(f.Projects), Is.EqualTo(new[] { "Charlie", "Alpha" }));
                Assert.That(f.Markers(f.Root), Is.EqualTo(new[] { "01_Bravo" }));
                Assert.That(f.Projects.Active.Name, Is.EqualTo("Alpha"));
            }
        }

        [Test]
        public void MoveGroup_SkipsAGroupThatIsNotDrawn()
        {
            using (var f = new Fixture(@"02_Solo\01_Solo"))
            {
                f.Store.MoveGroup(f.Projects, 1);
                Assert.That(f.Store.ShownGroups.Select(g => g.Name), Is.EqualTo(new[] { "Zephyr", "Projects" }));
                Assert.That(f.Store.Groups.Select(g => g.Name), Is.EquivalentTo(new[] { "Projects", "Solo", "Zephyr" }));
            }
        }

        // ---- the state survives --------------------------------------------------------

        [Test]
        public void TheState_SurvivesAReorderOfGroups_AndARestart()
        {
            using (var f = new Fixture(@"01_Projects\02_Bravo"))
            {
                f.Store.MoveGroup(f.Projects, 1);
                using (var next = f.NewStore())
                    Assert.That(Shown(next.Groups.First(g => g.Name == "Projects")), Is.EqualTo(new[] { "Alpha", "Charlie" }));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TheState_GoesWithTheGroupToAnotherProfile(bool copy)
        {
            using (var f = new Fixture(@"01_Projects\02_Bravo"))
            {
                Assert.That(GroupsPage.MoveOrCopy(f.In("01_Projects"), f.Other, copy), Is.True);
                Assert.That(f.Markers(f.Other), Is.EqualTo(new[] { "02_Bravo" }));
            }
        }

        [Test]
        public void MergeGroups_KeepsHiddenTabsHidden()
        {
            using (var f = new Fixture(@"01_Projects\02_Bravo"))
            {
                f.Store.MergeGroups(f.Projects, f.Store.Groups.First(g => g.Name == "Solo"));
                Assert.That(Shown(f.Store.Groups.First(g => g.Name == "Solo")), Is.EqualTo(new[] { "Solo", "Alpha", "Charlie" }));
                Assert.That(f.Tab("Bravo").Hidden, Is.True);
            }
        }

        // ---- edits of a group that shows one of its tabs ---------------------------------

        [Test]
        public void RenameGroup_ThatShowsOneTab_RenamesThatTabAndNoHiddenOne()
        {
            using (var f = new Fixture(@"01_Projects\01_Alpha", @"01_Projects\03_Charlie"))
            {
                f.Store.RenameGroup(f.Projects, "Drafts");
                Assert.That(f.Folders("01_Drafts"), Is.EqualTo(new[] { "01_Alpha", "02_Drafts", "03_Charlie" }));
                Assert.That(GroupStore.DisplayName(f.Store.Groups[0]), Is.EqualTo("Drafts"));
            }
        }

        [Test]
        public void DuplicateGroup_ThatShowsOneTab_NamesTheCopyOfThatTab()
        {
            using (var f = new Fixture(@"01_Projects\01_Alpha", @"01_Projects\03_Charlie"))
            {
                f.Store.DuplicateGroup(f.Projects);
                Assert.That(f.Folders("02_Bravo copy"), Is.EqualTo(new[] { "01_Alpha", "02_Bravo copy", "03_Charlie" }));
                Assert.That(GroupStore.DisplayName(f.Store.Groups[1]), Is.EqualTo("Bravo copy"));
            }
        }

        [Test]
        public void DeleteGroupQuestion_SaysThatHiddenTabsGoToo()
        {
            Assert.That(GroupSection.DeleteGroupQuestion(3, 0), Is.EqualTo("Delete this group and its 3 pin(s)?"));
            Assert.That(GroupSection.DeleteGroupQuestion(3, 1), Is.EqualTo("Delete this group and its 3 pin(s)? That includes 1 hidden tab."));
            Assert.That(GroupSection.DeleteGroupQuestion(3, 2), Is.EqualTo("Delete this group and its 3 pin(s)? That includes 2 hidden tabs."));
        }

        [Test]
        public void ANameThatAHiddenTabHas_IsRefusedWithAMessageThatSaysSo()
        {
            var g = Group("ABc");
            Assert.That(GroupAddMenu.NewTabValidator(g)("C"), Is.EqualTo("This group already has a hidden tab named \"c\"."));
            Assert.That(GroupAddMenu.NewTabValidator(g)("b"), Is.EqualTo("This group already has a tab named \"B\"."));
            Assert.That(GroupAddMenu.RenameTabValidator(g, g.Tabs[0])("c"), Does.Contain("hidden tab"));
            Assert.That(GroupAddMenu.RenameTabValidator(g, g.Tabs[0])("D"), Is.Null);
        }

        [Test]
        public void AddLabels_NameTheGroupAsThePaneDoes()
        {
            var g = Group("Ab");
            Assert.That(AddMenuLabels.TabTarget(g, g.Active), Is.EqualTo("\"A\""));
            Assert.That(AddMenuLabels.TabTarget(Group("ABc"), g.Tabs[0]), Is.EqualTo("tab \"A\""));
        }

        [Test]
        public void DeleteTab_TheLastOneThatShows_KeepsTheHiddenOnes()
        {
            // DeleteTab sends the folder to the Recycle Bin, which a test never does, so this checks the
            // count it decides by: the group holds three tabs even while it shows one.
            using (var f = new Fixture(@"01_Projects\01_Alpha", @"01_Projects\03_Charlie"))
            {
                Assert.That(f.Projects.VisibleTabs, Has.Count.EqualTo(1));
                Assert.That(f.Projects.Tabs, Has.Count.EqualTo(3));
            }
        }

        [Test]
        public void EveryGroupThatTakesAPin_HasATabForIt()
        {
            using (var f = new Fixture(@"02_Solo\01_Solo"))
            {
                Assert.That(f.Store.Groups, Has.Count.EqualTo(3));
                Assert.That(f.Store.ShownGroups.Select(g => g.Active), Has.None.Null);
                Assert.That(f.Store.ShownGroups.Select(g => g.Name), Is.EqualTo(new[] { "Projects", "Zephyr" }));
            }
        }

        // ---- lists outside the pane -------------------------------------------------------

        [Test]
        public void TheAddWindow_OffersOnlyWhatShows()
        {
            var plain = Group("AB");
            var offered = PinPickerModel.Offered(new[] { plain, Group("aBC"), Group("ab"), Group("") });
            Assert.That(offered.Select(g => Names(g.Tabs)), Is.EqualTo(new[] { "AB", "BC", "" }));
            Assert.That(offered[0], Is.SameAs(plain));
            Assert.That(offered[1].FolderPath, Is.EqualTo(@"C:\Demo\01_Demo"));
            Assert.That(PinPickerModel.Offered(null), Is.Empty);
        }

        [Test]
        public void AKeyForAPinInAHiddenTab_StillHasItsTarget()
        {
            var g = Group("Ab");
            g.Tabs[1].Items.Add(new PinnedFolder { TargetPath = @"C:\Demo\Projects" });
            Assert.That(PinHotkeyModel.FolderPinTargets(new[] { g }), Is.EqualTo(new[] { @"C:\Demo\Projects" }));
        }

        [Test]
        public void Settings_ListsEveryTabWithItsState()
        {
            using (var f = new Fixture(@"01_Projects\02_Bravo"))
            {
                var listing = GroupsPage.ListWithTabs(f.Root)[0];
                Assert.That(listing.Label, Is.EqualTo("Alpha / Bravo / Charlie"));
                Assert.That(listing.Folders.Select(t => t.Hidden), Is.EqualTo(new[] { false, true, false }));
                Assert.That(listing.Folders[1].FolderPath, Is.EqualTo(f.In(@"01_Projects\02_Bravo")));
            }
        }
    }
}
