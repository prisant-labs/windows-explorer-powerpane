using System.Collections.Generic;
using System.Windows;
using NUnit.Framework;
using PowerPane.UI;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers the arithmetic behind reordering a tab by drag (#333): which gap the pointer is over,
    /// and where the lifted tab goes. No window is shown; the tab positions are invented numbers.
    /// </summary>
    [TestFixture]
    public class TabDragTests
    {
        // Three tabs, 40 wide, side by side: middles at 20, 60 and 100.
        private static readonly double[] Lefts = { 0, 40, 80 };
        private static readonly double[] Widths = { 40, 40, 40 };

        [TestCase(5, 0)]
        [TestCase(25, 1)]
        [TestCase(59, 1)]
        [TestCase(61, 2)]
        [TestCase(101, 3)]
        [TestCase(500, 3)]
        public void TabGapAt_CountsTheMiddlesLeftOfThePointer(double x, int gap)
        {
            Assert.That(GroupSection.TabGapAt(x, Lefts, Widths), Is.EqualTo(gap));
        }

        [Test]
        public void TabGapAt_NoTabs_IsTheFirstGap()
        {
            Assert.That(GroupSection.TabGapAt(30, new List<double>(), new List<double>()), Is.EqualTo(0));
        }

        [Test]
        public void TabIndexWithoutSource_MovingRight_IsOneLess()
        {
            // The first of three tabs dropped between the second and third: gap 2 with the tab still
            // in the row, index 1 once it is lifted out, giving 2, 1, 3. Before the fix it landed at
            // index 2 and gave 2, 3, 1.
            Assert.That(GroupSection.TabIndexWithoutSource(2, 0), Is.EqualTo(1));
            Assert.That(GroupSection.TabIndexWithoutSource(3, 0), Is.EqualTo(2), "after the last tab");
        }

        [Test]
        public void TabIndexWithoutSource_MovingLeft_IsUnchanged()
        {
            Assert.That(GroupSection.TabIndexWithoutSource(0, 2), Is.EqualTo(0));
            Assert.That(GroupSection.TabIndexWithoutSource(1, 2), Is.EqualTo(1));
        }

        [TestCase(1, 1)]
        [TestCase(2, 1)]
        public void TabIndexWithoutSource_EitherSideOfItself_IsItsOwnPlace(int gap, int source)
        {
            Assert.That(GroupSection.TabIndexWithoutSource(gap, source), Is.EqualTo(source));
        }

        [Test]
        public void TabIndexWithoutSource_UnknownSource_IsTheGap()
        {
            Assert.That(GroupSection.TabIndexWithoutSource(2, -1), Is.EqualTo(2));
        }

        [TestCase(0, 0, true)]
        [TestCase(99.9, 19.9, true)]
        [TestCase(100, 10, false)]
        [TestCase(10, 20, false)]
        [TestCase(-1, 10, false)]
        [TestCase(10, -0.5, false)]
        public void IsInside_OnlyPointsWithinTheRow(double x, double y, bool expected)
        {
            Assert.That(GroupSection.IsInside(new Point(x, y), new Size(100, 20)), Is.EqualTo(expected));
        }
    }
}
