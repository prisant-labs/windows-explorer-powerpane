using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using PowerPane.Models;

namespace PowerPane.Services
{
    /// <summary>
    /// Loads and saves settings.json. Writes are atomic (temp file then replace) so a crash or
    /// Explorer close mid-write can never leave a truncated file. Raises Changed after every save
    /// so open sidebars can react live with no Apply button.
    ///
    /// Save() serializes on the calling thread and writes the file on a work lane. The caller is the
    /// UI thread, which in inside mode shares Explorer's input queue, so a write to a slow or
    /// redirected AppData folder used to freeze the Settings window and could stall Explorer too
    /// (prisant-labs/windows-explorer-powerpane#163). Saves that queue up while a write is pending
    /// collapse into one write of the newest bytes. Anything that reads settings.json from disk must
    /// call <see cref="Flush()"/> first.
    /// </summary>
    public sealed class SettingsStore
    {
        public event EventHandler Changed;

        // Raised when the active profile is switched, added, removed, or renamed, so the app can re-point
        // the group store at the new folder and refresh.
        public event EventHandler ProfilesChanged;

        // Raised when Current became another object: an import or a restored snapshot. A Settings page holds
        // on to the object it was built from, so an open one has to be built again (#402).
        public event EventHandler Replaced;

        // Raised continuously while the user drags the pane edge, so every sidebar can relayout live
        // without writing settings.json on each pixel. The final value is persisted on drag release.
        public event EventHandler WidthChangedLive;

        public AppSettings Current { get; private set; }

        public void NotifyWidthLive(int widthPx)
        {
            if (widthPx < 160) widthPx = 160;
            if (widthPx > 400) widthPx = 400;
            Current.SidebarWidthPx = widthPx;
            WidthChangedLive?.Invoke(this, EventArgs.Empty);
        }

        private readonly string _dir;
        private readonly string _file;

        /// <summary>How long <see cref="Flush()"/> waits by default. Long enough for a slow disk, short
        /// enough that exit, session end, and a backup never hang on a folder that does not answer.</summary>
        internal static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(3);

        // ---- deferred write (#163) ---------------------------------------------
        private readonly Action<string, Exception> _onError;
        private readonly CoalescedPost _writer;
        // Guards the three fields below. Save() swaps in new bytes under it, and the write job takes
        // them under it, so a job always writes the newest bytes, never the ones it was queued for.
        private readonly object _writeGate = new object();
        // Held for a whole write job, so the inline write in Load() and a lane write can never both
        // be writing settings.json.tmp at once.
        private readonly object _ioGate = new object();
        // Set when the newest Save() has reached the disk (or failed to), which is what Flush waits on.
        private readonly ManualResetEventSlim _idle = new ManualResetEventSlim(true);
        private byte[] _pendingBytes;
        private long _generation;
        private bool _lastWriteFailed;
        // Set while settings.json still holds a file that Load could not read, so the write that replaces
        // it keeps it. Load sets it on the caller's thread, and the write job clears it (#385).
        private volatile bool _keepOldFile;

        public SettingsStore()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PowerPane"),
                   work => WorkQueue.PostSettingsWrite("settings-write", work), null)
        {
        }

        /// <summary>Points the store at an arbitrary folder instead of the real %APPDATA%\PowerPane.
        /// Exists so tests can round-trip settings in a temp directory without touching the user's own
        /// settings file. Writes run inline, so a Save() is on disk when it returns and a test that
        /// saves and then reloads needs no Flush.</summary>
        internal SettingsStore(string dir) : this(dir, null, null)
        {
        }

        /// <summary>Test seam for the deferred write. <paramref name="postWrite"/> queues the write
        /// job, and null runs it inline on the caller. <paramref name="onError"/> receives write
        /// failures and Flush timeouts, and defaults to <see cref="Log.Error(string, Exception)"/>, so
        /// a test that makes a write fail can keep that failure out of the real log.</summary>
        internal SettingsStore(string dir, Action<Action> postWrite, Action<string, Exception> onError)
        {
            _dir = dir;
            _file = Path.Combine(_dir, "settings.json");
            _onError = onError ?? Log.Error;
            // CoalescedPost keeps at most one write job queued behind the running one, however many
            // saves arrive meanwhile, and the job reads the newest bytes when it runs: last write wins.
            _writer = new CoalescedPost(WritePending, postWrite ?? (work => work()));
        }

        /// <summary>Fully expanded groups folder path (environment tokens resolved at read time).</summary>
        public string ExpandedGroupsPath
        {
            get { return Environment.ExpandEnvironmentVariables(Current.GroupsPath); }
        }

        private byte[] _loadedBytes;

        /// <summary>The folder that holds settings.json and everything else PowerPane keeps.</summary>
        internal string DataFolder { get { return _dir; } }

        /// <summary>The bytes of settings.json as <see cref="Load"/> read them, once, or null when there
        /// was no file (#402).</summary>
        internal byte[] TakeLoadedBytes()
        {
            var bytes = _loadedBytes;
            _loadedBytes = null;
            return bytes;
        }

        public void Load()
        {
            try
            {
                Directory.CreateDirectory(_dir);
                if (File.Exists(_file))
                {
                    // Kept as read, for the snapshot a new version takes before its own changes (#402).
                    _loadedBytes = File.ReadAllBytes(_file);
                    // Not ReadSettings: a file cut down by hand may have no "groupsPath", and it still loads.
                    Current = Parse(_loadedBytes);
                }
                if (Current == null) Current = AppSettings.CreateDefault();
                Current.Normalize();
                Current.LoadActiveToTop(); // the active profile is the source of truth at load
            }
            catch (Exception ex)
            {
                _onError("settings load failed, using defaults", ex);
                // The next save used to put the defaults over the file, and the profiles and choices in it
                // were gone (#385). It is kept by that save and not here, because pin mode loads the same
                // file in a process of its own, and a file that was only locked may be readable by then.
                LoadFailed = _keepOldFile = true;
                Current = AppSettings.CreateDefault();
                Current.Normalize();
                Current.LoadActiveToTop();
            }

            // The groups folder is not created here. Load runs on the UI thread before the tray icon
            // exists, and a groups folder on a share that does not answer held startup for the network
            // timeout. GroupStore creates it on the worker when it scans
            // (prisant-labs/windows-explorer-powerpane#70).

            // Materialize defaults with an inline write, not a queued one. Load already touches the
            // disk here, and pin mode (App.RunPinMode) builds a short-lived store of its own that the
            // exit Flush never sees, so a queued write could be lost when that process ends (#163).
            if (!File.Exists(_file)) Save(true);
        }

        /// <summary>Persist <see cref="Current"/>. Returns once the settings are serialized; the file
        /// itself is written on the settings lane (#163). Never throws: a failed write is logged.</summary>
        public void Save() { Save(false); }

        private static byte[] Serialize(AppSettings settings)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(ms, settings);
                return Indent(ms.ToArray());
            }
        }

        private void Save(bool inline, bool quiet = false)
        {
            byte[] bytes;
            try
            {
                // Everything that reads or changes Current stays on the calling thread, which owns it.
                Current.SyncTopToActive(); // persist live top-level edits into the active profile first
                Current.Normalize();
                bytes = Serialize(Current);
            }
            catch (Exception ex)
            {
                _onError("settings save failed", ex);
                return;
            }

            lock (_writeGate)
            {
                _pendingBytes = bytes;
                _generation++;
                _idle.Reset();
            }
            if (inline) WritePending();
            else _writer.Request();

            // Changed fires here, on the calling thread, once Current is serialized and before the
            // bytes reach the disk (#163). Every subscriber needs the UI thread and none needs the
            // file: App's handler reloads groups inline and re-applies the pane color, and the panes,
            // the dock, the follower, and the dialog watcher relayout or rebuild from Current. Each
            // one reads Current, never settings.json. A write that later fails has still raised
            // Changed, which matches the session: the change is live, and the log says it was not
            // persisted.
            if (quiet) return;
            try { Changed?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { _onError("settings changed handler failed", ex); }
        }

        /// <summary>The write job. Takes the newest bytes, so a job queued for an older save writes
        /// the newer one instead, and a job that finds nothing left to write only marks the store
        /// idle. Runs on the settings lane, or inline from Load(true) and the test constructor.</summary>
        private void WritePending()
        {
            lock (_ioGate)
            {
                byte[] bytes;
                long gen;
                lock (_writeGate)
                {
                    bytes = _pendingBytes;
                    gen = _generation;
                    _pendingBytes = null;
                }

                bool failed = false;
                try
                {
                    if (bytes != null) WriteFile(bytes);
                }
                catch (Exception ex)
                {
                    failed = true;
                    _onError("settings save failed", ex);
                }
                finally
                {
                    // Set idle even after a failure, or every later Flush would wait out its timeout.
                    // A newer save that arrived mid-write keeps it reset until its own job runs.
                    lock (_writeGate)
                    {
                        if (bytes != null) _lastWriteFailed = failed;
                        if (gen == _generation) _idle.Set();
                    }
                }
            }
        }

        private void WriteFile(byte[] bytes)
        {
            Directory.CreateDirectory(_dir);
            var tmp = _file + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(_file)) File.Replace(tmp, _file, _keepOldFile ? FreeKeptName() : null);
            else File.Move(tmp, _file);
            _keepOldFile = false; // only after a write that worked, so a failed one keeps the file next time
        }

        /// <summary>True when <see cref="Load"/> found a settings.json that it could not read, and started
        /// on the defaults. The app tells the user (#385).</summary>
        internal bool LoadFailed { get; private set; }

        /// <summary>The name a file that could not be read is kept under, beside settings.json.</summary>
        internal const string KeptFileName = "settings.json.unreadable";

        internal const string LoadFailedTitle = "PowerPane could not read its settings";

        /// <summary>Windows 11 shows four lines of about 32 characters and cuts off the rest.</summary>
        internal const string LoadFailedText = "It started with default settings. Your old file is kept as " + KeptFileName +
            ". Click to open Settings.";

        // File.Replace overwrites an existing backup, so a second damaged file gets a number instead.
        private string FreeKeptName()
        {
            var first = Path.Combine(_dir, KeptFileName);
            var name = first;
            for (int n = 2; File.Exists(name) || Directory.Exists(name); n++) name = first + "-" + n;
            return name;
        }

        /// <summary>Wait up to <see cref="FlushTimeout"/> for the newest Save() to reach settings.json.
        /// Returns false, and logs, if the write is still pending when the wait ends.</summary>
        public bool Flush() { return Flush(FlushTimeout); }

        /// <summary>Wait up to <paramref name="timeout"/> for the newest Save() to reach settings.json
        /// (#163). A failed write counts as finished. Never call this from a job on the settings lane,
        /// which would wait for itself.</summary>
        public bool Flush(TimeSpan timeout)
        {
            if (_idle.Wait(timeout)) return true;
            _onError("settings write still pending after " + (long)timeout.TotalMilliseconds + " ms",
                new TimeoutException("settings.json write did not finish in time"));
            return false;
        }

        // ---- backup / restore -----------------------------------------------
        public void ExportTo(string path)
        {
            Save();
            // The copy reads settings.json from disk, so it waits for the write that Save just queued.
            // Copying early would back up the previous file and report success (#163). Throwing hands
            // BackupPage an "Export failed" message instead of a stale backup.
            if (!Flush()) throw new IOException("Settings are still being written. Try again in a moment.");
            bool failed;
            lock (_writeGate) failed = _lastWriteFailed;
            if (failed) throw new IOException("Settings could not be written. See debug.log in the log folder.");
            File.Copy(_file, path, true);
        }

        internal const string UnreadableFileMessage = "The file could not be read.";
        internal const string NotSettingsMessage = "The file does not hold PowerPane settings.";

        /// <summary>Whether <see cref="ImportFrom"/> would take a file, and if not, why. It changes
        /// nothing, so it may run on a work lane.</summary>
        internal static bool CanImport(string path, out string error)
        {
            error = null;
            try
            {
                var read = ReadSettings(File.ReadAllBytes(path));
                if (read == null) error = NotSettingsMessage;
                else read.Normalize();
            }
            catch (Exception ex) { Log.Error("read a settings file to import", ex); error = UnreadableFileMessage; }
            return error == null;
        }

        /// <summary>Replaces every setting with those in a file. False when the file cannot be read or is
        /// some other kind of JSON. Any JSON object used to be taken as settings with every value missing,
        /// and replaced the real ones (#402).</summary>
        public bool ImportFrom(string path)
        {
            try
            {
                var loaded = ReadSettings(File.ReadAllBytes(path));
                if (loaded == null) return false;
                // Before Current changes: a damaged file can throw here, and it used to leave the app
                // running on it while the page said that the import had failed.
                loaded.Normalize();
                loaded.TurnOffCustomCommands();   // an imported file may not be the user's own (#190)
                loaded.LoadActiveToTop();
                Current = loaded;
                // No Flush first. This Save bumps the generation and replaces the pending bytes, so a
                // write still queued from an older save writes the restored settings instead, and a
                // write already under way finishes before the follow-up job writes them, because the
                // lane runs one write at a time (#163). The restore never waits on the disk.
                Save();
            }
            catch (Exception ex) { Log.Error("settings import failed", ex); return false; }

            // Outside, because the import has happened by now, and a failing handler must not deny it.
            try
            {
                ProfilesChanged?.Invoke(this, EventArgs.Empty);
                Replaced?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) { Log.Error("after a settings import", ex); }
            return true;
        }

        /// <summary>Reads settings from the bytes of a file, skipping a UTF-8 byte-order mark, which the
        /// JSON reader refuses. Null when the JSON is not PowerPane's: every version, QuickPane included,
        /// writes a top-level "groupsPath". Throws when it is not JSON.</summary>
        internal static AppSettings ReadSettings(byte[] bytes)
        {
            return HasGroupsPath(bytes, AfterMark(bytes)) ? Parse(bytes) : null;
        }

        private static AppSettings Parse(byte[] bytes)
        {
            int start = AfterMark(bytes);
            using (var ms = new MemoryStream(bytes, start, bytes.Length - start))
                return (AppSettings)new DataContractJsonSerializer(typeof(AppSettings)).ReadObject(ms);
        }

        /// <summary>Where the JSON begins: after a UTF-8 byte-order mark, when there is one.</summary>
        private static int AfterMark(byte[] bytes)
        {
            return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        }

        private static bool HasGroupsPath(byte[] bytes, int start)
        {
            using (var json = JsonReaderWriterFactory.CreateJsonReader(bytes, start, bytes.Length - start,
                Encoding.UTF8, System.Xml.XmlDictionaryReaderQuotas.Max, null))
            {
                bool found = false;
                // Reads to the end, so a file cut short is refused as well.
                while (json.Read())
                    if (json.Depth == 1 && json.NodeType == System.Xml.XmlNodeType.Element
                        && json.LocalName == "groupsPath" && json.GetAttribute("type") == "string") found = true;
                return found;
            }
        }

        // ---- snapshots (#402) ------------------------------------------------

        /// <summary>What SnapshotStore needs to save the setup as it is now. Call it on the UI thread,
        /// which owns <see cref="Current"/>. Current itself keeps its passwords.</summary>
        internal SnapshotRequest CaptureForSnapshot(string name, string reason, string appVersion)
        {
            Current.SyncTopToActive();
            return SnapshotRequestFor(ReadSettings(Serialize(Current)), name, reason, appVersion);
        }

        /// <summary>Turns a copy of the settings into a snapshot request. The copy loses its passwords
        /// here, on every path to a snapshot, because settings.json holds them as plain text and each
        /// snapshot would be one more readable copy. Never pass <see cref="Current"/>.</summary>
        internal static SnapshotRequest SnapshotRequestFor(AppSettings copy, string name, string reason, string appVersion)
        {
            copy.Normalize();
            foreach (var drive in copy.SshProfiles) drive.Password = string.Empty;
            var profiles = new System.Collections.Generic.List<SnapshotProfile>();
            foreach (var p in copy.Profiles) profiles.Add(new SnapshotProfile { Name = p.Name, GroupsPath = p.GroupsPath });
            return new SnapshotRequest { Settings = Serialize(copy), Profiles = profiles, Name = name, Reason = reason, AppVersion = appVersion };
        }

        /// <summary>Makes a snapshot's settings the current ones, on the UI thread. Returns the names of
        /// the remote drives whose password has to be typed again. Custom commands stay as they were:
        /// unlike an imported file, a snapshot never left PowerPane's own data folder. With
        /// <paramref name="quiet"/> no event is raised, for an exit, when the panes are already gone.</summary>
        internal System.Collections.Generic.List<string> ApplySnapshot(AppSettings restored, bool quiet = false)
        {
            var before = Current;
            restored.Normalize();
            var missing = new System.Collections.Generic.List<string>();
            foreach (var drive in restored.SshProfiles)
            {
                foreach (var old in before.SshProfiles ?? new System.Collections.Generic.List<SshProfile>())
                    if (old != null && old.Port == drive.Port && !string.IsNullOrEmpty(old.Password)
                        && string.Equals(old.Hostname, drive.Hostname, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(old.Username, drive.Username, StringComparison.Ordinal))
                    { drive.Password = old.Password; break; }
                if (drive.AuthMethod == "password" && string.IsNullOrEmpty(drive.Password)) missing.Add(drive.Name);
            }
            // Folders cleared from Recent since the snapshot must not come back.
            restored.RecentClearedTicks = Math.Max(restored.RecentClearedTicks, before.RecentClearedTicks);
            restored.LastUpdateCheckUtc = before.LastUpdateCheckUtc;
            restored.UpdateNoticeVersion = before.UpdateNoticeVersion;

            Current = restored;
            Current.LoadActiveToTop();
            Save(false, quiet);
            if (quiet) return missing;
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            Replaced?.Invoke(this, EventArgs.Empty);
            return missing;
        }

        // ---- profiles --------------------------------------------------------

        /// <summary>Expanded groups folder for any profile.</summary>
        public string ExpandedGroupsPathFor(Profile p)
        {
            return Environment.ExpandEnvironmentVariables(p != null ? p.GroupsPath : Current.GroupsPath);
        }

        public void SwitchProfile(int index)
        {
            if (Current.Profiles == null || index < 0 || index >= Current.Profiles.Count) return;
            if (index == Current.ActiveProfileIndex) return;
            Current.SyncTopToActive();          // keep the profile we are leaving up to date
            Current.ActiveProfileIndex = index;
            Current.LoadActiveToTop();          // bring the new profile's values forward
            Save();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }

        public Profile AddProfile(string name)
        {
            if (Current.Profiles == null) Current.Profiles = new System.Collections.Generic.List<Profile>();
            if (string.IsNullOrWhiteSpace(name)) name = "Profile " + (Current.Profiles.Count + 1);
            // Each new profile gets its own groups folder so it starts independent.
            string safe = ProfileFolderBase(name, Current.Profiles.Count + 1);
            var used = new System.Collections.Generic.List<string>();
            foreach (var other in Current.Profiles) if (other != null) used.Add(other.GroupsPath);
            used.Add(Current.GroupsPath); // the active profile's live value, which may not be synced yet
            string folder = ChooseProfileFolder(safe, used, ProfileFolderExists ?? ProfileFolderProbe());
            var p = new Profile
            {
                Name = name.Trim(),
                GroupsPath = ProfileGroupsPath(folder),
                RecentsMaxCount = 15,
                SidebarWidthPx = 220
            };
            Current.Profiles.Add(p);
            Save();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            return p;
        }

        /// <summary>The name a duplicate of <paramref name="name"/> is offered first: "Work copy", or
        /// "Work copy 2", "Work copy 3" and so on while another profile has that name, ignoring case
        /// (#300).</summary>
        internal static string CopyName(string name, System.Collections.Generic.IEnumerable<string> existingNames)
        {
            string stem = (string.IsNullOrWhiteSpace(name) ? "Profile" : name.Trim()) + " copy";
            var taken = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingNames != null)
                foreach (var n in existingNames) if (n != null) taken.Add(n.Trim());
            if (!taken.Contains(stem)) return stem;
            for (int i = 2; i < 1000; i++)
                if (!taken.Contains(stem + " " + i)) return stem + " " + i;
            return stem + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>Whether a profile already has <paramref name="name"/>, ignoring case and outer
        /// spaces. The duplicate row refuses such a name, because two chips with one name cannot be
        /// told apart (#300).</summary>
        internal static bool ProfileNameTaken(string name, System.Collections.Generic.IEnumerable<Profile> profiles)
        {
            if (string.IsNullOrWhiteSpace(name) || profiles == null) return false;
            string n = name.Trim();
            foreach (var p in profiles)
                if (p != null && string.Equals((p.Name ?? string.Empty).Trim(), n, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>What a duplicate of a profile needs from the UI thread, captured before the copy
        /// runs on the worker (#300): the source, the folder its groups are in now, the name, and every
        /// groups folder a profile already uses.</summary>
        internal sealed class ProfileCopyRequest
        {
            public Profile Source;
            public string Name;
            public string SourceRoot;
            public string FolderBase;
            public System.Collections.Generic.List<string> UsedGroupsPaths;
            public Func<string, bool?> FolderExists;
        }

        /// <summary>Starts a duplicate of the profile at <paramref name="index"/>, on the UI thread.
        /// Null when the index is out of range. For the active profile the live groups folder is used,
        /// since it may not be synced into the profile yet.</summary>
        internal ProfileCopyRequest BeginProfileCopy(int index, string name)
        {
            if (Current.Profiles == null || index < 0 || index >= Current.Profiles.Count || string.IsNullOrWhiteSpace(name)) return null;
            var source = Current.Profiles[index];
            string groups = index == Current.ActiveProfileIndex ? Current.GroupsPath : source.GroupsPath;
            var used = new System.Collections.Generic.List<string>();
            foreach (var other in Current.Profiles) if (other != null) used.Add(other.GroupsPath);
            used.Add(Current.GroupsPath);
            return new ProfileCopyRequest
            {
                Source = source,
                Name = name.Trim(),
                SourceRoot = Environment.ExpandEnvironmentVariables(groups ?? string.Empty),
                FolderBase = ProfileFolderBase(name, Current.Profiles.Count + 1),
                UsedGroupsPaths = used,
                // The worker may wait on the disk, so it needs no time budget; the seam still wins.
                FolderExists = ProfileFolderExists ?? ProbePath
            };
        }

        /// <summary>Chooses the copy's groups folder and copies the source into it, on the worker.
        /// Returns the stored groups path, or null when nothing was copied. The folder is chosen the
        /// way <see cref="AddProfile"/> chooses one, so it is never a folder another profile uses or
        /// one left on disk (#303).</summary>
        internal static string CopyProfileGroups(ProfileCopyRequest request)
        {
            if (request == null) return null;
            string folder = ChooseProfileFolder(request.FolderBase, request.UsedGroupsPaths, request.FolderExists);
            string groupsPath = ProfileGroupsPath(folder);
            return GroupStore.CopyGroupsRoot(request.SourceRoot, Environment.ExpandEnvironmentVariables(groupsPath))
                ? groupsPath : null;
        }

        /// <summary>Adds the duplicate once its groups are copied, on the UI thread (#300). It goes at
        /// the end of the list, so no index moves and the active profile stays as it is. It takes the
        /// source's Recents count and pane width, the active profile's live values when the source is
        /// active, and starts shown in the profile row. Null when the source was removed meanwhile.</summary>
        internal Profile AddProfileCopy(ProfileCopyRequest request, string groupsPath)
        {
            if (request == null || string.IsNullOrEmpty(groupsPath) || Current.Profiles == null) return null;
            Current.SyncTopToActive();
            if (!Current.Profiles.Contains(request.Source))
            {
                Log.Info("duplicate a profile: the source was removed while it copied; the copy's folder is left on disk");
                return null;
            }
            // A profile added while the copy ran may have chosen the same folder, which was still
            // absent then. Two profiles must never share one (#303), so the copy is not added.
            string mine = FullForCompare(groupsPath);
            foreach (var other in Current.Profiles)
                if (other != null && !string.IsNullOrWhiteSpace(other.GroupsPath)
                    && string.Equals(FullForCompare(other.GroupsPath), mine, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Info("duplicate a profile: another profile took the copy's folder meanwhile; the copy is not added");
                    return null;
                }
            var p = new Profile
            {
                Name = request.Name,
                GroupsPath = groupsPath,
                RecentsMaxCount = request.Source.RecentsMaxCount,
                SidebarWidthPx = request.Source.SidebarWidthPx,
                // The copy's pins point at the same folders, so its pin shortcuts (#299) come along.
                // Unassign of a free number returns a new list, so the two profiles never share one.
                PinHotkeys = PinHotkeyModel.Unassign(request.Source.PinHotkeys, 0)
            };
            Current.Profiles.Add(p);
            Save();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            return p;
        }

        private const string ProfilesRoot = @"%APPDATA%\PowerPane\Profiles\";

        private static string ProfileGroupsPath(string folder)
        {
            return ProfilesRoot + folder + @"\Groups";
        }

        /// <summary>Test seam for the on-disk half of <see cref="ChooseProfileFolder"/>: given an
        /// expanded profile folder, says whether something is already there, or null when the disk did
        /// not answer in time. Null uses the real probe, so tests set it to keep away from the user's
        /// own AppData folder.</summary>
        internal Func<string, bool?> ProfileFolderExists { get; set; }

        /// <summary>The real probe. AppData can be redirected to a share and this runs on the UI
        /// thread, which in inside mode shares Explorer's input queue (#163), so every probe for one
        /// new profile shares a single 500 ms budget. Once the budget is spent the probe answers
        /// "unknown", never "free": a folder a removed profile left behind on a slow share must not be
        /// handed to the new profile (#303). A file with the folder's name counts as taken, because
        /// the groups folder could not be made inside it.</summary>
        private static Func<string, bool?> ProfileFolderProbe()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            const int budgetMs = 500;
            return path =>
            {
                int left = budgetMs - (int)clock.ElapsedMilliseconds;
                if (left <= 0) return null;
                try
                {
                    var task = System.Threading.Tasks.Task.Run(() => ProbePath(path));
                    return task.Wait(left) ? task.Result : null;
                }
                catch (Exception) { return null; }
            };
        }

        /// <summary>Whether anything, a folder or a file, is at <paramref name="path"/>: true when
        /// it is there, false only when Windows says the path or its parent is missing, and null for
        /// any other answer. <see cref="Directory.Exists"/> returns false for "access denied" or a
        /// dropped share too, and taking that as "free" would hand a removed profile's folder to the
        /// new one once access came back (#303).</summary>
        internal static bool? ProbePath(string path)
        {
            try
            {
                File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception) { return null; }
        }

        internal const int MaxFolderBaseLength = 200;

        private static readonly string[] ReservedNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
            // Windows also reserves these with superscript digits.
            "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³"
        };

        /// <summary>The folder name a profile called <paramref name="name"/> would like, before any
        /// clash is resolved. Characters a folder name cannot hold are dropped, and so is "%", because
        /// the stored path is expanded at every launch and a name such as "%TEAM%" would point at a
        /// different folder whenever that variable changed. Trailing dots and spaces go too, because
        /// Windows drops them. A device name such as CON or NUL.txt gets a leading underscore, because
        /// Windows refuses a folder by that name.</summary>
        internal static string ProfileFolderBase(string name, int fallbackNumber)
        {
            string safe = (name ?? string.Empty).Trim();
            foreach (var c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c.ToString(), string.Empty);
            safe = safe.Replace("%", string.Empty).TrimEnd('.', ' ');
            // A folder name holds at most 255 characters, and a clash adds " 2" or a random suffix.
            if (safe.Length > MaxFolderBaseLength)
            {
                // Never cut between the two halves of a character such as an emoji: a lone half is
                // not valid text, and the settings file would no longer load.
                int cut = MaxFolderBaseLength;
                if (char.IsHighSurrogate(safe[cut - 1])) cut--;
                safe = safe.Substring(0, cut).TrimEnd('.', ' ');
            }
            if (string.IsNullOrWhiteSpace(safe)) return "Profile" + fallbackNumber;
            int dot = safe.IndexOf('.');
            string stem = (dot < 0 ? safe : safe.Substring(0, dot)).TrimEnd(' ');
            foreach (var r in ReservedNames)
                if (string.Equals(stem, r, StringComparison.OrdinalIgnoreCase)) return "_" + safe;
            return safe;
        }

        /// <summary>Picks the folder name under the Profiles folder for a new profile: <paramref name="safe"/>
        /// itself, or "safe 2", "safe 3" and so on when that folder is taken. A folder is taken when
        /// any profile's groups folder is it or sits in it, compared as full paths without regard to
        /// case as Windows does, or when something already exists there on disk, such as the folder a
        /// removed profile left behind. Before this check two profiles could share one groups folder,
        /// so an edit in one showed in the other (#303). <paramref name="exists"/> receives the
        /// expanded profile folder. When it cannot tell (null), the name gets a random suffix instead,
        /// so not knowing never means reusing someone else's folder.</summary>
        internal static string ChooseProfileFolder(string safe, System.Collections.Generic.IEnumerable<string> usedGroupsPaths,
            Func<string, bool?> exists)
        {
            var used = new System.Collections.Generic.List<string>();
            if (usedGroupsPaths != null)
                foreach (var u in usedGroupsPaths)
                    if (!string.IsNullOrWhiteSpace(u)) used.Add(FullForCompare(u));

            for (int n = 1; n < 1000; n++)
            {
                string folder = n == 1 ? safe : safe + " " + n;
                string root = FullForCompare(ProfilesRoot + folder);
                bool taken = false;
                foreach (var u in used)
                    if (string.Equals(u, root, StringComparison.OrdinalIgnoreCase)
                        || u.StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase)) { taken = true; break; }
                if (taken) continue;
                bool? there = exists == null ? false : exists(root);
                if (there == null) break;
                if (there.Value) continue;
                return folder;
            }
            return safe + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>A path expanded, with "." and ".." segments resolved, so "Profiles\.\Work",
        /// "profiles/work/" and the expanded spelling all compare equal. This works on the text
        /// alone. <see cref="Path.GetFullPath(string)"/> was not used because on .NET Framework it can
        /// reach a share to expand a short name, and this runs on the UI thread outside the probe's
        /// time budget.</summary>
        internal static string FullForCompare(string path)
        {
            string expanded = Environment.ExpandEnvironmentVariables(path.Trim()).Replace('/', '\\');
            string prefix = string.Empty;
            if (expanded.StartsWith(@"\\")) { prefix = @"\\"; expanded = expanded.Substring(2); }
            var parts = new System.Collections.Generic.List<string>();
            // Never climb above the drive, or above the server and share of a network path.
            int floor = prefix.Length > 0 ? 2 : 1;
            foreach (var raw in expanded.Split('\\'))
            {
                if (raw.Length == 0 || raw == ".") continue;
                if (raw == "..") { if (parts.Count > floor) parts.RemoveAt(parts.Count - 1); continue; }
                // Windows drops trailing dots and spaces from each name, so "Work." is the folder "Work".
                string part = parts.Count == 0 ? raw : raw.TrimEnd('.', ' ');
                if (part.Length == 0) continue;
                parts.Add(part);
            }
            return prefix + string.Join(@"\", parts);
        }

        public void RemoveProfile(int index)
        {
            if (Current.Profiles == null || Current.Profiles.Count <= 1) return; // always keep one
            if (index < 0 || index >= Current.Profiles.Count) return;
            Current.SyncTopToActive();          // keep the active profile's live values before indexes move
            Current.Profiles.RemoveAt(index);
            Current.ActiveProfileIndex = ActiveIndexAfterRemove(Current.ActiveProfileIndex, index, Current.Profiles.Count);
            Current.LoadActiveToTop();
            Save();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The active profile's index once the profile at <paramref name="removed"/> is gone.
        /// Removing a profile listed before the active one shifts the active one down a place, so the
        /// index follows it. Keeping the old index used to switch the user to the next profile without
        /// a word, and when the profile the user was on was hidden from the row, it also lost its chip,
        /// leaving the pane no way back to it (#6). Removing the active profile itself makes the one after it active, or the
        /// last one when it was last.</summary>
        internal static int ActiveIndexAfterRemove(int active, int removed, int countAfter)
        {
            if (countAfter <= 0) return 0;
            if (removed < active) active--;
            if (active >= countAfter) active = countAfter - 1;
            if (active < 0) active = 0;
            return active;
        }

        /// <summary>Shows or hides a profile's chip in the pane's profile row (#6). The active profile
        /// keeps its chip either way, so this only changes what the row shows once another profile is
        /// active.</summary>
        public void SetProfileHiddenFromRow(int index, bool hidden)
        {
            if (Current.Profiles == null || index < 0 || index >= Current.Profiles.Count) return;
            if (Current.Profiles[index].HiddenFromRow == hidden) return;
            Current.Profiles[index].HiddenFromRow = hidden;
            Save();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RenameProfile(int index, string name)
        {
            if (Current.Profiles == null || index < 0 || index >= Current.Profiles.Count) return;
            if (string.IsNullOrWhiteSpace(name)) return;
            Current.Profiles[index].Name = name.Trim();
            Save();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }

        // DataContractJsonSerializer emits compact JSON. A light indent keeps the file
        // hand-editable, which matters because groupsPath is meant to be user editable.
        private static byte[] Indent(byte[] compact)
        {
            try
            {
                var s = Encoding.UTF8.GetString(compact);
                var sb = new StringBuilder();
                int depth = 0;
                bool inStr = false;
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c == '"' && (i == 0 || s[i - 1] != '\\')) inStr = !inStr;
                    if (inStr) { sb.Append(c); continue; }
                    switch (c)
                    {
                        case '{':
                        case '[':
                            sb.Append(c).Append('\n').Append(new string(' ', ++depth * 2));
                            break;
                        case '}':
                        case ']':
                            sb.Append('\n').Append(new string(' ', --depth * 2)).Append(c);
                            break;
                        case ',':
                            sb.Append(c).Append('\n').Append(new string(' ', depth * 2));
                            break;
                        case ':':
                            sb.Append(": ");
                            break;
                        default:
                            sb.Append(c);
                            break;
                    }
                }
                return Encoding.UTF8.GetBytes(sb.ToString());
            }
            catch
            {
                return compact;
            }
        }
    }
}
