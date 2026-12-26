using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;
using PowerPane.UI.Settings.Pages;

namespace PowerPane.Tests
{
    /// <summary>
    /// Duplicating a profile (#300): the name offered, the refused name, the whole-folder copy and
    /// the new profile's values. Every file stays in a temporary folder, and no test copies into the
    /// real profiles folder.
    /// </summary>
    [TestFixture]
    public class DuplicateProfileTests
    {
        // ---- the name offered and the name refused ------------------------------

        [Test]
        public void CopyName_OffersCopy_ThenNumbersIt_IgnoringCase()
        {
            Assert.That(SettingsStore.CopyName("Work", new[] { "Work", "Home" }), Is.EqualTo("Work copy"));
            Assert.That(SettingsStore.CopyName("Work", new[] { "Work", "work COPY" }), Is.EqualTo("Work copy 2"));
            Assert.That(SettingsStore.CopyName("Work", new[] { "Work", "Work copy", "Work copy 2" }), Is.EqualTo("Work copy 3"));
            Assert.That(SettingsStore.CopyName("  Work ", null), Is.EqualTo("Work copy"));
        }

        [Test]
        public void ProfileNameTaken_MatchesIgnoringCaseAndOuterSpaces()
        {
            var profiles = new List<Profile> { new Profile { Name = "Work" }, new Profile { Name = "Home" } };
            Assert.That(SettingsStore.ProfileNameTaken(" work ", profiles), Is.True);
            Assert.That(SettingsStore.ProfileNameTaken("Work copy", profiles), Is.False);
            Assert.That(SettingsStore.ProfileNameTaken("", profiles), Is.False);
        }

        // ---- the whole-folder copy ---------------------------------------------

        private static string Shortcut(string dir, string name, DateTime created)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, name);
            ShellLink.Create(path, dir);
            File.SetCreationTimeUtc(path, created);
            return path;
        }

        private static string[] Tree(string root)
        {
            return Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Select(p => p.Substring(root.Length)).OrderBy(p => p, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void CopyGroupsRoot_CopiesEveryGroupTabPinAndMarker_AndKeepsTheSource()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Work", "Groups");
                var t = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
                Shortcut(Path.Combine(src, "01_Projects", "01_Apollo"), "001_Reports.lnk", t);
                Shortcut(Path.Combine(src, "01_Projects", "02_Borealis"), "002!_Plans.lnk", t.AddDays(2));
                File.WriteAllText(Path.Combine(src, "01_Projects", "02_Borealis", PinSorter.MarkerFileName), "recent");
                Shortcut(Path.Combine(src, "02_Reference"), "001_Contoso.lnk", t);
                Directory.CreateDirectory(Path.Combine(src, "03_Archive"));
                var before = Tree(src);
                var dst = Path.Combine(temp.Path, "Work copy", "Groups");

                Assert.That(GroupStore.CopyGroupsRoot(src, dst), Is.True);

                Assert.That(Tree(dst), Is.EqualTo(before));
                Assert.That(Tree(src), Is.EqualTo(before));
                Assert.That(File.GetCreationTimeUtc(Path.Combine(dst, "01_Projects", "02_Borealis", "002!_Plans.lnk")), Is.EqualTo(t.AddDays(2)));
                Assert.That(File.ReadAllText(Path.Combine(dst, "01_Projects", "02_Borealis", PinSorter.MarkerFileName)), Is.EqualTo("recent"));
            }
        }

        [Test]
        public void CopyGroupsRoot_ADestinationThatExists_IsRefusedAndLeftAlone()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Work", "Groups");
                Shortcut(Path.Combine(src, "01_Projects"), "001_Apollo.lnk", DateTime.UtcNow);
                var dst = Path.Combine(temp.Path, "Old", "Groups");
                Shortcut(Path.Combine(dst, "01_Leftover"), "001_Mango.lnk", DateTime.UtcNow);
                var before = Tree(dst);

                Assert.That(GroupStore.CopyGroupsRoot(src, dst), Is.False);
                Assert.That(Tree(dst), Is.EqualTo(before));
            }
        }

        [Test]
        public void CopyGroupsRoot_ADestinationInsideTheSource_IsRefusedWithoutRecursing()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Groups");
                Shortcut(Path.Combine(src, "01_Projects"), "001_Apollo.lnk", DateTime.UtcNow);
                var before = Tree(src);

                Assert.That(GroupStore.CopyGroupsRoot(src, Path.Combine(src, "Inner")), Is.False);
                Assert.That(GroupStore.CopyGroupsRoot(src, src + @"\"), Is.False);
                Assert.That(Tree(src), Is.EqualTo(before));
            }
        }

        [Test]
        public void CopyGroupsRoot_ASiblingThatSharesAPrefix_IsAllowed()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Groups");
                Shortcut(Path.Combine(src, "01_Projects"), "001_Apollo.lnk", DateTime.UtcNow);

                Assert.That(GroupStore.CopyGroupsRoot(src, Path.Combine(temp.Path, "Groups2")), Is.True);
                Assert.That(File.Exists(Path.Combine(temp.Path, "Groups2", "01_Projects", "001_Apollo.lnk")), Is.True);
            }
        }

        [Test]
        public void CopyGroupsRoot_AMissingSource_MakesAnEmptyProfile()
        {
            using (var temp = new TempDir())
            {
                var dst = Path.Combine(temp.Path, "Copy", "Groups");
                Assert.That(GroupStore.CopyGroupsRoot(Path.Combine(temp.Path, "Never"), dst), Is.True);
                Assert.That(Directory.Exists(dst), Is.True);
                Assert.That(Directory.GetFileSystemEntries(dst), Is.Empty);
            }
        }

        [Test]
        public void CopyGroupsRoot_AFailurePartWay_RemovesThePartialCopy()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Work", "Groups");
                Shortcut(Path.Combine(src, "01_Projects"), "001_Apollo.lnk", DateTime.UtcNow);
                var locked = Shortcut(Path.Combine(src, "02_Reference"), "001_Contoso.lnk", DateTime.UtcNow);
                var dst = Path.Combine(temp.Path, "Copy", "Groups");

                // An open handle that shares nothing makes the copy of this one file fail.
                using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.That(GroupStore.CopyGroupsRoot(src, dst), Is.False);
                }

                Assert.That(Directory.Exists(dst), Is.False);
                Assert.That(Directory.GetFileSystemEntries(Path.Combine(temp.Path, "Copy")), Is.Empty, "no staging folder is left");
                Assert.That(File.Exists(locked), Is.True);
            }
        }

        // OneDrive sets the reparse attribute on every folder it syncs, and the copy took them all for
        // links: the new profile came out empty and the copy said that it had worked (#406).
        [Test]
        public void CopyGroupsRoot_CopiesTheFoldersThatOneDriveMarks()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Work", "Groups");
                var group = Path.Combine(src, "01_Projects");
                var tab = Path.Combine(group, "01_Apollo");
                Shortcut(tab, "001_Reports.lnk", DateTime.UtcNow);
                Shortcut(Path.Combine(src, "02_Reference"), "001_Contoso.lnk", DateTime.UtcNow);
                var before = Tree(src);
                var dst = Path.Combine(temp.Path, "Copy", "Groups");

                using (ReparseFolders.MarkAsCloud(src, group, tab, Path.Combine(src, "02_Reference")))
                    Assert.That(GroupStore.CopyGroupsRoot(src, dst), Is.True);

                Assert.That(Tree(dst), Is.EqualTo(before));
            }
        }

        [Test]
        public void CopyGroupFolder_CopiesATabThatOneDriveMarks()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "01_Projects");
                var tab = Path.Combine(group, "01_Apollo");
                Shortcut(tab, "001_Reports.lnk", DateTime.UtcNow);
                var destRoot = Path.Combine(temp.Path, "Home");

                using (ReparseFolders.MarkAsCloud(group, tab)) GroupStore.CopyGroupFolder(group, destRoot);

                Assert.That(Tree(destRoot), Is.EqualTo(new[] { @"\01_Projects", @"\01_Projects\01_Apollo", @"\01_Projects\01_Apollo\001_Reports.lnk" }));
            }
        }

        // Skipping it would report success for a copy that is not whole, and a move to another drive
        // would then remove the original.
        [Test]
        public void CopyDir_ThatCannotTellWhetherAFolderIsALink_Fails()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Work");
                Directory.CreateDirectory(Path.Combine(src, "01_Projects"));
                Assert.That(() => GroupStore.CopyDir(src, Path.Combine(temp.Path, "Copy"), d => null), Throws.InstanceOf<IOException>());
            }
        }

        [Test]
        public void CopyGroupFolder_AFailurePartWay_LeavesNothingAndSaysSo()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "01_Projects");
                Shortcut(Path.Combine(group, "01_Apollo"), "001_Reports.lnk", DateTime.UtcNow);
                var locked = Shortcut(Path.Combine(group, "02_Borealis"), "001_Plans.lnk", DateTime.UtcNow);
                var destRoot = Path.Combine(temp.Path, "Home");
                Directory.CreateDirectory(Path.Combine(destRoot, "01_House"));

                using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.That(GroupsPage.MoveOrCopy(group, destRoot, copy: true), Is.False);
                Assert.That(Tree(destRoot), Is.EqualTo(new[] { @"\01_House" }));

                Assert.That(GroupsPage.MoveOrCopy(group, destRoot, copy: true), Is.True, "and a second try works");
                Assert.That(Directory.GetDirectories(destRoot).Length, Is.EqualTo(2));
            }
        }

        [Test]
        public void CopyGroupFolder_IntoAFolderInsideTheGroup_IsRefused()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "01_Projects");
                var tab = Path.Combine(group, "01_Apollo");
                Shortcut(tab, "001_Reports.lnk", DateTime.UtcNow);
                var before = Tree(group);
                using (ReparseFolders.MarkAsCloud(tab))
                {
                    Assert.That(GroupStore.CopyGroupFolder(group, tab), Is.False);
                    Assert.That(GroupStore.CopyGroupFolder(group, group), Is.False);
                    Assert.That(GroupStore.TabToRoot(group, tab, "Apollo", Path.Combine(tab, "Inner"), copy: true, sameVolume: null, removeSource: null), Is.Null);
                }
                Assert.That(Tree(group), Is.EqualTo(before));
            }
        }

        [Test]
        public void MoveGroupFolder_ThatFails_SaysSoAndKeepsTheGroup()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "01_Projects");
                var held = Shortcut(group, "001_Reports.lnk", DateTime.UtcNow);
                using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.That(GroupsPage.MoveOrCopy(group, Path.Combine(temp.Path, "Home"), copy: false), Is.False);
                Assert.That(File.Exists(held), Is.True);
            }
        }

        // ---- a move to a profile on another drive (#418) -------------------------

        // A second drive is simulated, and a plain delete inside the temporary folder stands in for the
        // Recycle Bin, as in SendTabToProfileTests.
        private static readonly Func<string, string, bool> OtherDrive = (a, b) => false;

        [Test]
        public void MoveGroupFolder_ToAnotherDrive_CopiesTheWholeGroupThenRemovesTheOriginal()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "03_Projects");
                var added = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
                Shortcut(Path.Combine(group, "01_Apollo"), "001_Reports.lnk", added);
                File.WriteAllText(Path.Combine(group, "01_Apollo", ".pane-sort"), "recent");
                File.WriteAllText(Path.Combine(group, "01_Apollo", ".pane-style"), "style");
                Directory.CreateDirectory(Path.Combine(group, "02_Empty"));
                var home = Path.Combine(temp.Path, "Home");
                Directory.CreateDirectory(Path.Combine(home, "01_Existing"));
                var before = Tree(group);
                var removed = new List<string>();

                Assert.That(GroupStore.MoveGroupFolder(group, home, OtherDrive, p => { removed.Add(p); Directory.Delete(p, true); }), Is.True);

                var moved = Path.Combine(home, "02_Projects");
                Assert.That(Tree(moved), Is.EqualTo(before), "every tab, pin and marker arrives");
                Assert.That(File.GetCreationTimeUtc(Path.Combine(moved, "01_Apollo", "001_Reports.lnk")), Is.EqualTo(added), "a tab sorted by Recently added keeps its order");
                Assert.That(removed, Is.EqualTo(new[] { group }));
                Assert.That(Directory.Exists(group), Is.False);
            }
        }

        [Test]
        public void MoveGroupFolder_ToAnotherDrive_AFailurePartWay_KeepsTheOriginalAndLeavesNothing()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "01_Projects");
                Shortcut(Path.Combine(group, "01_Apollo"), "001_Reports.lnk", DateTime.UtcNow);
                var held = Shortcut(Path.Combine(group, "02_Borealis"), "001_Plans.lnk", DateTime.UtcNow);
                var home = Path.Combine(temp.Path, "Home");
                var before = Tree(group);
                var removed = new List<string>();

                using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.That(GroupStore.MoveGroupFolder(group, home, OtherDrive, removed.Add), Is.False);

                Assert.That(removed, Is.Empty);
                Assert.That(Tree(group), Is.EqualTo(before));
                Assert.That(Directory.GetDirectories(home), Is.Empty);
            }
        }

        [Test]
        public void MoveGroupFolder_ToAnotherDrive_IntoTheGroupItself_IsRefused()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "01_Projects");
                Shortcut(Path.Combine(group, "01_Apollo"), "001_Reports.lnk", DateTime.UtcNow);
                var before = Tree(group);
                var removed = new List<string>();

                Assert.That(GroupStore.MoveGroupFolder(group, Path.Combine(group, "Inner"), OtherDrive, removed.Add), Is.False);

                Assert.That(removed, Is.Empty);
                Assert.That(Tree(group), Is.EqualTo(before));
            }
        }

        [Test]
        public void MoveGroupFolder_OnTheSameDrive_NeverCopiesOrRecycles()
        {
            using (var temp = new TempDir())
            {
                var group = Path.Combine(temp.Path, "Work", "01_Projects");
                Shortcut(Path.Combine(group, "01_Apollo"), "001_Reports.lnk", DateTime.UtcNow);
                var home = Path.Combine(temp.Path, "Home");
                var before = Tree(group);
                var removed = new List<string>();

                Assert.That(GroupStore.MoveGroupFolder(group, home, null, removed.Add), Is.True, "the real drive check sees one drive");

                Assert.That(removed, Is.Empty);
                Assert.That(Directory.Exists(group), Is.False);
                Assert.That(Tree(Path.Combine(home, "01_Projects")), Is.EqualTo(before));
            }
        }

        [Test]
        public void CopyGroupsRoot_StillSkipsAJunctionThatPointsBackUpTheTree()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Work", "Groups");
                Shortcut(Path.Combine(src, "01_Projects"), "001_Apollo.lnk", DateTime.UtcNow);
                ReparseFolders.Junction(Path.Combine(src, "01_Projects", "01_Loop"), src);
                var dst = Path.Combine(temp.Path, "Copy", "Groups");

                Assert.That(GroupStore.CopyGroupsRoot(src, dst), Is.True);

                Assert.That(Tree(dst), Is.EqualTo(new[] { @"\01_Projects", @"\01_Projects\001_Apollo.lnk" }));
            }
        }

        [Test]
        public void CopyGroupsRoot_ASourceThatIsAFile_IsRefused()
        {
            using (var temp = new TempDir())
            {
                var src = Path.Combine(temp.Path, "Groups");
                File.WriteAllText(src, "not a folder");
                var dst = Path.Combine(temp.Path, "Copy", "Groups");

                Assert.That(GroupStore.CopyGroupsRoot(src, dst), Is.False);
                Assert.That(Directory.Exists(dst), Is.False);
            }
        }

        [TestCase(@"C:\Demo\Groups", @"C:\Demo\Groups", true)]
        [TestCase(@"c:\demo\groups\", @"C:\Demo\Groups", true)]
        [TestCase(@"C:\Demo\Groups\Inner", @"C:\Demo\Groups\", true)]
        [TestCase(@"C:\Demo\Groups2", @"C:\Demo\Groups", false)]
        [TestCase(@"C:\Demo", @"C:\Demo\Groups", false)]
        [TestCase("", @"C:\Demo\Groups", false)]
        public void IsInsideOrSame_ComparesOnSeparatorBoundaries(string candidate, string root, bool expected)
        {
            Assert.That(GroupStore.IsInsideOrSame(candidate, root), Is.EqualTo(expected));
        }

        // ---- the new profile ---------------------------------------------------

        private static SettingsStore TwoProfileStore(TempDir temp, int active = 0)
        {
            var config = AppSettings.CreateDefault();
            config.Profiles = new List<Profile>
            {
                new Profile { Name = "Work", GroupsPath = Path.Combine(temp.Path, "Work"), RecentsMaxCount = 25, SidebarWidthPx = 300, HiddenFromRow = true },
                new Profile { Name = "Home", GroupsPath = Path.Combine(temp.Path, "Home"), RecentsMaxCount = 10, SidebarWidthPx = 200 }
            };
            config.ActiveProfileIndex = active;
            var a = config.Profiles[active];
            config.GroupsPath = a.GroupsPath;
            config.RecentsMaxCount = a.RecentsMaxCount;
            config.SidebarWidthPx = a.SidebarWidthPx;
            using (var fs = File.Create(Path.Combine(temp.Path, "settings.json")))
                new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(fs, config);
            var store = new SettingsStore(temp.Path) { ProfileFolderExists = path => false };
            store.Load();
            return store;
        }

        private const string CopyPath = @"%APPDATA%\PowerPane\Profiles\Work copy\Groups";

        [Test]
        public void AddProfileCopy_AppendsAShownProfileWithTheSourcesValues_AndKeepsTheActiveProfile()
        {
            using (var temp = new TempDir())
            {
                var store = TwoProfileStore(temp, active: 1);
                int raised = 0;
                store.ProfilesChanged += (s, e) => raised++;

                var request = store.BeginProfileCopy(0, "Work copy");
                var added = store.AddProfileCopy(request, CopyPath);

                Assert.That(added, Is.Not.Null);
                Assert.That(store.Current.Profiles.Last(), Is.SameAs(added));
                Assert.That(added.Name, Is.EqualTo("Work copy"));
                Assert.That(added.GroupsPath, Is.EqualTo(CopyPath));
                Assert.That(added.RecentsMaxCount, Is.EqualTo(25));
                Assert.That(added.SidebarWidthPx, Is.EqualTo(300));
                Assert.That(added.HiddenFromRow, Is.False, "the source is hidden, the copy starts shown");
                Assert.That(store.Current.ActiveProfileIndex, Is.EqualTo(1));
                Assert.That(store.Current.GroupsPath, Is.EqualTo(Path.Combine(temp.Path, "Home")));
                Assert.That(raised, Is.EqualTo(1));
            }
        }

        [Test]
        public void AddProfileCopy_CopiesThePinShortcutsIntoAListOfItsOwn()
        {
            using (var temp = new TempDir())
            {
                var store = TwoProfileStore(temp, active: 1);
                var source = store.Current.Profiles[0];
                source.PinHotkeys = new List<PinHotkeyEntry> { new PinHotkeyEntry { Slot = 1, Target = @"C:\Demo\Projects\Apollo" } };

                var added = store.AddProfileCopy(store.BeginProfileCopy(0, "Work copy"), CopyPath);

                Assert.That(added.PinHotkeys, Is.Not.Null);
                Assert.That(added.PinHotkeys.Count, Is.EqualTo(1));
                Assert.That(added.PinHotkeys[0].Slot, Is.EqualTo(1));
                Assert.That(added.PinHotkeys[0].Target, Is.EqualTo(@"C:\Demo\Projects\Apollo"));
                Assert.That(added.PinHotkeys, Is.Not.SameAs(source.PinHotkeys));
                Assert.That(added.PinHotkeys[0], Is.Not.SameAs(source.PinHotkeys[0]));
            }
        }

        [Test]
        public void BeginProfileCopy_OfTheActiveProfile_UsesItsLiveFolder_AndTheCopyItsLiveValues()
        {
            using (var temp = new TempDir())
            {
                var store = TwoProfileStore(temp, active: 0);
                // Live edits sit in the top-level fields until the next sync.
                store.Current.RecentsMaxCount = 40;
                store.Current.SidebarWidthPx = 350;
                store.Current.GroupsPath = Path.Combine(temp.Path, "Moved");

                var request = store.BeginProfileCopy(0, "Work copy");
                Assert.That(request.SourceRoot, Is.EqualTo(Path.Combine(temp.Path, "Moved")));
                Assert.That(request.UsedGroupsPaths, Does.Contain(Path.Combine(temp.Path, "Moved")));
                Assert.That(request.FolderBase, Is.EqualTo("Work copy"));

                var added = store.AddProfileCopy(request, CopyPath);
                Assert.That(added.RecentsMaxCount, Is.EqualTo(40));
                Assert.That(added.SidebarWidthPx, Is.EqualTo(350));
            }
        }

        [Test]
        public void AddProfileCopy_WhenTheSourceWasRemoved_AddsNothing()
        {
            using (var temp = new TempDir())
            {
                var store = TwoProfileStore(temp, active: 1);
                var request = store.BeginProfileCopy(0, "Work copy");
                store.RemoveProfile(0);

                Assert.That(store.AddProfileCopy(request, CopyPath), Is.Null);
                Assert.That(store.Current.Profiles.Select(p => p.Name), Is.EqualTo(new[] { "Home" }));
            }
        }

        [Test]
        public void AddProfileCopy_WhenAnotherProfileTookTheFolderMeanwhile_AddsNothing()
        {
            using (var temp = new TempDir())
            {
                var store = TwoProfileStore(temp, active: 1);
                var request = store.BeginProfileCopy(0, "Work copy");
                store.Current.Profiles.Add(new Profile { Name = "Work copy?", GroupsPath = CopyPath.ToLowerInvariant() });

                Assert.That(store.AddProfileCopy(request, CopyPath), Is.Null);
                Assert.That(store.Current.Profiles.Count, Is.EqualTo(3));
            }
        }

        [Test]
        public void BeginProfileCopy_AnOutOfRangeIndexOrABlankName_GivesNull()
        {
            using (var temp = new TempDir())
            {
                var store = TwoProfileStore(temp);
                Assert.That(store.BeginProfileCopy(5, "Work copy"), Is.Null);
                Assert.That(store.BeginProfileCopy(0, "  "), Is.Null);
            }
        }

        [Test]
        public void AddProfileCopy_SurvivesASaveAndAReload()
        {
            using (var temp = new TempDir())
            {
                var store = TwoProfileStore(temp, active: 1);
                store.AddProfileCopy(store.BeginProfileCopy(0, "Work copy"), CopyPath);
                store.Flush();

                var again = new SettingsStore(temp.Path);
                again.Load();
                var copy = again.Current.Profiles.Last();
                Assert.That(copy.Name, Is.EqualTo("Work copy"));
                Assert.That(copy.GroupsPath, Is.EqualTo(CopyPath));
                Assert.That(copy.RecentsMaxCount, Is.EqualTo(25));
                Assert.That(again.Current.ActiveProfileIndex, Is.EqualTo(1));
            }
        }
    }
}
