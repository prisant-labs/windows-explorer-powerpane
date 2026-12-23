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
