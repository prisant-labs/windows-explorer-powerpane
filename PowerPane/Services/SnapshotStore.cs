using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using PowerPane.Models;

namespace PowerPane.Services
{
    /// <summary>A snapshot could not be taken or restored, with a message written for the person who
    /// asked. The message always says whether anything was changed.</summary>
    internal sealed class SnapshotException : Exception
    {
        public SnapshotException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>What a snapshot needs from the UI thread, which owns the settings: a copy of them with
    /// no password, already serialized. SettingsStore builds it.</summary>
    internal sealed class SnapshotRequest
    {
        public byte[] Settings;
        public List<SnapshotProfile> Profiles;   // name and groups path only
        public string Name;
        public string Reason;
        public string AppVersion;
    }

    /// <summary>What a restore did on disk, for the UI thread to finish.</summary>
    internal sealed class SnapshotRestoreResult
    {
        public AppSettings Settings;
        public SnapshotInfo Safety;                                  // null when none was asked for
        public List<string> LeftAlone = new List<string>();          // profiles whose groups were not in the snapshot
    }

    /// <summary>
    /// Copies of the settings, groups and pins inside PowerPane's own data folder, and the way back to
    /// one (#402). Every member reads or writes the disk, so call it on the general work lane. That lane
    /// also runs group edits and scans, so a snapshot never sees half an edit and a restore never races one.
    ///
    /// The layout and the reasons behind it are in docs/internal/decisions/0004. Two rules matter most.
    /// A groups folder can be any folder on the PC, so only shortcuts and PowerPane's own markers are
    /// copied, and a restore refuses a group folder that holds anything else. And nothing moves until
    /// every replacement is ready beside its groups folder, so a failure before that changes nothing and
    /// a failure during the moves is undone.
    /// </summary>
    internal sealed class SnapshotStore
    {
        internal const int KeepAutomatic = 10;
        internal const string ManifestName = "snapshot.json";
        internal const string SettingsName = "settings.json";
        internal const string VersionName = "version.txt";
        private const string BuildingPrefix = "~building~";

        /// <summary>How long a groups folder may take to answer. The lane also carries the pane's icons
        /// and group edits, so an offline share must not hold it for the network's own timeout.</summary>
        private const int AnswerMs = 3000;

        private readonly string _dir;

        // Test seams.
        internal Func<DateTime> Clock = () => DateTime.UtcNow;
        internal Action<string> Recycle = GroupStore.Recycle;
        internal Action<string, string> MoveFolder = (from, to) => Directory.Move(Long(from), Long(to));
        internal Func<string, FolderAnswer> Probe = ProbeFolder;
        internal Action<string, Exception> OnError = Log.Error;

        public SnapshotStore(string dir) { _dir = dir; }

        // ---- list ------------------------------------------------------------

        /// <summary>Every complete snapshot, newest first. One that cannot be read is left out and logged.</summary>
        public List<SnapshotInfo> List()
        {
            var found = new List<SnapshotInfo>();
            if (!Directory.Exists(_dir)) return found;
            foreach (var folder in Directory.GetDirectories(_dir))
            {
                if (Path.GetFileName(folder).StartsWith("~", StringComparison.Ordinal)) continue;
                try
                {
                    var manifest = Path.Combine(folder, ManifestName);
                    if (!File.Exists(manifest)) continue;
                    SnapshotInfo info;
                    using (var fs = File.OpenRead(manifest))
                        info = (SnapshotInfo)new DataContractJsonSerializer(typeof(SnapshotInfo)).ReadObject(fs);
                    if (info == null) continue;
                    info.Folder = folder;
                    if (info.Profiles == null) info.Profiles = new List<SnapshotProfile>();
                    info.Profiles.RemoveAll(p => p == null);
                    found.Add(info);
                }
                catch (Exception ex) { OnError("read a snapshot", ex); }
            }
            return found.OrderByDescending(i => i.CreatedUtc).ThenByDescending(i => i.Folder, StringComparer.Ordinal).ToList();
        }

        // ---- create ----------------------------------------------------------

        /// <summary>Takes a snapshot, or throws <see cref="SnapshotException"/>. A groups folder that is
        /// missing or cannot be read does not stop it: the profile is recorded without groups, never as
        /// an empty profile, because an unplugged drive looks just like a deleted folder.</summary>
        public SnapshotInfo Create(SnapshotRequest request)
        {
            foreach (var p in request.Profiles)
            {
                var root = Expand(p.GroupsPath);
                if (GroupStore.IsInsideOrSame(_dir, root) || GroupStore.IsInsideOrSame(root, _dir))
                    throw new SnapshotException("The groups folder of \"" + p.Name + "\" and PowerPane's Snapshots folder are inside each other, so no snapshot can be taken. Choose another groups folder for that profile.");
            }

            var now = Clock();
            string id = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
            string building = Path.Combine(_dir, BuildingPrefix + id);
            try
            {
                Directory.CreateDirectory(_dir);
                RemoveUnfinished();
                Directory.CreateDirectory(building);
                File.WriteAllBytes(Path.Combine(building, SettingsName), request.Settings);

                var info = new SnapshotInfo
                {
                    Format = SnapshotInfo.CurrentFormat,
                    Name = string.IsNullOrWhiteSpace(request.Name) ? null : request.Name.Trim(),
                    Reason = request.Reason,
                    CreatedUtcText = now.ToString("o", CultureInfo.InvariantCulture),
                    AppVersion = request.AppVersion,
                    Profiles = new List<SnapshotProfile>()
                };
                var byRoot = new Dictionary<string, SnapshotProfile>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in request.Profiles)
                {
                    var saved = new SnapshotProfile { Name = p.Name, GroupsPath = p.GroupsPath, Extra = p.Extra };
                    string key = SettingsStore.FullForCompare(p.GroupsPath);
                    SnapshotProfile same;
                    if (byRoot.TryGetValue(key, out same))
                    {
                        saved.Folder = same.Folder; saved.Unreadable = same.Unreadable;
                        saved.Groups = same.Groups; saved.Pins = same.Pins;
                    }
                    else
                    {
                        CaptureGroups(Expand(p.GroupsPath), building, "g" + byRoot.Count, saved);
                        byRoot[key] = saved;
                    }
                    info.Profiles.Add(saved);
                }

                using (var fs = File.Create(Path.Combine(building, ManifestName)))
                    new DataContractJsonSerializer(typeof(SnapshotInfo)).WriteObject(fs, info);
                var final = Path.Combine(_dir, id);
                Directory.Move(building, final);   // only a complete snapshot ever has a listed name
                info.Folder = final;
                Log.Info("snapshot taken. reason=" + info.Reason + " groupsFolders=" + byRoot.Count
                    + " unreadable=" + byRoot.Values.Count(v => v.Unreadable) + " pins=" + byRoot.Values.Sum(v => v.Pins));
                return info;
            }
            catch (Exception ex)
            {
                OnError("take a snapshot", ex);
                TryDeleteTree(building);
                throw new SnapshotException("The snapshot could not be saved: " + ex.Message, ex);
            }
        }

        // A groups folder that fails partway is recorded as unreadable, and its partial copy is removed.
        private void CaptureGroups(string root, string building, string folderName, SnapshotProfile saved)
        {
            var answer = Probe(root);
            if (answer != FolderAnswer.There)
            {
                saved.Unreadable = answer == FolderAnswer.NoAnswer;
                return;
            }
            var dest = Path.Combine(building, folderName);
            try
            {
                int groups = 0, pins = 0;
                Directory.CreateDirectory(Long(dest));
                foreach (var group in Folders(root))
                {
                    if (IsLink(group)) continue;
                    groups++;
                    var groupDest = Path.Combine(dest, Path.GetFileName(group));
                    pins += CopyOwned(group, groupDest);
                    foreach (var tab in Folders(group))
                        if (!IsLink(tab)) pins += CopyOwned(tab, Path.Combine(groupDest, Path.GetFileName(tab)));
                }
                saved.Folder = folderName; saved.Groups = groups; saved.Pins = pins;
            }
            catch (Exception ex)
            {
                OnError("copy a groups folder into a snapshot", ex);
                TryDeleteTree(dest);
                saved.Unreadable = true;
            }
        }

        /// <summary>Copies the shortcuts and markers directly inside one folder, and returns how many
        /// shortcuts there were. The creation time is kept, because a tab sorted by Recent uses it.</summary>
        private static int CopyOwned(string src, string dst)
        {
            Directory.CreateDirectory(Long(dst));
            int pins = 0;
            foreach (var path in Directory.GetFiles(Long(src)))
            {
                string name = Path.GetFileName(path);
                if (!IsPin(name) && !IsMarker(name)) continue;
                if (IsPin(name)) pins++;
                var copy = Long(Path.Combine(dst, name));
                File.Copy(path, copy, true);
                var attributes = File.GetAttributes(copy);
                if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(copy, attributes & ~FileAttributes.ReadOnly);
                File.SetCreationTimeUtc(copy, File.GetCreationTimeUtc(path));
            }
            return pins;
        }

        // ---- delete and prune ------------------------------------------------

        /// <summary>Sends a snapshot to the Recycle Bin. Only a folder directly inside the Snapshots
        /// folder is ever touched.</summary>
        public void Delete(SnapshotInfo info)
        {
            if (!IsOurs(info)) return;
            Recycle(info.Folder);
            if (Directory.Exists(info.Folder)) throw new SnapshotException("The snapshot could not be deleted. Another program may be using it.");
        }

        /// <summary>Removes the automatic snapshots after the newest ten. A snapshot a person took is
        /// never removed, and neither is one in <paramref name="keep"/>.</summary>
        public void Prune(params SnapshotInfo[] keep)
        {
            try
            {
                var kept = new HashSet<string>((keep ?? new SnapshotInfo[0]).Where(k => k != null && k.Folder != null).Select(k => k.Folder), StringComparer.OrdinalIgnoreCase);
                foreach (var old in List().Where(i => i.IsAutomatic).Skip(KeepAutomatic))
                    if (!kept.Contains(old.Folder) && IsOurs(old)) TryDeleteTree(old.Folder);
            }
            catch (Exception ex) { OnError("remove old snapshots", ex); }
        }

        private bool IsOurs(SnapshotInfo info)
        {
            return info != null && !string.IsNullOrEmpty(info.Folder)
                && string.Equals(Path.GetDirectoryName(info.Folder), _dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        private void RemoveUnfinished()
        {
            foreach (var left in Directory.GetDirectories(_dir, BuildingPrefix + "*")) TryDeleteTree(left);
        }

        // ---- the first start of a version ------------------------------------

        /// <summary>Takes a snapshot the first time a version starts on an existing setup, from the
        /// settings file as it was read. version.txt remembers the version, and is written only when that
        /// worked, so a full disk is tried again at the next start. A new setup has nothing to save.</summary>
        public void FirstStart(byte[] settingsAsRead, string version)
        {
            var marker = Path.Combine(_dir, VersionName);
            try
            {
                if (File.Exists(marker) && string.Equals(File.ReadAllText(marker).Trim(), version, StringComparison.Ordinal)) return;
                if (settingsAsRead != null)
                {
                    var settings = SettingsStore.ReadSettings(settingsAsRead);
                    if (settings == null) return;
                    Create(SettingsStore.SnapshotRequestFor(settings, null, SnapshotInfo.BeforeUpdate, version));
                    Prune();
                }
                Directory.CreateDirectory(_dir);
                File.WriteAllText(marker, version);
            }
            catch (Exception ex) { OnError("snapshot at the first start of a version", ex); }
        }

        // ---- restore ---------------------------------------------------------

        private sealed class Target
        {
            public SnapshotProfile Profile;
            public string Root;       // the groups folder to restore into
            public string Source;     // its groups in the snapshot
            public string Staged;     // the replacements, ready beside Root
            public string SetAside;   // where Root's own group folders go
            public bool RootExists;
        }

        /// <summary>Puts a snapshot's groups back on disk and returns its settings, which the caller
        /// applies on the UI thread. <paramref name="safety"/>, when given, is taken first, and must hold
        /// every groups folder that is about to be replaced. Throws <see cref="SnapshotException"/>.</summary>
        public SnapshotRestoreResult Restore(SnapshotInfo info, SnapshotRequest safety)
        {
            const string Unchanged = " Nothing was changed.";
            var result = new SnapshotRestoreResult();
            var targets = new List<Target>();
            string id = Guid.NewGuid().ToString("N").Substring(0, 8);

            // Everything that can be known without writing.
            if (!IsOurs(info) || !Directory.Exists(info.Folder)) throw new SnapshotException("This snapshot is no longer there." + Unchanged);
            if (!info.CanRestore) throw new SnapshotException("This snapshot was made by a newer version of PowerPane." + Unchanged);
            try { result.Settings = SettingsStore.ReadSettings(File.ReadAllBytes(Path.Combine(info.Folder, SettingsName))); }
            catch (Exception ex) { OnError("read a snapshot's settings", ex); }
            if (result.Settings == null) throw new SnapshotException("The settings in this snapshot could not be read." + Unchanged);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in info.Profiles)
            {
                if (string.IsNullOrEmpty(p.Folder)) { if (!p.Extra) result.LeftAlone.Add(p.Name); continue; }
                if (!seen.Add(SettingsStore.FullForCompare(p.GroupsPath))) continue;
                targets.Add(Plan(info, p, id, Unchanged));
            }

            if (safety != null)
            {
                result.Safety = TakeSafety(safety, targets, Unchanged);
            }

            // The replacements, beside each groups folder, so that every move below is a rename.
            try
            {
                foreach (var t in targets)
                {
                    foreach (var group in Folders(t.Source))
                    {
                        var staged = Path.Combine(t.Staged, Path.GetFileName(group));
                        CopyOwned(group, staged);
                        foreach (var tab in Folders(group)) CopyOwned(tab, Path.Combine(staged, Path.GetFileName(tab)));
                    }
                }
            }
            catch (Exception ex)
            {
                OnError("prepare a restore", ex);
                foreach (var t in targets) TryDeleteTree(t.Staged);
                throw new SnapshotException("The snapshot's groups could not be copied: " + ex.Message + Unchanged, ex);
            }

            Swap(targets);

            foreach (var t in targets)
            {
                TryDeleteTree(t.Staged);
                if (!Directory.Exists(t.SetAside)) continue;
                // With a safety snapshot these are a second copy. Without one they are the only copy.
                if (result.Safety != null) TryDeleteTree(t.SetAside);
                else Recycle(t.SetAside);
            }
            Prune(info, result.Safety);
            Log.Info("snapshot restored. groupsFolders=" + targets.Count + " leftAlone=" + result.LeftAlone.Count + " safety=" + (result.Safety != null));
            return result;
        }

        private Target Plan(SnapshotInfo info, SnapshotProfile p, string id, string unchanged)
        {
            var root = Expand(p.GroupsPath).TrimEnd('\\', '/');
            string label = "The groups folder of \"" + p.Name + "\"";
            string parent = null;
            try { parent = Path.GetDirectoryName(root); } catch (Exception ex) { OnError("plan a restore", ex); }
            if (string.IsNullOrEmpty(parent)) throw new SnapshotException(label + " is the top of a drive or share, so its groups cannot be restored." + unchanged);
            if (GroupStore.IsInsideOrSame(_dir, root) || GroupStore.IsInsideOrSame(root, _dir))
                throw new SnapshotException(label + " and PowerPane's Snapshots folder are inside each other." + unchanged);

            var source = Path.Combine(info.Folder, Path.GetFileName(p.Folder));   // a name only, never a path
            if (!Directory.Exists(source)) throw new SnapshotException("The groups of \"" + p.Name + "\" are missing from this snapshot." + unchanged);

            var answer = Probe(root);
            if (answer == FolderAnswer.NoAnswer) throw new SnapshotException(label + " cannot be reached: " + root + "." + unchanged);
            if (answer == FolderAnswer.There)
            {
                string foreign;
                try { foreign = FirstForeign(root); }
                catch (Exception ex)
                {
                    OnError("check a groups folder before a restore", ex);
                    throw new SnapshotException(label + " could not be read: " + ex.Message + unchanged, ex);
                }
                if (foreign != null)
                    throw new SnapshotException(label + " holds something that is not PowerPane's: " + foreign + ". Move it somewhere else, then restore again." + unchanged);
            }
            return new Target
            {
                Profile = p, Root = root, Source = source, RootExists = answer == FolderAnswer.There,
                Staged = root + ".~new~" + id, SetAside = root + ".~old~" + id
            };
        }

        /// <summary>The safety snapshot, extended with any folder about to be replaced that no current
        /// profile uses, such as one of a profile removed since. It counts only when it really holds each
        /// of them.</summary>
        private SnapshotInfo TakeSafety(SnapshotRequest request, List<Target> targets, string unchanged)
        {
            var have = new HashSet<string>(request.Profiles.Select(p => SettingsStore.FullForCompare(p.GroupsPath)), StringComparer.OrdinalIgnoreCase);
            foreach (var t in targets)
                if (t.RootExists && have.Add(SettingsStore.FullForCompare(t.Profile.GroupsPath)))
                    request.Profiles.Add(new SnapshotProfile { Name = t.Profile.Name, GroupsPath = t.Profile.GroupsPath, Extra = true });

            SnapshotInfo taken;
            try { taken = Create(request); }
            catch (SnapshotException ex) { throw new SnapshotException("Your current setup could not be saved first. " + ex.Message + unchanged, ex); }

            foreach (var t in targets)
            {
                if (!t.RootExists) continue;
                string key = SettingsStore.FullForCompare(t.Profile.GroupsPath);
                var copy = taken.Profiles.First(p => string.Equals(SettingsStore.FullForCompare(p.GroupsPath), key, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(copy.Folder))
                    throw new SnapshotException("The current groups of \"" + t.Profile.Name + "\" could not be saved first." + unchanged);
            }
            return taken;
        }

        // Every rename is recorded, so that a failure can be undone in reverse order.
        private void Swap(List<Target> targets)
        {
            var moved = new List<Tuple<string, string>>();
            var madeRoots = new List<string>();
            Action<string, string> move = (from, to) => { MoveFolder(from, to); moved.Add(Tuple.Create(from, to)); };
            try
            {
                foreach (var t in targets)
                {
                    if (!Directory.Exists(t.Root)) { Directory.CreateDirectory(t.Root); madeRoots.Add(t.Root); }
                    var current = Folders(t.Root);
                    if (current.Length > 0) Directory.CreateDirectory(t.SetAside);
                    foreach (var group in current) move(group, Path.Combine(t.SetAside, Path.GetFileName(group)));
                    // A snapshot of a profile with no groups stages nothing.
                    var replacements = Directory.Exists(t.Staged) ? Folders(t.Staged) : new string[0];
                    foreach (var group in replacements) move(group, Path.Combine(t.Root, Path.GetFileName(group)));
                }
            }
            catch (Exception ex)
            {
                OnError("restore a snapshot's groups", ex);
                bool undone = true;
                for (int i = moved.Count - 1; i >= 0; i--)
                {
                    try { MoveFolder(moved[i].Item2, moved[i].Item1); }
                    catch (Exception back) { undone = false; OnError("undo a restore", back); }
                }
                foreach (var t in targets)
                {
                    // After a failed undo these folders may hold the only copy of a group.
                    if (!undone) break;
                    TryDeleteTree(t.Staged);
                    TryDeleteTree(t.SetAside);
                }
                if (undone) foreach (var made in madeRoots) { try { Directory.Delete(made); } catch (Exception left) { OnError("remove a new groups folder", left); } }
                if (undone) throw new SnapshotException("A group folder could not be moved: " + ex.Message + " Every group was put back, and nothing was changed.", ex);
                throw new SnapshotException("A group folder could not be moved, and some groups could not be put back. They are in the folder ending in \"" + targets[0].SetAside.Substring(targets[0].Root.Length) + "\" beside " + targets[0].Root + ".", ex);
            }
        }

        // ---- what belongs to PowerPane ---------------------------------------

        private static bool IsPin(string name) { return name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase); }

        private static bool IsMarker(string name)
        {
            return string.Equals(name, PinSorter.MarkerFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, TabStyle.MarkerFileName, StringComparison.OrdinalIgnoreCase);
        }

        // Files that Windows adds by itself to a folder someone has opened.
        private static bool IsWindowsOwn(string name)
        {
            return string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "thumbs.db", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The first thing inside a group folder that PowerPane did not make, or null. Files
        /// directly in the groups folder are not looked at, because a restore never moves them.</summary>
        internal static string FirstForeign(string root)
        {
            foreach (var group in Folders(root))
            {
                if (IsLink(group)) return group;
                var file = ForeignFile(group);
                if (file != null) return file;
                foreach (var tab in Folders(group))
                {
                    if (IsLink(tab)) return tab;
                    file = ForeignFile(tab);
                    if (file != null) return file;
                    var deeper = Folders(tab).FirstOrDefault();
                    if (deeper != null) return deeper;
                }
            }
            return null;
        }

        private static string ForeignFile(string folder)
        {
            foreach (var path in Directory.GetFiles(Long(folder)))
            {
                var name = Path.GetFileName(path);
                if (!IsPin(name) && !IsMarker(name) && !IsWindowsOwn(name)) return Path.Combine(folder, name);
            }
            return null;
        }

        // ---- the disk --------------------------------------------------------

        internal enum FolderAnswer { There, Missing, NoAnswer }

        /// <summary>Whether a folder is there, missing, or not answering. "Missing" is only for a path
        /// that Windows says is not there, on a drive that is. Access denied, a dropped share and an
        /// unplugged drive are all "no answer".</summary>
        private static FolderAnswer ProbeFolder(string path)
        {
            bool timedOut;
            if (PathStatus.FolderExistsWithin(path, AnswerMs, out timedOut)) return FolderAnswer.There;
            if (timedOut) return FolderAnswer.NoAnswer;
            if (SettingsStore.ProbePath(path) != false) return FolderAnswer.NoAnswer;
            string drive = null;
            try { drive = Path.GetPathRoot(path); } catch (ArgumentException) { }
            return !string.IsNullOrEmpty(drive) && Directory.Exists(drive) ? FolderAnswer.Missing : FolderAnswer.NoAnswer;
        }

        private static string Expand(string path) { return Environment.ExpandEnvironmentVariables(path ?? string.Empty); }

        // The folders come back without the \\?\ prefix, because every path built from them is compared
        // or shown somewhere. A folder that is gone throws: reading it as empty would save an empty
        // profile, and restoring that would wipe the real one.
        private static string[] Folders(string path)
        {
            return Directory.GetDirectories(Long(path)).Select(d => Path.Combine(path, Path.GetFileName(d))).ToArray();
        }

        private static bool IsLink(string folder) { return (File.GetAttributes(Long(folder)) & FileAttributes.ReparsePoint) != 0; }

        /// <summary>The form that lifts Windows' 260-character limit. A pin that just fits in its groups
        /// folder would not fit in the snapshot's longer path. Used only in the call to the file system.</summary>
        internal static string Long(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            var full = Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
        }

        private void TryDeleteTree(string folder)
        {
            try
            {
                var path = Long(folder);
                if (!Directory.Exists(path)) return;
                foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(path, true);
            }
            catch (Exception ex) { OnError("remove a snapshot's working folder", ex); }
        }
    }
}
