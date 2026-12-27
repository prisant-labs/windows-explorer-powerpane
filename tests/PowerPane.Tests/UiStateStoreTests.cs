using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers UiStateStore, the state behind UiState. Toggles update memory at once and the file is
    /// written by a coalesced pass on a lane of its own (#359). Every test points the store at its own
    /// temp directory and collects errors instead of logging them.
    /// </summary>
    [TestFixture]
    public class UiStateStoreTests
    {
        private string _dir;
        private string _file;
        private List<string> _errors;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "PowerPaneUiState-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _file = Path.Combine(_dir, "uistate.txt");
            _errors = new List<string>();
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private UiStateStore Make(Action<Action> post, string file = null)
        {
            return new UiStateStore(file ?? _file, @"C:\Demo\AppData", post, (m, e) => _errors.Add(m));
        }

        [Test]
        public void SetExpanded_UpdatesMemoryAtOnce_BeforeAnyWrite()
        {
            var posted = new List<Action>();
            var store = Make(posted.Add);

            store.SetExpanded("section:demo", false);

            Assert.That(store.GetExpanded("section:demo", true), Is.False);
            Assert.That(File.Exists(_file), Is.False);
        }

        [Test]
        public void RapidToggles_QueueOnePass_AndTheLastOneLandsOnDisk()
        {
            var posted = new List<Action>();
            var store = Make(posted.Add);

            store.SetExpanded("section:demo", false);
            store.SetExpanded("section:demo", true);
            store.SetExpanded("section:demo", false);
            Assert.That(posted.Count, Is.EqualTo(1));
            posted[0]();

            CollectionAssert.AreEqual(new[] { "section:demo|0" }, File.ReadAllLines(_file));
            Assert.That(File.Exists(_file + ".tmp"), Is.False);
        }

        private static KeyValuePair<string, string> Move(string from, string to)
        {
            return new KeyValuePair<string, string>(from, to);
        }

        [Test]
        public void MoveKeys_SwapsTwoEntries_AndWritesOnce()
        {
            var posted = new List<Action>();
            var store = Make(posted.Add);
            store.SetExpanded("group:01_Projects", false);
            store.SetExpanded("group:02_Projects", true);
            posted[0]();
            posted.Clear();

            store.MoveKeys(new[] { Move("group:01_Projects", "group:02_Projects"), Move("group:02_Projects", "group:01_Projects") });

            Assert.That(store.GetExpanded("group:02_Projects", true), Is.False);
            Assert.That(store.GetExpanded("group:01_Projects", false), Is.True);
            Assert.That(posted.Count, Is.EqualTo(1));
            posted[0]();
            CollectionAssert.AreEquivalent(new[] { "group:01_Projects|1", "group:02_Projects|0" }, File.ReadAllLines(_file));
        }

        [Test]
        public void MoveKeys_AGroupWithNoEntry_DoesNotTakeOverAnOldOne()
        {
            var store = Make(null);
            store.SetExpanded("group:03_Projects copy", false);   // left by a group deleted since

            store.MoveKeys(new[] { Move("group:05_Projects copy", "group:03_Projects copy") });

            Assert.That(store.GetExpanded("group:03_Projects copy", true), Is.True);
        }

        [Test]
        public void MoveKeys_WithNothingToMove_WritesNothing()
        {
            var posted = new List<Action>();
            var store = Make(posted.Add);

            store.MoveKeys(new[] { Move("group:01_Projects", "group:01_Projects"), Move("group:02_Archive", "group:03_Archive") });

            Assert.That(posted, Is.Empty);
        }

        [Test]
        public void ToggleDuringAWrite_SchedulesAnotherPass()
        {
            var posted = new List<Action>();
            var store = Make(posted.Add);
            store.SetExpanded("a", true);
            posted[0]();

            store.SetExpanded("b", false);
            Assert.That(posted.Count, Is.EqualTo(2));
            posted[1]();

            var lines = new List<string>(File.ReadAllLines(_file));
            CollectionAssert.AreEquivalent(new[] { "a|1", "b|0" }, lines);
        }

        [Test]
        public void Flush_ReturnsOnceTheWriteIsOnDisk()
        {
            var lane = new WorkLane("UiStateStoreTest", (m, e) => _errors.Add(m));
            var store = Make(work => lane.Post("test-job", work));

            store.SetExpanded("section:demo", false);

            Assert.That(store.Flush(TimeSpan.FromSeconds(10)), Is.True);
            CollectionAssert.AreEqual(new[] { "section:demo|0" }, File.ReadAllLines(_file));
            Assert.That(_errors, Is.Empty);
        }

        [Test]
        public void Flush_WithNothingPending_ReturnsAtOnce()
        {
            var store = Make(a => { });
            Assert.That(store.Flush(TimeSpan.Zero), Is.True);
        }

        [Test]
        public void Flush_WhenTheWriteNeverRuns_LogsAndReturnsFalse()
        {
            var store = Make(a => { });
            store.SetExpanded("section:demo", false);

            Assert.That(store.Flush(TimeSpan.FromMilliseconds(50)), Is.False);
            Assert.That(_errors.Count, Is.EqualTo(1));
        }

        [Test]
        public void UnwritableTarget_LogsThroughOnError_AndFlushStillReturns()
        {
            // A file where the folder should be makes CreateDirectory fail.
            var blocker = Path.Combine(_dir, "blocker");
            File.WriteAllText(blocker, "x");
            var store = Make(null, Path.Combine(blocker, "uistate.txt"));

            store.SetExpanded("section:demo", false);

            Assert.That(_errors, Has.Member("uistate save"));
            Assert.That(store.Flush(TimeSpan.Zero), Is.True);
            Assert.That(store.GetExpanded("section:demo", true), Is.False);
        }

        [Test]
        public void NewStore_ReadsWhatTheLastOneWrote()
        {
            var first = Make(null);
            first.SetExpanded("section:demo", false);

            var second = Make(null);

            Assert.That(second.GetExpanded("section:demo", true), Is.False);
        }
    }
}
