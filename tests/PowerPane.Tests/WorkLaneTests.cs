using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers WorkLane, the background thread behind WorkQueue. Folder clicks run on a lane of their
    /// own so they never wait behind slow work on the general lane (#38). Every wait has a timeout, so
    /// a broken lane fails the test instead of hanging the run.
    /// </summary>
    [TestFixture]
    public class WorkLaneTests
    {
        private const int Timeout = 5000;
        // How long work that other tests left on a real lane may take to finish.
        private const int DrainTimeout = 60000;

        [Test]
        public void Post_RunsWorkInOrder()
        {
            var lane = new WorkLane("test-order");
            var seen = new List<int>();
            var done = new ManualResetEventSlim();
            for (int i = 0; i < 20; i++)
            {
                int n = i;
                lane.Post("test-job", () => { lock (seen) seen.Add(n); });
            }
            lane.Post("test-job", done.Set);

            Assert.That(done.Wait(Timeout), Is.True);
            Assert.That(seen, Is.EqualTo(System.Linq.Enumerable.Range(0, 20)));
        }

        [Test]
        public void Post_FailingItem_IsReportedAndDoesNotStopTheLane()
        {
            // The handler keeps the expected failure out of the real log.
            Exception reported = null;
            var lane = new WorkLane("test-failure", (message, ex) => reported = ex);
            var done = new ManualResetEventSlim();
            lane.Post("test-job", () => { throw new InvalidOperationException("expected by the test"); });
            lane.Post("test-job", done.Set);

            Assert.That(done.Wait(Timeout), Is.True);
            Assert.That(reported, Is.InstanceOf<InvalidOperationException>());
        }

        [Test]
        public void Post_RunsOnAnStaThread()
        {
            // Shell COM such as Shell.Application and IShellLink expects a single-threaded apartment.
            var lane = new WorkLane("test-sta");
            var apartment = ApartmentState.Unknown;
            var done = new ManualResetEventSlim();
            lane.Post("test-job", () => { apartment = Thread.CurrentThread.GetApartmentState(); done.Set(); });

            Assert.That(done.Wait(Timeout), Is.True);
            Assert.That(apartment, Is.EqualTo(ApartmentState.STA));
        }

        [Test]
        public void Post_OneLaneBlocked_OtherLaneStillRuns()
        {
            // The bug: a click queued behind a slow copy or a dead network probe on the shared worker.
            var general = new WorkLane("test-general");
            var navigation = new WorkLane("test-navigation");
            var release = new ManualResetEventSlim();
            var clicked = new ManualResetEventSlim();
            try
            {
                general.Post("test-job", () => release.Wait(Timeout));
                navigation.Post("test-job", clicked.Set);

                Assert.That(clicked.Wait(Timeout), Is.True);
                Assert.That(release.IsSet, Is.False);
            }
            finally { release.Set(); }
        }

        // The Recent query has a lane of its own (#374). These two use the app's real lanes. Nothing posted
        // here throws, and no job waits long enough for a slow-job line, so the real log stays clean.

        [Test]
        public void PostExplorerQuery_Blocked_OtherLanesStillRun()
        {
            var blocked = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var finished = new ManualResetEventSlim();
            var general = new ManualResetEventSlim();
            var clicked = new ManualResetEventSlim();
            // Other tests share these two lanes, and some leave work there, such as a probe of a server
            // that does not exist. Wait that out first, so only the query job can hold a lane below.
            var generalIdle = new ManualResetEventSlim();
            var navigationIdle = new ManualResetEventSlim();
            WorkQueue.Post("test-job", generalIdle.Set);
            WorkQueue.PostNavigation("test-job", navigationIdle.Set);
            Assert.That(generalIdle.Wait(DrainTimeout), Is.True);
            Assert.That(navigationIdle.Wait(DrainTimeout), Is.True);
            try
            {
                WorkQueue.PostExplorerQuery("test-job", () => { blocked.Set(); release.Wait(Timeout - 1000); finished.Set(); });
                Assert.That(blocked.Wait(Timeout), Is.True);
                WorkQueue.Post("test-job", general.Set);
                WorkQueue.PostNavigation("test-job", clicked.Set);

                Assert.That(general.Wait(Timeout), Is.True);
                Assert.That(clicked.Wait(Timeout), Is.True);
                Assert.That(finished.IsSet, Is.False, "both ran while the query was still waiting");
            }
            finally { release.Set(); }
            Assert.That(finished.Wait(Timeout), Is.True);
        }

        // Program starts have a lane of their own too (#379), so a click on a file never waits behind a
        // copy. This uses the app's real lanes, as the two above do.
        [Test]
        public void PostLaunch_GeneralBlocked_StillRuns()
        {
            var blocked = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var finished = new ManualResetEventSlim();
            var launched = new ManualResetEventSlim();
            // Other tests leave work on both lanes. Wait that out first, so only the job below holds one.
            var generalIdle = new ManualResetEventSlim();
            var launchIdle = new ManualResetEventSlim();
            WorkQueue.Post("test-job", generalIdle.Set);
            WorkQueue.PostLaunch("test-job", launchIdle.Set);
            Assert.That(generalIdle.Wait(DrainTimeout), Is.True);
            Assert.That(launchIdle.Wait(DrainTimeout), Is.True);
            try
            {
                WorkQueue.Post("test-job", () => { blocked.Set(); release.Wait(Timeout - 1000); finished.Set(); });
                Assert.That(blocked.Wait(Timeout), Is.True);
                WorkQueue.PostLaunch("test-job", launched.Set);

                Assert.That(launched.Wait(Timeout), Is.True);
                Assert.That(finished.IsSet, Is.False, "it ran while the general lane was still busy");
            }
            finally { release.Set(); }
            Assert.That(finished.Wait(Timeout), Is.True);
        }

        [Test]
        public void PostExplorerQuery_RunsOnAnStaThread()
        {
            var apartment = ApartmentState.Unknown;
            var done = new ManualResetEventSlim();
            WorkQueue.PostExplorerQuery("test-job", () => { apartment = Thread.CurrentThread.GetApartmentState(); done.Set(); });

            Assert.That(done.Wait(Timeout), Is.True);
            Assert.That(apartment, Is.EqualTo(ApartmentState.STA));
        }

        [Test]
        public void Post_Null_IsIgnored()
        {
            var lane = new WorkLane("test-null");
            var done = new ManualResetEventSlim();
            lane.Post("test-job", null);
            lane.Post("test-job", done.Set);

            Assert.That(done.Wait(Timeout), Is.True);
        }

        [Test]
        public void Post_QueueBacksUp_LogsOneDepthLine()
        {
            // The bug: a stalled lane's backlog was invisible. Block the lane on the first item, then
            // post 30 more; the depth line should fire exactly once, at 25 (#77).
            var lines = new List<string>();
            var lane = new WorkLane("test-depth", (m, ex) => { }, m => { lock (lines) lines.Add(m); });
            var release = new ManualResetEventSlim();
            try
            {
                lane.Post("test-job", () => release.Wait(Timeout));
                // Post() reports the depth synchronously on this thread, so no wait is needed: the
                // lane thread stays blocked on the first item for the whole loop below.
                for (int i = 0; i < 30; i++) lane.Post("test-job", () => { });

                Assert.That(lines, Is.EqualTo(new[] { "test-depth queue depth 25" }));
            }
            finally { release.Set(); }
        }

        [Test]
        public void ShouldReportDepth_CrossesLinesAndResetsAtEmpty()
        {
            int next = 25;
            Assert.That(WorkLane.ShouldReportDepth(24, ref next), Is.False);
            Assert.That(next, Is.EqualTo(25));

            Assert.That(WorkLane.ShouldReportDepth(25, ref next), Is.True);
            Assert.That(next, Is.EqualTo(50));

            Assert.That(WorkLane.ShouldReportDepth(30, ref next), Is.False);
            Assert.That(next, Is.EqualTo(50));

            Assert.That(WorkLane.ShouldReportDepth(50, ref next), Is.True);
            Assert.That(next, Is.EqualTo(100));
        }

        [Test]
        public void ShouldReportDepth_EmptyQueueResetsNextLine()
        {
            int next = 200;
            Assert.That(WorkLane.ShouldReportDepth(0, ref next), Is.False);
            Assert.That(next, Is.EqualTo(25));
            Assert.That(WorkLane.ShouldReportDepth(25, ref next), Is.True);
        }

        [Test]
        public void ShouldReportDepth_LargeJump_AdvancesPastIt()
        {
            // A burst that jumps straight from 20 to 120 still gets exactly one line, and the next
            // threshold lands above the jump instead of requiring several more crossings.
            int next = 25;
            Assert.That(WorkLane.ShouldReportDepth(120, ref next), Is.True);
            Assert.That(next, Is.EqualTo(200));
        }

        // Lane counters for the resource line (#361).

        [TestCase(0L, 5000L, 1000L, 0L)]       // start 0 means no such job
        [TestCase(1000L, 1000L, 1000L, 0L)]    // same instant
        [TestCase(2000L, 1000L, 1000L, 0L)]    // start after now never goes negative
        [TestCase(1000L, 3500L, 1000L, 2500L)] // 2500 ticks at 1000 Hz is 2500 ms
        [TestCase(1000L, 3500L, 0L, 0L)]       // a zero frequency cannot divide
        public void AgeMs_ConvertsTicksToWholeMilliseconds(long start, long now, long frequency, long expected)
        {
            Assert.That(WorkLane.AgeMs(start, now, frequency), Is.EqualTo(expected));
        }

        [Test]
        public void Counters_IdleLane_ReadsZero()
        {
            var lane = new WorkLane("test-idle");
            var c = lane.Counters("idle");
            Assert.That(c.Name, Is.EqualTo("idle"));
            Assert.That(c.Depth, Is.EqualTo(0));
            Assert.That(c.OldestWaitingMs, Is.EqualTo(0));
            Assert.That(c.RunningMs, Is.EqualTo(0));
            Assert.That(c.RunningJob, Is.Null);
        }

        // Job names, so a slow or stalled job says what it was (#375).

        [Test]
        public void SlowLine_EndsWithTheJobName()
        {
            // The old text comes first, so whatever matched the line before still matches it.
            Assert.That(WorkLane.FormatSlowLine("PowerPaneWorker", 7221, 1, "recent-query"),
                Is.EqualTo("task on PowerPaneWorker ran 7221 ms; 1 waiting; job recent-query"));
        }

        [Test]
        public void Post_FailingItem_NamesTheJob()
        {
            var messages = new List<string>();
            var lane = new WorkLane("test-failure-name", (message, ex) => { lock (messages) messages.Add(message); });
            var done = new ManualResetEventSlim();
            lane.Post("failing-job", () => { throw new InvalidOperationException("expected by the test"); });
            lane.Post("next-job", done.Set);

            Assert.That(done.Wait(Timeout), Is.True);
            Assert.That(messages, Is.EqualTo(new[] { "background work failed on test-failure-name (job failing-job)" }));
        }

        [Test]
        public void Counters_BusyLane_NamesTheRunningJob()
        {
            var lane = new WorkLane("test-running-name");
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var done = new ManualResetEventSlim();
            lane.Post("running-job", () => { started.Set(); release.Wait(Timeout); });
            Assert.That(started.Wait(Timeout), Is.True);
            lane.Post("waiting-job", done.Set);

            var c = lane.Counters("busy");
            release.Set();

            Assert.That(c.RunningJob, Is.EqualTo("running-job"));
            Assert.That(done.Wait(Timeout), Is.True);
            Assert.That(SpinWait.SpinUntil(() => lane.Counters("busy").RunningJob == null, Timeout), Is.True);
        }

        [Test]
        public void Counters_BusyLane_ShowsRunningAgeAndWaitingJobs()
        {
            var lane = new WorkLane("test-busy");
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var done = new ManualResetEventSlim();
            lane.Post("test-job", () => { started.Set(); release.Wait(Timeout); });
            Assert.That(started.Wait(Timeout), Is.True);
            lane.Post("test-job", () => { });
            lane.Post("test-job", done.Set);
            Thread.Sleep(60);

            var c = lane.Counters("busy");
            release.Set();

            Assert.That(c.Depth, Is.EqualTo(2));
            Assert.That(c.RunningMs, Is.GreaterThan(0));
            Assert.That(c.OldestWaitingMs, Is.GreaterThan(0));
            Assert.That(done.Wait(Timeout), Is.True);
            // Once the lane drains, both ages go back to zero.
            var deadline = Environment.TickCount + Timeout;
            LaneCounters after = lane.Counters("busy");
            while ((after.RunningMs != 0 || after.Depth != 0) && Environment.TickCount < deadline)
            {
                Thread.Sleep(10);
                after = lane.Counters("busy");
            }
            Assert.That(after.Depth, Is.EqualTo(0));
            Assert.That(after.RunningMs, Is.EqualTo(0));
            Assert.That(after.OldestWaitingMs, Is.EqualTo(0));
        }

        [Test]
        public void Snapshot_NamesEveryLane()
        {
            var names = new List<string>();
            var lanes = new LaneCounters[WorkQueue.LaneCount];
            WorkQueue.Snapshot(lanes);
            foreach (var c in lanes) names.Add(c.Name);
            Assert.That(names, Is.EqualTo(new[] { "general", "nav", "settings", "uistate", "query", "launch" }));
        }
    }
}
