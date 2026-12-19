using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>Covers the pane counts the resource line reports (#361). Each owner publishes its own
    /// field and the reader adds them, so neither owner can overwrite the other.</summary>
    [TestFixture]
    public class PaneCountsTests
    {
        [SetUp]
        public void Reset() { ResetAll(); }

        [TearDown]
        public void Clean() { ResetAll(); }

        private static void ResetAll()
        {
            PaneCounts.SetExplorerInside(0);
            PaneCounts.SetDialogInside(0);
            PaneCounts.SetExplorerBeside(0);
            PaneCounts.SetDialogBeside(0);
            PaneCounts.SetFollowedTabs(0);
        }

        [Test]
        public void Inside_AddsExplorerAndDialogPanes()
        {
            PaneCounts.SetExplorerInside(3);
            PaneCounts.SetDialogInside(2);
            Assert.That(PaneCounts.Inside, Is.EqualTo(5));
            Assert.That(PaneCounts.Beside, Is.EqualTo(0));
        }

        [Test]
        public void Beside_AddsFollowerAndDialogPanes()
        {
            PaneCounts.SetExplorerBeside(4);
            PaneCounts.SetDialogBeside(1);
            Assert.That(PaneCounts.Beside, Is.EqualTo(5));
            Assert.That(PaneCounts.Inside, Is.EqualTo(0));
        }

        [Test]
        public void OneOwnerPublishing_DoesNotOverwriteTheOther()
        {
            PaneCounts.SetExplorerInside(2);
            PaneCounts.SetDialogInside(1);
            PaneCounts.SetDialogInside(0);
            Assert.That(PaneCounts.Inside, Is.EqualTo(2));
            PaneCounts.SetExplorerInside(0);
            Assert.That(PaneCounts.Inside, Is.EqualTo(0));
        }

        [Test]
        public void FollowedTabs_ReadsWhatWasPublished()
        {
            PaneCounts.SetFollowedTabs(7);
            Assert.That(PaneCounts.FollowedTabs, Is.EqualTo(7));
        }

        [TestCase(0, 0, 0)]
        [TestCase(2, 3, 5)]
        [TestCase(-4, 3, 3)]
        [TestCase(2, -1, 2)]
        public void Add_TreatsNegativeAsZero(int a, int b, int expected)
        {
            Assert.That(PaneCounts.Add(a, b), Is.EqualTo(expected));
        }
    }
}
