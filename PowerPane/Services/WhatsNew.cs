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
        public const string Version = "4.5.1";

        public static readonly Item[] Items =
        {
            new Item("Escape closes pane menus",
                "Escape now closes a pane menu inside Explorer, and in a Save As or Open dialog it closes the menu instead of cancelling the dialog."),
            new Item("Settings search lands on the control",
                "Choosing a search result inside a collapsed section opens that section, and Check for updates keeps keyboard focus."),
            new Item("New in 4.5.0",
                "Pinned folders can have keyboard shortcuts, a pin can stay at the top of its tab, and a profile can be duplicated."),
        };
    }
}
