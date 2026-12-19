using System;
using System.Threading;
using NUnit.Framework;
using PowerPane.Explorer;

namespace PowerPane.Tests
{
    /// <summary>What a failed attempt to follow an Explorer tab must undo, and that a dropped tab's sink
    /// goes quiet (#358).</summary>
    [TestFixture]
    public class NavigationListenerCleanupTests
    {
        // Flags: 1 = release the point, 2 = unadvise. Nothing was acquired: nothing to release or unadvise.
        [TestCase(false, false, 0)]
        // The point was acquired but Advise did not succeed: release the point only.
        [TestCase(true, false, 1)]
        // Advise succeeded and a later step threw: unadvise that cookie, then release the point.
        [TestCase(true, true, 3)]
        public void CleanupFor_FollowsHowFarTheAttemptGot(bool pointAcquired, bool advised, int expected)
        {
            Assert.That((int)NavigationListener.CleanupFor(pointAcquired, advised), Is.EqualTo(expected));
        }

        [Test]
        public void DeadSink_IgnoresOnQuit_AndLiveSinkHonoursIt()
        {
            using (var wake = new AutoResetEvent(false))
            {
                var live = new NavigationBrowserSink(new IntPtr(1), wake);
                live.OnQuit();
                Assert.That(live.Quit, Is.True);

                var dead = new NavigationBrowserSink(new IntPtr(2), wake);
                dead.Kill();
                dead.OnQuit();
                Assert.That(dead.Quit, Is.False);
            }
        }

        // A COM-failure reset (unadvise false) keeps its orphans recording until the rebuild (#358).
        [TestCase(true, true)]
        [TestCase(false, false)]
        public void ShouldKillSink_OnlyWhenUnadvising(bool unadvise, bool expected)
        {
            Assert.That(NavigationListener.ShouldKillSink(unadvise), Is.EqualTo(expected));
        }
    }
}
