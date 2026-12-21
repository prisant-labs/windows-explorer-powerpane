using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>The pure half of tab icons and colours (#369): the marker text, the icon catalogue, the
    /// palette, and the brush decision. The store's half is in TabStyleStoreTests.</summary>
    [TestFixture]
    public class TabStyleTests
    {
        // ---- Parse -------------------------------------------------------------

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   \r\n  \r\n")]
        public void Parse_EmptyOrBlank_IsNone(string text)
        {
            var s = TabStyle.Parse(text);
            Assert.That(s.IsEmpty, Is.True);
            Assert.That(s.IconId, Is.Null);
            Assert.That(s.ColorName, Is.Null);
        }

        [Test]
        public void Parse_BothLines_ReadsBoth()
        {
            var s = TabStyle.Parse("icon=star\r\ncolor=blue\r\n");
            Assert.That(s.IconId, Is.EqualTo("star"));
            Assert.That(s.ColorName, Is.EqualTo("Blue"));
        }

        [Test]
        public void Parse_UnknownKey_IsIgnored()
        {
            var s = TabStyle.Parse("shape=square\r\nicon=cloud\r\n");
            Assert.That(s.IconId, Is.EqualTo("cloud"));
            Assert.That(s.ColorName, Is.Null);
        }

        [Test]
        public void Parse_UnknownIdOrColour_ReadsAsNoneForThatField()
        {
            var s = TabStyle.Parse("icon=rocket\r\ncolor=chartreuse\r\n");
            Assert.That(s.IconId, Is.Null);
            Assert.That(s.ColorName, Is.Null);
            Assert.That(TabStyle.Parse("icon=home\r\ncolor=chartreuse").IconId, Is.EqualTo("home"));
            Assert.That(TabStyle.Parse("icon=rocket\r\ncolor=red").ColorName, Is.EqualTo("Red"));
        }

        [Test]
        public void Parse_MixedCaseKeysAndValues_AreRead()
        {
            var s = TabStyle.Parse("ICON=Music\nColor=PURPLE");
            Assert.That(s.IconId, Is.EqualTo("music"));
            Assert.That(s.ColorName, Is.EqualTo("Purple"));
        }

        [Test]
        public void Parse_DuplicateKeys_LastWins()
        {
            var s = TabStyle.Parse("icon=star\r\nicon=work\r\ncolor=red\r\ncolor=teal\r\n");
            Assert.That(s.IconId, Is.EqualTo("work"));
            Assert.That(s.ColorName, Is.EqualTo("Teal"));
        }

        [Test]
        public void Parse_LastDuplicateThatIsUnknown_ClearsTheField()
        {
            Assert.That(TabStyle.Parse("icon=star\r\nicon=rocket\r\n").IconId, Is.Null);
        }

        [Test]
        public void Parse_ExtraWhitespace_IsTrimmed()
        {
            var s = TabStyle.Parse("  icon  =   globe  \r\n\r\n\t color = gray \r\n");
            Assert.That(s.IconId, Is.EqualTo("globe"));
            Assert.That(s.ColorName, Is.EqualTo("Gray"));
        }

        [Test]
        public void Parse_BinaryGarbage_IsNone_AndDoesNotThrow()
        {
            var garbage = new string(Enumerable.Range(0, 300).Select(i => (char)(i * 7 % 256)).ToArray());
            Assert.DoesNotThrow(() => TabStyle.Parse(garbage));
            Assert.That(TabStyle.Parse(garbage).IsEmpty, Is.True);
            Assert.That(TabStyle.Parse("\0\0\0=\0icon").IsEmpty, Is.True);
        }

        // ---- Serialize and Merge -----------------------------------------------

        [Test]
        public void Serialize_BothEmpty_IsNull()
        {
            Assert.That(TabStyle.Serialize(TabStyle.None), Is.Null);
            Assert.That(TabStyle.Serialize(null), Is.Null);
            Assert.That(TabStyle.Serialize(new TabStyle("rocket", "chartreuse")), Is.Null);
        }

        [Test]
        public void Serialize_OneField_WritesOneLine()
        {
            Assert.That(TabStyle.Serialize(new TabStyle("star", null)), Is.EqualTo("icon=star\r\n"));
            Assert.That(TabStyle.Serialize(new TabStyle(null, "Red")), Is.EqualTo("color=red\r\n"));
        }

        [Test]
        public void Serialize_BothFields_WritesIconThenColour()
        {
            Assert.That(TabStyle.Serialize(new TabStyle("Star", "BLUE")), Is.EqualTo("icon=star\r\ncolor=blue\r\n"));
        }

        [Test]
        public void SerializeThenParse_RoundTripsEveryIconAndColour()
        {
            foreach (var icon in TabIcons.All)
                foreach (var color in TabColors.All)
                {
                    var back = TabStyle.Parse(TabStyle.Serialize(new TabStyle(icon.Id, color.Name)));
                    Assert.That(back.IconId, Is.EqualTo(icon.Id));
                    Assert.That(back.ColorName, Is.EqualTo(color.Name));
                }
        }

        [Test]
        public void Merge_ChangesOneField_AndKeepsUnknownLinesExactly()
        {
            var text = "icon=star\r\nfuture=keep this\r\ncolor=red\r\nmood = Calm\r\n";

            var recoloured = TabStyle.Merge(text, TabStyleField.Color, "green");
            var reiconed = TabStyle.Merge(text, TabStyleField.Icon, "code");

            Assert.That(recoloured, Is.EqualTo("icon=star\r\ncolor=green\r\nfuture=keep this\r\nmood = Calm\r\n"));
            Assert.That(reiconed, Is.EqualTo("icon=code\r\ncolor=red\r\nfuture=keep this\r\nmood = Calm\r\n"));
        }

        [Test]
        public void Merge_ChoosingNoIcon_ClearsTheColourToo()
        {
            var text = "icon=star\r\ncolor=red\r\nfuture=1\r\n";
            Assert.That(TabStyle.Merge(text, TabStyleField.Icon, null), Is.EqualTo("future=1\r\n"));
            Assert.That(TabStyle.Merge("icon=star\r\ncolor=red\r\n", TabStyleField.Icon, ""), Is.Null);
        }

        [Test]
        public void Merge_ClearingTheColour_KeepsTheIcon()
        {
            Assert.That(TabStyle.Merge("icon=star\r\ncolor=red\r\n", TabStyleField.Color, null), Is.EqualTo("icon=star\r\n"));
        }

        [Test]
        public void Merge_ClearingFromNoText_IsNull()
        {
            Assert.That(TabStyle.Merge(null, TabStyleField.Icon, null), Is.Null);
            Assert.That(TabStyle.Merge("", TabStyleField.Color, "none"), Is.Null);
        }

        [Test]
        public void Merge_ReplacesDuplicateLines_WithOne()
        {
            var merged = TabStyle.Merge("icon=star\r\nicon=work\r\ncolor=red\r\ncolor=blue\r\n", TabStyleField.Color, "pink");
            Assert.That(merged, Is.EqualTo("icon=star\r\nicon=work\r\ncolor=pink\r\n"));
            Assert.That(TabStyle.Parse(merged).IconId, Is.EqualTo("work"));
        }

        [Test]
        public void Merge_AnUnknownValue_ClearsTheField()
        {
            Assert.That(TabStyle.Merge("icon=star\r\ncolor=red\r\n", TabStyleField.Color, "chartreuse"), Is.EqualTo("icon=star\r\n"));
        }

        [Test]
        public void ALaterIcon_StartsWithNoColour()
        {
            var cleared = TabStyle.Merge("icon=star\r\ncolor=red\r\n", TabStyleField.Icon, null);
            var later = TabStyle.Merge(cleared, TabStyleField.Icon, "home");
            Assert.That(TabStyle.Parse(later).ColorName, Is.Null);
            Assert.That(TabStyle.Parse(later).IconId, Is.EqualTo("home"));
        }

        // ---- icon catalogue ----------------------------------------------------

        [Test]
        public void Catalogue_HasThirteenEntries_InTheAgreedOrder()
        {
            Assert.That(TabIcons.All.Select(i => i.Id), Is.EqualTo(new[]
            {
                "folder", "star", "home", "work", "code", "cloud", "photo",
                "music", "document", "people", "globe", "download", "circle"
            }));
        }

        [Test]
        public void Catalogue_IdsAreUniqueAndLowerCase()
        {
            var ids = TabIcons.All.Select(i => i.Id).ToList();
            Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count));
            foreach (var id in ids) Assert.That(id, Is.EqualTo(id.ToLowerInvariant()));
        }

        [Test]
        public void Catalogue_EveryGlyphIsOnePrivateUseCharacter_AndEveryEntryHasAName()
        {
            foreach (var icon in TabIcons.All)
            {
                Assert.That(icon.Glyph.Length, Is.EqualTo(1), icon.Id);
                Assert.That((int)icon.Glyph[0], Is.InRange(0xE000, 0xF8FF), icon.Id);
                Assert.That(string.IsNullOrWhiteSpace(icon.DisplayName), Is.False, icon.Id);
            }
            Assert.That(TabIcons.All.Select(i => i.Glyph).Distinct().Count(), Is.EqualTo(TabIcons.All.Count));
        }

        [TestCase(@"C:\Windows\Fonts\SegoeIcons.ttf")]
        [TestCase(@"C:\Windows\Fonts\segmdl2.ttf")]
        public void Catalogue_EveryGlyphExistsInTheSegoeIconFonts(string fontPath)
        {
            if (!File.Exists(fontPath)) Assert.Inconclusive(fontPath + " is not installed on this machine");
            var face = new GlyphTypeface(new Uri(fontPath));
            foreach (var icon in TabIcons.All)
                Assert.That(face.CharacterToGlyphMap.ContainsKey(icon.Glyph[0]), Is.True,
                    icon.Id + " (U+" + ((int)icon.Glyph[0]).ToString("X4") + ") is missing from " + Path.GetFileName(fontPath));
        }

        // ---- palette -----------------------------------------------------------

        [Test]
        public void Palette_HasEightUniqueNames_AndUnknownReadsAsNone()
        {
            Assert.That(TabColors.All.Count, Is.EqualTo(8));
            Assert.That(TabColors.All.Select(c => c.Name.ToLowerInvariant()).Distinct().Count(), Is.EqualTo(8));
            Assert.That(TabColors.Find("Chartreuse"), Is.Null);
            Assert.That(TabColors.Find(null), Is.Null);
            Assert.That(TabColors.Find("  BLUE "), Is.Not.Null);
        }

        [Test]
        public void Palette_ValuesAreTheAgreedOnes()
        {
            var blue = TabColors.Find("blue");
            Assert.That(blue.Light, Is.EqualTo(Color.FromRgb(0x00, 0x58, 0xA8)));
            Assert.That(blue.Dark, Is.EqualTo(Color.FromRgb(0x60, 0xCD, 0xFF)));
            Assert.That(TabColors.Find("gray").Light, Is.EqualTo(Color.FromRgb(0x5A, 0x5A, 0x5A)));
        }

        // The WCAG 2.x relative luminance and contrast ratio, as PaneColorTests uses them.
        private static double Channel(byte v)
        {
            double c = v / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private static double Luminance(Color c) { return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B); }

        private static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        // The tint at its own alpha, laid over a solid backdrop.
        private static Color Over(Color tint, Color backdrop)
        {
            double a = tint.A / 255.0;
            return Color.FromRgb(
                (byte)Math.Round(tint.R * a + backdrop.R * (1 - a)),
                (byte)Math.Round(tint.G * a + backdrop.G * (1 - a)),
                (byte)Math.Round(tint.B * a + backdrop.B * (1 - a)));
        }

        [Test]
        public void Palette_EveryColour_HasThreeToOneContrastAgainstEveryPaneBackground()
        {
            foreach (var dark in new[] { false, true })
                foreach (var pane in ThemeService.PaneColorNames)
                {
                    var bg = ThemeService.PreviewColor(pane, dark);
                    var opaque = Color.FromRgb(bg.R, bg.G, bg.B);
                    foreach (var color in TabColors.All)
                    {
                        var value = dark ? color.Dark : color.Light;
                        var where = color.Name + (dark ? " (dark) on " : " (light) on ") + pane;
                        Assert.That(Contrast(value, opaque), Is.GreaterThanOrEqualTo(3.0), where);
                        // The pane is translucent, so the backdrop behind it moves the tint toward
                        // black or white. Both extremes must keep the floor.
                        Assert.That(Contrast(value, Over(bg, Colors.Black)), Is.GreaterThanOrEqualTo(3.0), where + " over black");
                        Assert.That(Contrast(value, Over(bg, Colors.White)), Is.GreaterThanOrEqualTo(3.0), where + " over white");
                    }
                }
        }

        // ---- brush resolver ----------------------------------------------------

        [TestCase(false, null, false, false, TabIconBrush.NotDrawn)]
        [TestCase(false, "Red", false, false, TabIconBrush.NotDrawn)]        // colour without an icon draws nothing
        [TestCase(false, "Red", true, true, TabIconBrush.NotDrawn)]
        [TestCase(true, null, false, false, TabIconBrush.Label)]
        [TestCase(true, "", true, false, TabIconBrush.Label)]
        [TestCase(true, "chartreuse", true, false, TabIconBrush.Label)]      // unknown colour reads as none
        [TestCase(true, "Red", false, false, TabIconBrush.PaletteLight)]
        [TestCase(true, "red", true, false, TabIconBrush.PaletteDark)]
        [TestCase(true, "Red", false, true, TabIconBrush.Label)]             // high contrast ignores the colour
        [TestCase(true, "Red", true, true, TabIconBrush.Label)]
        public void ResolveIconColor_TruthTable(bool hasIcon, string color, bool isDark, bool highContrast, TabIconBrush expected)
        {
            Assert.That(TabStyle.ResolveIconColor(hasIcon, color, isDark, highContrast), Is.EqualTo(expected));
        }
    }
}
