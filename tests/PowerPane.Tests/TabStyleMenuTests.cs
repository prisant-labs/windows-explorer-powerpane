using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>The "Icon colour" submenu (#369): a colour needs an icon, a contrast theme ignores
    /// colour, and the header says why the submenu is disabled.</summary>
    [TestFixture]
    public class TabStyleMenuTests
    {
        [TestCase(true, false, true, "Icon colour")]
        [TestCase(false, false, false, "Icon colour (choose an icon first)")]
        [TestCase(true, true, false, "Icon colour (ignored in high contrast)")]
        [TestCase(false, true, false, "Icon colour (ignored in high contrast)")]
        public void ColourSubmenu_StateAndHeader(bool hasIcon, bool highContrast, bool enabled, string header)
        {
            Assert.That(TabStyleMenu.ColorEnabled(hasIcon, highContrast), Is.EqualTo(enabled));
            Assert.That(TabStyleMenu.ColorHeader(hasIcon, highContrast), Is.EqualTo(header));
        }
    }
}
