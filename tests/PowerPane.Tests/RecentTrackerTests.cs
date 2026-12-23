using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using PowerPane.Explorer;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers ShouldQuery, the gate that lets a Recent poll tick skip the cross-process COM query when
    /// the Explorer window in front has not visibly changed (#39), and the query job itself (#374). No
    /// window is needed. The window handles are invented, and each test takes its own, because the folder
    /// history they reach is static.
    /// </summary>
    [TestFixture]
    public class RecentTrackerTests
    {
        [Test]
        public void ShouldQuery_NothingChanged_Skips()
        {
            Assert.That(RecentTracker.ShouldQuery(true, true, true, 2000), Is.False);
        }

        [Test]
        public void ShouldQuery_TitleChanged_Queries()
        {
            // An in-window navigation changes the title to the new folder's name.
            Assert.That(RecentTracker.ShouldQuery(true, true, false, 2000), Is.True);
        }

        [Test]
        public void ShouldQuery_FrontTabChanged_Queries()
        {
            // Switching tabs can keep the title, for example two tabs on folders with the same name.
            Assert.That(RecentTracker.ShouldQuery(true, false, true, 2000), Is.True);
        }

        [Test]
        public void ShouldQuery_OtherWindow_Queries()
        {
            Assert.That(RecentTracker.ShouldQuery(false, true, true, 2000), Is.True);
        }

        [Test]
        public void ShouldQuery_RefreshDue_Queries()
        {
            // Catches a move between two folders with the same name, which leaves the title unchanged.
            Assert.That(RecentTracker.ShouldQuery(true, true, true, RecentTracker.RefreshMs), Is.True);
        }

        [Test]
        public void ShouldQuery_ClockWentBackwards_Queries()
        {
            Assert.That(RecentTracker.ShouldQuery(true, true, true, -1), Is.True);
        }

        // The query job (#374).

        /// <summary>A tracker whose posted jobs wait here until the test runs them.</summary>
        private sealed class Harness
        {
            public readonly List<Action> Posted = new List<Action>();
            public readonly List<string> Recorded = new List<string>();
            public readonly List<Exception> Errors = new List<Exception>();
            public Func<IntPtr, string> Read = window => null;
            public int Reads;
            public readonly RecentTracker Tracker;

            public Harness()
            {
                Tracker = new RecentTracker(Posted.Add, window => { Reads++; return Read(window); },
                    Recorded.Add, (message, ex) => Errors.Add(ex));
            }

            /// <summary>Runs the one job posted since the last call.</summary>
            public void RunQuery()
            {
                Assert.That(Posted.Count, Is.EqualTo(1));
                var job = Posted[0];
                Posted.Clear();
                job();
            }
        }

        [Test]
        public void DefaultPost_RunsOnTheQueryLane()
        {
            // The delegate the app uses. On the general lane, a slow Explorer held up everything else there.
            string thread = null;
            var done = new ManualResetEventSlim();

            RecentTracker.DefaultPost(() => { thread = Thread.CurrentThread.Name; done.Set(); });

            Assert.That(done.Wait(5000), Is.True);
            Assert.That(thread, Is.EqualTo("PowerPaneExplorerQuery"));
        }

        [Test]
        public void BeginQuery_PostsAndReadsNothingInline()
        {
            var h = new Harness();

            h.Tracker.BeginQuery(new IntPtr(0x7E5801));

            Assert.That(h.Posted.Count, Is.EqualTo(1));
            Assert.That(h.Reads, Is.EqualTo(0));
            Assert.That(h.Tracker.Busy, Is.True);
        }

        [Test]
        public void BeginQuery_OvertakenAnswer_IsDroppedAndAskedAgain()
        {
            // The window moves while Explorer is still answering, and the listener reports the move.
            var window = new IntPtr(0x7E5802);
            WindowFolderHistory.Record(window, @"C:\Demo\Old");
            var h = new Harness { Read = w => @"C:\Demo\Old" };
            h.Tracker.BeginQuery(window);
            WindowFolderHistory.Record(window, @"C:\Demo\New");

            h.RunQuery();

            Assert.That(WindowFolderHistory.Recent(window), Is.EqualTo(new[] { @"C:\Demo\New", @"C:\Demo\Old" }));
            Assert.That(h.Recorded, Is.Empty);
            Assert.That(h.Tracker.AskAgain, Is.True);
            Assert.That(h.Tracker.Busy, Is.False);

            // An answer that already names the newest folder is current, whoever recorded it first. The
            // listener writes only the history, never Recent, so this answer must still reach Recent.
            var other = new IntPtr(0x7E5803);
            WindowFolderHistory.Record(other, @"C:\Demo\Old");
            var again = new Harness { Read = w => @"C:\Demo\New" };
            again.Tracker.BeginQuery(other);
            WindowFolderHistory.Record(other, @"C:\Demo\New");

            again.RunQuery();

            Assert.That(again.Recorded, Is.EqualTo(new[] { @"C:\Demo\New" }));
            Assert.That(again.Tracker.AskAgain, Is.False);
        }

        [Test]
        public void PollDue_AfterADroppedAnswer_AsksOnceMore()
        {
            var window = new IntPtr(0x7E5806);
            WindowFolderHistory.Record(window, @"C:\Demo\Old");
            var h = new Harness { Read = w => @"C:\Demo\Old" };
            h.Tracker.BeginQuery(window);
            WindowFolderHistory.Record(window, @"C:\Demo\New");
            Assert.That(h.Tracker.PollDue(true, true, true, 2000), Is.False, "before an answer is dropped");

            h.RunQuery();

            Assert.That(h.Tracker.PollDue(true, true, true, 2000), Is.True,
                "nothing visible changed, but the answer was dropped");

            // The next query clears the request before it goes out. Left set, every tick would ask Explorer
            // again for as long as PowerPane runs, which is the traffic #39 removed.
            h.Tracker.BeginQuery(window);

            Assert.That(h.Tracker.AskAgain, Is.False);
            Assert.That(h.Tracker.PollDue(true, true, true, 2000), Is.False);
        }

        [Test]
        public void BeginQuery_CurrentAnswer_IsRecorded()
        {
            var window = new IntPtr(0x7E5804);
            var h = new Harness { Read = w => @"C:\Demo\Projects" };

            h.Tracker.BeginQuery(window);
            h.RunQuery();
            h.Tracker.BeginQuery(window);
            h.RunQuery();

            Assert.That(h.Recorded, Is.EqualTo(new[] { @"C:\Demo\Projects" }), "a repeat is not recorded again");
            Assert.That(WindowFolderHistory.Recent(window), Is.EqualTo(new[] { @"C:\Demo\Projects" }));
            Assert.That(h.Tracker.AskAgain, Is.False);
            Assert.That(h.Tracker.Busy, Is.False);
        }

        [Test]
        public void BeginQuery_Failure_AllowsTheNextQuery()
        {
            var window = new IntPtr(0x7E5805);
            var h = new Harness { Read = w => { throw new InvalidOperationException("expected by the test"); } };

            h.Tracker.BeginQuery(window);
            h.RunQuery();

            Assert.That(h.Tracker.Busy, Is.False, "after a query that throws");
            Assert.That(h.Errors.Count, Is.EqualTo(1));

            h.Read = w => null;
            h.Tracker.BeginQuery(window);
            h.RunQuery();

            Assert.That(h.Tracker.Busy, Is.False, "after a query that finds no path");
            Assert.That(h.Recorded, Is.Empty);
            Assert.That(h.Tracker.AskAgain, Is.False);
            Assert.That(h.Errors.Count, Is.EqualTo(1));
        }
    }
}
