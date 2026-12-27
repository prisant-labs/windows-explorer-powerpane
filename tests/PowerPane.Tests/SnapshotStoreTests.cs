using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PowerPane.Interop;
using PowerPane.Models;
using PowerPane.Services;
using PowerPane.UI.Settings.Pages;

namespace PowerPane.Tests
{
    /// <summary>Snapshots of the settings, groups and pins (#402). Everything stays in a temporary
    /// folder, the Recycle Bin is a list, and the shortcuts are plain files, because the store copies
    /// them and never opens one.</summary>
    [TestFixture]
    public class SnapshotStoreTests
    {
        private sealed class Setup : IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly SettingsStore Settings;
            public readonly SnapshotStore Store;
            public readonly List<string> Recycled = new List<string>();
            public readonly List<string> Errors = new List<string>();
            public readonly string Work, Home;
            public DateTime Now = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);

            public Setup()
            {
                Work = Path.Combine(Temp.Path, "Work", "Groups");
                Home = Path.Combine(Temp.Path, "Home", "Groups");
                Pin(Work, @"01_Projects\01_Main\001_Apollo.lnk", "apollo");
                Pin(Work, @"01_Projects\01_Main\002!_Borealis.lnk", "borealis");
                Pin(Work, @"01_Projects\01_Main\.pane-sort", "recent");
                Pin(Work, @"01_Projects\02_Extra\.pane-style", "icon=star");
                Pin(Work, @"01_Projects\02_Extra\.pane-hidden", "");   // a hidden tab comes back hidden (#420)
                Pin(Work, @"02_Loose\001_Cascade.lnk", "cascade");
                Directory.CreateDirectory(Path.Combine(Work, "03_Empty"));
                Pin(Home, @"01_House\01_Main\001_Garden.lnk", "garden");

                Settings = new SettingsStore(Path.Combine(Temp.Path, "Data"));
                Settings.Load();
                var s = Settings.Current;
                s.GroupsPath = Work;
                s.Profiles = new List<Profile> { new Profile { Name = "Work", GroupsPath = Work }, new Profile { Name = "Home", GroupsPath = Home } };
                s.SidebarWidthPx = 300;
                Settings.Save();
                Store = new SnapshotStore(Path.Combine(Temp.Path, "Data", "Snapshots"))
                {
                    Clock = () => Now,
                    Recycle = f => { Recycled.Add(f); if (Directory.Exists(f)) Directory.Delete(f, true); },
                    OnError = (m, ex) => Errors.Add(m),
                    Gate = new RestoreGate()
                };
            }

            public static void Pin(string root, string relative, string content)
            {
                var path = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, content);
            }

            public SnapshotRequest Request(string name = null, string reason = SnapshotInfo.Manual)
            {
                return Settings.CaptureForSnapshot(name, reason, "4.10.0");
            }

            public SnapshotInfo Take(string name = null, string reason = SnapshotInfo.Manual)
            {
                Now = Now.AddMinutes(1);
                return Store.Create(Request(name, reason));
            }

            public string[] Leftovers()
            {
                return Directory.GetDirectories(Temp.Path, "*.~*", SearchOption.AllDirectories);
            }

            public void Dispose() { Temp.Dispose(); }
        }

        /// <summary>Every folder and file under a root, with each file's text.</summary>
        private static string Tree(string root)
        {
            var lines = Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Select(e => e.Substring(root.Length) + (File.Exists(e) ? "=" + File.ReadAllText(e) : ""));
            return string.Join("\n", lines.OrderBy(l => l, StringComparer.Ordinal));
        }

        // ---- taking one ------------------------------------------------------

        [Test]
        public void Create_CopiesEveryProfile_AndListShowsTheCounts()
        {
            using (var x = new Setup())
            {
                x.Take(" Before tidying ");
                var info = x.Store.List().Single();
                Assert.That(info.Name, Is.EqualTo("Before tidying"));
                Assert.That(info.IsAutomatic, Is.False);
                Assert.That(info.CreatedUtc, Is.EqualTo(x.Now));
                Assert.That(info.Profiles.Select(p => p.Name + ":" + p.Groups + ":" + p.Pins), Is.EqualTo(new[] { "Work:3:3", "Home:1:1" }));
                Assert.That(Tree(Path.Combine(info.Folder, "g0")), Is.EqualTo(Tree(x.Work)));
                Assert.That(Tree(Path.Combine(info.Folder, "g1")), Is.EqualTo(Tree(x.Home)));
            }
        }

        [Test]
        public void Create_KeepsCreationTimes_AndDropsReadOnly()
        {
            using (var x = new Setup())
            {
                var pin = Path.Combine(x.Work, @"01_Projects\01_Main\001_Apollo.lnk");
                var created = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
                File.SetCreationTimeUtc(pin, created);
                File.SetAttributes(pin, FileAttributes.ReadOnly);
                var info = x.Take();
                var copy = Path.Combine(info.Folder, @"g0\01_Projects\01_Main\001_Apollo.lnk");
                Assert.That(File.GetCreationTimeUtc(copy), Is.EqualTo(created));
                Assert.That(File.GetAttributes(copy) & FileAttributes.ReadOnly, Is.EqualTo((FileAttributes)0));
                File.SetAttributes(pin, FileAttributes.Normal);
            }
        }

        [Test]
        public void Create_CopiesOnlyShortcutsAndMarkers()
        {
            using (var x = new Setup())
            {
                Setup.Pin(x.Work, @"01_Projects\01_Main\budget.xlsx", "private");
                Setup.Pin(x.Work, @"01_Projects\01_Main\deeper\more.lnk", "private");
                var info = x.Take();
                Assert.That(Tree(info.Folder), Does.Not.Contain("private"));
            }
        }

        [Test]
        public void Create_NeverHoldsAPassword_AndTheCurrentSettingsKeepIt()
        {
            using (var x = new Setup())
            {
                x.Settings.Current.SshProfiles = new List<SshProfile> { new SshProfile { Name = "Demo", Hostname = "demo.example.com", AuthMethod = "password", Password = "invented-secret" } };
                var info = x.Take();
                Assert.That(File.ReadAllText(Path.Combine(info.Folder, "settings.json")), Does.Not.Contain("invented-secret").And.Contain("demo.example.com"));
                Assert.That(x.Settings.Current.SshProfiles[0].Password, Is.EqualTo("invented-secret"));
            }
        }

        [Test]
        public void Create_TwoProfilesWithOneFolder_ShareOneCopy()
        {
            using (var x = new Setup())
            {
                x.Settings.Current.Profiles[1].GroupsPath = x.Work + @"\";
                var info = x.Take();
                Assert.That(info.Profiles.Select(p => p.Folder), Is.EqualTo(new[] { "g0", "g0" }));
                Assert.That(Directory.Exists(Path.Combine(info.Folder, "g1")), Is.False);
            }
        }

        [Test]
        public void Create_AMissingOrSilentGroupsFolder_IsRecorded_NeverSavedAsEmpty()
        {
            using (var x = new Setup())
            {
                Directory.Delete(x.Home, true);
                var missing = x.Take().Profiles[1];
                Assert.That(missing.Folder, Is.Null);
                Assert.That(missing.Unreadable, Is.False);

                x.Store.Probe = p => p == x.Home ? SnapshotStore.FolderAnswer.NoAnswer : SnapshotStore.FolderAnswer.There;
                var silent = x.Take().Profiles[1];
                Assert.That(silent.Folder, Is.Null);
                Assert.That(silent.Unreadable, Is.True);

                // Gone between the check and the copy.
                x.Store.Probe = p => SnapshotStore.FolderAnswer.There;
                var vanished = x.Take().Profiles[1];
                Assert.That(vanished.Folder, Is.Null);
                Assert.That(vanished.Unreadable, Is.True);
            }
        }

        [Test]
        public void Create_RefusesASnapshotsFolderInsideAGroupsFolder()
        {
            using (var x = new Setup())
            {
                x.Settings.Current.Profiles[1].GroupsPath = Path.Combine(x.Temp.Path, "Data");
                Assert.That(() => x.Take(), Throws.TypeOf<SnapshotException>().With.Message.Contains("Home"));
            }
        }

        [Test]
        public void Create_WorksPast260Characters_AndSoDoesTheRestore()
        {
            using (var x = new Setup())
            {
                // Fits where it is, and not in the snapshot's longer path.
                string dir = Path.Combine(x.Work, @"01_Projects\01_Main");
                string name = "003_" + new string('n', 255 - dir.Length - 9) + ".lnk";
                File.WriteAllText(Path.Combine(dir, name), "long");
                Assume.That(Path.Combine(dir, name).Length, Is.LessThan(260));
                var info = x.Take();
                Assert.That(Path.Combine(info.Folder, @"g0\01_Projects\01_Main", name).Length, Is.GreaterThan(260));
                Assert.That(info.Profiles[0].Unreadable, Is.False);
                Assert.That(info.Profiles[0].Pins, Is.EqualTo(4));

                File.Delete(Path.Combine(dir, name));
                x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(File.ReadAllText(Path.Combine(dir, name)), Is.EqualTo("long"));
                Assert.That(x.Leftovers(), Is.Empty);
            }
        }

        // ---- the list --------------------------------------------------------

        [Test]
        public void List_IsNewestFirst_AndSkipsUnfinishedAndDamagedOnes()
        {
            using (var x = new Setup())
            {
                Assert.That(x.Store.List(), Is.Empty);
                x.Take("first"); x.Take("second");
                var dir = Path.Combine(x.Temp.Path, "Data", "Snapshots");
                Setup.Pin(dir, @"~building~left\snapshot.json", "{\"format\":1}");
                Setup.Pin(dir, @"20200101-000000-dead\snapshot.json", "not json");
                Directory.CreateDirectory(Path.Combine(dir, "20200101-000000-none"));
                Assert.That(x.Store.List().Select(i => i.Name), Is.EqualTo(new[] { "second", "first" }));
                x.Take("third");
                Assert.That(Directory.Exists(Path.Combine(dir, "~building~left")), Is.False, "the next snapshot removes an unfinished one");
            }
        }

        [Test]
        public void Prune_KeepsTenAutomaticOnes_EveryManualOne_AndTheOnesNamed()
        {
            using (var x = new Setup())
            {
                x.Take("mine");
                var oldest = x.Take(null, SnapshotInfo.BeforeUpdate);
                for (int i = 0; i < 11; i++) x.Take(null, SnapshotInfo.BeforeImport);
                x.Store.Prune(oldest);
                var left = x.Store.List();
                Assert.That(left.Count(i => i.IsAutomatic), Is.EqualTo(11), "ten, and the one named");
                Assert.That(left.Any(i => i.Folder == oldest.Folder), Is.True);
                Assert.That(left.Any(i => i.Name == "mine"), Is.True);
                x.Store.Prune();
                Assert.That(x.Store.List().Count, Is.EqualTo(11), "ten automatic and the manual one");
            }
        }

        [Test]
        public void Delete_GoesToTheRecycleBin_AndTouchesNothingElse()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                x.Store.Delete(info);
                Assert.That(x.Recycled, Is.EqualTo(new[] { info.Folder }));
                x.Store.Delete(new SnapshotInfo { Folder = x.Work });
                Assert.That(Directory.Exists(x.Work), Is.True);
                Assert.That(x.Recycled.Count, Is.EqualTo(1));
            }
        }

        // ---- restoring -------------------------------------------------------

        [Test]
        public void Restore_BringsBackGroupsAndSettings_AndTheSafetySnapshotUndoesIt()
        {
            using (var x = new Setup())
            {
                string work = Tree(x.Work), home = Tree(x.Home);
                var info = x.Take("good");

                Directory.Delete(Path.Combine(x.Work, "01_Projects"), true);
                Setup.Pin(x.Work, @"04_New\01_Main\001_Delta.lnk", "delta");
                Setup.Pin(x.Work, "note.txt", "a loose file");
                x.Settings.Current.SidebarWidthPx = 200;
                x.Settings.Current.Profiles.RemoveAt(1);
                x.Settings.Save();
                string changed = Tree(x.Work);

                x.Now = x.Now.AddMinutes(1);
                var result = x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                var missing = x.Settings.ApplySnapshot(result.Settings);

                Assert.That(File.ReadAllText(Path.Combine(x.Work, "note.txt")), Is.EqualTo("a loose file"));
                File.Delete(Path.Combine(x.Work, "note.txt"));
                Assert.That(Tree(x.Work), Is.EqualTo(work));
                Assert.That(Tree(x.Home), Is.EqualTo(home));
                Assert.That(x.Settings.Current.SidebarWidthPx, Is.EqualTo(300));
                Assert.That(x.Settings.Current.Profiles.Select(p => p.Name), Is.EqualTo(new[] { "Work", "Home" }));
                Assert.That(missing, Is.Empty);
                Assert.That(x.Leftovers(), Is.Empty);
                Assert.That(x.Recycled.Count, Is.EqualTo(2), "the old groups are never simply deleted");

                // Home belonged to no profile when the restore ran, and the safety snapshot still has it.
                Assert.That(result.Safety.Profiles.Single(p => p.Extra).Name, Is.EqualTo("Home"));
                Setup.Pin(x.Work, "note.txt", "a loose file");
                var back = x.Store.Restore(result.Safety, null);
                x.Settings.ApplySnapshot(back.Settings);
                Assert.That(Tree(x.Work), Is.EqualTo(changed));
                Assert.That(x.Settings.Current.SidebarWidthPx, Is.EqualTo(200));
                Assert.That(x.Settings.Current.Profiles.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void Restore_WithoutASafetySnapshot_SendsTheOldGroupsToTheRecycleBin()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                Assert.That(x.Store.Restore(info, null).Safety, Is.Null);
                Assert.That(x.Recycled.Count, Is.EqualTo(2));
                Assert.That(x.Recycled, Has.All.Contains(".~old~"));
                Assert.That(x.Store.List().Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void Restore_WhenAMoveFailsHalfway_PutsEveryGroupBack([Range(1, 8)] int failAt)
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                Directory.Delete(Path.Combine(x.Work, "02_Loose"), true);
                Setup.Pin(x.Home, @"02_Added\01_Main\001_Echo.lnk", "echo");
                string work = Tree(x.Work), home = Tree(x.Home);

                // 2 out and 3 in for Work, then 2 out and 1 in for Home.
                int calls = 0;
                x.Store.MoveFolder = (from, to) =>
                {
                    if (++calls == failAt) throw new IOException("in use");
                    Directory.Move(from, to);
                };
                Assert.That(() => x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore)),
                    Throws.TypeOf<SnapshotException>().With.Message.Contains("nothing was changed"));
                Assert.That(Tree(x.Work), Is.EqualTo(work));
                Assert.That(Tree(x.Home), Is.EqualTo(home));
                Assert.That(x.Leftovers(), Is.Empty);
                Assert.That(x.Recycled, Is.Empty);
            }
        }

        [Test]
        public void Restore_WhenTheUndoFailsToo_KeepsEveryCopyAndSaysWhere()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                int calls = 0;
                x.Store.MoveFolder = (from, to) => { if (++calls >= 3) throw new IOException("in use"); Directory.Move(from, to); };
                Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>()
                    .With.Message.Contains("could not be put back").And.Message.Contains(".~old~"));
                var aside = Directory.GetDirectories(Path.GetDirectoryName(x.Work), "*.~old~*").Single();
                Assert.That(Tree(aside), Does.Contain("apollo"));
                Assert.That(x.Recycled, Is.Empty);
            }
        }

        [TestCase(@"01_Projects\01_Main\budget.xlsx")]
        [TestCase(@"01_Projects\readme.txt")]
        [TestCase(@"01_Projects\01_Main\deeper\001_Pin.lnk")]
        public void Restore_RefusesAGroupThatHoldsSomethingElse(string foreign)
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                Setup.Pin(x.Work, foreign, "not ours");
                string before = Tree(x.Work);
                Assert.That(() => x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore)),
                    Throws.TypeOf<SnapshotException>().With.Message.Contains("Nothing was changed").And.Message.Contains(Path.GetDirectoryName(foreign)));
                Assert.That(Tree(x.Work), Is.EqualTo(before));
                Assert.That(x.Store.List().Count, Is.EqualTo(1), "it stops before the safety snapshot");
            }
        }

        [Test]
        public void Restore_AllowsTheFilesWindowsAddsByItself()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                Setup.Pin(x.Work, @"01_Projects\desktop.ini", "[ViewState]");
                Assert.DoesNotThrow(() => x.Store.Restore(info, null));
            }
        }

        [Test]
        public void Restore_StopsWhenTheSafetySnapshotMissesAFolderItWouldReplace()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                string home = Tree(x.Home), work = Tree(x.Work);
                int asked = 0;
                // Home answers the restore's own check and not the safety snapshot's.
                x.Store.Probe = p => p == x.Home && ++asked > 1 ? SnapshotStore.FolderAnswer.NoAnswer : SnapshotStore.FolderAnswer.There;
                Assert.That(() => x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore)),
                    Throws.TypeOf<SnapshotException>().With.Message.Contains("Home").And.Message.Contains("Nothing was changed"));
                Assert.That(Tree(x.Home), Is.EqualTo(home));
                Assert.That(Tree(x.Work), Is.EqualTo(work));
            }
        }

        [Test]
        public void Restore_RefusesALinkedFolder_AndTouchesNothing([Values(@"04_Link", @"01_Projects\09_Link")] string at)
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                var target = Path.Combine(x.Temp.Path, "Elsewhere");
                Setup.Pin(target, "001_Far.lnk", "far");
                ReparseFolders.Junction(Path.Combine(x.Work, at), target);
                Assert.That(() => x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore)),
                    Throws.TypeOf<SnapshotException>().With.Message.Contains(Path.Combine(x.Work, at)).And.Message.Contains("Nothing was changed"));
                Assert.That(File.Exists(Path.Combine(x.Work, at, "001_Far.lnk")), Is.True);
                Assert.That(x.Store.List().Count, Is.EqualTo(1), "refused before the safety snapshot");

                // A snapshot does hold what the pane shows, linked or not.
                var with = x.Take();
                Assert.That(with.Profiles[0].Pins, Is.EqualTo(4));
            }
        }

        [Test]
        public void IsLink_TellsAJunctionFromACloudFolder()
        {
            Assert.That(NativeMethods.IsNameSurrogate(0xA0000003), Is.True, "junction");
            Assert.That(NativeMethods.IsNameSurrogate(0xA000000C), Is.True, "symbolic link");
            Assert.That(NativeMethods.IsNameSurrogate(0x9000601A), Is.False, "a OneDrive folder");
            Assert.That(NativeMethods.IsNameSurrogate(0x9000E01A), Is.False, "a OneDrive folder, another state");
            using (var x = new Setup())
            {
                var link = Path.Combine(x.Temp.Path, "Link");
                ReparseFolders.Junction(link, x.Work);
                uint tag;
                Assert.That(NativeMethods.TryGetReparseTag(link, out tag), Is.True);
                Assert.That(tag, Is.EqualTo(0xA0000003));
                Assert.That(SnapshotStore.IsLink(link), Is.True);
                Assert.That(SnapshotStore.IsLink(x.Work), Is.False);
            }
        }

        [Test]
        public void Restore_OneFolderUnderTwoNames_EndsWithItsGroups()
        {
            using (var x = new Setup())
            {
                // As with a mapped drive: two profiles, two paths, one folder.
                var alias = Path.Combine(x.Temp.Path, "Alias");
                ReparseFolders.Junction(alias, Path.GetDirectoryName(x.Work));
                x.Settings.Current.Profiles[1].GroupsPath = Path.Combine(alias, "Groups");
                string work = Tree(x.Work);
                var info = x.Take();
                foreach (var group in Directory.GetDirectories(x.Work)) Directory.Delete(group, true);
                x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(Tree(x.Work), Is.EqualTo(work), "restored into an empty folder");
                x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(Tree(x.Work), Is.EqualTo(work), "restored over the same groups");
                Assert.That(x.Leftovers(), Is.Empty);
            }
        }

        [Test]
        public void Restore_RefusesAGroupsFolderInsideAnother()
        {
            using (var x = new Setup())
            {
                x.Settings.Current.Profiles[1].GroupsPath = Path.Combine(x.Work, "Inner");
                Setup.Pin(x.Work, @"Inner\01_House\001_Garden.lnk", "garden");
                var info = x.Take();
                // Everything lost is when somebody restores, and then no foreign folder gives it away.
                foreach (var group in Directory.GetDirectories(x.Work)) Directory.Delete(group, true);
                Assert.That(() => x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore)),
                    Throws.TypeOf<SnapshotException>().With.Message.Contains("is inside the groups folder of").And.Message.Contains("Nothing was changed"));
                Assert.That(x.Store.List().Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void Restore_TwoProfilesWithOneFolder_RestoresItOnce()
        {
            using (var x = new Setup())
            {
                x.Settings.Current.Profiles[1].GroupsPath = x.Work;
                string work = Tree(x.Work);
                var info = x.Take();
                Directory.Delete(Path.Combine(x.Work, "01_Projects"), true);
                x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(Tree(x.Work), Is.EqualTo(work));
                Assert.That(x.Recycled.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void Restore_APinAddedAfterTheSafetySnapshot_GoesToTheRecycleBin()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                bool added = false, recycled = false;
                x.Store.MoveFolder = (from, to) =>
                {
                    if (!added) { added = true; Setup.Pin(x.Work, @"02_Loose\002_Late.lnk", "late"); }
                    Directory.Move(from, to);
                };
                x.Store.Recycle = f => { recycled |= Tree(f).Contains("late"); Directory.Delete(f, true); };
                var result = x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(recycled, Is.True);
                Assert.That(result.NotRemoved, Is.Empty);
            }
        }

        [Test]
        public void Restore_NamesOldGroupsThatWouldNotGoToTheRecycleBin()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                x.Store.Recycle = f => { };
                var result = x.Store.Restore(info, null);
                Assert.That(result.NotRemoved.Select(Path.GetDirectoryName), Is.EqualTo(new[] { Path.GetDirectoryName(x.Work), Path.GetDirectoryName(x.Home) }));
                Assert.That(result.NotRemoved, Has.All.Matches<string>(Directory.Exists));
            }
        }

        [Test]
        public void Restore_WhenTheUndoFailsForTheSecondFolder_NamesThatOne()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                // Work takes six moves. Home's group is set aside by the seventh, and the eighth fails.
                int calls = 0;
                x.Store.MoveFolder = (from, to) =>
                {
                    calls++;
                    if (calls == 8 || calls == 9) throw new IOException("in use");
                    Directory.Move(from, to);
                };
                Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>()
                    .With.Message.Contains(x.Home + ".~old~").And.Message.Not.Contains(x.Work + ".~old~"));
                Assert.That(Tree(Directory.GetDirectories(Path.GetDirectoryName(x.Home), "*.~old~*").Single()), Does.Contain("garden"));
            }
        }

        [Test]
        public void Restore_WhenThePreparedGroupsVanish_PutsEverythingBack()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                string work = Tree(x.Work), home = Tree(x.Home);
                bool gone = false;
                x.Store.MoveFolder = (from, to) =>
                {
                    if (!gone) { gone = true; Directory.Delete(Directory.GetDirectories(Path.GetDirectoryName(x.Work), "*.~new~*").Single(), true); }
                    Directory.Move(from, to);
                };
                Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>().With.Message.Contains("nothing was changed"));
                Assert.That(Tree(x.Work), Is.EqualTo(work));
                Assert.That(Tree(x.Home), Is.EqualTo(home));
            }
        }

        [Test]
        public void Restore_RefusesTheTopOfADrive_AndAFolderAroundTheSnapshots()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                info.Profiles[1].GroupsPath = @"C:\";
                Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>().With.Message.Contains("top of a drive"));
                foreach (var path in new[] { Path.Combine(x.Temp.Path, "Data"), Path.Combine(x.Temp.Path, "Data", "Snapshots", "Groups") })
                {
                    info.Profiles[1].GroupsPath = path;
                    Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>().With.Message.Contains("inside each other"), path);
                }
            }
        }

        [Test]
        public void Restore_RefusesDamagedSettings_BeforeAnythingMoves()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                string work = Tree(x.Work);
                foreach (var bad in new[] { "{\"groupsPath\":\"C:\\\\Demo\",\"profiles\":[null]}", "{}", "not json" })
                {
                    File.WriteAllText(Path.Combine(info.Folder, "settings.json"), bad);
                    Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>().With.Message.Contains("could not be read"), bad);
                }
                Assert.That(Tree(x.Work), Is.EqualTo(work));
            }
        }

        [Test]
        public void Restore_IsRefusedOnceTheAppIsClosing()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                string work = Tree(x.Work);
                x.Store.Gate.Finish(TimeSpan.Zero, owed => Assert.That(owed, Is.Null));
                Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>().With.Message.Contains("closing"));
                Assert.That(Tree(x.Work), Is.EqualTo(work));
                Assert.That(x.Leftovers(), Is.Empty);
            }
        }

        [Test]
        public void RestoreGate_AnExitWaitsForTheMoves_AndTakesTheSettingsOnce()
        {
            using (var x = new Setup())
            using (var moving = new ManualResetEventSlim())
            {
                var info = x.Take();
                x.Store.MoveFolder = (from, to) => { moving.Set(); Thread.Sleep(20); Directory.Move(from, to); };
                var restore = Task.Run(() => x.Store.Restore(info, null));
                Assert.That(moving.Wait(5000), Is.True);
                AppSettings owed = null;
                x.Store.Gate.Finish(TimeSpan.FromSeconds(10), s => owed = s);
                Assert.That(owed, Is.Not.Null, "the exit waited, and applies the settings itself");
                restore.Wait(5000);
                Assert.That(owed, Is.SameAs(restore.Result.Settings));
                Assert.That(x.Store.Gate.TakeOwed(), Is.Null, "the restore's own callback gets nothing");
            }
        }

        [Test]
        public void RestoreGate_SavesTheSettingsBeforeItWaitsForTheTidying()
        {
            using (var x = new Setup())
            using (var tidying = new ManualResetEventSlim())
            using (var go = new ManualResetEventSlim())
            {
                var info = x.Take();
                // Only the save lets the recycling go on. An exit that waits for the recycling first leaves
                // it waiting in vain, for 3 seconds each time (#407).
                int recycled = 0, inVain = 0;
                x.Store.Recycle = f => { tidying.Set(); if (!go.Wait(3000)) inVain++; recycled++; Directory.Delete(f, true); };
                var restore = Task.Run(() => x.Store.Restore(info, null));
                Assert.That(tidying.Wait(5000), Is.True);

                AppSettings saved = null;
                x.Store.Gate.Finish(TimeSpan.FromSeconds(30), s => { saved = s; go.Set(); });
                Assert.That(saved, Is.Not.Null);
                Assert.That(recycled, Is.EqualTo(2), "the exit then waited for the recycling");
                Assert.That(inVain, Is.EqualTo(0), "the settings were saved while the recycling went on");
                Assert.That(x.Leftovers(), Is.Empty);
                Assert.That(restore.Wait(5000), Is.True);
            }
        }

        [Test]
        public void RestoreGate_MovesThatEndDuringTheSave_StillGetTheirSettingsSaved()
        {
            using (var x = new Setup())
            using (var moving = new ManualResetEventSlim())
            using (var go = new ManualResetEventSlim())
            {
                var info = x.Take();
                x.Store.MoveFolder = (from, to) => { moving.Set(); go.Wait(20000); Directory.Move(from, to); };
                var restore = Task.Run(() => x.Store.Restore(info, null));
                Assert.That(moving.Wait(5000), Is.True);

                // The first save runs because the wait for the moves timed out. The moves end while it runs.
                var saved = new List<AppSettings>();
                x.Store.Gate.Finish(TimeSpan.FromMilliseconds(100), s => { saved.Add(s); go.Set(); restore.Wait(10000); });
                Assert.That(saved.Count, Is.EqualTo(2));
                Assert.That(saved[0], Is.Null);
                Assert.That(saved[1], Is.Not.Null.And.SameAs(restore.Result.Settings));
            }
        }

        [Test]
        public void RestoreGate_ARecyclingThatHangs_HoldsAnExitOnlyUntilTheTimeout()
        {
            using (var x = new Setup())
            using (var tidying = new ManualResetEventSlim())
            using (var go = new ManualResetEventSlim())
            {
                var info = x.Take();
                x.Store.Recycle = f => { tidying.Set(); go.Wait(20000); Directory.Delete(f, true); };
                var restore = Task.Run(() => x.Store.Restore(info, null));
                Assert.That(tidying.Wait(5000), Is.True);
                int saves = 0;
                x.Store.Gate.Finish(TimeSpan.FromMilliseconds(200), s => { if (s != null) saves++; });
                x.Store.Gate.Finish(TimeSpan.Zero, s => { if (s != null) saves++; });
                Assert.That(saves, Is.EqualTo(1), "a sign-out and the exit after it save the restored settings once");
                Assert.That(x.Leftovers(), Is.Not.Empty, "the exit did not wait for the end");
                go.Set();
                Assert.That(restore.Wait(5000), Is.True);
            }
        }

        [Test]
        public void RecycleOnly_LeavesAFolderThatTheShellWouldDeleteForGood()
        {
            using (var x = new Setup())
            {
                // Nothing here reaches the shell: the long one is refused first, and the short one is only asked about.
                Assert.That(GroupStore.HasPathTooLongToRecycle(x.Work), Is.False);
                Assert.That(GroupStore.HasPathTooLongToRecycle(Path.Combine(x.Temp.Path, "missing")), Is.False);
                var folder = Path.Combine(x.Temp.Path, "Long");
                var tab = Path.Combine(folder, "01_" + new string('t', 100));
                var pin = Path.Combine(tab, new string('p', 260 - tab.Length - 1 - 4) + ".lnk");
                Assert.That(pin.Length, Is.EqualTo(260));
                Directory.CreateDirectory(tab);
                File.WriteAllText(SnapshotStore.Long(pin), "far");
                Assert.That(GroupStore.HasPathTooLongToRecycle(folder), Is.True);
                GroupStore.RecycleOnly(folder);
                Assert.That(File.Exists(SnapshotStore.Long(pin)), Is.True);
                File.Delete(SnapshotStore.Long(pin));
            }
        }

        [Test]
        public void ASnapshotNeverFallsBackToDeleting()
        {
            using (var x = new Setup())
            {
                Assert.That(new SnapshotStore(x.Temp.Path).Recycle, Is.EqualTo((Action<string>)GroupStore.RecycleOnly));
                var info = x.Take();
                x.Store.Recycle = f => { };   // the shell refused
                Assert.That(() => x.Store.Delete(info), Throws.TypeOf<SnapshotException>().With.Message.Contains(info.Folder));
                Assert.That(x.Store.List().Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void HasSetAside_FindsWhatACutShortRestoreLeft()
        {
            using (var x = new Setup())
            {
                Assert.That(SnapshotStore.HasSetAside(x.Work), Is.False);
                Directory.CreateDirectory(x.Work + ".~old~abc-0");
                Assert.That(SnapshotStore.HasSetAside(x.Work + "\\"), Is.True);
                Assert.That(SnapshotStore.HasSetAside(x.Home), Is.False);
                Assert.That(SnapshotStore.HasSetAside(@"C:\"), Is.False);
            }
        }

        [Test]
        public void Restore_LeavesAProfileAloneWhenItsGroupsWereNotSaved()
        {
            using (var x = new Setup())
            {
                x.Store.Probe = p => p == x.Home ? SnapshotStore.FolderAnswer.NoAnswer : SnapshotStore.FolderAnswer.There;
                var info = x.Take();
                Setup.Pin(x.Home, @"02_Later\01_Main\001_Echo.lnk", "echo");
                string home = Tree(x.Home);
                var result = x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(result.LeftAlone, Is.EqualTo(new[] { "Home" }));
                Assert.That(Tree(x.Home), Is.EqualTo(home));
            }
        }

        [Test]
        public void Restore_MakesAGroupsFolderThatIsGone()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                string home = Tree(x.Home);
                Directory.Delete(Path.GetDirectoryName(x.Home), true);
                x.Store.Restore(info, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(Tree(x.Home), Is.EqualTo(home));
            }
        }

        [Test]
        public void Restore_RefusesANewerFormat_AndASnapshotThatIsGone()
        {
            using (var x = new Setup())
            {
                var info = x.Take();
                info.Format = SnapshotInfo.CurrentFormat + 1;
                Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>().With.Message.Contains("newer version"));
                info.Format = 1;
                Directory.Delete(info.Folder, true);
                Assert.That(() => x.Store.Restore(info, null), Throws.TypeOf<SnapshotException>().With.Message.Contains("no longer there"));
            }
        }

        [Test]
        public void Restore_KeepsTheRestoredOldestAutomaticSnapshot()
        {
            using (var x = new Setup())
            {
                var oldest = x.Take(null, SnapshotInfo.BeforeUpdate);
                for (int i = 0; i < 12; i++) x.Take(null, SnapshotInfo.BeforeImport);
                x.Now = x.Now.AddMinutes(1);
                x.Store.Restore(oldest, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(x.Store.List().Any(i => i.Folder == oldest.Folder), Is.True);
                Assert.That(x.Store.List().Count, Is.EqualTo(11), "the newest ten, the safety one among them, and the restored one");
            }
        }

        // ---- the settings half -----------------------------------------------

        [Test]
        public void ApplySnapshot_KeepsPasswordsOfTheSameDrive_AndNamesTheOthers()
        {
            using (var x = new Setup())
            {
                Func<string, string, SshProfile> drive = (host, password) => new SshProfile { Name = host, Hostname = host, Username = "demo", AuthMethod = "password", Password = password };
                x.Settings.Current.SshProfiles = new List<SshProfile> { drive("one.example.com", "invented-1"), drive("two.example.com", "invented-2") };
                var info = x.Take();
                x.Settings.Current.SshProfiles.RemoveAt(1);
                x.Settings.Current.RecentClearedTicks = 500;
                x.Settings.Current.LastUpdateCheckUtc = "2026-12-24T10:00:00Z";
                x.Settings.Current.UpdateNoticeVersion = "9.9.9";
                var missing = x.Settings.ApplySnapshot(x.Store.Restore(info, null).Settings);
                Assert.That(x.Settings.Current.SshProfiles.Select(d => d.Password), Is.EqualTo(new[] { "invented-1", "" }));
                Assert.That(missing, Is.EqualTo(new[] { "two.example.com" }));
                Assert.That(x.Settings.Current.RecentClearedTicks, Is.EqualTo(500), "cleared folders stay cleared");
                Assert.That(x.Settings.Current.UpdateNoticeVersion, Is.EqualTo("9.9.9"));
                Assert.That(x.Settings.Current.LastUpdateCheckUtc, Is.EqualTo("2026-12-24T10:00:00Z"));
            }
        }

        [Test]
        public void ApplySnapshot_NeverSendsAPasswordToAnotherPortOrUser()
        {
            using (var x = new Setup())
            {
                Func<string, int, string, SshProfile> drive = (name, port, user) => new SshProfile { Name = name, Hostname = "one.example.com", Port = port, Username = user, AuthMethod = "password", Password = "invented" };
                x.Settings.Current.SshProfiles = new List<SshProfile> { drive("same", 22, "demo"), drive("port", 2222, "demo"), drive("user", 22, "other") };
                var info = x.Take();
                x.Settings.Current.SshProfiles.RemoveRange(1, 2);
                var missing = x.Settings.ApplySnapshot(x.Store.Restore(info, null).Settings);
                Assert.That(missing, Is.EqualTo(new[] { "port", "user" }));
                Assert.That(x.Settings.Current.SshProfiles.Select(d => d.Password), Is.EqualTo(new[] { "invented", "", "" }));
            }
        }

        [Test]
        public void ApplySnapshot_KeepsCustomCommandsOn_AndAnImportTurnsThemOff()
        {
            using (var x = new Setup())
            {
                string id = CustomCommandTemplate.IdPrefix + "a";
                var s = x.Settings.Current;
                s.CustomCommands = new List<CustomCommand> { new CustomCommand { Id = id, Name = "A", Template = "calc" } };
                s.Normalize();
                s.QuickActions.Single(a => a.Id == id).Enabled = true;
                var info = x.Take();
                var file = Path.Combine(x.Temp.Path, "export.json");
                x.Settings.ExportTo(file);
                x.Settings.ApplySnapshot(x.Store.Restore(info, null).Settings);
                Assert.That(x.Settings.Current.QuickActions.Single(a => a.Id == id).Enabled, Is.True);
                Assert.That(x.Settings.ImportFrom(file), Is.True);
                Assert.That(x.Settings.Current.QuickActions.Single(a => a.Id == id).Enabled, Is.False);
            }
        }

        [Test]
        public void ApplySnapshotAndImport_SayThatTheSettingsWereReplaced_UnlessQuiet()
        {
            using (var x = new Setup())
            {
                int replaced = 0, changed = 0;
                x.Settings.Replaced += (s, e) => replaced++;
                x.Settings.Changed += (s, e) => changed++;
                var info = x.Take();
                x.Settings.ApplySnapshot(x.Store.Restore(info, null).Settings);
                Assert.That(new[] { replaced, changed }, Is.EqualTo(new[] { 1, 1 }));
                x.Settings.Current.SidebarWidthPx = 210;
                x.Settings.ApplySnapshot(x.Store.Restore(info, null).Settings, quiet: true);
                Assert.That(new[] { replaced, changed }, Is.EqualTo(new[] { 1, 1 }));
                x.Settings.Flush();
                var again = new SettingsStore(Path.Combine(x.Temp.Path, "Data"));
                again.Load();
                Assert.That(again.Current.SidebarWidthPx, Is.EqualTo(300), "still written at an exit");
                var file = Path.Combine(x.Temp.Path, "export.json");
                x.Settings.ExportTo(file);
                x.Settings.ProfilesChanged += (s, e) => { throw new InvalidOperationException("a handler"); };
                Assert.That(x.Settings.ImportFrom(file), Is.True, "the import has happened by then");
            }
        }

        [Test]
        public void ImportFrom_ADamagedFile_ChangesNothing()
        {
            using (var x = new Setup())
            {
                var file = Path.Combine(x.Temp.Path, "import.json");
                var before = x.Settings.Current;
                string error;
                File.WriteAllText(file, "{\"groupsPath\":\"C:\\\\Demo\",\"profiles\":[null]}");
                Assert.That(SettingsStore.CanImport(file, out error), Is.False);
                Assert.That(x.Settings.ImportFrom(file), Is.False);
                Assert.That(x.Settings.Current, Is.SameAs(before));
            }
        }

        [Test]
        public void SaveBeforeImport_KeepsTheSetupFirst_AndStopsWhenItCannot()
        {
            using (var x = new Setup())
            {
                var file = Path.Combine(x.Temp.Path, "import.json");
                File.WriteAllText(file, "{}");
                Assert.That(BackupPage.SaveBeforeImport(x.Store, file, x.Request(null, SnapshotInfo.BeforeImport)), Is.EqualTo(SettingsStore.NotSettingsMessage));
                Assert.That(x.Store.List(), Is.Empty, "a file that cannot be imported leaves no snapshot");

                x.Settings.ExportTo(file);
                for (int i = 0; i < 10; i++) x.Take(null, SnapshotInfo.BeforeImport);
                x.Now = x.Now.AddMinutes(1);
                Assert.That(BackupPage.SaveBeforeImport(x.Store, file, x.Request(null, SnapshotInfo.BeforeImport)), Is.Null);
                Assert.That(x.Store.List().Count, Is.EqualTo(10), "and the oldest one went");
                Assert.That(x.Store.List()[0].CreatedUtc, Is.EqualTo(x.Now));

                x.Settings.Current.Profiles[1].GroupsPath = x.Temp.Path;   // the Snapshots folder is inside it
                Assert.That(BackupPage.SaveBeforeImport(x.Store, file, x.Request(null, SnapshotInfo.BeforeImport)), Does.StartWith("Your current setup could not be saved first."));
            }
        }

        [Test]
        public void ImportFrom_RefusesOtherJson_AndSkipsAByteOrderMark()
        {
            using (var x = new Setup())
            {
                var file = Path.Combine(x.Temp.Path, "import.json");
                string error;
                foreach (var other in new[] { "{}", "[]", "{\"name\":\"demo\",\"nested\":{\"groupsPath\":\"x\"}}", "{\"groupsPath\":5}" })
                {
                    File.WriteAllText(file, other);
                    Assert.That(SettingsStore.CanImport(file, out error), Is.False, other);
                    Assert.That(error, Is.EqualTo(SettingsStore.NotSettingsMessage), other);
                    Assert.That(x.Settings.ImportFrom(file), Is.False, other);
                    Assert.That(x.Settings.Current.SidebarWidthPx, Is.EqualTo(300));
                }
                x.Settings.ExportTo(file);
                File.WriteAllText(file, File.ReadAllText(file), new UTF8Encoding(true));
                x.Settings.Current.SidebarWidthPx = 200;
                Assert.That(SettingsStore.CanImport(file, out error), Is.True);
                Assert.That(error, Is.Null);
                Assert.That(x.Settings.ImportFrom(file), Is.True);
                Assert.That(x.Settings.Current.SidebarWidthPx, Is.EqualTo(300));
            }
        }

        // ---- the first start of a version ------------------------------------

        [Test]
        public void FirstStart_TakesOnePerVersion_WithNoPassword()
        {
            using (var x = new Setup())
            {
                x.Settings.Current.SshProfiles = new List<SshProfile> { new SshProfile { Hostname = "demo.example.com", AuthMethod = "password", Password = "invented-secret" } };
                x.Settings.Save();
                var again = new SettingsStore(Path.Combine(x.Temp.Path, "Data"));
                again.Load();
                var bytes = again.TakeLoadedBytes();
                Assert.That(again.TakeLoadedBytes(), Is.Null, "kept once");

                x.Store.FirstStart(bytes, "4.10.0");
                x.Store.FirstStart(bytes, "4.10.0");
                var info = x.Store.List().Single();
                Assert.That(info.Reason, Is.EqualTo(SnapshotInfo.BeforeUpdate));
                Assert.That(info.AppVersion, Is.EqualTo("4.10.0"));
                Assert.That(info.Profiles[0].Pins, Is.EqualTo(3));
                Assert.That(File.ReadAllText(Path.Combine(info.Folder, "settings.json")), Does.Not.Contain("invented-secret"));
                x.Store.FirstStart(bytes, "4.11.0");
                Assert.That(x.Store.List().Count, Is.EqualTo(2));
            }
        }

        [Test]
        public void FirstStart_KeepsTenAutomaticOnes()
        {
            using (var x = new Setup())
            {
                for (int i = 0; i < 10; i++) x.Take(null, SnapshotInfo.BeforeImport);
                x.Now = x.Now.AddMinutes(1);
                x.Store.FirstStart(File.ReadAllBytes(Path.Combine(x.Temp.Path, "Data", "settings.json")), "4.10.0");
                Assert.That(x.Store.List().Count, Is.EqualTo(10));
                Assert.That(x.Store.List()[0].Reason, Is.EqualTo(SnapshotInfo.BeforeUpdate));
            }
        }

        [Test]
        public void FirstStart_ANewSetup_OnlyRemembersTheVersion()
        {
            using (var x = new Setup())
            {
                x.Store.FirstStart(null, "4.10.0");
                Assert.That(x.Store.List(), Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(x.Temp.Path, "Data", "Snapshots", "version.txt")), Is.EqualTo("4.10.0"));
                Assert.That(x.Errors, Is.Empty);
            }
        }
    }
}
