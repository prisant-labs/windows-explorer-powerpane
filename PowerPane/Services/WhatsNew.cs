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
        public const string Version = "4.9.0";

        public static readonly Item[] Items =
        {
            new Item("Folder clicks",
                "A click works while another Explorer window is hung, opens a new window if Explorer lost track of yours, and uses the front tab."),
            new Item("Double-click changed",
                "A double-click on a tab now expands or collapses its group. To rename instead, see Settings, Keyboard and mouse."),
            new Item("Tab icons and colours",
                "Right-click a tab and choose Icon, then Icon colour if you like. Nothing changes until you do."),
            new Item("File dialogs",
                "Moving a dialog just after it opens no longer pushes the pane out beside it, and a dialog that refuses the pane is left alone."),
            new Item("Background work and startup",
                "More slow work runs in the background, and with several windows open, panes now appear one at a time."),
        };
    }
}
