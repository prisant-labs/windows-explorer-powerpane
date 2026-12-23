using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>Covers the line ResourceLog writes every 30 minutes (#352). The timer is never started.</summary>
    [TestFixture]
    public class ResourceLogTests
    {
        private const long Mb = 1024L * 1024;

        private static string Line(long priv, long ws, long managed, TimeSpan up)
        {
            return ResourceLog.Format(priv, ws, managed, 1271, 33, 125, 66, 812, up);
        }

        [Test]
        public void Format_WritesEveryField()
        {
            var line = Line(362 * Mb, 128 * Mb, 41 * Mb, TimeSpan.FromDays(12.6));
            Assert.That(line, Is.EqualTo("[resources] private 362 MB, working set 128 MB, managed 41 MB, "
                + "handles 1271, threads 33, GDI 125, USER 66, gen2 collections 812, up 12.6 d"));
        }

        [Test]
        public void Format_RoundsMegabytesToWholeNumbers()
        {
            var line = Line(362 * Mb + Mb / 2 - 1, 128 * Mb + Mb / 2, 0, TimeSpan.Zero);
            Assert.That(line, Does.Contain("private 362 MB"));
            Assert.That(line, Does.Contain("working set 129 MB"));
            Assert.That(line, Does.Contain("managed 0 MB"));
        }

        [TestCase(0, "0 min")]
        [TestCase(59, "59 min")]
        [TestCase(60, "1 h")]
        [TestCase(23 * 60 + 59, "23 h")]
        [TestCase(24 * 60, "1.0 d")]
        [TestCase(36 * 60, "1.5 d")]
        public void Format_PicksTheUptimeUnit(int minutes, string expected)
        {
            Assert.That(Line(Mb, Mb, Mb, TimeSpan.FromMinutes(minutes)), Does.EndWith(", up " + expected));
        }

        [Test]
        public void Format_NegativeUptimeReadsAsZero()
        {
            Assert.That(Line(Mb, Mb, Mb, TimeSpan.FromMinutes(-5)), Does.EndWith(", up 0 min"));
        }

        [Test]
        public void Format_IgnoresACommaDecimalCulture()
        {
            var saved = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                var line = Line(1234567890, Mb, Mb, TimeSpan.FromDays(2.5));
                Assert.That(line, Does.EndWith(", up 2.5 d"));
                Assert.That(line, Does.Contain("handles 1271"));
                Assert.That(line, Does.Contain("private 1177 MB"));
            }
            finally { Thread.CurrentThread.CurrentCulture = saved; }
        }

        // Pane counts and lane counters (#361).

        private static LaneCounters Lane(string name, int depth, long waitMs, long runMs, long startedAt = -1)
        {
            // A job's start identifies it. Tests that do not care get one start per running lane.
            if (startedAt < 0) startedAt = runMs > 0 ? 1000 : 0;
            return new LaneCounters { Name = name, Depth = depth, OldestWaitingMs = waitMs, RunningMs = runMs, RunStartedAt = startedAt };
        }

        [Test]
        public void Format_WithCounters_AppendsAfterTheExistingFields()
        {
            var lanes = new[] { Lane("general", 0, 0, 0), Lane("nav", 2, 130, 40), Lane("settings", 0, 0, 12000) };
            var line = ResourceLog.Format(362 * Mb, 128 * Mb, 41 * Mb, 1271, 33, 125, 66, 812,
                TimeSpan.FromDays(12.6), 3, 1, 5, lanes);
            Assert.That(line, Is.EqualTo("[resources] private 362 MB, working set 128 MB, managed 41 MB, "
                + "handles 1271, threads 33, GDI 125, USER 66, gen2 collections 812, up 12.6 d, "
                + "panes inside 3 beside 1, tabs 5, lanes general 0/0ms/0ms nav 2/130ms/40ms settings 0/0ms/12000ms"));
        }

        [Test]
        public void Format_WithCounters_IgnoresACommaDecimalCulture()
        {
            var saved = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                var line = ResourceLog.Format(Mb, Mb, Mb, 1, 1, 1, 1, 1, TimeSpan.Zero, 12345, 0, 0,
                    new[] { Lane("general", 1234, 5678, 9012) });
                Assert.That(line, Does.EndWith("panes inside 12345 beside 0, tabs 0, lanes general 1234/5678ms/9012ms"));
            }
            finally { Thread.CurrentThread.CurrentCulture = saved; }
        }

        [Test]
        public void Format_WithNoLanes_StillEndsWithTheLanesLabel()
        {
            var line = ResourceLog.Format(Mb, Mb, Mb, 1, 1, 1, 1, 1, TimeSpan.Zero, 0, 0, 0, null);
            Assert.That(line, Does.EndWith(", tabs 0, lanes"));
        }

        [Test]
        public void StalledLanes_ReportsOnceForOneStalledJob()
        {
            var reported = new long[2];
            var first = ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 0), Lane("b", 3, 0, 5001) }, reported, 5000);
            Assert.That(first, Is.EqualTo(new List<int> { 1 }));

            var second = ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 0), Lane("b", 3, 0, 10001) }, reported, 5000);
            Assert.That(second, Is.Empty);
        }

        [Test]
        public void StalledLanes_ExactlyAtTheLimit_IsNotStalled()
        {
            var reported = new long[1];
            Assert.That(ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 5000) }, reported, 5000), Is.Empty);
        }

        [Test]
        public void StalledLanes_ReportsAgainAfterTheJobEndsAndAnotherStalls()
        {
            var reported = new long[1];
            Assert.That(ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 6000) }, reported, 5000), Has.Count.EqualTo(1));
            Assert.That(ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 0) }, reported, 5000), Is.Empty);
            Assert.That(ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 7000, 2000) }, reported, 5000), Has.Count.EqualTo(1));
        }

        [Test]
        public void StalledLanes_TracksEachLaneSeparately()
        {
            var reported = new long[2];
            ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 6000), Lane("b", 0, 0, 0) }, reported, 5000);
            var next = ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 11000), Lane("b", 0, 0, 6000) }, reported, 5000);
            Assert.That(next, Is.EqualTo(new List<int> { 1 }));
        }

        [Test]
        public void StalledLanes_ALateTickThatFindsANewStalledJob_ReportsIt()
        {
            // Job A was reported and ended; job B started and stalled before the next tick, which the
            // thread pool delivered late. The lane never looked idle in between, and B still needs a line.
            var reported = new long[1];
            Assert.That(ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 6000, 1000) }, reported, 5000), Has.Count.EqualTo(1));
            Assert.That(ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 6500, 2000) }, reported, 5000), Has.Count.EqualTo(1));
            Assert.That(ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, 11500, 2000) }, reported, 5000), Is.Empty);
        }

        [Test]
        public void StallLine_EndsWithTheJobName()
        {
            // The old text comes first, so whatever matched the line before still matches it (#375).
            var lane = Lane("general", 0, 0, 5615);
            lane.RunningJob = "recent-query";
            Assert.That(ResourceLog.FormatStallLine(lane),
                Is.EqualTo("general lane job has run 5615 ms, 0 waiting, job recent-query"));
        }

        [Test]
        public void StallTick_WhileATickIsStillRunning_ReturnsAtOnce()
        {
            // A tick writes the log while it holds the gate. With a log disk that does not answer,
            // ticks that wait for the gate would each hold a thread-pool thread, one more every second.
            // The lanes are idle here, so the tick has nothing to write.
            var tick = new Thread(ResourceLog.StallTick) { IsBackground = true };
            bool returned;
            Monitor.Enter(ResourceLog.StallGate);
            try
            {
                tick.Start();
                returned = tick.Join(5000);
            }
            finally { Monitor.Exit(ResourceLog.StallGate); }

            Assert.That(returned, Is.True);
        }

        [Test]
        public void StallCheck_CatchesASixSecondJobAtEveryPhase()
        {
            // The bug: the check ran every 5 seconds for jobs already past 5 seconds, so a job of D
            // seconds was seen with a chance of only (D - 5) / 5, and a 7,221 ms job went unseen
            // (#375). Ticks are spaced by the app's own period, and every offset between the job's
            // start and the first tick is tried.
            const int Phases = 1000;
            const long JobMs = 6001;
            var missed = new List<long>();
            for (int i = 0; i < Phases; i++)
            {
                long phase = (long)i * ResourceLog.StallPeriodMs / Phases;
                var reported = new long[1];
                int lines = 0;
                // The job starts at 0 and runs until JobMs, so a tick at t sees it t milliseconds old.
                for (long t = phase; t < JobMs; t += ResourceLog.StallPeriodMs)
                    lines += ResourceLog.StalledLanes(new[] { Lane("a", 0, 0, t, 1) }, reported,
                        ResourceLog.StallAfterMs).Count;
                if (lines != 1) missed.Add(phase);
            }
            Assert.That(missed.Count, Is.EqualTo(0), "phases, of " + Phases + ", that gave no line or two");
        }
    }
}
