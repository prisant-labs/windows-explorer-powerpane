using System;
using NUnit.Framework;
using PowerPane.Explorer;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers the count rule that hands a file dialog from the inside pane to the beside follower
    /// (#376). The rule takes the time as an argument, so no window and no waiting are needed.
    /// </summary>
    [TestFixture]
    public class DialogFightWindowTests
    {
        private static bool Pass(DialogFightWindow fight, int now, int putBack)
        {
            return fight.Note(now, putBack, false, 1024, 700);
        }

        // Environment.TickCount turns negative after 24.9 days without a restart and stays negative for
        // the next 24.9. A window that was never opened counted as begun at tick 0, so while the clock
        // was negative it never ended and every pass of the dialog's life added up.
        [TestCase(1000, TestName = "Note_SlowPasses_NeverHandOver_AtAnyClock: positive ticks")]
        [TestCase(int.MinValue + 1000, TestName = "Note_SlowPasses_NeverHandOver_AtAnyClock: negative ticks")]
        [TestCase(int.MaxValue - 5000, TestName = "Note_SlowPasses_NeverHandOver_AtAnyClock: across the wrap")]
        public void Note_SlowPasses_NeverHandOver_AtAnyClock(int start)
        {
            var fight = new DialogFightWindow();
            for (int i = 0; i < 30; i++)
                Assert.That(Pass(fight, unchecked(start + i * 2000), 2), Is.False, "pass " + (i + 1) + ", 2 s after the one before");
        }

        // A title-bar drag gives a location event per pixel, and each one is a full pass while the dialog
        // is new. The controls move with the dialog, so none of those passes has anything to put back.
        [Test]
        public void Note_PassesThatPutNothingBack_NeverHandOver()
        {
            var fight = new DialogFightWindow();
            for (int i = 0; i < 100; i++)
                Assert.That(Pass(fight, 10000 + i * 10, 0), Is.False, "pass " + (i + 1) + ", 10 ms after the one before");
        }

        [Test]
        public void Placed_OverASequenceOfPasses()
        {
            var fight = new DialogFightWindow();
            IntPtr fighter = new IntPtr(1), never = new IntPtr(2), late = new IntPtr(3);

            // The pass after attach: one control takes its place, one is moved and does not arrive.
            Assert.That(fight.Observe(fighter, false), Is.False, "seen for the first time");
            Assert.That(fight.Observe(fighter, true), Is.False, "the read after the move");
            Assert.That(fight.Observe(never, false), Is.False, "seen for the first time");
            Assert.That(fight.Observe(never, false), Is.False, "the read after the move");

            // A later pass: a control the dialog built late, one that never arrived, one that left.
            Assert.That(fight.Observe(late, false), Is.False, "a control built late");
            Assert.That(fight.Observe(late, true), Is.False);
            Assert.That(fight.Observe(never, false), Is.False, "a control that has never reached its place");
            Assert.That(fight.Observe(fighter, false), Is.True, "it had reached its place and left it");
            Assert.That(fight.Observe(fighter, false), Is.True, "it refuses the place on the read after the move");
            Assert.That(fight.Observe(fighter, false), Is.True, "and on the next pass it is still a fight");
            Assert.That(fight.Observe(late, true), Is.False, "a control that stays is nothing to count");

            // The places are recorded anew, at a new pane width or after a border drag.
            fight.ForgetPlaced();
            Assert.That(fight.Observe(fighter, false), Is.False, "no place has been reached yet");
        }

        [Test]
        public void Note_ThirteenPutBacksInTheWindow_HandOver()
        {
            var fight = new DialogFightWindow();
            for (int i = 0; i < 12; i++)
                Assert.That(Pass(fight, 10000 + i * 100, 2), Is.False, "pass " + (i + 1));
            Assert.That(Pass(fight, 11200, 2), Is.True, "the thirteenth pass, 1200 ms after the first");
        }
    }
}
