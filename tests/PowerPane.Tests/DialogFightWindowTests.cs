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
