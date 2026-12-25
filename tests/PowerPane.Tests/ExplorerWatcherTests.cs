using System;
using System.Collections.Generic;
using NUnit.Framework;
using PowerPane.Explorer;
using PowerPane.Interop;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers DragYieldActive, the cap that hands a dragged window back to normal layout when the
    /// end-of-drag event is lost; DragEndLost, the sweep's earlier release once Explorer's move/size
    /// loop has ended; ExplorerWindow.HidesForDrag, which decides whether a drag hides the pane; and
    /// ResizeBorder.Contains, which tells a resize from a move. No window or hook is needed.
    /// </summary>
    [TestFixture]
    public class ExplorerWatcherTests
    {
        // ---- the "pane shown" and "attach pass" lines (#378) ------------------

        [Test]
        public void FormatPaneShown_HoldsNumbersOnly()
        {
            // The whole line is fixed words, a handle and numbers, so no title or path can ride along.
            Assert.That(ExplorerWindow.FormatPaneShown(new IntPtr(0x1A2B), 84, 61),
                Is.EqualTo("pane shown cabinet=1A2B shownToPane=84ms attachToPane=61ms"));
            // A pane that shows within the same millisecond has a time of 0, which is not unknown.
            Assert.That(ExplorerWindow.FormatPaneShown(new IntPtr(0x1A2B), 0, 0),
                Is.EqualTo("pane shown cabinet=1A2B shownToPane=0ms attachToPane=0ms"));
        }

        [Test]
        public void FormatPaneShown_SaysUnknownWhenNoShowEventWasSeen()
        {
            Assert.That(ExplorerWindow.FormatPaneShown(new IntPtr(0x1A2B), -1, 61),
                Is.EqualTo("pane shown cabinet=1A2B shownToPane=unknown attachToPane=61ms"));
        }

        [Test]
        public void ElapsedMs_IsUnknownWithoutAStartStamp()
        {
            // Stopwatch stamps count at the machine's own rate, so the rate is part of the sum.
            Assert.That(ExplorerWindow.ElapsedMs(5000, 7500, 10000), Is.EqualTo(250));
            Assert.That(ExplorerWindow.ElapsedMs(0, 7500, 10000), Is.EqualTo(-1));
        }

        [Test]
        public void ElapsedMs_ReadsAnEndBeforeItsStartAsZero()
        {
            // A show time comes from the coarse tick clock and can land just after the pane's stamp.
            Assert.That(ExplorerWindow.ElapsedMs(7600, 7500, 10000), Is.EqualTo(0));
        }

        [Test]
        public void EventStamp_GoesBackByTheTimeTheEventWaited()
        {
            // 10,000 stamps a second, so an event heard 200 ms late happened 2,000 stamps ago.
            Assert.That(ExplorerWatcher.EventStamp(50000, 10000, 1200, 1000), Is.EqualTo(48000));
            // TickCount is negative for the second half of each 49.7 days, and it wraps.
            Assert.That(ExplorerWatcher.EventStamp(50000, 10000, -100, unchecked((uint)-300)), Is.EqualTo(48000));
            Assert.That(ExplorerWatcher.EventStamp(50000, 10000, 100, uint.MaxValue - 99), Is.EqualTo(48000));
            // An event time ahead of the clock is no wait, not a huge one.
            Assert.That(ExplorerWatcher.EventStamp(50000, 10000, 1000, 1016), Is.EqualTo(50000));
        }

        [Test]
        public void PostPaneShown_ReadsAShowEventDeliveredAfterThePaneShowed()
        {
            // A window shown while this thread was building panes still has its show event queued when the
            // pane appears, so the line is written later and reads the show time then.
            long shown = 0;
            Action later = null;
            string line = null;
            ExplorerWindow.PostPaneShown(a => later = a, () => shown, new IntPtr(0x1A2B), 5000, 7500, 10000,
                s => line = s);
            Assert.That(line, Is.Null, "written before the queued events could be delivered");

            shown = 6000;
            later();

            Assert.That(line, Is.EqualTo("pane shown cabinet=1A2B shownToPane=150ms attachToPane=250ms"));
        }

        [Test]
        public void FormatAttachPass_HoldsNumbersOnly()
        {
            Assert.That(ExplorerWatcher.FormatAttachPass(12, new IntPtr(0x1A2B), 5),
                Is.EqualTo("attach pass=12 cabinet=1A2B queued=5"));
        }

        [Test]
        public void ForgetGone_KeepsTheShowTimesOfWindowsThatStillExist()
        {
            // A window whose attach gave up keeps its show time until the window is gone (#378).
            var shown = new Dictionary<IntPtr, long> { { new IntPtr(1), 10 }, { new IntPtr(2), 20 } };

            ExplorerWatcher.ForgetGone(shown, h => h == new IntPtr(2));

            Assert.That(shown.Keys, Is.EqualTo(new[] { new IntPtr(2) }));
        }

        // ---- one pane per tick (#378) -----------------------------------------

        private static KeyValuePair<IntPtr, int> Waiting(int hwnd, int arrival)
        {
            return new KeyValuePair<IntPtr, int>(new IntPtr(hwnd), arrival);
        }

        private static IntPtr[] Handles(params int[] hwnds)
        {
            return Array.ConvertAll(hwnds, h => new IntPtr(h));
        }

        [Test]
        public void OrderForAttach_ForegroundThenOldest()
        {
            // Listed out of order on purpose: a Dictionary promises no order, so the arrival number decides.
            var queued = new[] { Waiting(0xC, 3), Waiting(0xA, 1), Waiting(0xD, 4), Waiting(0xB, 2) };

            Assert.That(ExplorerWatcher.OrderForAttach(queued, new IntPtr(0xC)), Is.EqualTo(Handles(0xC, 0xA, 0xB, 0xD)));
            // A foreground window that is not queued, such as a dialog, changes nothing and is not added.
            Assert.That(ExplorerWatcher.OrderForAttach(queued, new IntPtr(0x99)), Is.EqualTo(Handles(0xA, 0xB, 0xC, 0xD)));
        }

        /// <summary>Runs one pass and returns the windows it tried to attach, in order.</summary>
        private static List<IntPtr> Pass(IntPtr[] order, int[] gone, int[] ready, List<IntPtr> dropped = null)
        {
            var tried = new List<IntPtr>();
            ExplorerWatcher.WalkQueue(new List<IntPtr>(order),
                h =>
                {
                    if (Array.IndexOf(Handles(gone), h) < 0) return false;
                    if (dropped != null) dropped.Add(h);
                    return true;
                },
                h => { tried.Add(h); return Array.IndexOf(Handles(ready), h) >= 0; });
            return tried;
        }

        [Test]
        public void WalkQueue_StopsAtTheFirstWindowThatAttaches()
        {
            Assert.That(Pass(Handles(1, 2, 3), new int[0], new[] { 1, 2, 3 }), Is.EqualTo(Handles(1)));
        }

        [Test]
        public void WalkQueue_AWindowThatIsNotReadyDoesNotHoldBackTheNext()
        {
            Assert.That(Pass(Handles(1, 2, 3), new int[0], new[] { 2, 3 }), Is.EqualTo(Handles(1, 2)));
        }

        [Test]
        public void WalkQueue_DropsAClosedWindowWithoutTryingIt()
        {
            var dropped = new List<IntPtr>();

            var tried = Pass(Handles(1, 2, 3), new[] { 1, 3 }, new[] { 2 }, dropped);

            Assert.That(tried, Is.EqualTo(Handles(2)));
            // The one behind the attached window leaves too, so it cannot keep the timer running.
            Assert.That(dropped, Is.EqualTo(Handles(1, 3)));
        }

        [Test]
        public void BurstActive_IsFalseAtItsStartTick()
        {
            // TickCount is negative from 24.9 days of uptime to 49.7. A watcher that starts then, and
            // has had no burst yet, must be idle: its burst ends at the tick it started.
            int start = -1000000;
            Assert.That(ExplorerWatcher.BurstActive(start, start), Is.False);
            Assert.That(ExplorerWatcher.BurstActive(start + 1, start), Is.False);
            // A burst runs until its end tick, across the wrap too.
            Assert.That(ExplorerWatcher.BurstActive(start, start + 250), Is.True);
            Assert.That(ExplorerWatcher.BurstActive(int.MaxValue - 100, unchecked(int.MaxValue + 150)), Is.True);
            Assert.That(ExplorerWatcher.BurstActive(unchecked(int.MaxValue + 150), int.MaxValue - 100), Is.False);
        }

        [Test]
        public void DragYieldActive_WithinCap_IsTrue()
        {
            Assert.That(ExplorerWatcher.DragYieldActive(1000, 1000), Is.True);
            Assert.That(ExplorerWatcher.DragYieldActive(1000, 1000 + ExplorerWatcher.DragYieldCapMs - 1), Is.True);
        }

        [Test]
        public void DragYieldActive_AtOrPastCap_IsFalse()
        {
            Assert.That(ExplorerWatcher.DragYieldActive(1000, 1000 + ExplorerWatcher.DragYieldCapMs), Is.False);
            Assert.That(ExplorerWatcher.DragYieldActive(1000, 1000 + 10 * ExplorerWatcher.DragYieldCapMs), Is.False);
        }

        [Test]
        public void DragYieldActive_AcrossTickCountWrap_StillCountsElapsedTime()
        {
            // Environment.TickCount runs from int.MaxValue to int.MinValue after 24.9 days.
            int start = int.MaxValue - 100;
            Assert.That(ExplorerWatcher.DragYieldActive(start, unchecked(start + 500)), Is.True);
            Assert.That(ExplorerWatcher.DragYieldActive(start, unchecked(start + ExplorerWatcher.DragYieldCapMs + 1)), Is.False);
        }

        private static NativeMethods.RECT Window(int l, int t, int r, int b)
        {
            return new NativeMethods.RECT { Left = l, Top = t, Right = r, Bottom = b };
        }

        private static NativeMethods.POINT At(int x, int y) { return new NativeMethods.POINT { X = x, Y = y }; }

        [TestCase(100, 400, true, TestName = "ResizeBorder.Contains: left edge")]
        [TestCase(107, 400, true, TestName = "ResizeBorder.Contains: last pixel of the left band")]
        [TestCase(108, 400, false, TestName = "ResizeBorder.Contains: just inside the left band")]
        [TestCase(1099, 400, true, TestName = "ResizeBorder.Contains: right edge")]
        [TestCase(600, 799, true, TestName = "ResizeBorder.Contains: bottom edge")]
        [TestCase(600, 203, true, TestName = "ResizeBorder.Contains: top edge")]
        [TestCase(600, 220, false, TestName = "ResizeBorder.Contains: title bar")]
        [TestCase(600, 500, false, TestName = "ResizeBorder.Contains: middle of the window")]
        [TestCase(1100, 400, false, TestName = "ResizeBorder.Contains: just outside the right edge")]
        [TestCase(50, 400, false, TestName = "ResizeBorder.Contains: well outside the window")]
        public void ResizeBorderContains_ClassifiesThePress(int x, int y, bool expected)
        {
            Assert.That(ResizeBorder.Contains(Window(100, 200, 1100, 800), At(x, y), 8), Is.EqualTo(expected));
        }

        [TestCase(true, true, true, TestName = "HidesForDrag: a resize with Explorer's tree showing hides the pane")]
        [TestCase(true, false, false, TestName = "HidesForDrag: a resize with no tree keeps the pane, so no empty strip")]
        [TestCase(false, true, false, TestName = "HidesForDrag: a move or border click keeps the pane")]
        [TestCase(false, false, false, TestName = "HidesForDrag: a move with no tree keeps the pane")]
        public void HidesForDrag_NeedsBothAResizeAndATree(bool sizeChanged, bool treeShown, bool expected)
        {
            Assert.That(ExplorerWindow.HidesForDrag(sizeChanged, treeShown), Is.EqualTo(expected));
        }

        [Test]
        public void DragEndLost_LoopEndedAfterGrace_IsTrue()
        {
            Assert.That(ExplorerWatcher.DragEndLost(1000, 1000 + ExplorerWatcher.DragEndLostGraceMs, false), Is.True);
        }

        [Test]
        public void DragEndLost_LoopStillRunning_IsFalse()
        {
            // A long drag or a keyboard resize keeps the loop running; never cut it short.
            Assert.That(ExplorerWatcher.DragEndLost(1000, 1000 + 20000, true), Is.False);
        }

        [Test]
        public void DragEndLost_WithinGrace_IsFalse()
        {
            Assert.That(ExplorerWatcher.DragEndLost(1000, 1000 + ExplorerWatcher.DragEndLostGraceMs - 1, false), Is.False);
        }

        [Test]
        public void DragEndLost_AcrossTickCountWrap_CountsElapsedTime()
        {
            int start = int.MaxValue - 100;
            Assert.That(ExplorerWatcher.DragEndLost(start, unchecked(start + ExplorerWatcher.DragEndLostGraceMs + 5), false), Is.True);
            Assert.That(ExplorerWatcher.DragEndLost(start, unchecked(start + 50), false), Is.False);
        }

        [Test]
        public void DragYieldActive_ClockBeforeStart_IsFalse()
        {
            // A start time in the future means the state is stale; never yield on it.
            Assert.That(ExplorerWatcher.DragYieldActive(5000, 4000), Is.False);
        }

        // HoldForReadiness (#356): the 5-second grace counts from the first visible pass.
        [Test]
        public void HoldForReadiness_Hidden_AlwaysHolds()
        {
            Assert.That(ExplorerWindow.HoldForReadiness(false, 80, 100000, false), Is.True);
            Assert.That(ExplorerWindow.HoldForReadiness(false, 0, 0, false), Is.True);
        }

        [Test]
        public void HoldForReadiness_VisibleWithRealTop_ProceedsAtOnce()
        {
            Assert.That(ExplorerWindow.HoldForReadiness(true, 1, 0, true), Is.False);
        }

        [Test]
        public void HoldForReadiness_VisibleNoTop_HoldsOnlyWithinGrace()
        {
            Assert.That(ExplorerWindow.HoldForReadiness(true, 0, 0, false), Is.True);
            Assert.That(ExplorerWindow.HoldForReadiness(true, 0, 4999, false), Is.True);
            Assert.That(ExplorerWindow.HoldForReadiness(true, 0, 5000, false), Is.False);
        }

        [Test]
        public void HoldForReadiness_TickCountWrap_StaysInsideGrace()
        {
            // First seen just before TickCount wraps; now is just after. Unchecked subtraction gives 201.
            int first = int.MaxValue - 100;
            int now = unchecked(int.MinValue + 100);
            int elapsed = unchecked(now - first);
            Assert.That(elapsed, Is.EqualTo(201));
            Assert.That(ExplorerWindow.HoldForReadiness(true, 0, elapsed, false), Is.True);
        }

        // A toolbar that Explorer lays out late (#403). The sizes are those a Windows 11 window went through.
        [Test]
        public void HoldForReadiness_WaitsLongerForAToolbar_ButNotForever()
        {
            Assert.That(ExplorerWindow.HoldForReadiness(true, 0, 5000, true), Is.True);
            Assert.That(ExplorerWindow.HoldForReadiness(true, 0, 29999, true), Is.True);
            Assert.That(ExplorerWindow.HoldForReadiness(true, 0, 30000, true), Is.False, "a window that never gets one still gets a pane");
        }

        [Test]
        public void ToolbarStateOf_TellsALaidOutToolbarFromTheOthers()
        {
            Assert.That(ExplorerWindow.ToolbarStateOf(false, 0, 0, 1656), Is.EqualTo(ExplorerWindow.ToolbarState.Pending), "just created");
            Assert.That(ExplorerWindow.ToolbarStateOf(true, 0, 1656, 1656), Is.EqualTo(ExplorerWindow.ToolbarState.Pending), "still over the whole window");
            Assert.That(ExplorerWindow.ToolbarStateOf(true, 2, 134, 1656), Is.EqualTo(ExplorerWindow.ToolbarState.LaidOut));
            Assert.That(ExplorerWindow.ToolbarStateOf(true, 0, 0, 1696), Is.EqualTo(ExplorerWindow.ToolbarState.Hidden), "full screen");
        }

        // A window that does not answer (#399).
        [Test]
        public void AskDue_AsksAWindowThatAnswers_EveryTime()
        {
            Assert.That(ExplorerWindow.AskDue(false, 1000, 1000), Is.True);
        }

        [Test]
        public void AskDue_LeavesASilentWindowAlone_ForFiveSeconds()
        {
            Assert.That(ExplorerWindow.AskDue(true, 1000, 1000), Is.False);
            Assert.That(ExplorerWindow.AskDue(true, 5999, 1000), Is.False);
            Assert.That(ExplorerWindow.AskDue(true, 6000, 1000), Is.True);
        }

        [Test]
        public void AskDue_StaysRightAcrossATickCountWrap()
        {
            int asked = int.MaxValue - 100;
            Assert.That(ExplorerWindow.AskDue(true, unchecked(asked + 200), asked), Is.False);
            Assert.That(ExplorerWindow.AskDue(true, unchecked(asked + 5000), asked), Is.True);
        }

        [Test]
        public void AnswerLimit_StaysUnderAFreeze_AndIsShorterForASilentWindow()
        {
            Assert.That(ExplorerWindow.AnswerLimit(false), Is.LessThan(UiFreezeWatch.LimitMs));
            Assert.That(ExplorerWindow.AnswerLimit(true), Is.LessThan(ExplorerWindow.AnswerLimit(false)));
        }

        // Strip detection (#346): the decision is pure; the measuring is not tested.
        [Test]
        public void IsStripOffset_NeedsHalfThePaneWidth()
        {
            Assert.That(ExplorerWindow.IsStripOffset(110, 220), Is.True);
            Assert.That(ExplorerWindow.IsStripOffset(109, 220), Is.False);
            Assert.That(ExplorerWindow.IsStripOffset(220, 220), Is.True);
            Assert.That(ExplorerWindow.IsStripOffset(5, 0), Is.False);
            Assert.That(ExplorerWindow.IsStripOffset(-300, 220), Is.False);
        }

        [Test]
        public void StripResetForView_ADifferentViewClearsRunAndReported()
        {
            int run = 1; bool reported = true;
            Assert.That(ExplorerWindow.StripResetForView((IntPtr)10, (IntPtr)20, ref run, ref reported), Is.True);
            Assert.That(run, Is.EqualTo(0));
            Assert.That(reported, Is.False);
        }

        [Test]
        public void StripResetForView_SameViewKeepsState()
        {
            int run = 1; bool reported = true;
            Assert.That(ExplorerWindow.StripResetForView((IntPtr)10, (IntPtr)10, ref run, ref reported), Is.False);
            Assert.That(run, Is.EqualTo(1));
            Assert.That(reported, Is.True);
        }

        [Test]
        public void StripResetForView_NewViewWithNothingReportedReturnsFalse()
        {
            int run = 1; bool reported = false;
            Assert.That(ExplorerWindow.StripResetForView((IntPtr)10, (IntPtr)20, ref run, ref reported), Is.False);
            Assert.That(run, Is.EqualTo(0));
        }

        [Test]
        public void StripStep_NeedsTwoInARowBeforeAppeared()
        {
            int run = 0; bool reported = false;
            Assert.That(ExplorerWindow.StripStep(220, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.None));
            Assert.That(ExplorerWindow.StripStep(220, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.Appeared));
            Assert.That(reported, Is.True);
            Assert.That(ExplorerWindow.StripStep(220, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.None));
        }

        [Test]
        public void StripStep_OneOffMeasurementResetsTheRun()
        {
            int run = 0; bool reported = false;
            ExplorerWindow.StripStep(220, 220, ref run, ref reported);
            Assert.That(ExplorerWindow.StripStep(0, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.None));
            Assert.That(ExplorerWindow.StripStep(220, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.None));
            Assert.That(reported, Is.False);
        }

        [Test]
        public void StripStep_GoneOnFirstNearZeroAfterAppearance_NotOnOtherOffsets()
        {
            int run = 0; bool reported = false;
            ExplorerWindow.StripStep(220, 220, ref run, ref reported);
            ExplorerWindow.StripStep(220, 220, ref run, ref reported);
            Assert.That(ExplorerWindow.StripStep(60, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.None));
            Assert.That(ExplorerWindow.StripStep(2, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.Gone));
            Assert.That(reported, Is.False);
            Assert.That(ExplorerWindow.StripStep(0, 220, ref run, ref reported), Is.EqualTo(ExplorerWindow.StripEvent.None));
        }

        [Test]
        public void StripMeasureDue_FirstTimeThenEveryFiveSeconds_AcrossWrap()
        {
            Assert.That(ExplorerWindow.StripMeasureDue(false, 0, 0), Is.True);
            Assert.That(ExplorerWindow.StripMeasureDue(true, 4999, 0), Is.False);
            Assert.That(ExplorerWindow.StripMeasureDue(true, 5000, 0), Is.True);
            int last = int.MaxValue - 1000;
            Assert.That(ExplorerWindow.StripMeasureDue(true, unchecked(last + 4000), last), Is.False);
            Assert.That(ExplorerWindow.StripMeasureDue(true, unchecked(last + 6000), last), Is.True);
        }

        // A strip that outlives a width change is logged once (#375).

        [Test]
        public void StripSurvived_LoggedOnce()
        {
            int run = 0; bool logged = false;
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 0, ref run, ref logged), Is.False, "no width change yet");
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 0, ref run, ref logged), Is.False, "no width change yet");
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 3, ref run, ref logged), Is.False, "one measurement is not enough");
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 3, ref run, ref logged), Is.True);
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 3, ref run, ref logged), Is.False);
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 9, ref run, ref logged), Is.False, "a later width change is no second line");
        }

        [Test]
        public void StripSurvived_AnOffsetThatIsNoStripStartsTheRunAgain()
        {
            int run = 0; bool logged = false;
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 1, ref run, ref logged), Is.False);
            Assert.That(ExplorerWindow.StripSurvived(60, 220, 1, ref run, ref logged), Is.False);
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 1, ref run, ref logged), Is.False);
            Assert.That(ExplorerWindow.StripSurvived(220, 220, 1, ref run, ref logged), Is.True);
        }

        [Test]
        public void StripSurvivedReset_NewView()
        {
            int run = 0, changes = 2; bool logged = false;
            ExplorerWindow.StripSurvived(220, 220, changes, ref run, ref logged);
            ExplorerWindow.StripSurvived(220, 220, changes, ref run, ref logged);
            Assert.That(logged, Is.True);
            ExplorerWindow.StripSurvivedReset(ref run, ref logged, ref changes);
            Assert.That(run, Is.EqualTo(0));
            Assert.That(logged, Is.False);
            Assert.That(changes, Is.EqualTo(0));
            Assert.That(ExplorerWindow.StripSurvived(220, 220, changes, ref run, ref logged), Is.False);
            Assert.That(ExplorerWindow.StripSurvived(220, 220, changes, ref run, ref logged), Is.False, "the old view's width changes do not count");
        }

        [Test]
        public void WidthChanged_FirstMeasurement_IsFalse()
        {
            Assert.That(ExplorerWindow.WidthChanged(0, 1280), Is.False);
        }

        [Test]
        public void WidthChanged_HeightOnly_IsFalse()
        {
            Assert.That(ExplorerWindow.WidthChanged(1280, 1280), Is.False);
            int last = 0, changes = 0;
            ExplorerWindow.CountWidthChange(new NativeMethods.RECT { Right = 1280, Bottom = 720 }, ref last, ref changes);
            ExplorerWindow.CountWidthChange(new NativeMethods.RECT { Right = 1280, Bottom = 900 }, ref last, ref changes);
            Assert.That(changes, Is.EqualTo(0));
        }

        [Test]
        public void CountWidthChange_CountsEachNewWidthOnce()
        {
            int last = 0, changes = 0;
            foreach (int width in new[] { 1280, 900, 900, 1280 })
                ExplorerWindow.CountWidthChange(new NativeMethods.RECT { Right = width, Bottom = 720 }, ref last, ref changes);
            Assert.That(changes, Is.EqualTo(2), "a window that was resized and put back changed twice");
            Assert.That(last, Is.EqualTo(1280));
        }

        [Test]
        public void WidthChanged_WiderAndNarrower_IsTrue()
        {
            Assert.That(ExplorerWindow.WidthChanged(1280, 1281), Is.True);
            Assert.That(ExplorerWindow.WidthChanged(1280, 900), Is.True);
        }

        // The "Mark a glitch" tray command writes one numbers-only line per window (#361).

        [Test]
        public void FormatMarkLine_WritesNumbersOnly()
        {
            var line = ExplorerWindow.FormatMarkLine(new IntPtr(0x1A2B), 1280, 720, 240, "257");
            Assert.That(line, Is.EqualTo("cabinet=1A2B client=1280x720 pane=240 listOffset=257"));
        }

        [Test]
        public void FormatMarkLine_UnmeasurableOffsetSaysUnknown()
        {
            var line = ExplorerWindow.FormatMarkLine(new IntPtr(0x10), 800, 600, 36, "unknown");
            Assert.That(line, Does.EndWith("listOffset=unknown"));
        }
    }
}
