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
        public const string Version = "4.11.0";

        public static readonly Item[] Items =
        {
            new Item("Hide a tab",
                "Hide tab, in a tab's right-click menu, takes a tab out of the pane without deleting it. A switch under Groups & profiles in Settings shows it again."),
            new Item("Duplicate a tab or a group",
                "The right-click menus can copy a tab or a group, with its pins, order, sorting, icon and colour."),
            new Item("Collapsed groups stay collapsed",
                "Reordering, adding or duplicating a group no longer opens the collapsed groups below it."),
            new Item("Moving a group to another drive",
                "A group can now be moved to a profile whose groups are on another drive."),
        };
    }
}
