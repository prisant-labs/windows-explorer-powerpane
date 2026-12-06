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
        public const string Version = "4.7.0";

        public static readonly Item[] Items =
        {
            new Item("Send a tab to another profile",
                "Right-click a tab and choose Move to profile or Copy to profile. It arrives as a group of its own, with its pins."),
            new Item("Groups named by their tabs",
                "Settings names each group the way the pane does, and says that moving or deleting a group takes every tab."),
            new Item("Refused shortcuts say so",
                "When another program holds the pane's or the quick switcher's shortcut, Settings says Windows refused it."),
            new Item("New in 4.6.1",
                "A drive dragged into a tab is named for its letter, and tab drags land where the marker shows."),
        };
    }
}
