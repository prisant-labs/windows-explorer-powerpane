using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;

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
                    OnError = (m, ex) => Errors.Add(m)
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
                Assert.That(x.Recycled, Is.Empty, "the safety snapshot holds the old groups");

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
                for (int i = 0; i < 9; i++) x.Take(null, SnapshotInfo.BeforeImport);
                x.Now = x.Now.AddMinutes(1);
                x.Store.Restore(oldest, x.Request(null, SnapshotInfo.BeforeRestore));
                Assert.That(x.Store.List().Any(i => i.Folder == oldest.Folder), Is.True);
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
                x.Settings.Current.UpdateNoticeVersion = "9.9.9";
                var missing = x.Settings.ApplySnapshot(x.Store.Restore(info, null).Settings);
                Assert.That(x.Settings.Current.SshProfiles.Select(d => d.Password), Is.EqualTo(new[] { "invented-1", "" }));
                Assert.That(missing, Is.EqualTo(new[] { "two.example.com" }));
                Assert.That(x.Settings.Current.RecentClearedTicks, Is.EqualTo(500), "cleared folders stay cleared");
                Assert.That(x.Settings.Current.UpdateNoticeVersion, Is.EqualTo("9.9.9"));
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
