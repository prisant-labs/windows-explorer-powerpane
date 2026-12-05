using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PowerPane.Services;
using PowerPane.UI.Settings.Pages;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers #91's testable decisions (GroupsPage.Reordered, GroupsPage.MoveOrCopy) against
    /// GroupStore in a temporary directory. These two methods are the page's
    /// Move up/down and Move-to-profile logic with no FrameworkElement involved, so they are
    /// covered directly rather than through the UI the page builds around them. Deletion
    /// (GroupStore.Recycle) is not exercised here: it calls the real Windows Recycle Bin.
    /// </summary>
    [TestFixture]
    public class Settings91GroupsPageTests
    {
        private sealed class ThreeGroups : System.IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly string RootA, RootB;
            public readonly string Alpha, Beta, Gamma;

            public ThreeGroups()
            {
                RootA = Path.Combine(Temp.Path, "ProfileA");
                RootB = Path.Combine(Temp.Path, "ProfileB");
                Alpha = Path.Combine(RootA, "01_Alpha");
                Beta = Path.Combine(RootA, "02_Beta");
                Gamma = Path.Combine(RootA, "03_Gamma");
                Directory.CreateDirectory(Path.Combine(Alpha, "01_Main"));
                Directory.CreateDirectory(Path.Combine(Beta, "01_Main"));
                Directory.CreateDirectory(Path.Combine(Gamma, "01_Main"));
                Directory.CreateDirectory(RootB);
            }

            public List<string> OrderedFolders()
            {
                return GroupStore.ListGroups(RootA).Select(g => g.Item1).ToList();
            }

            public void Dispose() { Temp.Dispose(); }
        }

        // ---- Reordered (Move up / Move down) ---------------------------------

        [Test]
        public void Reordered_SwapsWithTheNeighbourBelow()
        {
            var folders = new List<string> { @"C:\Demo\01_Alpha", @"C:\Demo\02_Beta", @"C:\Demo\03_Gamma" };
            var result = GroupsPage.Reordered(folders, 0, 1);
            Assert.That(result, Is.EqualTo(new[] { @"C:\Demo\02_Beta", @"C:\Demo\01_Alpha", @"C:\Demo\03_Gamma" }));
        }

        [Test]
        public void Reordered_SwapsWithTheNeighbourAbove()
        {
            var folders = new List<string> { @"C:\Demo\01_Alpha", @"C:\Demo\02_Beta", @"C:\Demo\03_Gamma" };
            var result = GroupsPage.Reordered(folders, 2, -1);
            Assert.That(result, Is.EqualTo(new[] { @"C:\Demo\01_Alpha", @"C:\Demo\03_Gamma", @"C:\Demo\02_Beta" }));
        }

        [Test]
        public void Reordered_AtTheTop_MoveUpReturnsNull()
        {
            var folders = new List<string> { @"C:\Demo\01_Alpha", @"C:\Demo\02_Beta" };
            Assert.That(GroupsPage.Reordered(folders, 0, -1), Is.Null);
        }

        [Test]
        public void Reordered_AtTheBottom_MoveDownReturnsNull()
        {
            var folders = new List<string> { @"C:\Demo\01_Alpha", @"C:\Demo\02_Beta" };
            Assert.That(GroupsPage.Reordered(folders, 1, 1), Is.Null);
        }

        [Test]
        public void Reordered_NullFolders_ReturnsNull()
        {
            Assert.That(GroupsPage.Reordered(null, 0, 1), Is.Null);
        }

        [Test]
        public void MoveUp_WrittenThroughReorderGroupFolders_MatchesDragReorder()
        {
            // The same disk result a drag-to-reorder would have produced: Beta moved above Alpha.
            using (var f = new ThreeGroups())
            {
                var before = f.OrderedFolders();
                var afterOrder = GroupsPage.Reordered(before, 1, -1); // move Beta up
                Assert.That(afterOrder, Is.Not.Null);

                GroupStore.ReorderGroupFolders(f.RootA, afterOrder);

                var names = GroupStore.ListGroups(f.RootA).Select(g => g.Item2).ToList();
                Assert.That(names, Is.EqualTo(new[] { "Beta", "Alpha", "Gamma" }));
            }
        }

        // ---- MoveOrCopy (Move to profile) -------------------------------------

        [Test]
        public void MoveOrCopy_SameRootPlainMove_IsANoOp()
        {
            using (var f = new ThreeGroups())
            {
                bool changed = GroupsPage.MoveOrCopy(f.Beta, f.RootA, copy: false);

                Assert.That(changed, Is.False);
                Assert.That(Directory.Exists(f.Beta), Is.True);
                Assert.That(GroupStore.ListGroups(f.RootA).Select(g => g.Item2), Is.EqualTo(new[] { "Alpha", "Beta", "Gamma" }));
            }
        }

        [Test]
        public void MoveOrCopy_Move_SameDiskResultAsADragWithoutCtrl()
        {
            using (var f = new ThreeGroups())
            {
                bool changed = GroupsPage.MoveOrCopy(f.Beta, f.RootB, copy: false);

                Assert.That(changed, Is.True);
                Assert.That(Directory.Exists(f.Beta), Is.False, "the source folder is gone after a move");
                Assert.That(GroupStore.ListGroups(f.RootA).Select(g => g.Item2), Is.EqualTo(new[] { "Alpha", "Gamma" }));
                var destNames = GroupStore.ListGroups(f.RootB).Select(g => g.Item2).ToList();
                Assert.That(destNames, Is.EqualTo(new[] { "Beta" }));
                Assert.That(Directory.Exists(Path.Combine(GroupStore.ListGroups(f.RootB)[0].Item1, "01_Main")), Is.True);
            }
        }

        [Test]
        public void MoveOrCopy_Copy_SameDiskResultAsADragWithCtrl()
        {
            using (var f = new ThreeGroups())
            {
                bool changed = GroupsPage.MoveOrCopy(f.Beta, f.RootB, copy: true);

                Assert.That(changed, Is.True);
                Assert.That(Directory.Exists(f.Beta), Is.True, "the source folder survives a copy");
                Assert.That(GroupStore.ListGroups(f.RootA).Select(g => g.Item2), Is.EqualTo(new[] { "Alpha", "Beta", "Gamma" }));
                var destNames = GroupStore.ListGroups(f.RootB).Select(g => g.Item2).ToList();
                Assert.That(destNames, Is.EqualTo(new[] { "Beta" }));
                Assert.That(Directory.Exists(Path.Combine(GroupStore.ListGroups(f.RootB)[0].Item1, "01_Main")), Is.True);
            }
        }

        [Test]
        public void MoveOrCopy_SameRootCopy_IsNeverANoOp()
        {
            // Unlike a plain move, copying onto the group's own profile still duplicates it: the old
            // window's OnProfileDrop only special-cased "same root and not copying".
            using (var f = new ThreeGroups())
            {
                bool changed = GroupsPage.MoveOrCopy(f.Beta, f.RootA, copy: true);

                Assert.That(changed, Is.True);
                var names = GroupStore.ListGroups(f.RootA).Select(g => g.Item2).ToList();
                Assert.That(names.Count(n => n == "Beta"), Is.EqualTo(2));
            }
        }

        [Test]
        public void MoveOrCopy_NullSource_IsANoOp()
        {
            using (var f = new ThreeGroups())
            {
                Assert.That(GroupsPage.MoveOrCopy(null, f.RootB, copy: false), Is.False);
                Assert.That(GroupsPage.MoveOrCopy(string.Empty, f.RootB, copy: true), Is.False);
            }
        }

        // ---- row names follow the tabs, not the group folder ----------------

        [Test]
        public void ListWithTabs_NamesAGroupByItsTabsInThePanesOrder()
        {
            // The group folder is still called Archive from when it was made, but the tab of that
            // name has since moved to the end, behind two tabs added later.
            using (var t = new TempDir())
            {
                string root = Path.Combine(t.Path, "Profile");
                string group = Path.Combine(root, "01_Archive");
                Directory.CreateDirectory(Path.Combine(group, "03_Archive"));
                Directory.CreateDirectory(Path.Combine(group, "01_Drafts"));
                Directory.CreateDirectory(Path.Combine(group, "02_Reports"));

                var listing = GroupsPage.ListWithTabs(root).Single();

                Assert.That(listing.FolderName, Is.EqualTo("Archive"));
                Assert.That(listing.Tabs, Is.EqualTo(new[] { "Drafts", "Reports", "Archive" }));
                Assert.That(listing.Label, Is.EqualTo("Drafts / Reports / Archive"));
            }
        }

        [Test]
        public void ListWithTabs_NamesAOneTabGroupByItsTab()
        {
            // A tab renamed inside a group never renames the group folder.
            using (var t = new TempDir())
            {
                string root = Path.Combine(t.Path, "Profile");
                Directory.CreateDirectory(Path.Combine(root, "01_Archive", "01_Invoices"));

                Assert.That(GroupsPage.ListWithTabs(root).Single().Label, Is.EqualTo("Invoices"));
            }
        }

        [Test]
        public void ListWithTabs_GroupWithNoTabFolders_UsesTheGroupName()
        {
            using (var t = new TempDir())
            {
                string root = Path.Combine(t.Path, "Profile");
                Directory.CreateDirectory(Path.Combine(root, "01_Archive"));

                var listing = GroupsPage.ListWithTabs(root).Single();
                Assert.That(listing.Tabs, Is.Empty);
                Assert.That(listing.Label, Is.EqualTo("Archive"));
            }
        }

        [Test]
        public void TabNames_MissingFolder_IsEmpty()
        {
            Assert.That(GroupStore.TabNames(@"C:\Demo\No such folder\01_Archive"), Is.Empty);
            Assert.That(GroupStore.TabNames(null), Is.Empty);
        }

        [Test]
        public void MoveScope_NamesEveryTabThatGoesWithTheGroup()
        {
            var tabs = new List<string> { "Drafts", "Reports", "Archive" };
            Assert.That(GroupsPage.MoveScope(tabs, copy: false), Is.EqualTo("Moves all 3 tabs in this group: Drafts, Reports and Archive."));
            Assert.That(GroupsPage.MoveScope(tabs, copy: true), Is.EqualTo("Copies all 3 tabs in this group: Drafts, Reports and Archive."));
            Assert.That(GroupsPage.MoveScope(new List<string> { "Drafts", "Reports" }, copy: false), Is.EqualTo("Moves both tabs in this group: Drafts and Reports."));
        }

        [Test]
        public void MoveScope_OneTabOrNone_SaysNothing()
        {
            Assert.That(GroupsPage.MoveScope(new List<string> { "Drafts" }, copy: false), Is.Null);
            Assert.That(GroupsPage.MoveScope(new List<string>(), copy: false), Is.Null);
            Assert.That(GroupsPage.MoveScope(null, copy: true), Is.Null);
        }

        [Test]
        public void DeleteQuestion_CountsTheTabsThatGoWithTheGroup()
        {
            Assert.That(GroupsPage.DeleteQuestion("Drafts / Reports", new List<string> { "Drafts", "Reports" }),
                Is.EqualTo("Delete group \"Drafts / Reports\" and both of its tabs?"));
            Assert.That(GroupsPage.DeleteQuestion("Drafts / Reports / Archive", new List<string> { "Drafts", "Reports", "Archive" }),
                Is.EqualTo("Delete group \"Drafts / Reports / Archive\" and all 3 of its tabs?"));
            Assert.That(GroupsPage.DeleteQuestion("Drafts", new List<string> { "Drafts" }),
                Is.EqualTo("Delete group \"Drafts\"?"));
        }
    }
}
