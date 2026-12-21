using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Media;

namespace PowerPane.Services
{
    /// <summary>Which half of a tab's style an edit changes (#369).</summary>
    public enum TabStyleField { Icon, Color }

    /// <summary>Which brush draws a tab's icon (#369). NotDrawn means the tab has no icon.</summary>
    public enum TabIconBrush { NotDrawn, Label, PaletteLight, PaletteDark }

    /// <summary>One icon a tab may carry. Glyph is one private-use character from Segoe Fluent Icons,
    /// which Segoe MDL2 Assets also holds at the same code point.</summary>
    internal sealed class TabIconInfo
    {
        public TabIconInfo(string id, string displayName, string glyph)
        {
            Id = id; DisplayName = displayName; Glyph = glyph;
        }
        public string Id { get; private set; }
        public string DisplayName { get; private set; }
        public string Glyph { get; private set; }
    }

    /// <summary>One colour a tab's icon may take, with a value for each theme.</summary>
    internal sealed class TabColorInfo
    {
        public TabColorInfo(string name, Color light, Color dark)
        {
            Name = name; Light = light; Dark = dark;
        }
        public string Name { get; private set; }
        public Color Light { get; private set; }
        public Color Dark { get; private set; }
    }

    /// <summary>The icons a tab can carry, in the order the picker lists them. "None" is not an
    /// entry: a tab with no icon simply has no marker line.</summary>
    /// <summary>The state and wording of the "Icon colour" submenu (#369). A colour needs an icon, and
    /// a contrast theme ignores colour, so the submenu is disabled in both cases and its header says
    /// why.</summary>
    internal static class TabStyleMenu
    {
        public static bool ColorEnabled(bool hasIcon, bool highContrast) { return hasIcon && !highContrast; }

        public static string ColorHeader(bool hasIcon, bool highContrast)
        {
            if (highContrast) return "Icon colour (ignored in high contrast)";
            return hasIcon ? "Icon colour" : "Icon colour (choose an icon first)";
        }
    }

    internal static class TabIcons
    {
        // The code points were checked by eye in Segoe Fluent Icons and in Segoe MDL2 Assets.
        // Glyphs are written as escapes, because a private-use character is dropped by some tools.
        public static readonly IReadOnlyList<TabIconInfo> All = new[]
        {
            new TabIconInfo("folder",   "Folder",    "\uF12B"),
            new TabIconInfo("star",     "Star",      "\uE734"),
            new TabIconInfo("home",     "Home",      "\uE80F"),
            new TabIconInfo("work",     "Work",      "\uE821"),
            new TabIconInfo("code",     "Code",      "\uE943"),
            new TabIconInfo("cloud",    "Cloud",     "\uE753"),
            new TabIconInfo("photo",    "Photos",    "\uEB9F"),
            new TabIconInfo("music",    "Music",     "\uE8D6"),
            new TabIconInfo("document", "Document",  "\uE8A5"),
            new TabIconInfo("people",   "People",    "\uE716"),
            new TabIconInfo("globe",    "Globe",     "\uE774"),
            new TabIconInfo("download", "Downloads", "\uE896"),
            // A plain filled circle, so a tab can be tagged by colour alone.
            new TabIconInfo("circle",   "Circle",    "\uE91F"),
        };

        /// <summary>The entry for an id, ignoring case, or null for an empty or unknown id.</summary>
        public static TabIconInfo Find(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            var t = id.Trim();
            return All.FirstOrDefault(i => string.Equals(i.Id, t, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The colours a tab's icon can take. A colour tints the icon only, and it needs an
    /// icon to show.</summary>
    internal static class TabColors
    {
        private static Color C(uint rgb)
        {
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        public static readonly IReadOnlyList<TabColorInfo> All = new[]
        {
            new TabColorInfo("Red",    C(0xB3261E), C(0xFF7B72)),
            new TabColorInfo("Orange", C(0x9A4D00), C(0xFFA24A)),
            new TabColorInfo("Green",  C(0x0F6B0F), C(0x6CCB5F)),
            new TabColorInfo("Teal",   C(0x00695F), C(0x4CC2BA)),
            new TabColorInfo("Blue",   C(0x0058A8), C(0x60CDFF)),
            new TabColorInfo("Purple", C(0x6A3BB0), C(0xB79CFF)),
            new TabColorInfo("Pink",   C(0xB0155A), C(0xFF86B8)),
            new TabColorInfo("Gray",   C(0x5A5A5A), C(0xB4B4B4)),
        };

        /// <summary>The entry for a name, ignoring case, or null for an empty or unknown name.</summary>
        public static TabColorInfo Find(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var t = name.Trim();
            return All.FirstOrDefault(c => string.Equals(c.Name, t, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// A tab's optional icon and icon colour (#369), kept in a small marker file named .pane-style
    /// inside the tab's folder, beside .pane-sort. See docs/internal/decisions/0003. The file holds
    /// at most two lines, "icon=&lt;id&gt;" and "color=&lt;name&gt;". Keys and values ignore case.
    /// An unknown key, id or colour, or an unreadable file, reads as none for that field. The last
    /// duplicate line wins. Both fields are null when unset: IconId is a catalogue id in lower case
    /// and ColorName is a palette name as <see cref="TabColors"/> spells it.
    /// </summary>
    internal sealed class TabStyle
    {
        public const string MarkerFileName = ".pane-style";

        public static readonly TabStyle None = new TabStyle(null, null);

        public TabStyle(string iconId, string colorName)
        {
            var icon = TabIcons.Find(iconId);
            var color = TabColors.Find(colorName);
            IconId = icon != null ? icon.Id : null;
            ColorName = color != null ? color.Name : null;
        }

        public string IconId { get; private set; }
        public string ColorName { get; private set; }
        public bool IsEmpty { get { return IconId == null && ColorName == null; } }

        /// <summary>Reads the text of a marker file. Null, empty or unreadable text is no style.</summary>
        public static TabStyle Parse(string text)
        {
            string icon = null, color = null;
            foreach (var line in Lines(text))
            {
                string key, value;
                if (!Split(line, out key, out value)) continue;
                if (key == "icon") icon = value;          // the last duplicate wins, even when it is unknown
                else if (key == "color") color = value;
            }
            return new TabStyle(icon, color);
        }

        /// <summary>The marker text for a style, or null when both fields are empty, which means the
        /// marker file is deleted. A colour with no icon is written as given, though it draws nothing.</summary>
        public static string Serialize(TabStyle style)
        {
            if (style == null || style.IsEmpty) return null;
            var sb = new StringBuilder();
            if (style.IconId != null) sb.Append("icon=").Append(style.IconId).Append("\r\n");
            if (style.ColorName != null) sb.Append("color=").Append(style.ColorName.ToLowerInvariant()).Append("\r\n");
            return sb.ToString();
        }

        /// <summary>Changes one field of the marker text it is given and keeps every other line, such
        /// as a key a later build wrote, exactly as read. A value that is empty or unknown clears the
        /// field. Choosing no icon clears the colour in the same write. Returns the new marker text,
        /// or null when no line is left, which means the marker file is deleted.</summary>
        public static string Merge(string existingText, TabStyleField field, string value)
        {
            string newIcon = null, newColor = null;
            bool changeIcon = field == TabStyleField.Icon;
            if (changeIcon) { var i = TabIcons.Find(value); newIcon = i != null ? i.Id : null; }
            else { var c = TabColors.Find(value); newColor = c != null ? c.Name.ToLowerInvariant() : null; }

            var kept = new List<string>();
            foreach (var line in Lines(existingText))
            {
                string key, v;
                if (Split(line, out key, out v))
                {
                    if (key == "icon" && changeIcon) continue;
                    if (key == "color" && (!changeIcon || newIcon == null)) continue;
                }
                kept.Add(line);
            }

            var lines = new List<string>();
            if (changeIcon)
            {
                if (newIcon != null) lines.Add("icon=" + newIcon);
                lines.AddRange(kept);
            }
            else
            {
                lines.AddRange(kept);
                if (newColor != null) lines.Add("color=" + newColor);
            }
            // Canonical order: the icon line, then the colour line, then lines this build does not know.
            var ordered = lines.Where(l => IsKey(l, "icon")).Concat(lines.Where(l => IsKey(l, "color")))
                .Concat(lines.Where(l => !IsKey(l, "icon") && !IsKey(l, "color"))).ToList();
            if (ordered.Count == 0) return null;
            return string.Join("\r\n", ordered) + "\r\n";
        }

        /// <summary>Decides which brush draws a tab's icon. Colour needs an icon, so a tab with no icon
        /// draws nothing. A high contrast theme ignores the stored colour and uses the label brush. A
        /// missing or unknown colour also uses the label brush. Pure, so a test needs no window.</summary>
        public static TabIconBrush ResolveIconColor(bool hasIcon, string colorName, bool isDark, bool highContrast)
        {
            if (!hasIcon) return TabIconBrush.NotDrawn;
            if (highContrast) return TabIconBrush.Label;
            if (TabColors.Find(colorName) == null) return TabIconBrush.Label;
            return isDark ? TabIconBrush.PaletteDark : TabIconBrush.PaletteLight;
        }

        private static IEnumerable<string> Lines(string text)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            foreach (var raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // Binary garbage can hold control characters; a line with one is not a style line.
                var line = raw.Trim();
                if (line.Length > 0) yield return line;
            }
        }

        private static bool Split(string line, out string key, out string value)
        {
            key = value = null;
            int eq = line.IndexOf('=');
            if (eq <= 0) return false;
            key = line.Substring(0, eq).Trim().ToLowerInvariant();
            value = line.Substring(eq + 1).Trim();
            return true;
        }

        private static bool IsKey(string line, string key)
        {
            string k, v;
            return Split(line, out k, out v) && k == key;
        }
    }
}
