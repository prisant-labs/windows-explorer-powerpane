using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PowerPane.Services
{
    /// <summary>
    /// Remembers expand/collapse choices so they survive pane rebuilds, profile switches, window
    /// switches, and restarts. Keyed by a stable id (section type, group folder, tree path) and stored
    /// as "key|0/1" lines in %APPDATA%\PowerPane\uistate.txt.
    /// </summary>
    public static class UiState
    {
        // The file is written on a lane of its own. SetExpanded runs on the UI thread, which in inside
        // mode shares Explorer's input queue, and it used to rewrite the whole file there on every
        // toggle (prisant-labs/windows-explorer-powerpane#359). A lane of its own keeps a Flush at exit
        // from waiting behind a group scan on the general lane or a navigation on its lane.
        private static readonly WorkLane Lane = new WorkLane("PowerPaneUiStateWriter");
        private static readonly UiStateStore Store = new UiStateStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PowerPane", "uistate.txt"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            work => Lane.Post("uistate-write", work), null);

        /// <summary>Moves a key that names a folder inside QuickPane's old data folder to the same folder
        /// inside PowerPane's. A group's key is "group:" plus its expanded folder path, so a uistate.txt
        /// copied over from QuickPane would otherwise miss every group and open each one at its
        /// default. Section keys, and tree keys for folders anywhere else, come back unchanged.</summary>
        internal static string MapFormerKey(string key, string appData)
        {
            if (string.IsNullOrEmpty(key)) return key;
            foreach (var prefix in new[] { "group:", "tree:" })
            {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return key.Substring(0, prefix.Length) +
                        Models.AppSettings.MapFormerDataPath(key.Substring(prefix.Length), appData);
            }
            return key;
        }

        public static bool GetExpanded(string key, bool dflt = true) { return Store.GetExpanded(key, dflt); }

        /// <summary>Records the choice in memory at once and queues the file write, so a burst of
        /// toggles becomes one write and the caller never waits on the disk (#359).</summary>
        public static void SetExpanded(string key, bool value) { Store.SetExpanded(key, value); }

        /// <summary>Waits a bounded time for the newest choice to reach uistate.txt, for app exit and
        /// session end, where the writer's background thread would otherwise be dropped with a write
        /// still queued (#359). Never call it from the writer itself or while holding a lock.</summary>
        internal static bool Flush() { return Store.Flush(UiStateStore.FlushTimeout); }

        /// <summary>This writer's lane, for the resource line and the stall check (#361).</summary>
        internal static LaneCounters LaneCounters() { return Lane.Counters("uistate"); }
    }

    /// <summary>The state behind <see cref="UiState"/>, as an instance so a test can point it at a temp
    /// file and run its writes inline or by hand instead of on the real lane.</summary>
    internal sealed class UiStateStore
    {
        /// <summary>How long a Flush waits by default. The file is tiny, so a longer wait only means a
        /// folder that does not answer, and exit must not hang on that.</summary>
        internal static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(2);

        private readonly object _gate = new object();
        // Held for a whole write, so two passes can never both be writing uistate.txt.tmp.
        private readonly object _ioGate = new object();
        private readonly Dictionary<string, bool> _map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly string _file;
        private readonly string _appData;
        private readonly Action<string, Exception> _onError;
        private readonly CoalescedPost _writer;
        // Set when the newest SetExpanded has reached the disk (or failed to), which Flush waits on.
        private readonly ManualResetEventSlim _idle = new ManualResetEventSlim(true);
        private bool _loaded;
        private long _generation;

        /// <param name="post">Queues a write pass; null runs it inline on the caller.</param>
        /// <param name="onError">Receives load and write failures and Flush timeouts; defaults to
        /// <see cref="Log.Error(string, Exception)"/>, so a test that makes a write fail keeps that out
        /// of the real log.</param>
        internal UiStateStore(string file, string appData, Action<Action> post, Action<string, Exception> onError)
        {
            _file = file;
            _appData = appData;
            _onError = onError ?? Log.Error;
            // CoalescedPost clears its pending flag before a pass runs, so a toggle that arrives mid-write
            // schedules exactly one more pass, and a burst before a pass collapses into it.
            _writer = new CoalescedPost(WritePending, post ?? (work => work()));
        }

        private void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(_file))
                {
                    foreach (var line in File.ReadAllLines(_file))
                    {
                        int bar = line.LastIndexOf('|');
                        if (bar <= 0) continue;
                        _map[UiState.MapFormerKey(line.Substring(0, bar), _appData)] = line.Substring(bar + 1).Trim() == "1";
                    }
                }
            }
            catch (Exception ex) { _onError("uistate load", ex); }
        }

        public bool GetExpanded(string key, bool dflt)
        {
            if (string.IsNullOrEmpty(key)) return dflt;
            lock (_gate)
            {
                EnsureLoaded();
                bool v;
                return _map.TryGetValue(key, out v) ? v : dflt;
            }
        }

        public void SetExpanded(string key, bool value)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (_gate)
            {
                EnsureLoaded();
                _map[key] = value;
                _generation++;
                _idle.Reset();
            }
            _writer.Request();
        }

        /// <summary>One write pass. Snapshots the lines under the lock, then writes outside it, so a
        /// toggle never waits on the disk.</summary>
        private void WritePending()
        {
            lock (_ioGate)
            {
                List<string> lines;
                long gen;
                lock (_gate)
                {
                    lines = new List<string>(_map.Count);
                    foreach (var kv in _map) lines.Add(kv.Key + "|" + (kv.Value ? "1" : "0"));
                    gen = _generation;
                }
                try { WriteFile(lines); }
                catch (Exception ex) { _onError("uistate save", ex); }
                finally
                {
                    // Idle even after a failure, or every later Flush would wait out its timeout. A
                    // toggle that arrived mid-write keeps it reset until its own pass runs.
                    lock (_gate) { if (gen == _generation) _idle.Set(); }
                }
            }
        }

        // Same replace as SettingsStore.WriteFile, so a crash mid-write leaves the old file whole.
        private void WriteFile(List<string> lines)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            var tmp = _file + ".tmp";
            File.WriteAllLines(tmp, lines);
            if (File.Exists(_file)) File.Replace(tmp, _file, null);
            else File.Move(tmp, _file);
        }

        /// <summary>Waits up to <paramref name="timeout"/> for the newest toggle to reach the file. A
        /// failed write counts as finished. Logs and returns false on timeout.</summary>
        public bool Flush(TimeSpan timeout)
        {
            if (_idle.Wait(timeout)) return true;
            _onError("uistate write still pending after " + (long)timeout.TotalMilliseconds + " ms",
                new TimeoutException("uistate.txt write did not finish in time"));
            return false;
        }
    }
}
