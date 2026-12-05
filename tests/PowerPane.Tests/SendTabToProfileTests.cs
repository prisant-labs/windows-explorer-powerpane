using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers #341 (move or copy a tab to another profile): <see cref="GroupStore.TabToRoot"/> on
    /// folders in a temporary directory, and <see cref="GroupStore.ProfileTargets"/>. A move between
    /// drives is simulated by passing a sameVolume answer of false, and its Recycle step is replaced
    /// by a plain delete inside the temporary directory, so no test reaches the Recycle Bin.
    /// </summary>
    [TestFixture]
    public class SendTabToProfileTests
    {
        private sealed class TwoProfiles : IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly string Work, Home, Group, Drafts, Reports;

            public TwoProfiles()
            {
                Work = Path.Combine(Temp.Path, "Work");
                Home = Path.Combine(Temp.Path, "Home");
                Group = Path.Combine(Work, "01_Archive");
                Drafts = Path.Combine(Group, "01_Drafts");
                Reports = Path.Combine(Group, "02_Reports");
                Directory.CreateDirectory(Drafts);
                Directory.CreateDirectory(Reports);
                File.WriteAllText(Path.Combine(Drafts, "001_Alpha.lnk"), "alpha");
                File.WriteAllText(Path.Combine(Drafts, "002_Bravo.lnk"), "bravo");
                File.WriteAllText(Path.Combine(Drafts, ".pane-sort"), "name");
                Directory.CreateDirectory(Home);
            }

            public void Dispose() { Temp.Dispose(); }
        }

        private static readonly Func<string, string, bool> SameDrive = (a, b) => true;
        private static readonly Func<string, string, bool> OtherDrive = (a, b) => false;

        private static string[] Names(string folder)
        {
            return Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        // ---- move and copy -----------------------------------------------------

        [Test]
        public void Move_MakesAOneTabGroupAtTheEndOfTheOtherProfile()
        {
            using (var f = new TwoProfiles())
            {
                Directory.CreateDirectory(Path.Combine(f.Home, "01_Existing", "01_Main"));

                string made = GroupStore.TabToRoot(f.Group, f.Drafts, "Drafts", f.Home, copy: false, sameVolume: SameDrive, removeSource: null);

                Assert.That(made, Is.EqualTo(Path.Combine(f.Home, "02_Drafts")));
                Assert.That(Names(Path.Combine(made, "01_Drafts")), Is.EqualTo(new[] { ".pane-sort", "001_Alpha.lnk", "002_Bravo.lnk" }));
                Assert.That(Directory.Exists(f.Drafts), Is.False, "a move takes the tab out of its group");
                Assert.That(Directory.Exists(f.Reports), Is.True, "the group's other tab stays");
            }
        }

        [Test]
        public void Copy_LeavesTheOriginalInPlace()
        {
            using (var f = new TwoProfiles())
            {
                string made = GroupStore.TabToRoot(f.Group, f.Drafts, "Drafts", f.Home, copy: true, sameVolume: SameDrive, removeSource: null);

                Assert.That(made, Is.EqualTo(Path.Combine(f.Home, "01_Drafts")));
                Assert.That(Names(Path.Combine(made, "01_Drafts")), Is.EqualTo(Names(f.Drafts)));
                Assert.That(Names(f.Drafts), Is.EqualTo(new[] { ".pane-sort", "001_Alpha.lnk", "002_Bravo.lnk" }));
            }
        }

        [Test]
        public void Move_OfTheLastTab_RemovesTheEmptiedGroup()
        {
            using (var f = new TwoProfiles())
            {
                Directory.Delete(f.Reports);

                GroupStore.TabToRoot(f.Group, f.Drafts, "Drafts", f.Home, copy: false, sameVolume: SameDrive, removeSource: null);

                Assert.That(Directory.Exists(f.Group), Is.False);
                Assert.That(Directory.Exists(Path.Combine(f.Home, "01_Drafts", "01_Drafts")), Is.True);
            }
        }

        [Test]
        public void Move_OfAGroupsImplicitTab_ArrivesAsAnEmptyTab()
        {
            // A group with no tab folders shows one implicit tab, whose folder is the group's own.
            using (var f = new TwoProfiles())
            {
                string bare = Path.Combine(f.Work, "02_Inbox");
                Directory.CreateDirectory(bare);

                string made = GroupStore.TabToRoot(bare, bare, "Inbox", f.Home, copy: false, sameVolume: SameDrive, removeSource: null);

                Assert.That(Directory.Exists(Path.Combine(made, "01_Inbox")), Is.True);
                Assert.That(Directory.Exists(bare), Is.False);
            }
        }

        [Test]
        public void Move_ToAnotherDrive_CopiesThenRemovesTheOriginal()
        {
            using (var f = new TwoProfiles())
            {
                var removed = new List<string>();
                string made = GroupStore.TabToRoot(f.Group, f.Drafts, "Drafts", f.Home, copy: false, sameVolume: OtherDrive,
                    removeSource: p => { removed.Add(p); Directory.Delete(p, true); });

                Assert.That(removed, Is.EqualTo(new[] { f.Drafts }));
                Assert.That(Names(Path.Combine(made, "01_Drafts")), Is.EqualTo(new[] { ".pane-sort", "001_Alpha.lnk", "002_Bravo.lnk" }));
                Assert.That(Directory.Exists(f.Reports), Is.True);
            }
        }

        [Test]
        public void SameGroupsFolder_DoesNothing()
        {
            using (var f = new TwoProfiles())
            {
                var before = Names(f.Work);
                string made = GroupStore.TabToRoot(f.Group, f.Drafts, "Drafts", f.Work + @"\", copy: false, sameVolume: SameDrive, removeSource: null);

                Assert.That(made, Is.Null);
                Assert.That(Names(f.Work), Is.EqualTo(before));
                Assert.That(Directory.Exists(f.Drafts), Is.True);
            }
        }

        [Test]
        public void MissingTab_DoesNothing()
        {
            using (var f = new TwoProfiles())
            {
                string gone = Path.Combine(f.Group, "09_Gone");
                Assert.That(GroupStore.TabToRoot(f.Group, gone, "Gone", f.Home, copy: true, sameVolume: SameDrive, removeSource: null), Is.Null);
                Assert.That(Names(f.Home), Is.Empty);
            }
        }

        [Test]
        public void FailedCopy_RemovesTheHalfMadeGroupAndKeepsTheOriginal()
        {
            using (var f = new TwoProfiles())
            {
                // A shortcut held open with no sharing cannot be copied, so the copy stops part way.
                using (new FileStream(Path.Combine(f.Drafts, "002_Bravo.lnk"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.That(() => GroupStore.TabToRoot(f.Group, f.Drafts, "Drafts", f.Home, copy: true, sameVolume: SameDrive, removeSource: null),
                        Throws.InstanceOf<IOException>());
                }

                Assert.That(Names(f.Home), Is.Empty, "no half-made group is left in the other profile");
                Assert.That(Names(f.Drafts), Is.EqualTo(new[] { ".pane-sort", "001_Alpha.lnk", "002_Bravo.lnk" }));
            }
        }

        [Test]
        public void FailedMoveToAnotherDrive_NeverRemovesTheOriginal()
        {
            using (var f = new TwoProfiles())
            {
                var removed = new List<string>();
                using (new FileStream(Path.Combine(f.Drafts, "002_Bravo.lnk"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.That(() => GroupStore.TabToRoot(f.Group, f.Drafts, "Drafts", f.Home, copy: false, sameVolume: OtherDrive,
                        removeSource: p => removed.Add(p)), Throws.InstanceOf<IOException>());
                }

                Assert.That(removed, Is.Empty);
                Assert.That(Names(f.Home), Is.Empty);
                Assert.That(Directory.Exists(f.Drafts), Is.True);
            }
        }

        // ---- which profiles are offered ---------------------------------------

        [Test]
        public void ProfileTargets_ListsTheOtherProfilesInOrder()
        {
            var profiles = new List<Profile>
            {
                new Profile { Name = "Work", GroupsPath = @"C:\Demo\Work" },
                new Profile { Name = "Home", GroupsPath = @"C:\Demo\Home" },
                new Profile { Name = "Travel", GroupsPath = @"D:\Demo\Travel" },
            };

            var names = GroupStore.ProfileTargets(profiles, 1, p => p.GroupsPath).Select(p => p.Name);

            Assert.That(names, Is.EqualTo(new[] { "Work", "Travel" }));
        }

        [Test]
        public void ProfileTargets_LeavesOutAProfileThatSharesTheActiveFolder()
        {
            // The same folder spelled with another case and a trailing separator is still the same.
            var profiles = new List<Profile>
            {
                new Profile { Name = "Work", GroupsPath = @"C:\Demo\Work" },
                new Profile { Name = "Work copy", GroupsPath = @"c:\demo\WORK\" },
                new Profile { Name = "Home", GroupsPath = @"C:\Demo\Home" },
            };

            var names = GroupStore.ProfileTargets(profiles, 0, p => p.GroupsPath).Select(p => p.Name);

            Assert.That(names, Is.EqualTo(new[] { "Home" }));
        }

        [Test]
        public void ProfileTargets_LeavesOutAProfileWithNoFolder()
        {
            var profiles = new List<Profile>
            {
                new Profile { Name = "Work", GroupsPath = @"C:\Demo\Work" },
                new Profile { Name = "Blank", GroupsPath = "" },
                new Profile { Name = "Broken", GroupsPath = null },
                new Profile { Name = "Home", GroupsPath = @"C:\Demo\Home" },
            };

            var names = GroupStore.ProfileTargets(profiles, 0, p => Environment.ExpandEnvironmentVariables(p.GroupsPath)).Select(p => p.Name);

            Assert.That(names, Is.EqualTo(new[] { "Home" }));
        }

        [Test]
        public void ProfileTargets_WithOneProfile_IsEmpty()
        {
            var profiles = new List<Profile> { new Profile { Name = "Work", GroupsPath = @"C:\Demo\Work" } };
            Assert.That(GroupStore.ProfileTargets(profiles, 0, p => p.GroupsPath), Is.Empty);
            Assert.That(GroupStore.ProfileTargets(null, 0, p => p.GroupsPath), Is.Empty);
        }

        [Test]
        public void SameVolume_ComparesDriveRoots()
        {
            Assert.That(GroupStore.SameVolume(@"C:\Demo\Work", @"c:\Demo\Home"), Is.True);
            Assert.That(GroupStore.SameVolume(@"C:\Demo\Work", @"D:\Demo\Home"), Is.False);
            Assert.That(GroupStore.SameVolume(@"\\server\share\Work", @"\\server\share\Home"), Is.True);
        }
    }
}
