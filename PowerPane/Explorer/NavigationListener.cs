using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using PowerPane.Interop;
using PowerPane.Services;

namespace PowerPane.Explorer
{
    /// <summary>
    /// Hears every Explorer folder change as it happens, so WindowFolderHistory knows each folder a
    /// window visited however briefly. RecentTracker polls every two seconds, and a visit shorter than
    /// that (into a subfolder and straight back, or two levels up in a row) never reached the history,
    /// so Copy path took the subfolder Explorer selects after Up or Back for a choice the user made.
    /// Each Explorer tab is a shell window that raises DWebBrowserEvents2.NavigateComplete2, with the
    /// new folder's path as its URL argument; this class subscribes to every one.
    ///
    /// Measured in Windows Sandbox before this was written. The listener runs on its own MTA thread.
    /// Explorer calls an event sink synchronously from its own UI thread, so a sink that waited on a
    /// message loop could stall Explorer's navigation; on an STA, a Navigate2 made from the same thread
    /// as the sink hung outright. From an MTA thread, events arrive on COM's own worker threads with no
    /// message loop at all. The cost is that QueryService for the tab's handle fails from this
    /// apartment, so the history is kept per Explorer window rather than per tab, and deep enough
    /// (WindowFolderHistory.Depth) to cover a few navigations in another tab of the same window.
    ///
    /// The sink takes the folder from the event's own argument and records it under a lock. It never
    /// calls back into Explorer, because a later read would already see the folder after the next
    /// navigation, which is exactly the visit this class exists to catch. New windows and tabs are
    /// picked up from DShellWindowsEvents.WindowRegistered, with a slow fallback check of the window
    /// count, and everything is rebuilt after a COM failure, such as an Explorer restart.
    /// </summary>
    internal sealed class NavigationListener : IDisposable
    {
        private const int FallbackCheckMs = 5000;
        private const int RetryAfterFailureMs = 3000;
        private const int MaxWindows = 64;
        private const int MaxQuickRetries = 5;
        private int _failedSyncs;

        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private volatile bool _stop;
        private Thread _thread;

        // Listener thread only.
        private object _shell, _windows;
        private IConnectionPoint _windowsPoint;
        private int _windowsCookie;
        private readonly List<Subscription> _subs = new List<Subscription>();
        private int _lastCount = -1;
        private volatile bool _dirty = true;
        private bool _retrySoon;
        private const int RetrySoonMs = 300;

        private sealed class Subscription
        {
            public object Window;
            public IConnectionPoint Point;
            public int Cookie;
            public NavigationBrowserSink Sink;
        }

        public void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "PowerPane navigation listener" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        private void Loop()
        {
            while (!_stop)
            {
                int wait = FallbackCheckMs;
                try
                {
                    _retrySoon = false;
                    EnsureShell();
                    int count = ToInt(Get(_windows, "Count"));
                    if (_dirty || count != _lastCount) Sync(count);
                    PruneClosed();
                    if (_retrySoon) wait = RetrySoonMs;
                }
                catch (Exception ex)
                {
                    // Explorer restarting is the usual cause: every proxy held here is now dead.
                    Log.Event("navigation listener", "shell windows unavailable; rebuilding", ex);
                    Reset(unadvise: false);
                    wait = RetryAfterFailureMs;
                }
                _wake.WaitOne(wait);
            }
            Reset(unadvise: true);
        }

        private void EnsureShell()
        {
            if (_windows != null) return;
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) throw new InvalidOperationException("Shell.Application is not registered.");
            _shell = Activator.CreateInstance(type);
            _windows = Call(_shell, "Windows");
            var container = _windows as IConnectionPointContainer;
            if (container != null)
            {
                Guid iid = typeof(DShellWindowsEvents).GUID;
                container.FindConnectionPoint(ref iid, out _windowsPoint);
                _windowsPoint.Advise(new NavigationWindowsSink(OnWindowsChanged), out _windowsCookie);
            }
            _dirty = true;
        }

        /// <summary>Subscribes to every shell window not already followed, and lets go of every one the
        /// shell no longer lists. The same COM object comes back as the same RCW on this thread, so a
        /// window seen before is recognized by reference and never subscribed twice; a second
        /// subscription would record every navigation twice. Letting go here, and not only on OnQuit,
        /// keeps a tab that closed without announcing it from holding one of the MaxWindows places
        /// for good, which would leave later tabs unfollowed.</summary>
        private void Sync(int count)
        {
            _dirty = false;
            _lastCount = count;
            int added = 0;
            bool complete = true;   // every listed window was read, so a followed one missing from it is gone
            var listed = new List<object>(count);
            for (int i = 0; i < count; i++)
            {
                object w = null;
                try { w = Call(_windows, "Item", i); }
                catch { complete = false; }
                if (w == null) continue;
                if (Followed(w)) { listed.Add(w); continue; }
                if (_subs.Count >= MaxWindows) { Release(w); continue; }

                var container = w as IConnectionPointContainer;
                if (container == null) { Release(w); continue; }
                // #358: the point and the cookie stay in locals until Advise has succeeded and the
                // subscription is in _subs, so a failure part-way releases what this attempt acquired
                // and nothing else.
                IConnectionPoint point = null;
                NavigationBrowserSink sink = null;
                int cookie = 0;
                bool advised = false, followed = false;
                try
                {
                    // A precaution, never seen in testing: a window caught the moment it registers might
                    // not have its HWND yet, and its events would be recorded under no window and lost.
                    // Leave it unfollowed and try again shortly. Read before the connection point is
                    // acquired, so a tab with no handle yet acquires nothing (#358).
                    long hwnd = ToLong(Get(w, "HWND"));
                    if (hwnd == 0) { Release(w); _dirty = true; _retrySoon = true; continue; }
                    Guid iid = typeof(DWebBrowserEvents2).GUID;
                    container.FindConnectionPoint(ref iid, out point);
                    sink = new NavigationBrowserSink(new IntPtr(hwnd), _wake);
                    point.Advise(sink, out cookie);
                    advised = true;
                    _subs.Add(new Subscription { Window = w, Point = point, Cookie = cookie, Sink = sink });
                    PaneCounts.SetFollowedTabs(_subs.Count); // #361
                    followed = true;
                }
                catch (Exception ex)
                {
                    Log.Event("navigation listener", "could not follow a shell window", ex);
                    if (sink != null) sink.Kill();
                    // Unadvise only when Advise had succeeded before a later step threw; otherwise no
                    // subscription exists and Explorer has nothing to drop (#358).
                    var cleanup = CleanupFor(point != null, advised);
                    if ((cleanup & AttemptCleanup.Unadvise) != 0) { try { point.Unadvise(cookie); } catch { } }
                    if ((cleanup & AttemptCleanup.ReleasePoint) != 0) Release(point);
                    Release(w);
                    complete = false;
                }
                if (followed)
                {
                    // #358: no Marshal.ReleaseComObject for the re-read window in the Followed branch
                    // above. Item returns the same COM object as the same RCW the subscription holds, so
                    // releasing it could take the wrapper's count to zero and detach the subscription,
                    // and the next Sync would subscribe the tab a second time and record every
                    // navigation twice.
                    listed.Add(w);
                    added++;
                }
            }
            // A window that could not be read or followed is tried again: the count alone would not
            // change, so without this the tab stayed unfollowed for as long as no window opened or
            // closed. A few quick retries, then the slow check keeps trying.
            if (!complete)
            {
                _dirty = true;
                if (++_failedSyncs <= MaxQuickRetries) _retrySoon = true;
            }
            else _failedSyncs = 0;

            int removed = 0;
            for (int i = _subs.Count - 1; i >= 0 && complete; i--)
            {
                if (listed.Exists(x => ReferenceEquals(x, _subs[i].Window))) continue;
                Drop(_subs[i], unadvise: true);
                _subs.RemoveAt(i);
                removed++;
            }
            if (removed > 0) PaneCounts.SetFollowedTabs(_subs.Count);
            if (added > 0 || removed > 0) LogFollowing();
        }

        private void LogFollowing()
        {
            var windows = new List<string>();
            foreach (var sub in _subs) windows.Add(sub.Sink.Window.ToString("X"));
            Log.Event("navigation listener", "following " + _subs.Count + " Explorer tab(s) in window(s) " + string.Join(",", windows));
        }

        // Raised on a COM worker thread when a window or tab opens or closes.
        private void OnWindowsChanged() { _dirty = true; try { _wake.Set(); } catch { } }

        private bool Followed(object w)
        {
            foreach (var s in _subs) if (ReferenceEquals(s.Window, w)) return true;
            return false;
        }

        /// <summary>Drops the tabs that announced OnQuit. Their windows are gone, so unadvising is a
        /// courtesy that may fail.</summary>
        private void PruneClosed()
        {
            int removed = 0;
            for (int i = _subs.Count - 1; i >= 0; i--)
            {
                if (!_subs[i].Sink.Quit) continue;
                Drop(_subs[i], unadvise: true);
                _subs.RemoveAt(i);
                removed++;
            }
            if (removed > 0) PaneCounts.SetFollowedTabs(_subs.Count);
            if (removed > 0) { _dirty = true; LogFollowing(); }
        }

        private void Reset(bool unadvise)
        {
            foreach (var s in _subs) Drop(s, unadvise);
            _subs.Clear();
            PaneCounts.SetFollowedTabs(0);
            if (_windowsPoint != null)
            {
                if (unadvise) { try { _windowsPoint.Unadvise(_windowsCookie); } catch { } }
                Release(_windowsPoint);
                _windowsPoint = null;
            }
            Release(_windows); _windows = null;
            Release(_shell); _shell = null;
            _lastCount = -1;
            _dirty = true;
        }

        /// <summary>Whether a dropped subscription's sink is silenced. Only a drop that unadvises is, so a
        /// COM-failure reset leaves its orphans recording until the rebuild (#358).</summary>
        internal static bool ShouldKillSink(bool unadvise) { return unadvise; }

        private static void Drop(Subscription s, bool unadvise)
        {
            // #358: mark the sink dead first, so an event Explorer delivers after this point records
            // nothing and wakes nothing, whether or not the Unadvise below succeeds. Reset(false) is
            // the exception: Explorer is probably still alive, and its orphaned sinks keep recording
            // until the rebuild, which the history needs ("Selection actions" trap). Their duplicate
            // records are harmless, because WindowFolderHistory.Push moves a known folder to the front.
            if (ShouldKillSink(unadvise)) s.Sink.Kill();
            // #358: Reset(false), taken after a COM failure, passes unadvise false on purpose. Unadvise
            // is a synchronous cross-process call and can block on a hung Explorer.
            if (unadvise) { try { s.Point.Unadvise(s.Cookie); } catch { } }
            Release(s.Point);
            Release(s.Window);
        }

        /// <summary>Stops the listener and unsubscribes from every tab. Unsubscribing is a cross-process
        /// call, so it is given a moment and then abandoned: a PowerPane that has exited leaves Explorer
        /// holding dead proxies, whose events fail at once rather than wait.</summary>
        public void Dispose()
        {
            _stop = true;
            _wake.Set();
            try { _thread?.Join(2000); } catch { }
        }

        /// <summary>The folder a NavigateComplete2 reports, or null when it is not a place on disk. Its
        /// URL argument is the folder's own path, such as C:\Demo or C:\, the same form ExplorerNavigator
        /// reads, and a shell: path arrives already resolved. Anything else, such as This PC's
        /// "::{GUID}" name, is not a folder Copy path could act on.</summary>
        internal static string FolderFromUrl(object url)
        {
            var s = url as string;
            if (string.IsNullOrEmpty(s)) return null;
            if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                try { s = new Uri(s).LocalPath; }
                catch (UriFormatException) { return null; }
            }
            return ExplorerNavigator.IsFileSystemPath(s) ? s : null;
        }

        private static object Get(object o, string name)
        {
            return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
        }

        private static object Call(object o, string name, params object[] args)
        {
            return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
        }

        private static int ToInt(object v)
        {
            try { return v == null ? 0 : Convert.ToInt32(v); }
            catch { return 0; }
        }

        private static long ToLong(object v)
        {
            try { return v == null ? 0 : Convert.ToInt64(v); }
            catch { return 0; }
        }

        /// <summary>What a failed attempt to follow a tab must undo, given how far it got (#358).</summary>
        [Flags]
        internal enum AttemptCleanup { None = 0, ReleasePoint = 1, Unadvise = 2 }

        internal static AttemptCleanup CleanupFor(bool pointAcquired, bool advised)
        {
            var c = AttemptCleanup.None;
            if (pointAcquired) c |= AttemptCleanup.ReleasePoint;
            if (pointAcquired && advised) c |= AttemptCleanup.Unadvise;
            return c;
        }

        private static void Release(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
            catch { }
        }
    }

    // The event interfaces and sinks are public and ComVisible on purpose. The assembly is
    // ComVisible(false), and COM can see only public types, so as nested or internal types Explorer's
    // QueryInterface for the event interface would fail and Advise would refuse without saying why.

    [ComVisible(true), ComImport, Guid("34A715A0-6587-11D0-924A-0020AFC7AC4D"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface DWebBrowserEvents2
    {
        [DispId(252)] void NavigateComplete2([MarshalAs(UnmanagedType.IDispatch)] object pDisp, [In] ref object URL);
        [DispId(253)] void OnQuit();
    }

    [ComVisible(true), ComImport, Guid("FE4106E0-399A-11D0-A48C-00A0C90A8F39"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface DShellWindowsEvents
    {
        [DispId(200)] void WindowRegistered(int lCookie);
        [DispId(201)] void WindowRevoked(int lCookie);
    }

    /// <summary>One tab's events. Runs on a COM worker thread while Explorer waits, so it only records
    /// under WindowFolderHistory's lock and never calls Explorer.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class NavigationBrowserSink : DWebBrowserEvents2
    {
        private readonly IntPtr _window;
        private readonly AutoResetEvent _wake;
        private volatile bool _quit;
        // Set when the listener lets go of this tab (#358). Written on the listener thread and read on
        // COM worker threads, volatile like _quit, because Explorer can still deliver an event it queued
        // before the Unadvise, or after an Unadvise that was never made.
        private volatile bool _dead;

        internal NavigationBrowserSink(IntPtr window, AutoResetEvent wake) { _window = window; _wake = wake; }

        internal IntPtr Window { get { return _window; } }

        internal bool Quit { get { return _quit; } }

        internal void Kill() { _dead = true; }

        public void NavigateComplete2(object pDisp, ref object URL)
        {
            if (_dead) return;
            try
            {
                var folder = NavigationListener.FolderFromUrl(URL);
                if (folder != null) WindowFolderHistory.Record(_window, folder);
            }
            catch { }   // never throw into Explorer
        }

        public void OnQuit()
        {
            if (_dead) return;
            _quit = true;
            try { _wake.Set(); } catch { }
        }
    }

    /// <summary>Tells the listener a window or tab opened or closed, so it subscribes at once rather
    /// than at the next fallback check.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class NavigationWindowsSink : DShellWindowsEvents
    {
        private readonly Action _changed;
        internal NavigationWindowsSink(Action changed) { _changed = changed; }
        public void WindowRegistered(int lCookie) { try { _changed(); } catch { } }
        public void WindowRevoked(int lCookie) { try { _changed(); } catch { } }
    }
}
