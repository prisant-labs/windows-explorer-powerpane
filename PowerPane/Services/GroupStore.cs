using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using PowerPane.Models;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.Services
{
    /// <summary>
    /// Reads and writes the groups hierarchy. A group is a folder NN_Name. Inside it, each tab is a
    /// subfolder TT_TabName, and a tab's pins are NNN_Name.lnk files in that subfolder. A legacy group
    /// that still holds loose .lnk files is migrated to a single tab on first scan, so a one-tab group
    /// looks exactly like a plain group while groups with several tabs show a tab row.
    /// </summary>
    public sealed class GroupStore : IDisposable
    {
        public event Action GroupsChanged;

        public IReadOnlyList<PinnedGroup> Groups { get { return _groups; } }

        private static readonly Regex Prefix = new Regex(@"^(\d+)_(.*)$", RegexOptions.Compiled);
        // A pin's prefix may carry the pinned-to-top flag, as in 003!_Apollo (#301). Groups and tabs
        // keep the plain pattern. A build without the flag reads 003!_Apollo as a pin with no prefix
        // named "003!_Apollo", which still works, so nothing is lost on a downgrade.
        private static readonly Regex PinPrefix = new Regex(@"^(\d+)(!?)_(.*)$", RegexOptions.Compiled);

        private readonly SettingsStore _settings;
        private readonly Dictionary<string, int> _activeTabs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // New tab folders that "Add tab" asked to select, with the UTC time each was asked (#253). The
        // index of a new tab is only known once a scan sorts it among the others, so the scan that
        // finds the folder selects it. Guarded by _gate, like _activeTabs.
        private readonly Dictionary<string, DateTime> _pendingSelect = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private List<PinnedGroup> _groups = new List<PinnedGroup>();
        private string _publishedRoot;   // the groups folder _groups was read from; null before the first scan
        // The folder's print from just before the scan that made _groups (#381), or null when that scan
        // could not read everything. Guarded by _gate, like _groups.
        private string _publishedPrint;
        private FileSystemWatcher _watcher;
        private Timer _debounce;
        private readonly object _gate = new object();
        private readonly CoalescedPost _rescan;
        // The watcher's own request, which may find that there is nothing to do (#381). _rescan always scans.
        private readonly CoalescedPost _watcherRescan;
        // The thread running a posted edit, or 0. While it runs, RaiseChanged on that thread only sets
        // _raiseHeld, which no other thread touches (#381).
        private volatile int _editThread;
        private bool _raiseHeld;
        // Temporary names a scan found and left alone, with the UTC time each was first seen (#338).
        // Only ScanCore touches it, under _scanLock.
        private readonly Dictionary<string, DateTime> _tempsSeen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private Timer _recheck;

        /// <summary>The clock RecoverTemps reads. Tests replace it to step past TempGrace (#338).</summary>
        internal Func<DateTime> Clock = () => DateTime.UtcNow;

        /// <summary>How a scan and SetPinTarget read a shortcut's own target. Tests replace it to stand
        /// in for a shortcut that cannot be read, which would otherwise write to the log (#379).</summary>
        internal Func<string, string> ReadTarget = ShellLink.ResolveTarget;

        /// <summary>Asks for one more scan after the delay, when a scan left a temporary name waiting.
        /// Defaults to a timer that requests a rescan; tests replace it so no scan runs after their
        /// folder is gone (#338).</summary>
        internal Action<TimeSpan> ScheduleRecheck;

        /// <summary>How GroupsChanged reaches the UI thread. Tests replace it, because a test host has no
        /// dispatcher and drops the work, and then no event could be counted (#381).</summary>
        internal Action<Action> PostUi = WorkQueue.PostUI;

        /// <summary>Where both rescan requests post their scan. Tests replace it to hold a scan and run it
        /// by hand (#381).</summary>
        internal Action<Action> RescanPost = work => WorkQueue.Post("group-rescan", work);

        /// <summary>How every print of the groups folder is taken. Tests replace it to change the folder
        /// just before a print, or just after it (#381).</summary>
        internal Func<string, string> TakePrint = ReadPrint;

        /// <summary>Where a failed scan or a failed posted edit is reported. Tests replace it, so a failure
        /// they make on purpose stays out of the log (#381).</summary>
        internal Action<string, Exception> OnError = Log.Error;

        /// <summary>Told which group folders a reorder renamed, as (old folder, new folder) pairs, so the
        /// open state saved for each folder can follow it (#423). Only the running app sets it, because the
        /// saved state is a file of the user's.</summary>
        internal Action<IList<KeyValuePair<string, string>>> GroupFoldersMoved;

        /// <summary>How many scans have started (#381).</summary>
        internal int ScanCount { get; private set; }

        private readonly Action<string> _info;
        private readonly Action<Action> _post;

        public GroupStore(SettingsStore settings) : this(settings, null, null) { }

        /// <summary>info receives notes such as a refused stale edit. It defaults to the log; tests pass
        /// their own so those notes stay out of it.</summary>
        internal GroupStore(SettingsStore settings, Action<string> info) : this(settings, info, null) { }

        /// <summary>post is the seam PostEdit runs a posted edit through. It defaults to the worker
        /// lane; a test passes a synchronous or a queuing fake so it can run a posted edit on its own
        /// schedule (prisant-labs/windows-explorer-powerpane#75).</summary>
        internal GroupStore(SettingsStore settings, Action<string> info, Action<Action> post)
        {
            _settings = settings;
            _info = info ?? Log.Info;
            _post = post ?? (work => WorkQueue.Post("group-edit", work));
            // A field initializer cannot call an instance method (CS0236), so this is built here
            // instead of alongside _debounce and _gate above.
            _rescan = new CoalescedPost(() => { ScanOnce(); RaiseChanged(); }, work => RescanPost(work));
            _watcherRescan = new CoalescedPost(RescanIfChanged, work => RescanPost(work));
            ScheduleRecheck = RecheckLater;
        }

        // Without this second scan, a name stranded by a crash would wait for some unrelated change
        // in the folder, and the pin picker, which has no watcher, would never recover it (#338). It
        // always scans: only time has passed for such a name, so the folder looks the same (#381).
        private void RecheckLater(TimeSpan delay)
        {
            lock (_gate)
            {
                if (_recheck == null)
                    _recheck = new Timer(_ => _rescan.Request(), null, Timeout.Infinite, Timeout.Infinite);
            }
            _recheck.Change(delay, Timeout.InfiniteTimeSpan);
        }

        public string Root { get { return _settings.ExpandedGroupsPath; } }

        /// <summary>Run edit on the worker as one operation with its scan, so a UI handler that
        /// renames, reorders, or pins something never waits on the scan lock or the shortcut COM
        /// calls a full ScanOnce makes for every pin (#75). Root is captured here, on the caller's
        /// thread; if a profile switch changes it before the posted action runs, the edit is refused
        /// the same way a stale group, tab, or pin already is, through the same _info note. Never
        /// post a lambda that touches a section or a control: closures here capture only data and the
        /// store itself (#69). GroupsChanged is raised once, when the edit ends, however many steps it
        /// has (#381). UI work the edit posts itself therefore runs before that event.</summary>
        public void PostEdit(Action<GroupStore> edit)
        {
            if (edit == null) return;
            var root = Root;
            _post(() =>
            {
                if (!SameRoot(root, Root))
                {
                    _info("ignored an edit outside the current groups folder; the profile changed under it");
                    return;
                }
                _editThread = Environment.CurrentManagedThreadId;
                try { edit(this); }
                catch (Exception ex) { OnError("posted group edit failed", ex); }
                finally
                {
                    // First, so an edit that throws cannot silence the events after it.
                    _editThread = 0;
                    if (_raiseHeld) { _raiseHeld = false; RaiseChanged(); }
                }
            });
        }

        // The first scan and a reload run on the worker. Both walk the groups folder and read every
        // pin's .lnk through COM, and on the UI thread a groups folder on a slow or unreachable share
        // froze startup, before the tray icon existed, for the network timeout
        // (prisant-labs/windows-explorer-powerpane#42). Panes show an empty Groups section until
        // GroupsChanged arrives and they rebuild.
        public void Start()
        {
            WorkQueue.Post("group-first-scan", () =>
            {
                // A scan discarded because the profile changed while it ran leaves the list empty, and
                // seeding then would write the default group into the new profile's folder.
                if (ScanOnce()) SeedDefaultsIfEmpty();
                InstallWatcher();
                RaiseChanged();
            });
        }

        // Called on the UI thread when the groups folder setting changes, usually a profile switch, after
        // edits made outside the store, such as a profile's folder moving, and by the tray's Reload groups.
        public void Reload()
        {
            if (DropIfRootChanged()) RaiseChanged();
            WorkQueue.Post("group-reload", () =>
            {
                InstallWatcher();
                ScanOnce();
                RaiseChanged();
            });
        }

        /// <summary>Drop the published groups when they were read from another groups folder, and
        /// report whether it did. After a profile switch, panes rebuild for the new profile straight
        /// away, and an edit on a group still showing from the old profile wrote into the old profile's
        /// folder, and a reorder moved its folders into the new one
        /// (prisant-labs/windows-explorer-powerpane#68). A reload of the same folder keeps them, so the
        /// Groups section does not go blank for the length of the scan.</summary>
        internal bool DropIfRootChanged()
        {
            lock (_gate)
            {
                if (SameRoot(_publishedRoot, Root)) return false;
                _groups = new List<PinnedGroup>();
                _publishedRoot = null;
                _publishedPrint = null;
                // A tab waiting to be selected belongs to the old folder and can never be found in
                // the new one (#253).
                _pendingSelect.Clear();
                return true;
            }
        }

        // GroupsChanged always fires on the UI thread, because scans can complete on the
        // FileSystemWatcher debounce (worker) and every subscriber is a WPF control. Every pane rebuilds
        // its Groups section for each event, so an edit with several steps holds them until it ends
        // (#381). A call from any other thread, such as Reload on the UI thread, goes through at once.
        private void RaiseChanged()
        {
            if (_editThread == Environment.CurrentManagedThreadId) { _raiseHeld = true; return; }
            PostUi(() => { GroupsChanged?.Invoke(); });
        }

        internal void SeedDefaultsIfEmpty()
        {
            try
            {
                // Only an empty list read from the current folder means an empty profile. After a switch
                // the list is empty because it was dropped, and seeding would write into the new profile.
                lock (_gate) { if (_groups.Count > 0 || !SameRoot(_publishedRoot, Root)) return; }
                // Empty because a restore was cut short, not because the profile is new (#402).
                if (SnapshotStore.HasSetAside(Root))
                {
                    Log.Event("snapshot", "the groups folder is empty and a restore left its groups beside it, so no default groups were added.");
                    return;
                }
                var group = CreateGroup("Library");
                if (group == null) return;

                // First tab is "Library", created with the group.
                var library = group.Tabs.FirstOrDefault();
                if (library != null)
                {
                    AddPin(library, Folder(Environment.SpecialFolder.DesktopDirectory));
                    AddPin(library, Down(Profile(), "Downloads"));
                    AddPin(library, Folder(Environment.SpecialFolder.MyDocuments));
                    AddPin(library, Folder(Environment.SpecialFolder.MyPictures));
                    AddPin(library, Folder(Environment.SpecialFolder.MyMusic));
                    AddPin(library, Folder(Environment.SpecialFolder.MyVideos));
                }

                var system = AddTab(group, "System");
                if (system != null)
                {
                    AddPin(system, Profile());
                    AddPin(system, "C:\\");
                    AddPin(system, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
                    AddPin(system, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
                    AddPin(system, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
                }
            }
            catch (Exception ex) { Log.Error("seed defaults failed", ex); }
        }

        private static string Profile() { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        private static string Folder(Environment.SpecialFolder f) { return Environment.GetFolderPath(f); }
        private static string Down(string b, string s) { try { return string.IsNullOrEmpty(b) ? null : Path.Combine(b, s); } catch { return null; } }

        // ---- scanning --------------------------------------------------------

        private readonly object _scanLock = new object();

        /// <summary>Rescan the groups folder and publish the result. Returns true when the scan read the
        /// whole folder and was published; false when it failed partway, or when the groups folder
        /// changed while it ran and its result was discarded.</summary>
        public bool ScanOnce()
        {
            // Serialize scans: they can run from the UI (mutations) and the watcher debounce
            // (worker) at the same time, and Materialize/recovery move things on disk.
            lock (_scanLock) { return ScanCore(true); }
        }

        /// <summary>Like <see cref="ScanOnce()"/>, but with readStyles false the scan does not read
        /// the .pane-style marker, so tabs come back with no icon or colour (#369). For a store that
        /// only lists groups and tabs, such as the Add to PowerPane picker, which draws no icons.</summary>
        public bool ScanOnce(bool readStyles)
        {
            lock (_scanLock) { return ScanCore(readStyles); }
        }

        private bool ScanCore(bool readStyles)
        {
            ScanCount++;
            var result = new List<PinnedGroup>();
            string root = null;
            bool complete = false;
            // Whether everything was read as it is on disk (#381). Something this scan could not read may be
            // readable a moment later with nothing changed on disk, so the watcher's next request must scan.
            string print = null;
            bool readAll = readStyles;
            Action<string, Exception> failed = (what, ex) => { readAll = false; OnError(what, ex); };
            // Tabs "Add tab" asked to select (#253). The scan works on a copy, and Publish commits
            // what it found only when the scan is kept, so a scan a profile switch discards never
            // writes _activeTabs or consumes a request.
            Dictionary<string, DateTime> pending = null;
            var selections = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var consumed = new List<string>();
            lock (_gate)
            {
                ExpirePending(_pendingSelect, DateTime.UtcNow);
                if (_pendingSelect.Count > 0)
                    pending = new Dictionary<string, DateTime>(_pendingSelect, StringComparer.OrdinalIgnoreCase);
            }
            try
            {
                root = Root;
                Directory.CreateDirectory(root);
                // Before anything is read or moved, never after: a change that lands during this scan then
                // makes the folder differ from the print, and the watcher scans again. After the scan, that
                // change would be in the print and not in the groups, and would stay hidden (#381).
                print = TakePrint(root);
                if (RecoverTemps(root, _tempsSeen, Clock(), failed))
                    ScheduleRecheck(TempGrace + TimeSpan.FromMilliseconds(500));
                // A temporary name still there is waiting, or could not be renamed. The next scan tries again.
                if (_tempsSeen.Count > 0) readAll = false;

                foreach (var dir in Directory.GetDirectories(root))
                {
                    // A temporary name still waiting belongs to a reorder that may be running in
                    // another process. Listing it would show the raw name, and an edit built on it
                    // would rename that process's entry out from under it (#338).
                    if (IsTempName(Path.GetFileName(dir))) continue;
                    int order; string name;
                    Split(Path.GetFileName(dir), out order, out name);
                    var group = new PinnedGroup { Name = name, FolderPath = dir, Order = order };

                    var all = Directory.GetDirectories(dir);
                    var subdirs = all.Where(d => !IsTempName(Path.GetFileName(d))).ToArray();
                    // Every tab is mid-reorder. Read as an empty group, it would get an implicit tab,
                    // and loose shortcuts would be moved into a new first tab, so skip it until the
                    // reorder finishes or the entries are recovered.
                    if (subdirs.Length == 0 && all.Length > 0) continue;
                    var loose = Directory.GetFiles(dir, "*.lnk");

                    if (subdirs.Length == 0 && loose.Length > 0)
                    {
                        Materialize(dir, name, loose, failed);  // legacy -> single tab
                        subdirs = Directory.GetDirectories(dir);
                        loose = new string[0];
                    }

                    if (subdirs.Length == 0)
                    {
                        // Empty group: present one implicit tab pointing at the group folder.
                        group.Tabs.Add(new PinnedTab { Name = name, FolderPath = dir, Order = 0 });
                    }
                    else
                    {
                        foreach (var sub in subdirs)
                        {
                            int torder; string tname;
                            Split(Path.GetFileName(sub), out torder, out tname);
                            var tab = new PinnedTab { Name = tname, FolderPath = sub, Order = torder };
                            if (!LoadPins(sub, tab, readStyles, failed)) readAll = false;
                            group.Tabs.Add(tab);
                        }
                        group.Tabs = OrderTabs(group.Tabs);

                        if (loose.Length > 0)
                        {
                            // Loose files alongside tabs: fold them into a new leading tab.
                            Materialize(dir, name, loose, failed);
                            // simplest: rescan this group next pass; for now skip the loose set. The move
                            // makes the folder differ from the print, so the watcher does run that pass.
                        }
                    }

                    // The selected tab is set in Publish, so that a tab clicked during this scan is kept.
                    if (pending != null)
                    {
                        int active = PendingSelectionIndex(group.Tabs.Select(t => t.FolderPath).ToList(), pending);
                        if (active >= 0)
                        {
                            selections[dir] = active;
                            consumed.AddRange(group.Tabs.Select(t => t.FolderPath).Where(pending.ContainsKey));
                        }
                    }
                    result.Add(group);
                }

                result = result.OrderBy(g => g.Order)
                    .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                complete = true;
            }
            catch (Exception ex) { OnError("ScanOnce failed", ex); }

            return Publish(root, result, selections, consumed, complete && readAll ? print : null) && complete;
        }

        /// <summary>Publish a scan of scannedRoot, unless the groups folder changed while it ran. Its
        /// groups then belong to the old folder, and the scan Reload queued for the new folder
        /// publishes instead (#68).</summary>
        internal bool Publish(string scannedRoot, List<PinnedGroup> groups)
        {
            return Publish(scannedRoot, groups, null, null, null);
        }

        /// <summary>Publish, and on the same branch, under the same lock, record the tabs the scan
        /// selected for "Add tab" and drop the requests it answered (#253). A discarded scan commits
        /// neither. Each group's selected tab is set here too, and not earlier in the scan: the user can
        /// click a tab while the scan runs, no print shows that, and since #381 no second scan follows an
        /// edit to put it right. print is the folder's print from before the scan, or null when the watcher's next
        /// request must scan whatever it finds (#381).</summary>
        internal bool Publish(string scannedRoot, List<PinnedGroup> groups,
            IDictionary<string, int> selections, ICollection<string> consumed, string print = null)
        {
            lock (_gate)
            {
                if (scannedRoot == null || !SameRoot(scannedRoot, Root)) return false;
                if (selections != null) foreach (var s in selections) _activeTabs[s.Key] = s.Value;
                foreach (var g in groups) ApplyActiveTab(g);
                _groups = groups;
                _publishedRoot = scannedRoot;
                _publishedPrint = print;
                if (consumed != null) foreach (var path in consumed) _pendingSelect.Remove(path);
                return true;
            }
        }

        /// <summary>How long a request to select a new tab waits for a scan to find it (#253). The scan
        /// AddTab runs next answers it, so this only stops a request whose scan was discarded from
        /// lingering.</summary>
        internal static readonly TimeSpan PendingSelectLifetime = TimeSpan.FromSeconds(10);

        /// <summary>The index in tabFolders, the group's tab folders in display order, of the tab a
        /// pending request asks to select, or -1. Paths compare ignoring case, as _activeTabs keys do.
        /// When two requests match one group, as after two quick "Add tab" edits, the later one wins
        /// (#253).</summary>
        internal static int PendingSelectionIndex(IList<string> tabFolders, IDictionary<string, DateTime> pending)
        {
            if (tabFolders == null || pending == null || pending.Count == 0) return -1;
            int best = -1;
            DateTime bestAt = DateTime.MinValue;
            for (int i = 0; i < tabFolders.Count; i++)
            {
                var folder = tabFolders[i];
                if (folder == null) continue;
                foreach (var p in pending)
                {
                    if (!string.Equals(p.Key, folder, StringComparison.OrdinalIgnoreCase)) continue;
                    if (best < 0 || p.Value > bestAt) { best = i; bestAt = p.Value; }
                }
            }
            return best;
        }

        /// <summary>Drop requests older than PendingSelectLifetime at <paramref name="now"/>. The
        /// caller passes the time, so a test never reads the clock (#253).</summary>
        internal static void ExpirePending(IDictionary<string, DateTime> pending, DateTime now)
        {
            if (pending == null || pending.Count == 0) return;
            var old = pending.Where(p => now - p.Value > PendingSelectLifetime).Select(p => p.Key).ToList();
            foreach (var key in old) pending.Remove(key);
        }

        /// <summary>Ask the next scan that finds tabFolder to select it (#253). AddTab calls this;
        /// tests pass their own time.</summary>
        internal void RequestSelect(string tabFolder, DateTime requestedUtc)
        {
            if (string.IsNullOrEmpty(tabFolder)) return;
            lock (_gate)
            {
                // A profile switch can land while AddTab creates the folder. DropIfRootChanged clears
                // requests under this same lock, so checking the root here closes the gap from either
                // side: a request recorded before the switch is cleared, and one after it is refused
                // (#253 review).
                if (!IsUnderRoot(tabFolder, Root)) return;
                _pendingSelect[tabFolder] = requestedUtc;
            }
        }

        /// <summary>True when path lies inside root, ignoring case and a trailing separator.</summary>
        internal static bool IsUnderRoot(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            var r = root.TrimEnd('\\', '/') + "\\";
            return path.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        internal int PendingSelectCount { get { lock (_gate) return _pendingSelect.Count; } }

        /// <summary>True when two groups folder paths name the same folder, ignoring case and a
        /// trailing separator.</summary>
        internal static bool SameRoot(string a, string b)
        {
            if (a == null || b == null) return a == b;
            return string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when path is the groups folder root or lies inside it. A group, tab, or pin
        /// whose path fails this came from another profile's snapshot, and editing it would write
        /// into that profile's folder (#68).</summary>
        internal static bool BelongsTo(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            var r = root.TrimEnd('\\', '/');
            if (r.Length == 0) return false;
            if (string.Equals(path.TrimEnd('\\', '/'), r, StringComparison.OrdinalIgnoreCase)) return true;
            return path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when path is a group folder directly inside root. Groups are checked this
        /// strictly because a group from another profile whose folder lies inside this one would pass
        /// BelongsTo, and a reorder would move it into this profile.</summary>
        internal static bool IsGroupIn(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            try
            {
                var parent = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
                return parent != null && SameRoot(parent, root);
            }
            catch { return false; }
        }

        // Every edit that takes a group, tab, or pin checks it first. Paths that are null are skipped,
        // so callers can pass optional arguments straight through.
        private bool Stale(params string[] paths) { return Refuse(paths, BelongsTo); }
        private bool StaleGroup(params string[] groupPaths) { return Refuse(groupPaths, IsGroupIn); }

        /// <summary>For a UI handler that asks before it goes on, such as after a prompt: true when path
        /// is in the current groups folder. Notes a refusal in the log, like the store's own edits.</summary>
        internal bool IsCurrent(string path) { return path != null && !Stale(path); }

        private bool Refuse(string[] paths, Func<string, string, bool> owned)
        {
            var root = Root;
            foreach (var p in paths)
            {
                if (p == null || owned(p, root)) continue;
                _info("ignored an edit outside the current groups folder; the profile changed under it");
                return true;
            }
            return false;
        }

        // One listing of a tab folder gives both the pins and the sort marker (#241). The pins carry
        // their stored order, display name, and creation time, and no target yet.
        private static List<PinnedFolder> ReadPinFiles(string tabDir, out PinSortMode mode)
        {
            TabStyle style;
            bool hidden;
            return ReadPinFiles(tabDir, false, Log.Error, out mode, out style, out hidden);
        }

        // The same listing also finds the .pane-style marker (#369). A tab with no marker costs no
        // further file system call, and a tab with one costs a single small read. A marker that cannot be
        // read goes to failed, and the tab then counts as having none.
        private static List<PinnedFolder> ReadPinFiles(string tabDir, bool readStyle, Action<string, Exception> failed,
            out PinSortMode mode, out TabStyle style, out bool hidden)
        {
            mode = PinSortMode.Manual;
            style = TabStyle.None;
            hidden = false;
            var pins = new List<PinnedFolder>();
            foreach (var fi in new DirectoryInfo(tabDir).GetFiles())
            {
                if (readStyle && string.Equals(fi.Name, TabStyle.MarkerFileName, StringComparison.OrdinalIgnoreCase))
                {
                    try { style = TabStyle.Parse(File.ReadAllText(fi.FullName)); }
                    catch (Exception ex) { failed("read the style marker", ex); }
                    continue;
                }
                // Found even when styles are not read, because the Add to PowerPane window leaves hidden tabs
                // out too. Only the name counts, so there is nothing to read (#420).
                if (string.Equals(fi.Name, HiddenMarkerFileName, StringComparison.OrdinalIgnoreCase)) { hidden = true; continue; }
                if (string.Equals(fi.Name, PinSorter.MarkerFileName, StringComparison.OrdinalIgnoreCase))
                {
                    try { mode = PinSorter.ParseMarker(File.ReadAllText(fi.FullName)); }
                    catch (Exception ex) { failed("read the sort marker", ex); }
                    continue;
                }
                if (!fi.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsTempName(fi.Name)) continue;   // a pin still being written or reordered (#338)
                int o; bool top; string disp;
                SplitPin(Path.GetFileNameWithoutExtension(fi.Name), out o, out top, out disp);
                pins.Add(new PinnedFolder { DisplayName = disp, LinkPath = fi.FullName, Order = o, PinnedToTop = top, AddedUtc = fi.CreationTimeUtc });
            }
            return pins;
        }

        // False when a shortcut could not be read, as when another program holds it open for a moment. The
        // pin is then listed with no target until a scan can read it.
        private bool LoadPins(string tabDir, PinnedTab tab, bool readStyles, Action<string, Exception> failed)
        {
            bool allRead = true;
            PinSortMode mode;
            TabStyle style;
            bool hidden;
            foreach (var pin in ReadPinFiles(tabDir, readStyles, failed, out mode, out style, out hidden))
            {
                var target = ReadTarget(pin.LinkPath);
                if (target == null) { allRead = false; target = string.Empty; }
                // Existence and file-vs-folder come from the background probe cache, never from a
                // direct disk hit here: scans run on the UI thread after mutations, and probing a
                // dead network target inline froze the input queue shared with Explorer.
                pin.TargetPath = target;
                pin.Exists = target.Length > 0 && PathStatus.IsAlive(target);
                pin.IsFile = target.Length > 0 && PathStatus.IsFile(target);
                tab.Items.Add(pin);
            }
            tab.SortMode = mode;
            tab.IconId = style.IconId;
            tab.ColorName = style.ColorName;
            tab.Hidden = hidden;
            tab.Items = PinSorter.Order(tab.Items, mode);
            return allRead;
        }

        /// <summary>Reads a pin's cached liveness: whether the path answered, and whether it is a file.
        /// False when the cache holds nothing for it; shownExists and shownIsFile are what the row shows
        /// now, which the cache starts a new entry from.</summary>
        internal delegate bool CachedLiveness(string path, bool shownExists, bool shownIsFile, out bool exists, out bool isFile);

        /// <summary>Sets a pin's Exists and IsFile from the background probe cache, never from the
        /// disk. A scan sets them once, but a probe can later find the target gone, such as a share
        /// that dropped, or back again. The pane calls this for each pin as it builds the rows, so the
        /// rebuild that a probe's Changed event triggers dims or restores the row at once, rather than
        /// waiting for the next groups scan (#136). A path the cache has nothing for keeps its last
        /// known state, and the cache starts its new entry from that state before probing it, so the
        /// probe rebuilds the pane only when the row must change. A pin evicted while broken still
        /// comes back when its share does, and a working set larger than the cache settles (#136
        /// reviews).</summary>
        internal static void RefreshLiveness(PinnedFolder pin)
        {
            RefreshLiveness(pin, PathStatus.TryGetCached);
        }

        internal static void RefreshLiveness(PinnedFolder pin, CachedLiveness read)
        {
            if (pin == null) return;
            var target = pin.TargetPath ?? string.Empty;
            if (target.Length == 0) { pin.Exists = false; pin.IsFile = false; return; }
            bool exists, isFile;
            if (!read(target, pin.Exists, pin.IsFile, out exists, out isFile)) return;
            pin.Exists = exists;
            pin.IsFile = isFile;
        }

        private static string MarkerPath(string tabDir) { return Path.Combine(tabDir, PinSorter.MarkerFileName); }

        // Removing a sort marker: the tab becomes Manual. Absent already is fine.
        private static void DeleteMarker(string tabDir)
        {
            var marker = MarkerPath(tabDir);
            if (File.Exists(marker)) File.Delete(marker);
        }

        // The real folder pins live in. A group with no tab subfolders shows one implicit tab that
        // points at the group folder, so the first write creates its 01_<name> subfolder.
        private string EnsureTabDir(PinnedTab tab)
        {
            var dir = tab.FolderPath;
            if (IsGroupFolder(dir))
            {
                dir = Path.Combine(dir, "01_" + (string.IsNullOrWhiteSpace(tab.Name) ? "Main" : tab.Name));
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        /// <summary>How long a temporary name must stay in place before a scan renames it to
        /// "Recovered" (#338). A reorder or a new pin normally finishes within milliseconds. The pin
        /// picker is a separate process with its own store, and no lock spans the two, so a scan in one
        /// could find the other's reorder halfway through. Only a name still there this long after a
        /// scan first saw it is taken as stranded.</summary>
        internal static readonly TimeSpan TempGrace = TimeSpan.FromSeconds(5);

        /// <summary>True for the temporary names a reorder (~ord~) or a new pin (~new~) uses.</summary>
        internal static bool IsTempName(string name)
        {
            return name != null
                && (name.StartsWith("~ord~", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("~new~", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Bring back anything stranded under a temporary name by a reorder that died halfway
        /// (crash, locked folder, antivirus). Recovered entries sort to the end but keep their contents.
        /// A temporary name is renamed only when an earlier scan saw it at least TempGrace before
        /// <paramref name="now"/>; seen records first sightings and drops names that are gone, because
        /// a rename keeps an entry's old timestamps and the disk cannot tell its age (#338). Returns
        /// true when a name is left waiting, so the caller schedules another scan. A listing that fails goes
        /// to <paramref name="failed"/>, the log by default, because a name may then be waiting that
        /// neither the result nor seen tells of (#381).</summary>
        internal static bool RecoverTemps(string root, IDictionary<string, DateTime> seen, DateTime now,
            Action<string, Exception> failed = null)
        {
            bool waiting = false;
            bool listed = false;
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Renamed at once only when a scan has seen it long enough; otherwise remembered.
            Action<string, string, bool> consider = (path, destBase, isDir) =>
            {
                found.Add(path);
                DateTime first;
                if (!seen.TryGetValue(path, out first)) { seen[path] = now; waiting = true; return; }
                if (now - first < TempGrace) { waiting = true; return; }
                // A rename that fails is retried by the next scan, but does not keep rescanning:
                // a name that stays locked would otherwise rescan every pin every few seconds.
                if (TryRename(path, destBase, isDir)) seen.Remove(path);
            };
            try
            {
                foreach (var dir in Directory.GetDirectories(root, "~ord~*"))
                    consider(dir, Path.Combine(root, "99_Recovered"), true);
                foreach (var group in Directory.GetDirectories(root))
                {
                    foreach (var sub in Directory.GetDirectories(group, "~ord~*"))
                        consider(sub, Path.Combine(group, "99_Recovered"), true);
                    foreach (var tabDir in Directory.GetDirectories(group))
                    {
                        foreach (var f in Directory.GetFiles(tabDir, "~ord~*.lnk"))
                            consider(f, Path.Combine(tabDir, "999_Recovered.lnk"), false);
                        foreach (var f in Directory.GetFiles(tabDir, "~new~*.lnk"))
                            consider(f, Path.Combine(tabDir, "999_Recovered.lnk"), false);
                    }
                }
                listed = true;
            }
            catch (Exception ex) { (failed ?? Log.Error)("recover temps", ex); }
            // Forget names that are gone, such as a reorder that finished or a groups folder left by a
            // profile switch. After a listing that failed partway, keep them all, since a name missing
            // from it may still be there.
            if (listed)
                foreach (var key in seen.Keys.Where(k => !found.Contains(k)).ToList()) seen.Remove(key);
            return waiting;
        }

        private static bool TryRename(string src, string destBase, bool isDir)
        {
            try
            {
                string dest = destBase;
                int n = 1;
                string dir = Path.GetDirectoryName(destBase);
                string name = Path.GetFileNameWithoutExtension(destBase);
                string ext = Path.GetExtension(destBase);
                while (isDir ? Directory.Exists(dest) : File.Exists(dest))
                    dest = Path.Combine(dir, name + " (" + (++n) + ")" + ext);
                if (isDir) Directory.Move(src, dest); else File.Move(src, dest);
                Log.Info("recovered stranded temp '" + src + "' -> '" + dest + "'");
                return true;
            }
            catch (Exception ex) { Log.Error("recover temp '" + src + "'", ex); return false; }
        }

        private static void Materialize(string groupDir, string name, string[] looseLnks, Action<string, Exception> failed)
        {
            try
            {
                var tabDir = Path.Combine(groupDir, "01_" + (string.IsNullOrWhiteSpace(name) ? "Main" : name));
                Directory.CreateDirectory(tabDir);
                foreach (var lnk in looseLnks)
                {
                    var dest = Path.Combine(tabDir, Path.GetFileName(lnk));
                    if (!File.Exists(dest)) File.Move(lnk, dest);
                }
            }
            catch (Exception ex) { failed("materialize failed", ex); }
        }

        // Two-phase rename used by every reorder: move to temp names, then to final names. If any
        // step throws (locked folder, antivirus hold), roll the temps back so nothing is left
        // stranded under a ~ord~ name. ScanCore's RecoverTemps is the second net for a hard crash.
        private static void TwoPhaseRename(List<Tuple<string, string, string>> plan, bool isDir)
        {
            var done = new List<Tuple<string, string, string>>(); // original -> temp completed
            try
            {
                foreach (var step in plan)
                {
                    if (isDir ? !Directory.Exists(step.Item1) : !File.Exists(step.Item1)) continue;
                    if (isDir) Directory.Move(step.Item1, step.Item2); else File.Move(step.Item1, step.Item2);
                    done.Add(step);
                }
                foreach (var step in done)
                {
                    if (isDir) Directory.Move(step.Item2, step.Item3); else File.Move(step.Item2, step.Item3);
                }
            }
            catch
            {
                // Put whatever is still sitting at a temp name back where it came from.
                foreach (var step in done)
                {
                    try
                    {
                        if (isDir ? Directory.Exists(step.Item2) : File.Exists(step.Item2))
                        {
                            if (isDir) Directory.Move(step.Item2, step.Item1); else File.Move(step.Item2, step.Item1);
                        }
                    }
                    catch { /* recovery of stragglers happens in RecoverTemps */ }
                }
                throw;
            }
        }

        // ---- group display name ----------------------------------------------
        /// <summary>The group's name from the tabs the pane draws. A group with every tab hidden is not
        /// drawn, and is named by all of them (#420).</summary>
        public static string DisplayName(PinnedGroup g)
        {
            if (g == null || g.Tabs.Count == 0) return "";
            return DisplayName((g.AllTabsHidden ? g.Tabs : g.VisibleTabs).Select(t => t.Name).ToList(), g.Name);
        }

        /// <summary>A group's name as the pane shows it, from its tab names in the pane's order:
        /// the one tab's name, or every tab's name joined by " / ". A group with no tab folders yet
        /// shows one implicit tab named for the group folder, so <paramref name="groupName"/> stands
        /// in. The Settings window names its group rows this way too, because the group folder's own
        /// name is set when the group is made and goes stale as tabs are added, renamed or
        /// reordered.</summary>
        internal static string DisplayName(IList<string> tabNames, string groupName)
        {
            if (tabNames == null || tabNames.Count == 0) return groupName ?? "";
            if (tabNames.Count == 1) return tabNames[0];
            return string.Join(" / ", tabNames);
        }

        /// <summary>Puts tabs in the order the pane shows them: by stored order, then by name. The
        /// scan and <see cref="TabNames"/> share it, so Settings lists a group's tabs in the same
        /// order as the pane.</summary>
        internal static List<PinnedTab> OrderTabs(IEnumerable<PinnedTab> tabs)
        {
            return tabs.OrderBy(t => t.Order)
                .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ---- active tab ------------------------------------------------------
        public void SetActiveTab(PinnedGroup group, int index)
        {
            if (group == null) return;
            if (index < 0) index = 0;
            if (index >= group.Tabs.Count) index = group.Tabs.Count - 1;
            group.ActiveTab = index;
            // Memory-only, so this stays on the UI thread; _gate still guards the dictionary
            // because Publish reads it on the worker (#75).
            lock (_gate)
            {
                _activeTabs[group.FolderPath] = index;
                // A scan may have published new groups since the pane built the one that was clicked. The
                // pane's next rebuild reads those, so they must show the click too (#381).
                foreach (var g in _groups)
                    if (string.Equals(g.FolderPath, group.FolderPath, StringComparison.OrdinalIgnoreCase)) ApplyActiveTab(g);
            }
        }

        // Shows the tab chosen last, within the tabs the group has now. Call it under _gate.
        private void ApplyActiveTab(PinnedGroup group)
        {
            int index;
            if (_activeTabs.TryGetValue(group.FolderPath, out index))
                group.ActiveTab = Math.Max(0, Math.Min(index, group.Tabs.Count - 1));
        }

        // ---- groups ----------------------------------------------------------
        public PinnedGroup CreateGroup(string name)
        {
            name = Sanitize(name);
            if (string.IsNullOrWhiteSpace(name)) name = "Group";
            int order = NextGroupOrder();
            var folder = Path.Combine(Root, order.ToString("00") + "_" + name);
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(Path.Combine(folder, "01_" + name)); // first tab
            ScanOnce();
            RaiseChanged();
            return _groups.FirstOrDefault(g => string.Equals(g.FolderPath, folder, StringComparison.OrdinalIgnoreCase));
        }

        public PinnedGroup CreateGroupAfter(PinnedGroup reference, string name)
        {
            // The prompt that asked for the name stayed open while a profile switch could happen, and
            // PostEdit reads the root only after it closes, so check the group this one goes below.
            if (reference != null && StaleGroup(reference.FolderPath)) return null;
            var created = CreateGroup(name);
            if (created == null || reference == null) return created;
            var ordered = _groups.Where(g => !ReferenceEquals(g, created)).ToList();
            int idx = ordered.FindIndex(g => string.Equals(g.FolderPath, reference.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return created;
            ordered.Insert(idx + 1, created);
            ReorderGroups(ordered);
            return _groups.FirstOrDefault(g => string.Equals(DisplayName(g), Sanitize(name), StringComparison.OrdinalIgnoreCase)) ?? created;
        }

        /// <summary>Copies a group and puts the copy right after it (#419). The copy keeps every tab,
        /// pin, sort mode, icon and colour, and is named "Projects copy", then "Projects copy 2". The pane
        /// shows a group of one tab by its tab's name, so that tab takes the new name too. A group of
        /// several tabs shows only their names, so they keep them and just the folder gets the new name.
        /// Hidden tabs are copied too and stay hidden, and only the visible ones decide which case it is (#420).
        /// Returns the copy, or null when nothing was copied.</summary>
        public PinnedGroup DuplicateGroup(PinnedGroup group)
        {
            if (group == null || StaleGroup(group.FolderPath)) return null;
            // Matched by path against the current scan, for the same reason as MoveGroup (#75).
            var ordered = _groups.ToList();
            int idx = ordered.FindIndex(g => string.Equals(g.FolderPath, group.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return null;
            var source = ordered[idx];
            var shown = source.VisibleTabs;
            bool oneTab = shown.Count == 1;
            var name = oneTab
                ? CopyNameFor(DisplayName(source), "Group", ordered.Select(DisplayName))
                : CopyNameFor(source.Name, "Group", ordered.Select(g => g.Name));
            string made;
            try { made = CopyGroupBeside(source.FolderPath, name, oneTab ? shown[0].FolderPath : null); }
            catch (Exception ex) { OnError("duplicate a group", ex); return null; }
            // The reorder reads only the folder and the name, and its scan finds the rest of the copy.
            // When it fails, it puts every group back, and the copy stays at the end.
            ordered.Insert(idx + 1, new PinnedGroup { Name = name, FolderPath = made });
            ReorderGroups(ordered);
            var placed = Path.Combine(Path.GetDirectoryName(made), (idx + 2).ToString("00") + "_" + name);
            return _groups.FirstOrDefault(g => string.Equals(g.FolderPath, placed, StringComparison.OrdinalIgnoreCase))
                ?? _groups.FirstOrDefault(g => string.Equals(g.FolderPath, made, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The disk work behind <see cref="DuplicateGroup"/>: copies the group folder to the end
        /// of its own groups folder. The whole group arrives or none of it, and a failure is thrown.
        /// The copy of <paramref name="renameTab"/>, one of the group's tab folders, takes the new name as
        /// well; pass null to rename none. A group with no tab folder yet has none to rename.</summary>
        internal static string CopyGroupBeside(string groupFolder, string name, string renameTab)
        {
            var root = Path.GetDirectoryName(groupFolder);
            var dest = UniqueDir(root, NextOrderInRoot(root), name);
            try
            {
                CopyDir(groupFolder, dest);
                var tab = renameTab == null ? null : Path.Combine(dest, Path.GetFileName(renameTab.TrimEnd('\\', '/')));
                if (tab != null && !SameRoot(renameTab, groupFolder) && Directory.Exists(tab))
                {
                    // Its number stays, because hidden tabs may sit on either side of it (#420).
                    int order; string old;
                    Split(Path.GetFileName(tab), out order, out old);
                    if (Directory.GetDirectories(dest).Length == 1) order = 1;
                    var renamed = Path.Combine(dest, order.ToString("00") + "_" + name);
                    if (!string.Equals(tab, renamed, StringComparison.OrdinalIgnoreCase)) Directory.Move(tab, renamed);
                }
                return dest;
            }
            catch { RemovePartialCopy(dest); throw; }
        }

        // The name of a copy, as the store would write it. A folder named only with a number has no name.
        private static string CopyNameFor(string name, string fallback, IEnumerable<string> taken)
        {
            name = Sanitize(name);
            return SettingsStore.CopyName(string.IsNullOrWhiteSpace(name) ? fallback : name, taken);
        }

        public void DeleteGroup(PinnedGroup group)
        {
            if (group == null || StaleGroup(group.FolderPath)) return;
            Try(() => Recycle(group.FolderPath));
        }

        public void RenameGroup(PinnedGroup group, string newName)
        {
            if (group == null || StaleGroup(group.FolderPath)) return;
            // A group that shows one tab renames that tab; the folder label is kept in sync.
            var shown = group.VisibleTabs;
            if (shown.Count == 1)
            {
                RenameTab(shown[0], newName);
                RenameGroupFolder(group, newName);
            }
            else RenameGroupFolder(group, newName);
        }

        private void RenameGroupFolder(PinnedGroup group, string newName)
        {
            Try(() =>
            {
                var dest = RenamedGroupPath(group, newName);
                if (dest != null && !string.Equals(dest, group.FolderPath, StringComparison.OrdinalIgnoreCase))
                    Directory.Move(group.FolderPath, dest);
            });
        }

        /// <summary>The folder a group moves to when it is renamed, or null when the name sanitizes to
        /// nothing. The pane reads it to carry the group's open state to the new folder (#368).</summary>
        internal static string RenamedGroupPath(PinnedGroup group, string newName)
        {
            if (group == null || string.IsNullOrEmpty(group.FolderPath)) return null;
            newName = Sanitize(newName);
            if (string.IsNullOrWhiteSpace(newName)) return null;
            try
            {
                var parent = Path.GetDirectoryName(group.FolderPath);
                return parent == null ? null : Path.Combine(parent, group.Order.ToString("00") + "_" + newName);
            }
            catch (ArgumentException) { return null; }
        }

        public void MoveGroup(PinnedGroup group, int delta)
        {
            if (group == null) return;
            var ordered = _groups.ToList();
            // Matched by path, not reference: a watcher rescan published between the click and this
            // edit running (PostEdit) replaces every group with a new object, and matching the
            // group the click captured by reference would turn the move into a silent no-op (#75).
            int idx = ordered.FindIndex(g => string.Equals(g.FolderPath, group.FolderPath, StringComparison.OrdinalIgnoreCase));
            int dest = StepOver(ordered.Select(g => g.AllTabsHidden).ToList(), idx, delta);
            if (dest < 0) return;
            ordered.RemoveAt(idx); ordered.Insert(dest, group);
            ReorderGroups(ordered);
        }

        public void ReorderGroups(List<PinnedGroup> ordered)
        {
            // Sources come from the groups and the destination from Root, so a stale group here would
            // be moved into the new profile's folder.
            if (ordered == null || StaleGroup(ordered.Select(g => g.FolderPath).ToArray())) return;
            try
            {
                var parent = Root;
                var plan = new List<Tuple<string, string, string>>();
                for (int i = 0; i < ordered.Count; i++)
                {
                    var g = ordered[i];
                    plan.Add(Tuple.Create(g.FolderPath,
                        Path.Combine(parent, "~ord~" + Guid.NewGuid().ToString("N")),
                        Path.Combine(parent, (i + 1).ToString("00") + "_" + g.Name)));
                }
                TwoPhaseRename(plan, isDir: true);
                FollowMovedGroups(MovesOf(plan));   // before the scan, which reads the selected tabs
            }
            catch (Exception ex) { Log.Error("ReorderGroups failed", ex); }
            ScanOnce(); RaiseChanged();
        }

        /// <summary>Lets each group's selected tab and open state follow its folder after a reorder
        /// (#423). Both are kept by the folder's path, and its name starts with the group's position.</summary>
        internal void FollowMovedGroups(IList<KeyValuePair<string, string>> moves)
        {
            if (moves == null || moves.Count == 0) return;
            lock (_gate) UiStateStore.MoveKeys(_activeTabs, moves);
            var moved = GroupFoldersMoved;
            if (moved != null) moved(moves);
        }

        private static List<KeyValuePair<string, string>> MovesOf(List<Tuple<string, string, string>> plan)
        {
            return plan.Select(step => new KeyValuePair<string, string>(step.Item1, step.Item3)).ToList();
        }

        // Move every tab of source into dest, then delete source (drag a group onto a group).
        public void MergeGroups(PinnedGroup source, PinnedGroup dest)
        {
            if (source != null && dest != null && StaleGroup(source.FolderPath, dest.FolderPath)) return;
            Try(() =>
            {
                if (source == null || dest == null || ReferenceEquals(source, dest)) return;
                if (string.Equals(source.FolderPath, dest.FolderPath, StringComparison.OrdinalIgnoreCase)) return;
                if (!Directory.Exists(source.FolderPath)) return;
                // The tabs are read from disk now, not from the source object the drag captured: an
                // edit queued before this one (PostEdit, #75) may have moved another tab into the
                // source group since, and that tab must move with the rest instead of being lost.
                int order = NextTabOrder(dest.FolderPath);
                foreach (var tabDir in Directory.GetDirectories(source.FolderPath).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    int o; string name;
                    Split(Path.GetFileName(tabDir), out o, out name);
                    Directory.Move(tabDir, UniqueDir(dest.FolderPath, order++, name));
                }
                // Anything still inside, such as a legacy loose pin, goes to the Recycle Bin rather
                // than being deleted outright; an empty folder is simply removed.
                if (Directory.EnumerateFileSystemEntries(source.FolderPath).Any()) Recycle(source.FolderPath);
                else Directory.Delete(source.FolderPath, false);
            });
        }

        // ---- tabs ------------------------------------------------------------
        /// <summary>Create a tab at the end of group. With <paramref name="select"/>, the new tab
        /// becomes the group's selected tab, so the pane's "Add tab" leaves the next "Add folder"
        /// aimed at it (#253). The pin picker keeps the default: it pins into the tab it made and
        /// closes, and the pane's selection stays as the user left it.</summary>
        public PinnedTab AddTab(PinnedGroup group, string name, bool select = false)
        {
            if (group == null || StaleGroup(group.FolderPath)) return null;
            name = Sanitize(name);
            if (string.IsNullOrWhiteSpace(name)) name = "Tab";
            int order = NextTabOrder(group.FolderPath);
            var dir = UniqueDir(group.FolderPath, order, name);
            Directory.CreateDirectory(dir);
            // Recorded before the scan and outside _scanLock: a watcher scan that runs first and
            // finds the folder answers the request just as this one would.
            if (select) RequestSelect(dir, DateTime.UtcNow);
            ScanOnce(); RaiseChanged();
            return _groups.SelectMany(g => g.Tabs).FirstOrDefault(t => string.Equals(t.FolderPath, dir, StringComparison.OrdinalIgnoreCase));
        }

        public void RenameTab(PinnedTab tab, string newName)
        {
            if (tab == null || Stale(tab.FolderPath)) return;
            Try(() =>
            {
                newName = Sanitize(newName);
                if (string.IsNullOrWhiteSpace(newName) || tab == null) return;
                if (IsGroupFolder(tab.FolderPath)) return; // implicit empty tab, nothing on disk yet
                var parent = Path.GetDirectoryName(tab.FolderPath);
                var dest = Path.Combine(parent, tab.Order.ToString("00") + "_" + newName);
                if (!string.Equals(dest, tab.FolderPath, StringComparison.OrdinalIgnoreCase))
                    Directory.Move(tab.FolderPath, dest);
            });
        }

        /// <summary>Copies a tab within its group and puts the copy right after it (#419). The copy keeps
        /// every pin, the sort mode, the icon and the colour, and is named "Drafts copy", then "Drafts
        /// copy 2", so no two tabs of the group share a name. The selected tab stays selected. Returns the
        /// copy, or null when nothing was copied.</summary>
        public PinnedTab DuplicateTab(PinnedGroup group, PinnedTab tab)
        {
            if (group == null || tab == null || StaleGroup(group.FolderPath) || Stale(tab.FolderPath)) return null;
            // An implicit tab is the group folder itself, which cannot be copied into itself.
            if (IsGroupFolder(tab.FolderPath)) return null;
            // Matched by path against the current scan, for the same reason as MoveGroup (#75).
            var current = _groups.FirstOrDefault(g => string.Equals(g.FolderPath, group.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (current == null) return null;
            var ordered = current.Tabs.ToList();
            int idx = ordered.FindIndex(t => string.Equals(t.FolderPath, tab.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return null;
            var name = CopyNameFor(ordered[idx].Name, "Tab", ordered.Select(t => t.Name));
            string made;
            try { made = CopyTabBeside(ordered[idx].FolderPath, name); }
            catch (Exception ex) { OnError("duplicate a tab", ex); return null; }
            // The reorder reads only the folder and the name, and its scan reads the copy's pins. When it
            // fails, it puts every tab back, and the copy stays at the end.
            ordered.Insert(idx + 1, new PinnedTab { Name = name, FolderPath = made });
            ReorderTabs(current, ordered);
            var after = _groups.FirstOrDefault(g => string.Equals(g.FolderPath, current.FolderPath, StringComparison.OrdinalIgnoreCase));
            return after == null ? null : after.Tabs.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The disk work behind <see cref="DuplicateTab"/>: copies the tab folder to the end of
        /// its own group. The whole tab arrives or none of it, and a failure is thrown.</summary>
        internal static string CopyTabBeside(string tabFolder, string name)
        {
            var parent = Path.GetDirectoryName(tabFolder);
            var dest = UniqueDir(parent, NextTabOrder(parent), name);
            try { CopyDir(tabFolder, dest); return dest; }
            catch { RemovePartialCopy(dest); throw; }
        }

        public void DeleteTab(PinnedGroup group, PinnedTab tab)
        {
            if (group == null || tab == null || StaleGroup(group.FolderPath) || Stale(tab.FolderPath)) return;
            Try(() =>
            {
                // The last tab drops the group. Hidden tabs count, so deleting the last tab that shows
                // never deletes the hidden ones with it (#420).
                if (group.Tabs.Count <= 1) { DeleteGroup(group); return; }
                Recycle(tab.FolderPath); // same undo path as DeleteGroup, not an outright erase
            });
        }

        public void MoveTab(PinnedGroup group, PinnedTab tab, int delta)
        {
            if (group == null || tab == null) return;
            // Matched by path against the current scan, for the same reason as MoveGroup (#75): the
            // group the click captured may be an object a rescan has since replaced.
            var current = _groups.FirstOrDefault(g => string.Equals(g.FolderPath, group.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (current == null) return;
            group = current;
            var ordered = group.Tabs.ToList();
            int idx = ordered.FindIndex(t => string.Equals(t.FolderPath, tab.FolderPath, StringComparison.OrdinalIgnoreCase));
            int dest = StepOver(ordered.Select(t => t.Hidden).ToList(), idx, delta);
            if (dest < 0) return;
            ordered.RemoveAt(idx); ordered.Insert(dest, tab);
            ReorderTabs(group, ordered);
        }

        /// <summary>Where the item at index lands when it moves delta places among the items that are
        /// shown: the place of the shown neighbour it changes places with, or -1 when there is none.
        /// Without this, a move past a hidden neighbour changed nothing on screen (#420).</summary>
        internal static int StepOver(IList<bool> hidden, int index, int delta)
        {
            if (hidden == null || index < 0 || index >= hidden.Count || delta == 0) return -1;
            int step = delta > 0 ? 1 : -1, left = Math.Abs(delta);
            for (int i = index + step; i >= 0 && i < hidden.Count; i += step)
                if (!hidden[i] && --left == 0) return i;
            return -1;
        }

        /// <summary>The tabs in their new order when <paramref name="tab"/> is dropped at
        /// <paramref name="shownIndex"/>, counted among the other tabs the row draws (#420). Hidden tabs
        /// keep their order. Null when the order the row shows would not change.</summary>
        internal static List<PinnedTab> PlaceAmongShown(IList<PinnedTab> tabs, PinnedTab tab, int shownIndex)
        {
            if (tabs == null || tab == null || !tabs.Contains(tab)) return null;
            var shown = tabs.Where(t => !t.Hidden).ToList();
            if (shown.IndexOf(tab) == shownIndex) return null;
            shown.Remove(tab);
            var ordered = tabs.Where(t => !ReferenceEquals(t, tab)).ToList();
            if (shownIndex < 0) shownIndex = 0;
            // Before the shown tab that follows it, or right after the last one.
            int at = shown.Count == 0 ? ordered.Count
                : shownIndex < shown.Count ? ordered.IndexOf(shown[shownIndex])
                : ordered.IndexOf(shown[shown.Count - 1]) + 1;
            ordered.Insert(at, tab);
            return ordered;
        }

        // ---- hidden tabs (#420) ----------------------------------------------
        /// <summary>The groups the pane draws, in order: every one but those whose tabs are all hidden.
        /// Whatever offers a group to put a pin in reads this, because a pin has no tab to go to in a
        /// group that is not drawn.</summary>
        internal List<PinnedGroup> ShownGroups { get { return Groups.Where(g => !g.AllTabsHidden).ToList(); } }

        /// <summary>The marker of a hidden tab: a file with this name in the tab's folder, whatever it
        /// holds. It travels with the folder like .pane-sort and .pane-style. See docs/internal/decisions/0005.</summary>
        internal const string HiddenMarkerFileName = ".pane-hidden";

        /// <summary>Hide a tab in the pane, or show it again, with its pins unchanged (#420). Hiding the
        /// selected tab selects the visible tab beside it. A tab that is gone or moved is refused with a
        /// note, and so is a group's implicit tab, which has no folder for the marker. Call it through
        /// <see cref="PostEdit"/>.</summary>
        public void SetTabHidden(PinnedGroup group, PinnedTab tab, bool hidden)
        {
            if (group == null || tab == null || StaleGroup(group.FolderPath) || Stale(tab.FolderPath)) return;
            // Matched by path against the current scan, for the same reason as MoveGroup (#75).
            var current = _groups.FirstOrDefault(g => string.Equals(g.FolderPath, group.FolderPath, StringComparison.OrdinalIgnoreCase));
            var mine = current == null ? null : current.Tabs.FirstOrDefault(t => string.Equals(t.FolderPath, tab.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (mine == null || IsGroupFolder(mine.FolderPath))
            {
                _info("ignored a hide edit; the tab is gone or moved");
                return;
            }
            bool selected = ReferenceEquals(current.Active, mine);
            if (!SetTabFolderHidden(mine.FolderPath, hidden)) return;
            mine.Hidden = hidden;
            // Kept as a real selection, so showing the tab again later does not take the selection back.
            if (hidden && selected && current.Active != null) RequestSelect(current.Active.FolderPath, DateTime.UtcNow);
            ScanOnce(); RaiseChanged();
        }

        /// <summary>Writes or deletes the marker of one tab folder, for a tab of any profile. False when
        /// the folder is gone or the file could not be changed. It touches the disk, so call it on the
        /// work lane.</summary>
        internal static bool SetTabFolderHidden(string tabFolder, bool hidden)
        {
            try
            {
                if (string.IsNullOrEmpty(tabFolder) || !Directory.Exists(tabFolder)) return false;
                var marker = Path.Combine(tabFolder, HiddenMarkerFileName);
                if (!hidden) File.Delete(marker);   // absent already is fine
                else if (!File.Exists(marker)) File.WriteAllBytes(marker, new byte[0]);
                return true;
            }
            catch (Exception ex) { Log.Error(hidden ? "hide a tab" : "show a tab", ex); return false; }
        }

        public void ReorderTabs(PinnedGroup group, List<PinnedTab> ordered)
        {
            if (group == null || ordered == null || StaleGroup(group.FolderPath)
                || Stale(ordered.Select(t => t.FolderPath).ToArray())) return;
            try
            {
                var parent = group.FolderPath;
                var plan = new List<Tuple<string, string, string>>();
                for (int i = 0; i < ordered.Count; i++)
                {
                    var t = ordered[i];
                    plan.Add(Tuple.Create(t.FolderPath,
                        Path.Combine(parent, "~ord~" + Guid.NewGuid().ToString("N")),
                        Path.Combine(parent, (i + 1).ToString("00") + "_" + t.Name)));
                }
                TwoPhaseRename(plan, isDir: true);
                // The selection is kept by index, so without this the tab that lands in the selected
                // tab's old place became the selected tab after every reorder (#333). Ask the scan
                // to select the selected tab at its new folder, as "Add tab" does (#253).
                var keep = SelectedTabDestination(group, plan);
                if (keep != null) RequestSelect(keep, DateTime.UtcNow);
            }
            catch (Exception ex) { Log.Error("ReorderTabs failed", ex); }
            ScanOnce(); RaiseChanged();
        }

        /// <summary>The folder the group's selected tab moves to in a reorder plan of (from, temp, to)
        /// renames, or null when no tab is selected or the plan does not move it. Paths compare
        /// ignoring case, as the scan's do.</summary>
        internal static string SelectedTabDestination(PinnedGroup group, IList<Tuple<string, string, string>> plan)
        {
            var active = group != null ? group.Active : null;
            if (active == null || plan == null) return null;
            foreach (var step in plan)
                if (string.Equals(step.Item1, active.FolderPath, StringComparison.OrdinalIgnoreCase)) return step.Item3;
            return null;
        }

        // Move a tab into another group as a tab (optionally at an index).
        public void MoveTabToGroup(PinnedTab tab, PinnedGroup dest, int index = -1)
        {
            if (tab != null && dest != null && (Stale(tab.FolderPath) || StaleGroup(dest.FolderPath))) return;
            Try(() =>
            {
                if (tab == null || dest == null) return;
                int order = NextTabOrder(dest.FolderPath);
                var destPath = UniqueDir(dest.FolderPath, order, tab.Name);
                if (Directory.Exists(tab.FolderPath)) Directory.Move(tab.FolderPath, destPath);
            });
        }

        // Pull a tab out to become its own group at the end of the list (drag a tab to empty space).
        public PinnedGroup MoveTabToNewGroup(PinnedGroup source, PinnedTab tab)
        {
            PinnedGroup created = null;
            if (tab != null && Stale(tab.FolderPath)) return null;
            Try(() =>
            {
                if (tab == null) return;
                int order = NextGroupOrder();
                var groupDir = Path.Combine(Root, order.ToString("00") + "_" + tab.Name);
                Directory.CreateDirectory(groupDir);
                var tabDir = Path.Combine(groupDir, "01_" + tab.Name);
                if (Directory.Exists(tab.FolderPath)) Directory.Move(tab.FolderPath, tabDir);
            });
            return created;
        }

        /// <summary>Moves or copies a tab into another profile's groups folder, where it becomes a
        /// new group of one tab at the end of that profile's list (#341). The other profile is not
        /// active, so only this store rescans.</summary>
        public void SendTabToProfile(PinnedGroup group, PinnedTab tab, string destExpandedRoot, bool copy)
        {
            if (group == null || tab == null || string.IsNullOrWhiteSpace(destExpandedRoot)) return;
            if (StaleGroup(group.FolderPath) || Stale(tab.FolderPath)) return;
            try { TabToRoot(group.FolderPath, tab.FolderPath, tab.Name, destExpandedRoot, copy, null, null); }
            catch (Exception ex) { Log.Error((copy ? "copy" : "move") + " a tab to another profile", ex); }
            ScanOnce(); RaiseChanged();
        }

        /// <summary>The disk work behind <see cref="SendTabToProfile"/>. Makes a group named for the
        /// tab in <paramref name="destRoot"/> and moves or copies the tab folder into it as its first
        /// tab, with every pin and marker file. A tab with no folder of its own (a group's implicit
        /// empty tab) arrives as an empty tab. A move between drives copies and then removes the
        /// original through <paramref name="removeSource"/>, the Recycle Bin by default, because a
        /// folder cannot be renamed across volumes. A move that empties its group removes the empty
        /// group folder, as deleting a group's last tab drops the group. A failure removes the half-made
        /// group and leaves the original tab alone. Returns the new group folder, or null when nothing
        /// was done: an empty path, a missing tab, or a destination that is the tab's own groups
        /// folder or lies inside the tab. <paramref name="sameVolume"/> and <paramref name="removeSource"/> are for tests.</summary>
        internal static string TabToRoot(string groupFolder, string tabFolder, string tabName, string destRoot, bool copy,
            Func<string, string, bool> sameVolume, Action<string> removeSource)
        {
            if (string.IsNullOrWhiteSpace(groupFolder) || string.IsNullOrWhiteSpace(tabFolder) || string.IsNullOrWhiteSpace(destRoot)) return null;
            if (!Directory.Exists(tabFolder)) return null;
            string sourceRoot = Path.GetDirectoryName(groupFolder.TrimEnd('\\'));
            if (string.IsNullOrEmpty(sourceRoot)) return null;
            if (string.Equals(SettingsStore.FullForCompare(sourceRoot), SettingsStore.FullForCompare(destRoot), StringComparison.OrdinalIgnoreCase))
                return null;   // the same groups folder: the tab is already in that profile

            bool implicitTab = string.Equals(tabFolder.TrimEnd('\\'), groupFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            string name = Sanitize(tabName);
            if (string.IsNullOrWhiteSpace(name)) name = "Tab";
            if (!implicitTab && IsInsideOrSame(destRoot, tabFolder))
            {
                Log.Info("send a tab to a profile: that profile's groups folder is inside the tab; nothing done");
                return null;
            }

            Directory.CreateDirectory(destRoot);
            var newGroup = UniqueDir(destRoot, NextOrderInRoot(destRoot), name);
            var newTab = Path.Combine(newGroup, "01_" + name);
            Directory.CreateDirectory(newGroup);
            bool moved = false;
            try
            {
                if (implicitTab) Directory.CreateDirectory(newTab);
                else if (copy) CopyDir(tabFolder, newTab);
                else if ((sameVolume ?? SameVolume)(tabFolder, destRoot)) { Directory.Move(tabFolder, newTab); moved = true; }
                else { CopyDir(tabFolder, newTab); moved = true; (removeSource ?? Recycle)(tabFolder); }
            }
            catch
            {
                // Only the half-made group is removed, never the original: a same-drive move that
                // threw did not happen, and a copy leaves the original where it was.
                if (!moved)
                {
                    RemovePartialCopy(newGroup);
                }
                throw;
            }

            // A move that took a group's last tab leaves an empty group folder behind. A plain
            // Directory.Delete refuses a folder that still holds anything, so nothing else can go.
            if (!copy)
            {
                try { if (Directory.Exists(groupFolder) && !Directory.EnumerateFileSystemEntries(groupFolder).Any()) Directory.Delete(groupFolder, false); }
                catch (Exception ex) { Log.Error("remove an emptied group folder", ex); }
            }
            return newGroup;
        }

        /// <summary>Whether two paths are on the same volume, judged by their roots, so a folder can be
        /// renamed from one to the other.</summary>
        internal static bool SameVolume(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetPathRoot(SettingsStore.FullForCompare(a)), Path.GetPathRoot(SettingsStore.FullForCompare(b)),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>The profiles a tab can be sent to from the active profile (#341): every other
        /// profile, in order, except one whose groups folder is the active profile's own, where the
        /// tab already is.</summary>
        internal static List<Profile> ProfileTargets(IList<Profile> profiles, int activeIndex, Func<Profile, string> rootOf)
        {
            var list = new List<Profile>();
            if (profiles == null || rootOf == null) return list;
            // A profile whose folder cannot be read as a path is never a target: a tab sent there
            // would land nowhere the person could find it.
            Func<Profile, string> root = x =>
            {
                try { var r = rootOf(x); return string.IsNullOrWhiteSpace(r) ? null : SettingsStore.FullForCompare(r); }
                catch { return null; }
            };
            string activeRoot = activeIndex >= 0 && activeIndex < profiles.Count && profiles[activeIndex] != null
                ? root(profiles[activeIndex]) : null;
            for (int i = 0; i < profiles.Count; i++)
            {
                var p = profiles[i];
                if (p == null || i == activeIndex) continue;
                string r = root(p);
                if (string.IsNullOrEmpty(r)) continue;
                if (activeRoot != null && string.Equals(r, activeRoot, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(p);
            }
            return list;
        }

        // ---- pins ------------------------------------------------------------
        // Pins may target folders or files; both are stored as ordinary .lnk shortcuts.
        public void AddPin(PinnedGroup group, string targetPath)
        {
            if (group == null) return;
            AddPin(group.Active, targetPath);
        }

        public void AddPin(PinnedTab tab, string targetPath)
        {
            AddPins(tab, new[] { targetPath });
        }

        /// <summary>Pin several targets at once with a single rescan at the end.</summary>
        public void AddPins(PinnedTab tab, System.Collections.Generic.IEnumerable<string> targetPaths)
        {
            try
            {
                if (tab == null || targetPaths == null || Stale(tab.FolderPath)) return;
                var dir = EnsureTabDir(tab); // an implicit empty tab gets a real subfolder
                int order = NextPinOrder(dir);
                bool any = false;
                foreach (var targetPath in targetPaths)
                {
                    if (string.IsNullOrEmpty(targetPath)) continue;
                    string leaf = SafeLeaf(targetPath);
                    string lnk = UniqueLink(dir, order++, leaf);
                    ShellLink.Create(lnk, targetPath, leaf);
                    any = true;
                }
                if (any) { ScanOnce(); RaiseChanged(); }
            }
            catch (Exception ex) { Log.Error("AddPin failed", ex); }
        }

        // Pin a target into a tab at a specific position, so a folder dropped on a line lands there.
        public void AddPinAtIndex(PinnedTab tab, string targetPath, int index)
        {
            try
            {
                if (tab == null || string.IsNullOrEmpty(targetPath) || Stale(tab.FolderPath)) return;
                var dir = EnsureTabDir(tab);
                string leaf = SafeLeaf(targetPath);
                string tmpNew = Path.Combine(dir, "~new~" + Guid.NewGuid().ToString("N") + ".lnk");
                ShellLink.Create(tmpNew, targetPath, leaf);
                InsertPinAt(dir, tmpNew, leaf, index);

                ScanOnce(); RaiseChanged();
            }
            catch (Exception ex) { Log.Error("AddPinAtIndex failed", ex); }
        }

        // Put a new shortcut, already inside dir under a temp name, at a position in the order the
        // tab shows on screen, and write that order into the file names. A tab that was sorted
        // loses its marker, because a pin placed at a line is a manual order (#241).
        // Every pin keeps its pinned-to-top flag, and the new pin is pinned only when it lands inside
        // the band of pinned pins (#301).
        private static void InsertPinAt(string dir, string newLink, string newName, int index)
        {
            PinSortMode mode;
            var existing = ReadPinFiles(dir, out mode)
                .Where(p => !string.Equals(p.LinkPath, newLink, StringComparison.OrdinalIgnoreCase));
            var order = PinSorter.Order(existing, mode)
                .Select(p => Tuple.Create(p.LinkPath, p.DisplayName, p.PinnedToTop)).ToList();
            if (index < 0) index = 0;
            if (index > order.Count) index = order.Count;
            bool top = PinSorter.TopAfterDrop(order.Count(p => p.Item3), false, index);
            order.Insert(index, Tuple.Create(newLink, newName, top));

            var plan = new List<Tuple<string, string, string>>();
            for (int i = 0; i < order.Count; i++)
            {
                plan.Add(Tuple.Create(order[i].Item1,
                    Path.Combine(dir, "~ord~" + Guid.NewGuid().ToString("N") + ".lnk"),
                    Path.Combine(dir, PinStem(i + 1, order[i].Item3, order[i].Item2) + ".lnk")));
            }
            TwoPhaseRename(plan, isDir: false);
            if (mode != PinSortMode.Manual) DeleteMarker(dir);
        }

        /// <summary>Move a pin into another tab at a position on screen, as a pin dragged from a
        /// different tab and dropped at a line. The destination keeps no sort marker afterwards.</summary>
        public void MovePinToTabAt(PinnedFolder folder, PinnedTab dest, int index)
        {
            if (folder == null || dest == null || Stale(folder.LinkPath, dest.FolderPath)) return;
            Try(() =>
            {
                var dir = EnsureTabDir(dest);
                var tmpNew = Path.Combine(dir, "~new~" + Guid.NewGuid().ToString("N") + ".lnk");
                File.Move(folder.LinkPath, tmpNew);
                InsertMovedPinAt(dir, tmpNew, folder.LinkPath, folder.DisplayName, index);
            });
        }

        // InsertPinAt rolls its renames back to the ~new~ name, and the next scan would turn that into
        // 999_Recovered and lose the pin's name and tab. So a failure puts the pin back where it came
        // from before it rethrows.
        internal static void InsertMovedPinAt(string dir, string tmpNew, string originalLink, string name, int index)
        {
            try { InsertPinAt(dir, tmpNew, name, index); }
            catch
            {
                try { if (File.Exists(tmpNew) && !File.Exists(originalLink)) File.Move(tmpNew, originalLink); }
                catch (Exception ex) { Log.Error("put back a pin after a failed move", ex); }
                throw;
            }
        }

        public void RemovePin(PinnedFolder folder)
        {
            if (folder == null || Stale(folder.LinkPath)) return;
            Try(() => { if (File.Exists(folder.LinkPath)) File.Delete(folder.LinkPath); });
        }

        public void RenamePin(PinnedFolder folder, string newName)
        {
            if (folder == null || Stale(folder.LinkPath)) return;
            Try(() =>
            {
                newName = Sanitize(newName);
                if (string.IsNullOrWhiteSpace(newName)) return;
                var dir = Path.GetDirectoryName(folder.LinkPath);
                var dest = Path.Combine(dir, PinStem(folder.Order, folder.PinnedToTop, newName) + ".lnk");
                if (!string.Equals(dest, folder.LinkPath, StringComparison.OrdinalIgnoreCase))
                    File.Move(folder.LinkPath, dest);
            });
        }

        /// <summary>Points a pin at another target and keeps its file name, so its name, place and
        /// pinned-to-top flag stay. The target is taken as typed. True when the shortcut was written.
        /// leftTarget is then the folder the pin left, or null when another pin still points there or
        /// the old target could not be read, so a key on that folder must not follow this pin.
        /// Call it on the store that <see cref="PostEdit"/> passes in, because the write and the rescan
        /// can both wait on a slow disk (#379).</summary>
        public bool SetPinTarget(PinnedFolder folder, string target, out string leftTarget)
        {
            leftTarget = null;
            if (folder == null || string.IsNullOrWhiteSpace(target) || Stale(folder.LinkPath)) return false;
            // A rename or a reorder that ran before this edit changed the shortcut's file name, and
            // writing the old name would make a second pin. Losing the edit is safer.
            if (!File.Exists(folder.LinkPath))
            {
                _info("edit path: the pin was renamed, moved or removed before the edit ran, so its target was not changed");
                return false;
            }
            // Read from the shortcut and never from folder, whose row keeps the target it was drawn with
            // until a rescan reaches the pane. A second edit made before that would be compared with the
            // wrong folder and would leave the key behind (#379).
            var old = ReadTarget(folder.LinkPath);
            if (string.Equals(target, old, StringComparison.OrdinalIgnoreCase)) return false;
            // Whether the key stays is asked of the list before this edit's scan and of the list after it.
            // Either scan can meet a shortcut or a folder it cannot read for a moment, and it then
            // publishes a list that lacks a pin which is still there. A key that stays by mistake can be
            // given to another pin, but one that leaves by mistake stops working for the pin that has it.
            bool stillPinned = OtherPinOn(old, folder);
            try { ShellLink.Create(folder.LinkPath, target); }
            catch (Exception ex)
            {
                Log.Error("edit the path of '" + folder.DisplayName + "'", ex);
                return false;
            }
            // No Reload: that would also rebuild the file watcher for nothing.
            ScanOnce(); RaiseChanged();
            // Asked here and not on the UI thread, so each edit counts the pins as it left them, however
            // late the key moves.
            stillPinned = stillPinned || OtherPinOn(old, folder);
            if (!stillPinned && !string.IsNullOrEmpty(old)) leftTarget = old;
            return true;
        }

        // Whether a folder pin other than this one points at target in the list as it is published now.
        // This pin is left out by its file, because until its edit's scan is published the list still
        // shows its old target.
        private bool OtherPinOn(string target, PinnedFolder except)
        {
            return _groups.SelectMany(g => g.Tabs).SelectMany(t => t.Items).Any(p => !p.IsFile
                && !string.Equals(p.LinkPath, except.LinkPath, StringComparison.OrdinalIgnoreCase)
                && PinHotkeyModel.Same(p.TargetPath, target));
        }

        /// <summary>Pin a pin to the top of its tab, or unpin it (#301). Only the flag in the file name
        /// changes. The stored order number stays, so in a Manual tab an unpinned pin goes back to the
        /// place it had, and a sorted tab keeps its sort marker.</summary>
        public void SetPinTop(PinnedFolder folder, bool top)
        {
            if (folder == null || folder.PinnedToTop == top || Stale(folder.LinkPath)) return;
            Try(() =>
            {
                if (!File.Exists(folder.LinkPath)) return;
                var dir = Path.GetDirectoryName(folder.LinkPath);
                int order = folder.Order == int.MaxValue ? NextPinOrder(dir) : folder.Order;
                var dest = UniqueLink(dir, order, top, folder.DisplayName);
                File.Move(folder.LinkPath, dest);
            });
        }

        public void MovePinToTab(PinnedFolder folder, PinnedTab dest)
        {
            if (folder == null || (dest != null && Stale(folder.LinkPath, dest.FolderPath))) return;
            Try(() =>
            {
                if (dest == null) return;
                var dir = EnsureTabDir(dest);
                int order = NextPinOrder(dir);
                var target = UniqueLink(dir, order, folder.DisplayName);
                File.Move(folder.LinkPath, target);
            });
        }

        public void MovePinToGroup(PinnedFolder folder, PinnedGroup dest)
        {
            if (dest != null) MovePinToTab(folder, dest.Active);
        }

        public void MovePin(PinnedTab tab, PinnedFolder folder, int delta)
        {
            if (tab == null || folder == null) return;
            // Matched by path against the current scan, for the same reason as MoveGroup (#75).
            var current = _groups.SelectMany(g => g.Tabs)
                .FirstOrDefault(t => string.Equals(t.FolderPath, tab.FolderPath, StringComparison.OrdinalIgnoreCase));
            if (current == null) return;
            tab = current;
            var ordered = tab.Items.ToList();
            int idx = ordered.FindIndex(p => string.Equals(p.LinkPath, folder.LinkPath, StringComparison.OrdinalIgnoreCase));
            int dest = idx + delta;
            if (idx < 0 || dest < 0 || dest >= ordered.Count) return;
            // Move up and Move down never carry a pin across the edge of the pinned-to-top band, so
            // a keyboard user cannot pin or unpin one by accident (#301).
            if (ordered[idx].PinnedToTop != ordered[dest].PinnedToTop) return;
            ordered.RemoveAt(idx); ordered.Insert(dest, folder);
            ReorderPins(tab, ordered);
        }

        public void ReorderPins(PinnedTab tab, List<PinnedFolder> ordered)
        {
            if (tab == null || ordered == null || Stale(tab.FolderPath)
                || Stale(ordered.Select(p => p.LinkPath).ToArray())) return;
            try
            {
                var dir = tab.FolderPath;
                var plan = new List<Tuple<string, string, string>>();
                for (int i = 0; i < ordered.Count; i++)
                {
                    var p = ordered[i];
                    plan.Add(Tuple.Create(p.LinkPath,
                        Path.Combine(dir, "~ord~" + Guid.NewGuid().ToString("N") + ".lnk"),
                        Path.Combine(dir, PinStem(i + 1, p.PinnedToTop, p.DisplayName) + ".lnk")));
                }
                TwoPhaseRename(plan, isDir: false);
                // A manual order replaces any sort mode. Only after the rename succeeded, so a
                // failed reorder leaves the tab sorted as it was.
                DeleteMarker(dir);
            }
            catch (Exception ex) { Log.Error("ReorderPins failed", ex); }
            ScanOnce(); RaiseChanged();
        }

        // The tab as the latest scan holds it, matched by path for the same reason as MovePin (#75).
        private PinnedTab CurrentTab(PinnedTab tab)
        {
            return _groups.SelectMany(g => g.Tabs).FirstOrDefault(t =>
                string.Equals(t.FolderPath, tab.FolderPath, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Set how a tab orders its pins (#241). Name and Recent write the marker and leave
        /// the file names alone. Manual freezes the order on screen into the file names first, so
        /// nothing visibly moves when keep-sorted turns off.</summary>
        public void SetPinSort(PinnedTab tab, PinSortMode mode)
        {
            if (tab == null || Stale(tab.FolderPath)) return;
            try
            {
                if (mode == PinSortMode.Manual)
                {
                    if (IsGroupFolder(tab.FolderPath)) return; // implicit tab: nothing on disk to clear
                    var current = CurrentTab(tab);
                    if (current == null || current.SortMode == PinSortMode.Manual) return;
                    ReorderPins(current, current.Items.ToList()); // clears the marker and scans
                    return;
                }
                var dir = EnsureTabDir(tab);
                File.WriteAllText(MarkerPath(dir), PinSorter.MarkerText(mode));
                ScanOnce(); RaiseChanged();
            }
            catch (Exception ex) { Log.Error("SetPinSort failed", ex); }
        }

        /// <summary>Set or clear one half of a tab's style: its icon or its icon colour (#369). The
        /// marker is read from disk at the moment of the edit and only that one field changes, so two
        /// edits made from stale snapshots both survive, and a line this build does not know stays.
        /// An empty or unknown value clears the field, and clearing the icon clears the colour too.
        /// Setting a colour on a tab with no icon is refused, because it would draw nothing. The marker
        /// is replaced in one step and deleted when nothing is left. A tab that is gone, moved out of
        /// the groups folder, or an implicit tab whose group has since gained tabs is refused with a
        /// note, and no folder is ever created for it. Clearing a field on an implicit tab with no
        /// marker returns before any numbered folder exists. Call it through <see cref="PostEdit"/>.</summary>
        public void SetTabStyle(PinnedTab tab, TabStyleField field, string value)
        {
            if (tab == null || Stale(tab.FolderPath)) return;
            try
            {
                bool implicitTab = IsGroupFolder(tab.FolderPath);
                string dir = tab.FolderPath;
                if (implicitTab)
                {
                    // The group had no tab folders when the pane drew it. If it has some now, the
                    // snapshot is out of date and a new first tab would sit beside them.
                    if (!Directory.Exists(dir) || Directory.GetDirectories(dir).Any(d => !IsTempName(Path.GetFileName(d))))
                    {
                        _info("ignored a style edit; the group changed under it");
                        return;
                    }
                }
                else if (!Directory.Exists(dir) || !IsGroupIn(Path.GetDirectoryName(dir.TrimEnd('\\', '/')), Root))
                {
                    _info("ignored a style edit; the tab folder is gone or moved");
                    return;
                }

                var markerPath = implicitTab ? null : Path.Combine(dir, TabStyle.MarkerFileName);
                string existing = null;
                if (markerPath != null && File.Exists(markerPath))
                {
                    try { existing = File.ReadAllText(markerPath); }
                    catch (Exception ex) { Log.Error("read the style marker", ex); return; }
                }
                if (field == TabStyleField.Color && TabColors.Find(value) != null && TabStyle.Parse(existing).IconId == null)
                {
                    _info("ignored a colour edit; the tab has no icon");
                    return;
                }
                var merged = TabStyle.Merge(existing, field, value);
                if (merged == null && existing == null) return;           // nothing to clear: no folder, no write
                if (string.Equals(merged, existing, StringComparison.Ordinal)) return;

                if (implicitTab)
                {
                    dir = EnsureTabDir(tab);
                    markerPath = Path.Combine(dir, TabStyle.MarkerFileName);
                }
                if (merged == null) { DeleteStyleMarker(markerPath); }
                else ReplaceFile(markerPath, merged);
                ScanOnce(); RaiseChanged();
            }
            catch (Exception ex) { Log.Error("SetTabStyle failed", ex); }
        }

        private static void DeleteStyleMarker(string markerPath)
        {
            if (File.Exists(markerPath)) File.Delete(markerPath);
        }

        // Writes text beside the target under a name the scan ignores (not .lnk, and not a ~new~ or
        // ~ord~ name), then swaps it in. A failed swap leaves the old bytes and removes the temp file.
        private static void ReplaceFile(string target, string text)
        {
            var temp = Path.Combine(Path.GetDirectoryName(target), TabStyle.MarkerFileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, text);
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
                throw;
            }
        }

        /// <summary>Write the A-to-Z order into the file names and leave the tab in Manual.</summary>
        public void SortPinsOnce(PinnedTab tab)
        {
            if (tab == null || Stale(tab.FolderPath)) return;
            var current = CurrentTab(tab);
            if (current == null || IsGroupFolder(current.FolderPath)) return;
            ReorderPins(current, PinSorter.Order(current.Items, PinSortMode.Name));
        }

        // ---- cross-profile group operations ----------------------------------
        // The settings page shows one column per profile. These read and move/copy group folders between
        // each profile's own groups root, identified by its expanded folder path.

        /// <summary>List (folderPath, displayName) of the groups under an expanded root, in order.</summary>
        public static List<Tuple<string, string>> ListGroups(string expandedRoot)
        {
            var list = new List<Tuple<string, string>>();
            try
            {
                if (!Directory.Exists(expandedRoot)) return list;
                var items = new List<Tuple<int, string, string>>();
                foreach (var d in Directory.GetDirectories(expandedRoot))
                {
                    int o; string n; Split(Path.GetFileName(d), out o, out n);
                    items.Add(Tuple.Create(o, d, n));
                }
                foreach (var it in items.OrderBy(x => x.Item1).ThenBy(x => x.Item3, StringComparer.CurrentCultureIgnoreCase))
                    list.Add(Tuple.Create(it.Item2, it.Item3));
            }
            catch (Exception ex) { Log.Error("ListGroups failed", ex); }
            return list;
        }

        /// <summary>The names of a group folder's tabs, in the order the pane shows them, read the
        /// way the scan reads them. Empty when the group has no tab folders yet. This reads the disk,
        /// so call it on the work lane.</summary>
        public static List<string> TabNames(string groupFolder)
        {
            return ListTabs(groupFolder).Select(t => t.Name).ToList();
        }

        /// <summary>A group folder's tabs, hidden ones too, in the order the pane shows them: each tab's
        /// name, folder and whether it is hidden, without its pins (#420). Like <see cref="TabNames"/>,
        /// it reads the disk.</summary>
        internal static List<PinnedTab> ListTabs(string groupFolder)
        {
            var tabs = new List<PinnedTab>();
            try
            {
                if (string.IsNullOrEmpty(groupFolder) || !Directory.Exists(groupFolder)) return tabs;
                foreach (var sub in Directory.GetDirectories(groupFolder))
                {
                    int o; string n; Split(Path.GetFileName(sub), out o, out n);
                    tabs.Add(new PinnedTab { Name = n, FolderPath = sub, Order = o, Hidden = File.Exists(Path.Combine(sub, HiddenMarkerFileName)) });
                }
            }
            catch (Exception ex) { Log.Error("ListTabs failed", ex); }
            return OrderTabs(tabs);
        }

        /// <summary>Create a new group folder (with a first tab) under any expanded root.</summary>
        public static void CreateGroupFolder(string expandedRoot, string name)
        {
            try
            {
                name = Sanitize(name);
                if (string.IsNullOrWhiteSpace(name)) name = "Group";
                Directory.CreateDirectory(expandedRoot);
                var folder = UniqueDir(expandedRoot, NextOrderInRoot(expandedRoot), name);
                Directory.CreateDirectory(folder);
                Directory.CreateDirectory(Path.Combine(folder, "01_" + name)); // first tab
            }
            catch (Exception ex) { Log.Error("CreateGroupFolder failed", ex); }
        }

        /// <summary>Delete a group folder and its contents.</summary>
        public static void DeleteGroupFolder(string folder)
        {
            Recycle(folder);
        }

        /// <summary>
        /// Send a group's folder to the Recycle Bin rather than erasing it. Deleting a group takes every
        /// pin in it with it, so the delete has to be one a person can take back from the desktop the way
        /// they take back any other deleted folder.
        /// </summary>
        internal static void Recycle(string folder)
        {
            try
            {
                int rc = ShellRecycle(folder);
                if (rc == 0) return;
                Log.Info("the shell refused to recycle \"" + folder + "\" (code " + rc + "); deleting it instead.");
                Directory.Delete(folder, true);
            }
            catch (Exception ex) { Log.Error("delete group folder '" + folder + "'", ex); }
        }

        /// <summary>The same, but a folder that the shell refuses stays whole. For a caller that has
        /// promised the Recycle Bin: deleting instead would erase every file up to the first one in use
        /// (#402).
        ///
        /// It also refuses a folder with a path that is too long for the Recycle Bin. The shell deletes such
        /// a folder for good and still answers that all went well, as a Sandbox probe showed.</summary>
        internal static void RecycleOnly(string folder)
        {
            try
            {
                if (HasPathTooLongToRecycle(folder))
                {
                    Log.Info("a path in \"" + folder + "\" is too long for the Recycle Bin; it was left where it is.");
                    return;
                }
                int rc = ShellRecycle(folder);
                if (rc != 0) Log.Info("the shell refused to recycle \"" + folder + "\" (code " + rc + "); it was left where it is.");
            }
            catch (Exception ex) { Log.Error("recycle folder '" + folder + "'", ex); }
        }

        /// <summary>Whether a folder, or anything in it, has a path past the limits that the shell keeps:
        /// 259 characters for a file and 247 for a folder.</summary>
        internal static bool HasPathTooLongToRecycle(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            if (folder.Length > 247) return true;
            var path = SnapshotStore.Long(folder);
            if (!Directory.Exists(path)) return false;
            // Counted without the prefix that Long adds, which differs between a drive and a share.
            if (Directory.GetFiles(path).Any(f => Path.Combine(folder, Path.GetFileName(f)).Length > 259)) return true;
            return Directory.GetDirectories(path).Any(d => HasPathTooLongToRecycle(folder.TrimEnd('\\') + "\\" + Path.GetFileName(d)));
        }

        // The shell's answer, 0 when it did it or there was nothing to do.
        private static int ShellRecycle(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return 0;
            // SHFileOperation reads pFrom as a double-null-terminated list.
            IntPtr buffer = Marshal.StringToHGlobalUni(folder + "\0\0");
            try
            {
                var op = new NM.SHFILEOPSTRUCT
                {
                    wFunc = NM.FO_DELETE,
                    pFrom = buffer,
                    fFlags = (ushort)(NM.FOF_ALLOWUNDO | NM.FOF_NOCONFIRMATION | NM.FOF_NOERRORUI | NM.FOF_SILENT)
                };
                return NM.SHFileOperation(ref op);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>Move a group folder into another profile's groups root (drag between columns). False
        /// when it did not move, with the reason logged if something went wrong.</summary>
        public static bool MoveGroupFolder(string groupFolder, string destExpandedRoot)
        {
            return MoveGroupFolder(groupFolder, destExpandedRoot, null, null);
        }

        /// <summary>A folder cannot be renamed from one drive to another, so a move between drives copies
        /// the group and then recycles the original (#418), as <see cref="TabToRoot"/> does for one tab.
        /// The original goes only once the whole copy is there. When Windows refuses to recycle it, it
        /// stays, because the group twice is better than a group erased for good. <paramref name="sameVolume"/>
        /// and <paramref name="removeSource"/> are for tests.</summary>
        internal static bool MoveGroupFolder(string groupFolder, string destExpandedRoot,
            Func<string, string, bool> sameVolume, Action<string> removeSource)
        {
            try
            {
                if (string.IsNullOrEmpty(groupFolder) || !Directory.Exists(groupFolder)) return false;
                if (string.Equals(Path.GetDirectoryName(groupFolder), destExpandedRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
                if (!(sameVolume ?? SameVolume)(groupFolder, destExpandedRoot))
                {
                    if (!CopyGroupFolder(groupFolder, destExpandedRoot)) return false;
                    (removeSource ?? RecycleOnly)(groupFolder);
                    return true;
                }
                Directory.CreateDirectory(destExpandedRoot);
                int o; string name; Split(Path.GetFileName(groupFolder), out o, out name);
                var dest = UniqueDir(destExpandedRoot, NextOrderInRoot(destExpandedRoot), name);
                Directory.Move(groupFolder, dest);
                return true;
            }
            catch (Exception ex) { Log.Error("MoveGroupFolder failed", ex); return false; }
        }

        /// <summary>Copy a group folder into another profile's groups root (Ctrl-drag between columns).
        /// The whole group arrives or none of it: a copy that fails partway is removed. False when
        /// nothing was copied, with the reason logged.</summary>
        public static bool CopyGroupFolder(string groupFolder, string destExpandedRoot)
        {
            string dest = null;
            try
            {
                if (string.IsNullOrEmpty(groupFolder) || !Directory.Exists(groupFolder)) return false;
                if (IsInsideOrSame(destExpandedRoot, groupFolder))
                {
                    Log.Info("copy a group: the other profile's groups folder is inside it; nothing copied");
                    return false;
                }
                Directory.CreateDirectory(destExpandedRoot);
                int o; string name; Split(Path.GetFileName(groupFolder), out o, out name);
                dest = UniqueDir(destExpandedRoot, NextOrderInRoot(destExpandedRoot), name);
                CopyDir(groupFolder, dest);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("CopyGroupFolder failed", ex);
                if (dest != null) RemovePartialCopy(dest);
                return false;
            }
        }

        // Directory.Delete does not go into a folder that OneDrive has marked, which it can do to a copy
        // that is only seconds old.
        private static void RemovePartialCopy(string folder)
        {
            try { if (Directory.Exists(folder)) SnapshotStore.DeleteTree(SnapshotStore.Long(folder)); }
            catch (Exception ex) { Log.Error("remove a partial copy", ex); }
        }

        /// <summary>Reorder the group folders under one profile's expanded root (drag-to-reorder within a
        /// profile's own group list in the settings page). Static and root-based like the other
        /// cross-profile helpers above, so it works on any profile column, active or not. Returns the
        /// (old folder, new folder) pairs for <see cref="FollowMovedGroups"/>, or none when it failed.</summary>
        public static List<KeyValuePair<string, string>> ReorderGroupFolders(string expandedRoot, List<string> orderedFolders)
        {
            try
            {
                var plan = new List<Tuple<string, string, string>>();
                for (int i = 0; i < orderedFolders.Count; i++)
                {
                    int o; string name; Split(Path.GetFileName(orderedFolders[i]), out o, out name);
                    plan.Add(Tuple.Create(orderedFolders[i],
                        Path.Combine(expandedRoot, "~ord~" + Guid.NewGuid().ToString("N")),
                        Path.Combine(expandedRoot, (i + 1).ToString("00") + "_" + name)));
                }
                TwoPhaseRename(plan, isDir: true);
                return MovesOf(plan);
            }
            catch (Exception ex) { Log.Error("ReorderGroupFolders failed", ex); return new List<KeyValuePair<string, string>>(); }
        }

        private static int NextOrderInRoot(string root)
        {
            int max = 0;
            try
            {
                foreach (var d in Directory.GetDirectories(root))
                {
                    int o; string n; Split(Path.GetFileName(d), out o, out n);
                    if (o != int.MaxValue && o > max) max = o;
                }
            }
            catch { }
            return max + 1;
        }

        /// <summary>Copies a whole groups folder into a new folder, for a duplicated profile (#300).
        /// Every group, tab, pin and sort marker keeps its name, so the copy shows the same order.
        /// The copy is made in a new folder beside the destination and then renamed into place, so a
        /// folder that appears at the destination meanwhile is never written into, and a failure
        /// removes only that new folder. Returns false, with the reason logged, when either path is
        /// empty, when the destination already exists, when one folder holds the other, when the
        /// source exists but cannot be read as a folder, or when the copy fails. A source that does
        /// not exist yet copies as an empty profile. Runs on the worker: it reads and writes the disk.</summary>
        public static bool CopyGroupsRoot(string srcRoot, string dstRoot)
        {
            if (string.IsNullOrWhiteSpace(srcRoot) || string.IsNullOrWhiteSpace(dstRoot)) return false;
            if (IsInsideOrSame(dstRoot, srcRoot) || IsInsideOrSame(srcRoot, dstRoot))
            {
                Log.Info("copy a groups folder: one folder holds the other; nothing copied");
                return false;
            }
            string staging = null;
            try
            {
                if (Directory.Exists(dstRoot) || File.Exists(dstRoot))
                {
                    Log.Info("copy a groups folder: the destination already exists; nothing copied");
                    return false;
                }
                bool sourceIsFolder = Directory.Exists(srcRoot);
                if (!sourceIsFolder && SettingsStore.ProbePath(srcRoot) != false)
                {
                    // A file, a folder that refuses access, or a share that did not answer: copying it
                    // as an empty profile would look like success and lose every group.
                    Log.Info("copy a groups folder: the source cannot be read as a folder; nothing copied");
                    return false;
                }
                var parent = Path.GetDirectoryName(dstRoot.TrimEnd('\\', '/'));
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                staging = dstRoot.TrimEnd('\\', '/') + ".~copy~" + Guid.NewGuid().ToString("N").Substring(0, 8);
                if (sourceIsFolder) CopyDir(srcRoot, staging);
                else Directory.CreateDirectory(staging);
                Directory.Move(staging, dstRoot);   // fails rather than merging when the destination now exists
                staging = null;
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("copy a groups folder", ex);
                return false;
            }
            finally
            {
                if (staging != null) RemovePartialCopy(staging);
            }
        }

        /// <summary>Whether <paramref name="candidate"/> is <paramref name="root"/> or lies inside it,
        /// compared as full paths, ignoring case and trailing separators, and only on a separator
        /// boundary, so C:\Demo\Groups2 is not inside C:\Demo\Groups.</summary>
        internal static bool IsInsideOrSame(string candidate, string root)
        {
            if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(root)) return false;
            string c = SettingsStore.FullForCompare(candidate);
            string r = SettingsStore.FullForCompare(root);
            if (c.Length == 0 || r.Length == 0) return false;
            return string.Equals(c, r, StringComparison.OrdinalIgnoreCase)
                || c.StartsWith(r + @"\", StringComparison.OrdinalIgnoreCase);
        }

        // Throws rather than leave out a folder that may not be a link, because every caller reports
        // success when this returns, and a move then removes the original. isLink is for tests.
        internal static void CopyDir(string src, string dst, Func<string, bool?> isLink = null)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
            {
                var copy = Path.Combine(dst, Path.GetFileName(f));
                File.Copy(f, copy, true);
                // A copy gets a new creation time, which would reorder a tab kept in Recent mode.
                try { File.SetCreationTimeUtc(copy, File.GetCreationTimeUtc(f)); }
                catch (Exception ex) { Log.Error("keep creation time of a copied file", ex); }
            }
            foreach (var d in Directory.GetDirectories(src))
            {
                // A junction or link inside a groups folder can point back up the tree, and following
                // it would copy the folder into itself until the path gets too long (#300 review). OneDrive
                // marks its folders with the same attribute, so only the tag tells a link (#406).
                bool? link = (isLink ?? SnapshotStore.IsLinkIfKnown)(d);
                if (link == null) throw new IOException("Windows did not say whether a folder is a link.");
                if (link.Value)
                {
                    Log.Info("copy a groups folder: skipped a linked folder");
                    continue;
                }
                CopyDir(d, Path.Combine(dst, Path.GetFileName(d)), isLink);
            }
        }

        // ---- helpers ---------------------------------------------------------
        private bool IsGroupFolder(string path)
        {
            try { return string.Equals(Path.GetDirectoryName(path), Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        private int NextGroupOrder()
        {
            int max = 0; foreach (var g in _groups) if (g.Order > max && g.Order != int.MaxValue) max = g.Order; return max + 1;
        }

        private static int NextTabOrder(string groupDir)
        {
            int max = 0;
            foreach (var sub in Directory.GetDirectories(groupDir))
            {
                int o; string n; Split(Path.GetFileName(sub), out o, out n);
                if (o != int.MaxValue && o > max) max = o;
            }
            return max + 1;
        }

        private static int NextPinOrder(string tabDir)
        {
            int max = 0;
            foreach (var lnk in Directory.GetFiles(tabDir, "*.lnk"))
            {
                // A pinned pin's number counts too, or a new pin could reuse it (#301).
                int o; bool top; string n; SplitPin(Path.GetFileNameWithoutExtension(lnk), out o, out top, out n);
                if (o != int.MaxValue && o > max) max = o;
            }
            return max + 1;
        }

        private static string UniqueDir(string parent, int order, string name)
        {
            name = Sanitize(name);
            var baseName = order.ToString("00") + "_" + name;
            var path = Path.Combine(parent, baseName);
            int n = 1;
            while (Directory.Exists(path)) path = Path.Combine(parent, baseName + " (" + (++n) + ")");
            return path;
        }

        private static string UniqueLink(string folder, int order, string leaf)
        {
            return UniqueLink(folder, order, false, leaf);
        }

        private static string UniqueLink(string folder, int order, bool top, string leaf)
        {
            leaf = Sanitize(leaf);
            var baseName = PinStem(order, top, leaf);
            var path = Path.Combine(folder, baseName + ".lnk");
            int n = 1;
            while (File.Exists(path)) path = Path.Combine(folder, baseName + " (" + (++n) + ").lnk");
            return path;
        }

        /// <summary>The name a new pin for targetPath gets: its last path part, with the characters a
        /// file name cannot hold taken out. A drive root has no last part, so D:\ gives "D". The
        /// name must be clean here, because AddPinAtIndex builds its final file name from it without
        /// UniqueLink: "D:" made "003_D:.lnk", the rename failed, and the next scan recovered the
        /// shortcut as "Recovered" (#332).</summary>
        internal static string SafeLeaf(string targetPath)
        {
            try
            {
                var trimmed = (targetPath ?? string.Empty).TrimEnd('\\', '/');
                var leaf = Path.GetFileName(trimmed);
                if (string.IsNullOrEmpty(leaf)) leaf = trimmed;
                leaf = Sanitize(leaf);
                return string.IsNullOrEmpty(leaf) ? "Folder" : leaf;
            }
            catch { return "Folder"; }
        }

        private static void Split(string raw, out int order, out string name)
        {
            var m = Prefix.Match(raw);
            if (m.Success && int.TryParse(m.Groups[1].Value, out order)) { name = m.Groups[2].Value; return; }
            order = int.MaxValue; name = raw;
        }

        /// <summary>Splits a pin's file name, without its extension, into its stored order, its
        /// pinned-to-top flag and its display name (#301). A name with no prefix has the largest
        /// order and no flag, as Split gives it.</summary>
        internal static void SplitPin(string raw, out int order, out bool top, out string name)
        {
            var m = PinPrefix.Match(raw ?? string.Empty);
            if (m.Success && int.TryParse(m.Groups[1].Value, out order))
            {
                top = m.Groups[2].Value.Length > 0;
                name = m.Groups[3].Value;
                return;
            }
            order = int.MaxValue; top = false; name = raw;
        }

        /// <summary>A pin's file name without its extension: 003_Apollo, or 003!_Apollo when it is
        /// pinned to top (#301). Every writer of a pin's name goes through this, so none drops the flag.</summary>
        internal static string PinStem(int order, bool top, string name)
        {
            return order.ToString("000") + (top ? "!" : string.Empty) + "_" + name;
        }

        /// <summary>What the store would write for a typed name, so the prompt compares names the way the store does.</summary>
        internal static string SanitizeName(string name) { return Sanitize(name); }

        private static string Sanitize(string name)
        {
            if (name == null) return null;
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), string.Empty);
            return name.Trim();
        }

        private void Try(Action action)
        {
            try { action(); ScanOnce(); RaiseChanged(); }
            catch (Exception ex) { Log.Error("group mutation failed", ex); }
        }

        // ---- watcher ---------------------------------------------------------
        private void InstallWatcher()
        {
            try
            {
                _watcher?.Dispose();
                Directory.CreateDirectory(Root);
                _watcher = new FileSystemWatcher(Root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                };
                _watcher.Created += OnFsEvent; _watcher.Deleted += OnFsEvent;
                _watcher.Renamed += OnFsEvent; _watcher.Changed += OnFsEvent;
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.Error("group watcher install failed", ex); }
        }

        internal void OnFsEvent(object sender, FileSystemEventArgs e)
        {
            if (!TriggersRescan(e.ChangeType, e.FullPath)) return;
            // Scan on the worker, not on the watcher's threadpool callback, so the timer thread is
            // never tied up by a slow disk and the scan is serialized with everything else. _debounce
            // used to be created lazily with no lock, a small race between threadpool callbacks; the
            // lock here closes that. _watcherRescan merges every timer fire that lands while a scan is
            // already queued or running into the one about to run (#77).
            lock (_gate)
            {
                if (_debounce == null)
                    _debounce = new Timer(_ => _watcherRescan.Request(), null, Timeout.Infinite, Timeout.Infinite);
            }
            _debounce.Change(250, Timeout.Infinite);
        }

        /// <summary>The watcher's rescan. The watcher also reports PowerPane's own edits, which have scanned
        /// already, so this does nothing while the folder still matches the print of the published groups
        /// (#381). It compares the folder and never the events, because an outside change can arrive in the
        /// same moment as an edit's own. Anything unknown counts as changed.</summary>
        internal void RescanIfChanged()
        {
            var root = Root;
            var print = TakePrint(root);
            lock (_gate)
            {
                if (print != null && SameRoot(_publishedRoot, root)
                    && string.Equals(print, _publishedPrint, StringComparison.Ordinal)) return;
            }
            ScanOnce(); RaiseChanged();
        }

        /// <summary>A short text of everything in the groups folder that a scan depends on (#381): the names
        /// of the groups and of their tabs, and the name, length, write time and creation time of each
        /// shortcut and each tab marker. Two equal prints mean that a scan would find the same groups. Null
        /// when anything could not be read, which never counts as equal. It opens no shortcut, which is the
        /// slow part of a scan. Files the scan ignores, such as desktop.ini, are left out.</summary>
        internal static string ReadPrint(string root)
        {
            try
            {
                var print = new StringBuilder();
                foreach (var group in InNameOrder(new DirectoryInfo(root).GetDirectories()))
                {
                    print.Append("group ").Append(group.Name).Append('\n');
                    PrintFiles(print, group.GetFiles("*.lnk"));   // loose shortcuts, with the scan's own pattern
                    foreach (var tab in InNameOrder(group.GetDirectories()))
                    {
                        print.Append("tab ").Append(tab.Name).Append('\n');
                        PrintFiles(print, tab.GetFiles().Where(ScanReads));
                    }
                }
                return print.ToString();
            }
            // Not logged: the scan that follows meets the same trouble and reports it.
            catch (Exception) { return null; }
        }

        private static IEnumerable<T> InNameOrder<T>(IEnumerable<T> entries) where T : FileSystemInfo
        {
            return entries.OrderBy(e => e.Name, StringComparer.Ordinal);
        }

        private static bool ScanReads(FileInfo file)
        {
            return file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                || string.Equals(file.Name, PinSorter.MarkerFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file.Name, TabStyle.MarkerFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file.Name, HiddenMarkerFileName, StringComparison.OrdinalIgnoreCase);
        }

        private static void PrintFiles(StringBuilder print, IEnumerable<FileInfo> files)
        {
            foreach (var file in InNameOrder(files))
            {
                // A folder listing can hold an old time for a file that is still open. Length throws for a
                // file that is gone by now, so its times are never read as defaults.
                file.Refresh();
                print.Append(file.Name).Append('|').Append(file.Length)
                    .Append('|').Append(file.LastWriteTimeUtc.Ticks)
                    .Append('|').Append(file.CreationTimeUtc.Ticks).Append('\n');
            }
        }

        /// <summary>Whether a watcher event can change the groups. Creates, deletes, and renames always
        /// can. A write-time change matters only for a .lnk, the one kind of file the scan reads: that
        /// is how a pin edited outside PowerPane, for example in its Properties dialog, is picked up.
        /// Write-time changes on folders, which fire whenever a file inside is added or removed, and on
        /// files such as desktop.ini or Thumbs.db each set off a full rescan of every pin for nothing
        /// (prisant-labs/windows-explorer-powerpane#49).</summary>
        internal static bool TriggersRescan(WatcherChangeTypes change, string path)
        {
            if (change != WatcherChangeTypes.Changed) return true;
            return path != null && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            try { _watcher?.Dispose(); } catch { }
            try { _debounce?.Dispose(); } catch { }
            try { _recheck?.Dispose(); } catch { }
        }
    }
}
