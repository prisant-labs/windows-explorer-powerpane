using NUnit.Framework;
using PowerPane.Explorer;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers the two size decisions behind the inside pane in a file dialog: fitting a child control
    /// back inside its shifted parent (#238), and the pane width a dialog can give when the user drags
    /// the pane's grip (#239). Neither needs a window.
    /// </summary>
    [TestFixture]
    public class DialogInsidePaneTests
    {
        [Test]
        public void FittedWidth_BandContainerWiderThanItsShiftedParent_EndsAtTheParentsEdge()
        {
            // Measured in Windows Sandbox: the top bar's container is 964 px wide after the shift, and
            // the band container inside it kept the 1184 px it took when the dialog was 220 px wider.
            Assert.That(DialogInsidePane.FittedWidth(228, 228 + 1184, 228, 228 + 964), Is.EqualTo(964));
        }

        [Test]
        public void FittedWidth_ChildThatFits_KeepsItsWidth()
        {
            Assert.That(DialogInsidePane.FittedWidth(300, 900, 228, 1192), Is.EqualTo(600));
            Assert.That(DialogInsidePane.FittedWidth(228, 1192, 228, 1192), Is.EqualTo(964));
        }

        [Test]
        public void FittedWidth_ChildStartingOutsideItsParent_IsLeftAlone()
        {
            Assert.That(DialogInsidePane.FittedWidth(100, 1400, 228, 1192), Is.EqualTo(1300));
            Assert.That(DialogInsidePane.FittedWidth(1200, 1400, 228, 1192), Is.EqualTo(200));
        }

        [TestCase(true, true, true, TestName = "UserResizeMissed: a size change inside the move/size loop is the user's resize (size grip, keyboard)")]
        [TestCase(true, false, false, TestName = "UserResizeMissed: a size change outside any loop is the dialog resizing itself")]
        [TestCase(false, true, false, TestName = "UserResizeMissed: a move with no size change is not a resize")]
        [TestCase(false, false, false, TestName = "UserResizeMissed: nothing changed")]
        public void UserResizeMissed_NeedsASizeChangeInsideTheLoop(bool sizeChanged, bool loopActive, bool expected)
        {
            Assert.That(DialogInsidePane.UserResizeMissed(sizeChanged, loopActive), Is.EqualTo(expected));
        }

        [Test]
        public void FitWidth_RoomToSpare_TakesTheRequestedWidth()
        {
            Assert.That(DialogInsidePane.FitWidth(300, 1200, 600), Is.EqualTo(300));
        }

        [Test]
        public void FitWidth_RequestOutsideThePaneLimits_IsClampedTo160Through400()
        {
            Assert.That(DialogInsidePane.FitWidth(100, 1600, 600), Is.EqualTo(160));
            Assert.That(DialogInsidePane.FitWidth(900, 1600, 600), Is.EqualTo(400));
        }

        [Test]
        public void FitWidth_RequestThatWouldSqueezeTheContent_IsCutToWhatFits()
        {
            // An 1000 px dialog that must keep 600 px of content can give the pane 400 at most, and
            // a 900 px one only 300.
            Assert.That(DialogInsidePane.FitWidth(400, 1000, 600), Is.EqualTo(400));
            Assert.That(DialogInsidePane.FitWidth(400, 900, 600), Is.EqualTo(300));
        }

        [Test]
        public void WidthFromCursor_FollowsTheCursorDistance_NotASumOfReports()
        {
            // An 80 px drag from 220 px asks for 300 px, however many move reports it took. Adding up a
            // still thumb's reports used to reach the 400 px limit instead (#239).
            Assert.That(PowerPane.UI.SidebarControl.WidthFromCursor(220, 500, 580, false), Is.EqualTo(300));
            Assert.That(PowerPane.UI.SidebarControl.WidthFromCursor(300, 580, 500, false), Is.EqualTo(220));
        }

        [Test]
        public void WidthFromCursor_LeftGrip_WidensWhenDraggedLeft()
        {
            Assert.That(PowerPane.UI.SidebarControl.WidthFromCursor(220, 1000, 940, true), Is.EqualTo(280));
        }

        [Test]
        public void FitWidth_DialogTooNarrowForAnyPane_StillReturnsThePaneMinimum()
        {
            Assert.That(DialogInsidePane.FitWidth(300, 700, 600), Is.EqualTo(160));
        }

        // A dialog wide enough to keep 600 px of its own beside the pane shares its width, so it closes
        // at the size it opened at. Widening it made a Select Folder dialog reopen one pane wider each
        // time, because the shell records the size before the pane's width comes back off.
        [TestCase(1420, 220, 600, true)]
        [TestCase(820, 220, 600, true, Description = "exactly the minimum")]
        [TestCase(819, 220, 600, false, Description = "one pixel short, so it is widened")]
        [TestCase(2520, 400, 600, true, Description = "a dialog grown near the screen's width")]
        [TestCase(1420, 0, 600, false, Description = "no pane width")]
        public void WantsSharedWidth_OnlyWhenTheContentKeepsTheMinimum(int dialog, int pane, int min, bool expected)
        {
            Assert.That(DialogInsidePane.WantsSharedWidth(dialog, pane, min), Is.EqualTo(expected));
        }

        // The sweep runs a relayout pass about once a second. Repainting the dialog on a pass that moved
        // nothing made it erase and redraw everything, synchronously, for as long as it was open.
        [TestCase(0, false, false, false, Description = "an idle pass")]
        [TestCase(1, false, false, true)]
        [TestCase(0, true, false, true)]
        [TestCase(0, false, true, true)]
        public void NeedsRepaint_OnlyWhenThePassChangedSomething(int moved, bool hostResized, bool sizeChanged, bool expected)
        {
            Assert.That(DialogInsidePane.NeedsRepaint(moved, hostResized, sizeChanged), Is.EqualTo(expected));
        }

        // A shared-width dialog restored partly off its work area is brought on screen before the pane
        // attaches at its left edge (Codex review, 2026-11-13).
        [TestCase(100, 1200, 0, 1920, 100, Description = "already inside")]
        [TestCase(-300, 1200, 0, 1920, 0, Description = "partly off the left edge")]
        [TestCase(1000, 1200, 0, 1920, 720, Description = "partly off the right edge")]
        [TestCase(-2900, 1200, -2560, 0, -2560, Description = "a monitor left of the primary one")]
        [TestCase(-1500, 1200, -2560, 0, -1500, Description = "inside a monitor with negative coordinates")]
        [TestCase(50, 2500, 0, 1920, 0, Description = "wider than the area")]
        public void ClampStart_KeepsTheWindowInsideTheArea(int start, int length, int areaStart, int areaEnd, int expected)
        {
            Assert.That(DialogInsidePane.ClampStart(start, length, areaStart, areaEnd), Is.EqualTo(expected));
        }

        // The hand-off line (#376). A comma-decimal culture is set to show that the line does not follow
        // it, and the whole line is compared, so nothing but numbers and fixed words can be in it.
        [Test]
        [SetCulture("de-DE")]
        public void FormatHandOff_HoldsNumbersOnly()
        {
            var seen = new DialogFightTotals
            {
                Passes = 13, PutBack = 26, Most = 4, Sized = 13, SpanMs = 1402,
                MinWidth = 1024, MinHeight = 700, MaxWidth = 1024, MaxHeight = 724,
            };
            Assert.That(DialogInsidePane.FormatHandOff("count", seen, 18, 257, 1, 19400),
                Is.EqualTo("route=count passes=13 putBack=26 most=4/18 sized=13 size=1024x700..1024x724 " +
                           "span=1402ms pane=257 refits=1 sinceAttach=19.4s"));
        }

        [Test]
        public void PointParam_PacksXLowAndYHigh()
        {
            Assert.That(PowerPane.Interop.DialogNavigator.PointParam(1841, 17).ToInt64(), Is.EqualTo((17L << 16) | 1841L));
            Assert.That(PowerPane.Interop.DialogNavigator.PointParam(0, 0).ToInt64(), Is.EqualTo(0L));
        }
    
        // Win32ErrorOf (#351): the error code the watcher uses to decide whether to try again.

        [Test]
        public void Win32ErrorOf_AccessDenied_ReadsFive()
        {
            Assert.That(DialogInsidePane.Win32ErrorOf(new System.ComponentModel.Win32Exception(5)), Is.EqualTo(5));
        }

        [Test]
        public void Win32ErrorOf_WrappedWin32Exception_ReadsTheInnerCode()
        {
            var wrapped = new System.InvalidOperationException("outer", new System.ComponentModel.Win32Exception(1400));
            Assert.That(DialogInsidePane.Win32ErrorOf(wrapped), Is.EqualTo(1400));
        }

        [Test]
        public void Win32ErrorOf_OtherOrNoException_IsZero()
        {
            Assert.That(DialogInsidePane.Win32ErrorOf(new System.InvalidOperationException("no code")), Is.EqualTo(0));
            Assert.That(DialogInsidePane.Win32ErrorOf(null), Is.EqualTo(0));
        }
    }
}
