using System.Threading;

namespace PowerPane.Services
{
    /// <summary>
    /// How many panes PowerPane has open right now, for the resource line in debug.log (#361). The
    /// watchers' dictionaries belong to the UI thread or the listener thread, so the timer never reads
    /// them. Each owner publishes its own count here with a single volatile write, right after it changes
    /// its collection, and the timer reads the numbers. Two owners can contribute to one figure, so each
    /// has its own field and the figure is their sum, which keeps either from overwriting the other.
    /// </summary>
    internal static class PaneCounts
    {
        private static int _explorerInside;
        private static int _dialogInside;
        private static int _explorerBeside;
        private static int _dialogBeside;
        private static int _followedTabs;

        public static void SetExplorerInside(int n) { Volatile.Write(ref _explorerInside, n); }
        public static void SetDialogInside(int n) { Volatile.Write(ref _dialogInside, n); }
        public static void SetExplorerBeside(int n) { Volatile.Write(ref _explorerBeside, n); }
        public static void SetDialogBeside(int n) { Volatile.Write(ref _dialogBeside, n); }
        public static void SetFollowedTabs(int n) { Volatile.Write(ref _followedTabs, n); }

        /// <summary>Explorer windows with a pane inside, plus file dialogs with a pane inside.</summary>
        public static int Inside { get { return Add(Volatile.Read(ref _explorerInside), Volatile.Read(ref _dialogInside)); } }

        /// <summary>Explorer windows with a follower pane beside them, plus file dialogs with a pane beside.</summary>
        public static int Beside { get { return Add(Volatile.Read(ref _explorerBeside), Volatile.Read(ref _dialogBeside)); } }

        /// <summary>Explorer tabs the navigation listener follows.</summary>
        public static int FollowedTabs { get { return Volatile.Read(ref _followedTabs); } }

        /// <summary>Adds two published counts. A negative figure reads as zero, so a bad publish can never
        /// make the sum look smaller than the other owner's own count.</summary>
        internal static int Add(int a, int b)
        {
            return (a < 0 ? 0 : a) + (b < 0 ? 0 : b);
        }
    }
}
