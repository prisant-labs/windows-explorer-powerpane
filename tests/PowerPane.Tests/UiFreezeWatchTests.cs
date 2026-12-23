using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Threading;
using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers the freeze watch (#375) with a clock the test moves by hand. No test starts its timer. The
    /// RealDispatcher tests block a real dispatcher on its own thread, and still move the clock by hand,
    /// so a loaded PC cannot change what they measure.
    /// </summary>
    [TestFixture]
    public class UiFreezeWatchTests
    {
        private const string Started = "freeze watch started: limit 500 ms, tick 250 ms";

        /// <summary>A watch, its clock, and a UI thread that answers a ping at once unless it is stuck.</summary>
        private sealed class Rig
        {
            private long _now = 1000000;
            public long Now { get { return Volatile.Read(ref _now); } set { Volatile.Write(ref _now, value); } }
            public long Idle;
            public bool Pane = true;
            public bool Stuck;
            public int Sent;
            public bool TwoOut;
            public Action AfterClock;           // runs once, just after the watch reads the clock
            public Action OnFreezeLine;
            public readonly List<string> Info = new List<string>();
            public readonly List<string> Freeze = new List<string>();
            public readonly UiFreezeWatch Watch;
            private Action _waiting;

            public Rig(Action<Action> ping = null)
            {
                Watch = new UiFreezeWatch(ReadClock, ping ?? Ping, () => Idle, () => Pane,
                    Info.Add, text => { Freeze.Add(text); OnFreezeLine?.Invoke(); });
            }

            private long ReadClock()
            {
                long now = Now;
                var after = AfterClock;
                AfterClock = null;
                after?.Invoke();
                return now;
            }

            private void Ping(Action answer)
            {
                Sent++;
                if (_waiting != null) TwoOut = true;
                if (Stuck) _waiting = answer; else answer();
            }

            public void Free()
            {
                Stuck = false;
                var answer = _waiting;
                _waiting = null;
                answer?.Invoke();
            }

            public void Tick(int count = 1)
            {
                for (int i = 0; i < count; i++) { Now += UiFreezeWatch.TickMs; Watch.Tick(); }
            }

            /// <summary>Moves the clock a millisecond at a time through one freeze that begins the given
            /// time after a tick, with ticks on schedule, until its end has been judged.</summary>
            public void RunFreeze(int phase, int length)
            {
                int end = phase + length;
                int last = (end / UiFreezeWatch.TickMs + 2) * UiFreezeWatch.TickMs;
                for (int t = 1; t <= last; t++)
                {
                    Now++;
                    if (t == phase + 1) Stuck = true;
                    if (t == end + 1) Free();
                    if (t % UiFreezeWatch.TickMs == 0) Watch.Tick();
                }
            }

            public string Exit()
            {
                Watch.Finish();
                return Info.Last();
            }
        }

        private static Rig Running()
        {
            var rig = new Rig();
            rig.Tick(3);
            Assert.That(rig.Info, Is.EqualTo(new[] { Started }));
            return rig;
        }

        private static int Ms(string line)
        {
            return int.Parse(Regex.Match(line, "([0-9]+) ms").Groups[1].Value);
        }

        // ---- a freeze gives lines -------------------------------------------------------------------

        [Test]
        public void Freeze_Of1900Ms_WritesOneLineAndNoLiveLine()
        {
            for (int phase = 0; phase < UiFreezeWatch.TickMs; phase++)
            {
                var rig = Running();
                rig.RunFreeze(phase, 1900);
                Assert.That(rig.Freeze.Count, Is.EqualTo(1), "phase " + phase);
                Assert.That(rig.Freeze[0], Does.StartWith("the UI thread did not answer for "));
                Assert.That(Ms(rig.Freeze[0]), Is.InRange(1900 - UiFreezeWatch.TickMs, 1900), "phase " + phase);
            }
        }

        [Test]
        public void Freeze_Of2300Ms_WritesExactlyOneLiveLineAndOneEnd()
        {
            for (int phase = 0; phase < UiFreezeWatch.TickMs; phase++)
            {
                var rig = Running();
                rig.RunFreeze(phase, 2300);
                Assert.That(rig.Freeze.Count, Is.EqualTo(2), "phase " + phase);
                Assert.That(rig.Freeze[0], Is.EqualTo("the UI thread has not answered for 2000 ms so far, step none"));
                Assert.That(rig.Freeze[1], Does.StartWith("the UI thread did not answer for "));
                Assert.That(rig.Exit(), Does.Contain("freezes 1, not written 0, voided 0"));
            }
        }

        [TestCase(750, 1, TestName = "Freeze_Of750Ms_IsAlwaysCaught")]
        [TestCase(499, 0, TestName = "Freeze_Under500Ms_IsNever")]
        public void Freeze_AroundTheLimit(int length, int lines)
        {
            for (int phase = 0; phase < UiFreezeWatch.TickMs; phase++)
            {
                var rig = Running();
                rig.RunFreeze(phase, length);
                Assert.That(rig.Freeze.Count, Is.EqualTo(lines), "phase " + phase);
            }
        }

        [Test]
        public void Freeze_OfAMinute_WritesOneLiveLine()
        {
            var rig = Running();
            rig.RunFreeze(10, 60000);
            Assert.That(rig.Freeze.Count, Is.EqualTo(2));
            Assert.That(Ms(rig.Freeze[1]), Is.InRange(59750, 60000));
        }

        [Test]
        public void Freeze_NamesTheStepSeenWhileThePingWaited()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick();                                 // the ping goes out
            string outer = UiStep.Enter("pane-attach");
            string inner = UiStep.Enter("layout");
            try { rig.Tick(8); }
            finally { UiStep.Leave(inner); }
            Assert.That(UiStep.Current, Is.EqualTo("pane-attach"));
            UiStep.Leave(outer);
            Assert.That(UiStep.Current, Is.Null);
            rig.Tick();                                 // no step now, and the freeze goes on
            rig.Free();
            rig.Tick();
            Assert.That(rig.Freeze, Is.EqualTo(new[]
            {
                "the UI thread has not answered for 2000 ms so far, step layout",
                "the UI thread did not answer for 2250 ms, step layout"
            }));
        }

        [Test]
        public void Freeze_StepThatBeginsAfterTheAnswer_IsNotNamed()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick(4);
            rig.Free();
            string before = UiStep.Enter("settings-open");
            try { rig.Tick(); }
            finally { UiStep.Leave(before); }
            Assert.That(rig.Freeze.Single(), Does.EndWith(", step none"));
        }

        [Test]
        public void Freeze_StepThatBeginsBetweenReadingTheTimeAndTheStep_IsNotNamed()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick(4);
            string before = UiStep.Current;
            // The answer is later than the tick, so this tick leaves it to the next one. The step it reads
            // began after the freeze all the same.
            rig.AfterClock = () => { rig.Now++; rig.Free(); UiStep.Enter("settings-open"); };
            try { rig.Tick(2); }
            finally { UiStep.Leave(before); }
            Assert.That(rig.Freeze, Is.EqualTo(new[] { "the UI thread did not answer for 1001 ms, step none" }));
        }

        // ---- a late tick ----------------------------------------------------------------------------

        // The numbers are written out, so a change to the limit in the code fails here.
        [TestCase(749, 1, 0, TestName = "LateTick_749MsAfterTheOneBefore_IsStillJudged")]
        [TestCase(750, 0, 1, TestName = "LateTick_750MsAfterTheOneBefore_VoidsThePing")]
        public void LateTick_AtTheLimit(int gap, int freezes, int voided)
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick();                                 // the ping goes out
            rig.Now += gap;
            rig.Watch.Tick();
            rig.Free();
            rig.Tick();
            Assert.That(rig.Freeze.Count, Is.EqualTo(freezes));
            Assert.That(rig.Exit(), Does.Contain("freezes " + freezes + ", not written 0, voided " + voided));
        }

        [Test]
        public void LateTick_VoidsThePing_BothOrders([Values] bool uiThreadWakesFirst)
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick();                                 // the ping goes out
            int sent = rig.Sent;
            rig.Now += 60000;                           // the PC sleeps
            if (uiThreadWakesFirst) rig.Free();
            rig.Watch.Tick();
            if (!uiThreadWakesFirst)
            {
                Assert.That(rig.Sent, Is.EqualTo(sent), "a void ping that has not run still blocks the next");
                rig.Free();
            }
            rig.Tick(4);
            Assert.That(rig.Freeze, Is.Empty);
            Assert.That(rig.Exit(), Does.StartWith("at exit: worst answer 0 ms, freezes 0, not written 0, voided 1, pings "));
        }

        [Test]
        public void LateTick_StopBetweenReadingTheTimeAndJudging_IsNoFreeze()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick();
            rig.AfterClock = () => { rig.Now += 3000; rig.Free(); };
            rig.Tick(4);
            Assert.That(rig.Freeze, Is.Empty);
            Assert.That(rig.Exit(), Does.Contain("freezes 0, not written 0, voided 1"));
        }

        [Test]
        public void LateTick_AfterALiveLine_StillWritesTheEnd()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick(10);                               // 2,250 ms old at the last good tick
            rig.Now += 60000;
            rig.Watch.Tick();
            rig.Free();
            rig.Tick(2);
            Assert.That(rig.Freeze.Count, Is.EqualTo(2));
            Assert.That(rig.Freeze[1], Is.EqualTo("the UI thread did not answer for 2250 ms, step none"));
            Assert.That(rig.Exit(), Does.Contain("freezes 1, not written 0, voided 1"));
        }

        [Test]
        public void LateTick_ASlowLogWriteIsNotOne()
        {
            var rig = Running();
            // The live line takes a second to write, and the ticks that find the watch busy are dropped.
            rig.OnFreezeLine = () => { rig.OnFreezeLine = null; rig.Tick(4); };
            rig.Stuck = true;
            rig.Tick(9);
            Assert.That(rig.Freeze.Count, Is.EqualTo(1));
            rig.Tick(4);
            rig.Free();
            rig.Tick();
            Assert.That(rig.Freeze[1], Is.EqualTo("the UI thread did not answer for 4000 ms, step none"));
            Assert.That(rig.Exit(), Does.Contain("voided 0"));
        }

        // ---- when a ping goes out -------------------------------------------------------------------

        [Test]
        public void Ping_IsNotSentWithoutInput()
        {
            var rig = Running();
            int sent = rig.Sent;
            rig.Idle = UiFreezeWatch.IdleLimitMs;
            rig.Tick(100);
            Assert.That(rig.Sent, Is.EqualTo(sent));
            rig.Idle = UiFreezeWatch.IdleLimitMs - 1;
            rig.Tick();
            Assert.That(rig.Sent, Is.EqualTo(sent + 1));
        }

        [Test]
        public void Ping_ThatIsOutIsStillJudgedWithoutInput()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick();
            rig.Idle = 60000;
            rig.Tick(5);
            rig.Free();
            rig.Tick();
            Assert.That(rig.Freeze.Count, Is.EqualTo(1));
        }

        [Test]
        public void Ping_WaitsForAPane_ThenStaysArmed()
        {
            var rig = new Rig { Pane = false };
            rig.Tick(20);
            Assert.That(rig.Sent, Is.EqualTo(0));
            Assert.That(rig.Info, Is.Empty);
            rig.Pane = true;
            rig.Tick();
            Assert.That(rig.Sent, Is.EqualTo(1));
            rig.Pane = false;
            rig.Tick(3);
            Assert.That(rig.Sent, Is.EqualTo(4));
            Assert.That(rig.Info, Is.EqualTo(new[] { Started }));
        }

        [Test]
        public void Ping_StartsAfterThirtySecondsWithoutAPane()
        {
            var rig = new Rig { Pane = false };
            rig.Tick(UiFreezeWatch.ArmAfterMs / UiFreezeWatch.TickMs - 1);
            Assert.That(rig.Sent, Is.EqualTo(0));
            rig.Tick();
            Assert.That(rig.Sent, Is.EqualTo(1));
        }

        [Test]
        public void Ping_NeverTwoAtOnce()
        {
            var rig = Running();
            for (int i = 0; i < 5; i++)
            {
                rig.Stuck = true;
                rig.Tick(6);
                rig.Now += 5000;                        // a late tick in the middle of a freeze
                rig.Watch.Tick();
                rig.Tick(6);
                rig.Free();
                rig.Tick(2);
            }
            Assert.That(rig.TwoOut, Is.False);
        }

        [Test]
        public void Ping_IsNotSentWhilePaused_AndTheOneOutIsVoid()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick();
            int sent = rig.Sent;
            for (int i = 0; i < 20; i++) { rig.Now += UiFreezeWatch.TickMs; rig.Watch.Tick(true); }
            rig.Free();
            rig.Now += UiFreezeWatch.TickMs;
            rig.Watch.Tick(true);
            Assert.That(rig.Sent, Is.EqualTo(sent));
            rig.Tick();
            Assert.That(rig.Sent, Is.EqualTo(sent + 1));
            Assert.That(rig.Freeze, Is.Empty);
            Assert.That(rig.Exit(), Does.Contain("voided 1"));
        }

        // ---- how many lines -------------------------------------------------------------------------

        [Test]
        public void RateLimit_CountsWhatItDrops()
        {
            var rig = Running();
            for (int i = 0; i < 7; i++) rig.RunFreeze(0, 1000);
            Assert.That(rig.Freeze.Count, Is.EqualTo(6));
            Assert.That(rig.Exit(), Does.Contain("freezes 7, not written 1,"));
        }

        [Test]
        public void RateLimit_NeverDropsTheEndOfAFreezeWithALiveLine()
        {
            var rig = Running();
            for (int i = 0; i < 5; i++) rig.RunFreeze(0, 1000);
            rig.RunFreeze(0, 2500);                     // its live line is the sixth, its end the seventh
            Assert.That(rig.Freeze.Count, Is.EqualTo(7));
            Assert.That(rig.Freeze[5], Does.Contain("so far"));
            Assert.That(rig.Freeze[6], Does.StartWith("the UI thread did not answer for "));
            rig.RunFreeze(0, 2500);                     // neither line of this one fits
            Assert.That(rig.Freeze.Count, Is.EqualTo(7));
            Assert.That(rig.Exit(), Does.Contain("freezes 7, not written 1,"));
        }

        [Test]
        public void RateLimit_LetsLinesThroughAgainAfterTenMinutes()
        {
            var rig = Running();
            for (int i = 0; i < 7; i++) rig.RunFreeze(0, 1000);
            rig.Tick(UiFreezeWatch.LineWindowMs / UiFreezeWatch.TickMs);
            rig.RunFreeze(0, 1000);
            Assert.That(rig.Freeze.Count, Is.EqualTo(7));
        }

        // ---- the summary lines ----------------------------------------------------------------------

        [Test]
        public void Summary_EveryThirtyMinutes_CountsSinceTheLastOne()
        {
            var rig = new Rig();
            rig.Tick(2);
            rig.RunFreeze(0, 1000);                     // the ping goes out 249 ms into it
            int perPeriod = UiFreezeWatch.PeriodMs / UiFreezeWatch.TickMs;
            rig.Tick(perPeriod);
            Assert.That(rig.Info.Count, Is.EqualTo(2));
            Assert.That(rig.Info[1], Does.Match("^last 30 min: worst answer 751 ms, freezes 1, not written 0, voided 0, pings [0-9]+$"));
            rig.Tick(perPeriod);
            Assert.That(rig.Info[2], Is.EqualTo("last 30 min: worst answer 0 ms, freezes 0, not written 0, voided 0, pings " + perPeriod));
            rig.Idle = 60000;
            rig.Tick(perPeriod * 3);
            Assert.That(rig.Info.Count, Is.LessThanOrEqualTo(4), "a period without a ping writes nothing");
            Assert.That(rig.Exit(), Does.StartWith("at exit: worst answer 751 ms, freezes 1, "));
        }

        [Test]
        public void Exit_EndsAFreezeThatHasALiveLine()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick(10);
            rig.Now += 100;
            Assert.That(rig.Exit(), Does.Contain("freezes 1, not written 0"));
            Assert.That(rig.Freeze.Last(), Is.EqualTo("the UI thread did not answer for 2350 ms, step none"));
            rig.Tick(10);
            Assert.That(rig.Freeze.Count, Is.EqualTo(2), "no tick runs after the exit line");
        }

        [Test]
        public void Exit_AfterASleep_VoidsThePing()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick();                                 // the ping goes out
            rig.Now += 60000;                           // the PC sleeps, and no tick runs before the exit
            rig.Free();
            Assert.That(rig.Exit(), Does.StartWith("at exit: worst answer 0 ms, freezes 0, not written 0, voided 1, pings "));
            Assert.That(rig.Freeze, Is.Empty);
        }

        [Test]
        public void Exit_DropsAPingThatMayOnlyWaitForTheExit()
        {
            var rig = Running();
            rig.Stuck = true;
            rig.Tick(5);
            Assert.That(rig.Exit(), Does.Contain("freezes 0, not written 0, voided 0"));
            Assert.That(rig.Freeze, Is.Empty);
        }

        [Test]
        public void Stop_WithoutAStart_DoesNothing()
        {
            Assert.DoesNotThrow(UiFreezeWatch.Stop);
        }

        // ---- a real dispatcher ----------------------------------------------------------------------

        private const int WaitMs = 30000;

        /// <summary>Runs the test with a dispatcher on its own STA thread and no window.</summary>
        private static void WithDispatcher(Action<Dispatcher, Rig> test)
        {
            Dispatcher ui = null;
            using (var ready = new ManualResetEventSlim())
            {
                var thread = new Thread(() =>
                {
                    ui = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                Assert.That(ready.Wait(WaitMs), Is.True);
                try { test(ui, new Rig(UiFreezeWatch.PingThrough(ui))); }
                finally
                {
                    ui.BeginInvokeShutdown(DispatcherPriority.Send);
                    Assert.That(thread.Join(WaitMs), Is.True);
                }
            }
        }

        // Returns once every ping posted so far has run, because Background is below Loaded.
        private static void Settle(Dispatcher ui)
        {
            var done = ui.BeginInvoke(DispatcherPriority.Background, new Action(() => { }));
            Assert.That(done.Wait(TimeSpan.FromMilliseconds(WaitMs)), Is.EqualTo(DispatcherOperationStatus.Completed));
        }

        [Test]
        public void RealDispatcher_Blocked_IsMeasured()
        {
            WithDispatcher((ui, rig) =>
            {
                rig.Tick();
                Settle(ui);
                using (var busy = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                {
                    ui.BeginInvoke(new Action(() => { busy.Set(); release.Wait(WaitMs); }));
                    Assert.That(busy.Wait(WaitMs), Is.True);
                    rig.Tick(6);                        // the ping goes out at the first of these
                    release.Set();
                    Settle(ui);
                }
                rig.Tick();
                Assert.That(rig.Freeze, Is.EqualTo(new[] { "the UI thread did not answer for 1250 ms, step none" }));
            });
        }

        [Test]
        public void RealDispatcher_AQueueOfShortJobs_IsMeasured()
        {
            // Each job is short and posts the next one, so a click waits behind all of them. A ping at Send
            // priority would run between two of them and read 0.
            WithDispatcher((ui, rig) =>
            {
                int jobs = 0;
                bool stop = false;
                Action job = null;
                job = () =>
                {
                    Interlocked.Increment(ref jobs);
                    if (!Volatile.Read(ref stop)) ui.BeginInvoke(DispatcherPriority.Normal, job);
                };
                ui.BeginInvoke(DispatcherPriority.Normal, job);
                for (int i = 0; i < 5; i++)
                {
                    rig.Tick();
                    int seen = Volatile.Read(ref jobs);
                    Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref jobs) > seen + 2, WaitMs), Is.True);
                }
                Volatile.Write(ref stop, true);
                Settle(ui);
                rig.Tick();
                Assert.That(rig.Freeze, Is.EqualTo(new[] { "the UI thread did not answer for 1000 ms, step none" }));
            });
        }

        [Test]
        public void RealDispatcher_NestedFrame_IsNoFreeze()
        {
            // A menu, a drag and a message box each run a loop inside the call that opened them.
            WithDispatcher((ui, rig) =>
            {
                rig.Tick();
                Settle(ui);
                DispatcherFrame frame = null;
                bool left = false;
                using (var inside = new ManualResetEventSlim())
                {
                    ui.BeginInvoke(new Action(() =>
                    {
                        frame = new DispatcherFrame();
                        inside.Set();
                        Dispatcher.PushFrame(frame);
                        Volatile.Write(ref left, true);
                    }));
                    Assert.That(inside.Wait(WaitMs), Is.True);
                    for (int i = 0; i < 16; i++) { rig.Tick(); Settle(ui); }
                    Assert.That(Volatile.Read(ref left), Is.False, "the loop ran the whole time");
                    frame.Continue = false;
                }
                Settle(ui);
                rig.Tick();
                Settle(ui);                             // that tick sent one more, which the exit counts
                Assert.That(rig.Freeze, Is.Empty);
                Assert.That(rig.Exit(), Is.EqualTo("at exit: worst answer 0 ms, freezes 0, not written 0, voided 0, pings 18"));
            });
        }
    }
}
