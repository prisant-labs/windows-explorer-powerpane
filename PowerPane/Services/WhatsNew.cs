namespace PowerPane.Services
{
    /// <summary>The short summary of this version on the About page (#208). It ships inside the
    /// program rather than arriving over the network, because the update check is PowerPane's only
    /// request of its own, and because this way it also works offline.
    ///
    /// Update this at every release, as docs/DEVELOPMENT.md's release steps say. A unit test fails
    /// when <see cref="Version"/> differs from the assembly's version, so a release cannot ship the
    /// last release's summary by accident. Keep it to a few lines: the full notes are one click away.</summary>
    internal static class WhatsNew
    {
        internal struct Item
        {
            public readonly string Title;
            public readonly string Summary;

            public Item(string title, string summary)
            {
                Title = title;
                Summary = summary;
            }
        }

        /// <summary>The version these lines describe, spelled as its release tag spells it after the "v".</summary>
        public const string Version = "4.5.0";

        public static readonly Item[] Items =
        {
            new Item("Pin shortcuts",
                "Turn on Pin shortcuts under Settings > Keyboard and mouse, then give a pinned folder Ctrl+Alt and a number from 1 to 9 with Assign shortcut in its menu."),
            new Item("Keep a pin at the top",
                "Right-click a pin and choose Pin to top, and it stays above the tab's other pins in every sort order."),
            new Item("Duplicate a profile",
                "Open a profile under Settings > Groups & profiles and press the copy button beside its name to copy every group, tab and pin into a new profile of its own."),
        };
    }
}
