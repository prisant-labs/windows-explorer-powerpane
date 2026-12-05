using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers GroupStore.RecoverTemps: a temporary name is renamed to "Recovered" only when a later
    /// scan, at least TempGrace after the first sighting, still finds it. The pin picker runs as its own
    /// process, so a scan there could otherwise rename a reorder still running in the tray (#338). The
    /// clock is passed in, so no test waits. Every file lives in the test's own temporary folder.
    /// </summary>
    [TestFixture]
    public class RecoverTempsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        private sealed class World : IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly string Root, Group, Tab;
            public readonly Dictionary<string, DateTime> Seen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

            public World()
            {
                Root = Path.Combine(Temp.Path, "Groups");
                Group = Path.Combine(Root, "01_Alpha");
                Tab = Path.Combine(Group, "01_Main");
                Directory.CreateDirectory(Tab);
            }

            public string File(string dir, string name)
            {
                var path = Path.Combine(dir, name);
                System.IO.File.WriteAllText(path, "");
                return path;
            }

            public string Dir(string parent, string name)
            {
                var path = Path.Combine(parent, name);
                Directory.CreateDirectory(path);
                return path;
            }

            public bool Pass(DateTime now) { return GroupStore.RecoverTemps(Root, Seen, now); }

            public void Dispose() { Temp.Dispose(); }
        }

        private static string[] Names(string dir)
        {
            return Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void FirstPass_RenamesNothing_AndReportsAWait()
        {
            using (var w = new World())
            {
                w.Dir(w.Root, "~ord~group");
                w.Dir(w.Group, "~ord~tab");
                w.File(w.Tab, "~ord~pin.lnk");
                w.File(w.Tab, "~new~pin.lnk");

                Assert.That(w.Pass(T0), Is.True);

                Assert.That(Names(w.Root), Is.EqualTo(new[] { "01_Alpha", "~ord~group" }));
                Assert.That(Names(w.Group), Is.EqualTo(new[] { "01_Main", "~ord~tab" }));
                Assert.That(Names(w.Tab), Is.EqualTo(new[] { "~new~pin.lnk", "~ord~pin.lnk" }));
                Assert.That(w.Seen.Count, Is.EqualTo(4));
            }
        }

        [Test]
        public void LaterPass_BeforeTheGrace_StillRenamesNothing()
        {
            using (var w = new World())
            {
                w.File(w.Tab, "~ord~pin.lnk");
                w.Pass(T0);

                Assert.That(w.Pass(T0 + GroupStore.TempGrace - TimeSpan.FromMilliseconds(1)), Is.True);

                Assert.That(Names(w.Tab), Is.EqualTo(new[] { "~ord~pin.lnk" }));
            }
        }

        [Test]
        public void LaterPass_AtTheGrace_RecoversEveryKind()
        {
            using (var w = new World())
            {
                w.Dir(w.Root, "~ord~group");
                w.Dir(w.Group, "~ord~tab");
                w.File(w.Tab, "~ord~pin.lnk");
                w.File(w.Tab, "~new~pin.lnk");
                w.Pass(T0);

                Assert.That(w.Pass(T0 + GroupStore.TempGrace), Is.False);

                Assert.That(Names(w.Root), Is.EqualTo(new[] { "01_Alpha", "99_Recovered" }));
                Assert.That(Names(w.Group), Is.EqualTo(new[] { "01_Main", "99_Recovered" }));
                Assert.That(Names(w.Tab), Is.EqualTo(new[] { "999_Recovered (2).lnk", "999_Recovered.lnk" }));
                Assert.That(w.Seen, Is.Empty);
            }
        }

        [Test]
        public void ANameThatFinishedItsRename_IsForgotten()
        {
            // The common case: another process's reorder finished between two scans.
            using (var w = new World())
            {
                var temp = w.File(w.Tab, "~ord~pin.lnk");
                w.Pass(T0);
                File.Move(temp, Path.Combine(w.Tab, "001_Apollo.lnk"));

                Assert.That(w.Pass(T0 + GroupStore.TempGrace), Is.False);

                Assert.That(Names(w.Tab), Is.EqualTo(new[] { "001_Apollo.lnk" }));
                Assert.That(w.Seen, Is.Empty);
            }
        }

        [Test]
        public void ANewNameAfterTheGrace_StartsItsOwnWait()
        {
            // The grace counts from when a scan first saw each name, not from the first scan.
            using (var w = new World())
            {
                w.File(w.Tab, "~ord~first.lnk");
                w.Pass(T0);
                w.File(w.Tab, "~ord~second.lnk");

                Assert.That(w.Pass(T0 + GroupStore.TempGrace), Is.True);

                Assert.That(Names(w.Tab), Is.EqualTo(new[] { "999_Recovered.lnk", "~ord~second.lnk" }));
            }
        }

        [Test]
        public void ARenameThatFails_IsRetriedLater_ButDoesNotAskForARecheck()
        {
            // A name that stays locked would otherwise rescan every pin every few seconds.
            using (var w = new World())
            {
                var temp = w.File(w.Tab, "~ord~pin.lnk");
                w.Pass(T0);

                using (new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.That(w.Pass(T0 + GroupStore.TempGrace), Is.False);
                    Assert.That(Names(w.Tab), Is.EqualTo(new[] { "~ord~pin.lnk" }));
                }

                Assert.That(w.Pass(T0 + GroupStore.TempGrace + GroupStore.TempGrace), Is.False);
                Assert.That(Names(w.Tab), Is.EqualTo(new[] { "999_Recovered.lnk" }));
            }
        }

        [Test]
        public void AFolderWithNoTemporaryNames_ReportsNoWait()
        {
            using (var w = new World())
            {
                w.File(w.Tab, "001_Apollo.lnk");

                Assert.That(w.Pass(T0), Is.False);
                Assert.That(w.Seen, Is.Empty);
            }
        }

        [Test]
        public void IsTempName_MatchesOnlyTheTwoPrefixes()
        {
            Assert.That(GroupStore.IsTempName("~ord~0123abc"), Is.True);
            Assert.That(GroupStore.IsTempName("~NEW~0123abc.lnk"), Is.True);
            Assert.That(GroupStore.IsTempName("001_~ord~ ideas.lnk"), Is.False);
            Assert.That(GroupStore.IsTempName("~orders"), Is.False);
            Assert.That(GroupStore.IsTempName(null), Is.False);
        }
    }
}
