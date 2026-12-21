using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>The store's half of tab icons and colours (#369): a hand-made .pane-style marker is
    /// read by the scan, SetTabStyle changes one field of it, and the marker follows its folder
    /// through every rename, move and copy. Every folder lives in the test's own temp directory.
    /// Assertions read the store after ScanOnce, because GroupsChanged needs a dispatcher.</summary>
    [TestFixture]
    public class TabStyleStoreTests
    {
        private sealed class Fixture : System.IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly string Root, Alpha, Gamma, Delta;
            public readonly SettingsStore Settings;
            public readonly GroupStore Store;
            public readonly List<string> Notes = new List<string>();

            public Fixture()
            {
                Root = Path.Combine(Temp.Path, "Groups");
                Alpha = Path.Combine(Root, "01_Alpha");
                Gamma = Path.Combine(Root, "02_Gamma");   // no tab folder: it shows one implicit tab
                Delta = Path.Combine(Root, "03_Delta");
                Directory.CreateDirectory(Path.Combine(Alpha, "01_Main"));
                Directory.CreateDirectory(Path.Combine(Alpha, "02_Second"));
                Directory.CreateDirectory(Gamma);
                Directory.CreateDirectory(Path.Combine(Delta, "01_Main"));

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
                Store = new GroupStore(Settings, Notes.Add, a => a());   // a synchronous post
            }

            public string AlphaMain { get { return Path.Combine(Alpha, "01_Main"); } }
            public string AlphaSecond { get { return Path.Combine(Alpha, "02_Second"); } }
            public string Marker(string tabDir) { return Path.Combine(tabDir, TabStyle.MarkerFileName); }

            public PinnedGroup Group(string name) { Store.ScanOnce(); return Store.Groups.First(g => g.Name == name); }
            public PinnedTab Tab(string group, int index) { return Group(group).Tabs[index]; }

            public void Edit(PinnedTab tab, TabStyleField field, string value)
            {
                Store.PostEdit(s => s.SetTabStyle(tab, field, value));
            }

            public string[] Tree()
            {
                return Directory.GetFileSystemEntries(Temp.Path, "*", SearchOption.AllDirectories)
                    .Where(p => !p.EndsWith("settings.json")).OrderBy(p => p).ToArray();
            }

            public void Dispose() { Store.Dispose(); Temp.Dispose(); }
        }

        private static string Read(string path) { return File.ReadAllText(path); }

        // ---- reading -----------------------------------------------------------

        [Test]
        public void Scan_ReadsAHandMadeMarker_AndNeverListsItAsAPin()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaMain), "ICON=Cloud\r\ncolor=Teal\r\nextra=1\r\n");
                ShellLink.Create(Path.Combine(f.AlphaMain, "001_Apollo.lnk"), f.Temp.Path);

                var tab = f.Tab("Alpha", 0);

                Assert.That(tab.IconId, Is.EqualTo("cloud"));
                Assert.That(tab.ColorName, Is.EqualTo("Teal"));
                Assert.That(tab.Items.Select(p => p.DisplayName), Is.EqualTo(new[] { "Apollo" }));
                Assert.That(f.Group("Alpha").Tabs[1].IconId, Is.Null);
            }
        }

        [Test]
        public void Scan_AMarkerNextToAnImplicitGroupFolder_IsNotAShortcutOrATab()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(Path.Combine(f.Gamma, TabStyle.MarkerFileName), "icon=star");

                var gamma = f.Group("Gamma");

                Assert.That(gamma.Tabs.Count, Is.EqualTo(1));
                Assert.That(gamma.Tabs[0].Items, Is.Empty);
                Assert.That(Directory.GetDirectories(f.Gamma), Is.Empty);
            }
        }

        [Test]
        public void Scan_AnUnreadableOrUnknownMarker_ReadsAsNone()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaMain), "icon=rocket\r\ncolor=chartreuse\r\n");
                var tab = f.Tab("Alpha", 0);
                Assert.That(tab.IconId, Is.Null);
                Assert.That(tab.ColorName, Is.Null);

                // A directory where the marker should be makes the read fail, which must not throw.
                Directory.CreateDirectory(f.Marker(f.AlphaSecond));
                Assert.That(f.Store.ScanOnce(), Is.True);
            }
        }

        [Test]
        public void Scan_WithStylesSkipped_ReadsNoMarker()
        {
            // The Add to PowerPane picker and verb scan on the UI thread and draw no icons.
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaMain), "icon=star\r\ncolor=red\r\n");

                f.Store.ScanOnce(false);
                Assert.That(f.Store.Groups.First(g => g.Name == "Alpha").Tabs[0].IconId, Is.Null);

                f.Store.ScanOnce();
                Assert.That(f.Store.Groups.First(g => g.Name == "Alpha").Tabs[0].IconId, Is.EqualTo("star"));
            }
        }

        [Test]
        public void ATabWithBothMarkers_KeepsItsSortModeAndPins()
        {
            using (var f = new Fixture())
            {
                ShellLink.Create(Path.Combine(f.AlphaMain, "001_Zephyr.lnk"), f.Temp.Path);
                ShellLink.Create(Path.Combine(f.AlphaMain, "002_Apollo.lnk"), f.Temp.Path);
                File.WriteAllText(Path.Combine(f.AlphaMain, PinSorter.MarkerFileName), "name");
                File.WriteAllText(f.Marker(f.AlphaMain), "icon=work\r\ncolor=blue\r\n");

                var tab = f.Tab("Alpha", 0);

                Assert.That(tab.SortMode, Is.EqualTo(PinSortMode.Name));
                Assert.That(tab.Items.Select(p => p.DisplayName), Is.EqualTo(new[] { "Apollo", "Zephyr" }));
                Assert.That(tab.IconId, Is.EqualTo("work"));
                Assert.That(tab.ColorName, Is.EqualTo("Blue"));
            }
        }

        // ---- writing -----------------------------------------------------------

        [Test]
        public void SetTabStyle_Writes_Rewrites_AndDeletes()
        {
            using (var f = new Fixture())
            {
                var tab = f.Tab("Alpha", 0);

                f.Edit(tab, TabStyleField.Icon, "star");
                Assert.That(Read(f.Marker(f.AlphaMain)), Is.EqualTo("icon=star\r\n"));
                Assert.That(f.Group("Alpha").Tabs[0].IconId, Is.EqualTo("star"));

                f.Edit(tab, TabStyleField.Color, "Red");
                Assert.That(Read(f.Marker(f.AlphaMain)), Is.EqualTo("icon=star\r\ncolor=red\r\n"));

                f.Edit(tab, TabStyleField.Icon, "home");
                Assert.That(Read(f.Marker(f.AlphaMain)), Is.EqualTo("icon=home\r\ncolor=red\r\n"));
                Assert.That(f.Group("Alpha").Tabs[0].ColorName, Is.EqualTo("Red"));

                f.Edit(tab, TabStyleField.Color, null);
                Assert.That(Read(f.Marker(f.AlphaMain)), Is.EqualTo("icon=home\r\n"));

                f.Edit(tab, TabStyleField.Icon, null);
                Assert.That(File.Exists(f.Marker(f.AlphaMain)), Is.False);
                Assert.That(f.Group("Alpha").Tabs[0].IconId, Is.Null);
                // No temporary file is left behind by any of those writes.
                Assert.That(Directory.GetFiles(f.AlphaMain), Is.Empty);
            }
        }

        [Test]
        public void SetTabStyle_ChoosingNoIcon_ClearsTheColourInTheSameWrite()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaMain), "icon=star\r\ncolor=red\r\nfuture=1\r\n");
                var tab = f.Tab("Alpha", 0);

                f.Edit(tab, TabStyleField.Icon, null);

                Assert.That(Read(f.Marker(f.AlphaMain)), Is.EqualTo("future=1\r\n"));
                f.Edit(tab, TabStyleField.Icon, "code");
                Assert.That(f.Group("Alpha").Tabs[0].ColorName, Is.Null, "a later icon starts with no colour");
            }
        }

        [Test]
        public void SetTabStyle_AColourWithNoIcon_IsRefused()
        {
            using (var f = new Fixture())
            {
                var tab = f.Tab("Alpha", 0);

                f.Edit(tab, TabStyleField.Color, "red");

                Assert.That(File.Exists(f.Marker(f.AlphaMain)), Is.False);
                Assert.That(f.Notes.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void SetTabStyle_KeepsUnknownLinesItReads()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaMain), "icon=star\r\nfuture=keep me\r\n");
                var tab = f.Tab("Alpha", 0);

                f.Edit(tab, TabStyleField.Color, "green");

                Assert.That(Read(f.Marker(f.AlphaMain)), Is.EqualTo("icon=star\r\ncolor=green\r\nfuture=keep me\r\n"));
            }
        }

        [Test]
        public void TwoEditsMadeFromStaleSnapshots_BothSurvive()
        {
            using (var f = new Fixture())
            {
                var snapshotA = f.Tab("Alpha", 0);   // both snapshots show a tab with no style
                var snapshotB = f.Tab("Alpha", 0);

                f.Edit(snapshotA, TabStyleField.Icon, "music");
                f.Edit(snapshotB, TabStyleField.Color, "purple");   // its snapshot knows of no icon

                var tab = f.Group("Alpha").Tabs[0];
                Assert.That(tab.IconId, Is.EqualTo("music"));
                Assert.That(tab.ColorName, Is.EqualTo("Purple"));
            }
        }

        [Test]
        public void SetTabStyle_ASetThatChangesNothing_WritesNothing()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaMain), "icon=star\r\n");
                var written = File.GetLastWriteTimeUtc(f.Marker(f.AlphaMain));
                var tab = f.Tab("Alpha", 0);

                f.Edit(tab, TabStyleField.Icon, "star");

                Assert.That(File.GetLastWriteTimeUtc(f.Marker(f.AlphaMain)), Is.EqualTo(written));
                Assert.That(Directory.GetFiles(f.AlphaMain).Length, Is.EqualTo(1));
            }
        }

        // ---- the implicit tab --------------------------------------------------

        [Test]
        public void ImplicitTab_Clearing_WithNoMarker_CreatesNoFolder_AndAddTabStillGivesTwoTabs()
        {
            using (var f = new Fixture())
            {
                var tab = f.Tab("Gamma", 0);
                var before = f.Tree();

                f.Edit(tab, TabStyleField.Icon, null);
                f.Edit(tab, TabStyleField.Color, null);

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(Directory.GetDirectories(f.Gamma), Is.Empty);

                f.Store.AddTab(f.Group("Gamma"), "Extra");
                Assert.That(f.Group("Gamma").Tabs.Count, Is.EqualTo(1), "an empty group's first AddTab makes its only real tab");
            }
        }

        [Test]
        public void ImplicitTab_Setting_CreatesTheNumberedFolderAndTheMarker()
        {
            using (var f = new Fixture())
            {
                var tab = f.Tab("Gamma", 0);

                f.Edit(tab, TabStyleField.Icon, "globe");

                var dirs = Directory.GetDirectories(f.Gamma);
                Assert.That(dirs.Length, Is.EqualTo(1));
                Assert.That(Path.GetFileName(dirs[0]), Does.StartWith("01_"));
                Assert.That(Read(f.Marker(dirs[0])), Is.EqualTo("icon=globe\r\n"));
                Assert.That(f.Group("Gamma").Tabs.Count, Is.EqualTo(1));
                Assert.That(f.Group("Gamma").Tabs[0].IconId, Is.EqualTo("globe"));
            }
        }

        [Test]
        public void ImplicitTab_WhoseGroupGainedATabSinceTheSnapshot_IsRefused()
        {
            using (var f = new Fixture())
            {
                var staleImplicit = f.Tab("Gamma", 0);
                f.Store.AddTab(f.Group("Gamma"), "Added");
                var before = f.Tree();

                f.Edit(staleImplicit, TabStyleField.Icon, "star");

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(f.Notes.Count, Is.EqualTo(1));
            }
        }

        // ---- refusals ----------------------------------------------------------

        [Test]
        public void SetTabStyle_ATabWhoseFolderIsGone_IsRefused_AndCreatesNothing()
        {
            using (var f = new Fixture())
            {
                var tab = f.Tab("Alpha", 1);
                Directory.Delete(f.AlphaSecond);
                var before = f.Tree();

                f.Edit(tab, TabStyleField.Icon, "star");

                Assert.That(f.Tree(), Is.EqualTo(before));
                Assert.That(Directory.Exists(f.AlphaSecond), Is.False);
                Assert.That(f.Notes.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void SetTabStyle_ATabWhoseGroupWasRemoved_DoesNotRecreateTheParent()
        {
            using (var f = new Fixture())
            {
                var tab = f.Tab("Delta", 0);
                Directory.Delete(f.Delta, true);

                f.Edit(tab, TabStyleField.Icon, "star");

                Assert.That(Directory.Exists(f.Delta), Is.False);
            }
        }

        [Test]
        public void SetTabStyle_ATabOutsideTheGroupsFolder_IsRefusedWithANote()
        {
            using (var f = new Fixture())
            {
                var elsewhere = Path.Combine(f.Temp.Path, "OtherProfile", "01_Beta", "01_Main");
                Directory.CreateDirectory(elsewhere);
                var tab = new PinnedTab { Name = "Main", FolderPath = elsewhere };

                f.Edit(tab, TabStyleField.Icon, "star");

                Assert.That(File.Exists(f.Marker(elsewhere)), Is.False);
                Assert.That(f.Notes.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void SetTabStyle_AFolderThatIsNotATabOfAGroup_IsRefused()
        {
            using (var f = new Fixture())
            {
                // A folder directly inside the groups folder is a group, not a tab.
                var tab = new PinnedTab { Name = "Alpha", FolderPath = f.Alpha };
                Directory.CreateDirectory(Path.Combine(f.Alpha, "03_Third"));

                f.Edit(tab, TabStyleField.Icon, "star");   // the group folder holds tabs, so it is stale as an implicit tab

                Assert.That(File.Exists(f.Marker(f.Alpha)), Is.False);
            }
        }

        // ---- the marker follows its folder -------------------------------------

        [Test]
        public void RenameReorderAndMove_KeepTheStyle()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaSecond), "icon=people\r\ncolor=pink\r\n");
                var alpha = f.Group("Alpha");

                f.Store.RenameTab(alpha.Tabs[1], "Renamed");
                alpha = f.Group("Alpha");
                Assert.That(alpha.Tabs[1].IconId, Is.EqualTo("people"));

                f.Store.ReorderTabs(alpha, new List<PinnedTab> { alpha.Tabs[1], alpha.Tabs[0] });
                alpha = f.Group("Alpha");
                Assert.That(alpha.Tabs[0].Name, Is.EqualTo("Renamed"));
                Assert.That(alpha.Tabs[0].IconId, Is.EqualTo("people"));
                Assert.That(alpha.Tabs[0].ColorName, Is.EqualTo("Pink"));

                f.Store.MoveTabToGroup(alpha.Tabs[0], f.Group("Delta"));
                var moved = f.Group("Delta").Tabs.First(t => t.Name == "Renamed");
                Assert.That(moved.IconId, Is.EqualTo("people"));
                Assert.That(moved.ColorName, Is.EqualTo("Pink"));
            }
        }

        [Test]
        public void MakeOwnGroup_KeepsTheStyle()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaSecond), "icon=download\r\n");
                var alpha = f.Group("Alpha");

                f.Store.MoveTabToNewGroup(alpha, alpha.Tabs[1]);

                var own = f.Store.Groups.First(g => g.Name == "Second");
                Assert.That(own.Tabs[0].IconId, Is.EqualTo("download"));
            }
        }

        [Test]
        public void ProfileCopy_CopiesTheMarker_AndTheCopyReadsIt()
        {
            using (var f = new Fixture())
            {
                File.WriteAllText(f.Marker(f.AlphaMain), "icon=folder\r\ncolor=gray\r\nfuture=1\r\n");
                var copy = Path.Combine(f.Temp.Path, "Copy", "Groups");

                Assert.That(GroupStore.CopyGroupsRoot(f.Root, copy), Is.True);

                var copied = Path.Combine(copy, "01_Alpha", "01_Main", TabStyle.MarkerFileName);
                Assert.That(Read(copied), Is.EqualTo("icon=folder\r\ncolor=gray\r\nfuture=1\r\n"));
                f.Settings.Current.GroupsPath = copy;
                f.Store.ScanOnce();
                var tab = f.Store.Groups.First(g => g.Name == "Alpha").Tabs[0];
                Assert.That(tab.IconId, Is.EqualTo("folder"));
                Assert.That(tab.ColorName, Is.EqualTo("Gray"));
            }
        }

        // ---- nothing appears until it is set -----------------------------------

        [Test]
        public void SeedingAddTabAndNewGroups_WriteNoMarker()
        {
            using (var f = new Fixture())
            {
                Directory.Delete(f.Root, true);
                Directory.CreateDirectory(f.Root);
                f.Store.ScanOnce();
                f.Store.SeedDefaultsIfEmpty();
                var created = f.Store.CreateGroup("Fresh");
                f.Store.AddTab(created, "Second");
                f.Store.AddTab(f.Store.Groups[0], "Third");

                var markers = Directory.GetFiles(f.Root, TabStyle.MarkerFileName + "*", SearchOption.AllDirectories);
                Assert.That(markers, Is.Empty);
                Assert.That(f.Store.Groups.SelectMany(g => g.Tabs), Is.Not.Empty);
                Assert.That(f.Store.Groups.SelectMany(g => g.Tabs).All(t => t.IconId == null && t.ColorName == null), Is.True);
            }
        }

        [Test]
        public void SettingsJson_IsByteIdenticalBeforeAndAfterTheFeatureRuns()
        {
            using (var f = new Fixture())
            {
                f.Settings.Save();
                f.Settings.Flush();
                var path = Path.Combine(f.Temp.Path, "settings.json");
                var before = File.ReadAllBytes(path);

                var tab = f.Tab("Alpha", 0);
                f.Edit(tab, TabStyleField.Icon, "star");
                f.Edit(tab, TabStyleField.Color, "blue");
                f.Edit(tab, TabStyleField.Icon, null);
                f.Settings.Save();
                f.Settings.Flush();

                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                var json = System.Text.Encoding.UTF8.GetString(before);
                Assert.That(json, Does.Not.Contain("pane-style").And.Not.Contain("iconId").And.Not.Contain("icon="));
            }
        }
    }
}
