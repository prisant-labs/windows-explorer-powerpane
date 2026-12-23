using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;

namespace PowerPane.Services
{
    /// <summary>
    /// Background STA workers for everything that can touch a slow disk, the network, or
    /// cross-process COM: shortcut resolution, Shell.Application navigation, icon extraction, and
    /// existence probes. This matters because in Inside mode the UI thread is input-attached to
    /// Explorer (and to any app hosting a file dialog we embedded in), so a single blocking call on
    /// the UI thread stalls input for the whole shell even though CPU stays idle. Posting here means
    /// the only threads that ever wait on I/O are these.
    ///
    /// Folder clicks get a lane of their own. They used to share the one worker with the Recent
    /// poll, path probes, drag-and-drop copies, and the update check, so a click waited for whatever
    /// was running, for seconds behind a large copy or a dead network share
    /// (prisant-labs/windows-explorer-powerpane#38).
    ///
    /// So does the background question of which folder Explorer shows. It is a cross-process COM call
    /// with no time limit, and on the general lane everything else there waited for as long as Explorer
    /// took to answer. One desktop's log holds general-lane jobs of up to 48 seconds that fit this query
    /// (prisant-labs/windows-explorer-powerpane#374).
    ///
    /// Starting a program the user clicked has one too. It ran on the UI thread, where a file on a slow
    /// share could hold the pane and Explorer, and on the general lane a click would wait behind a large
    /// copy or its prompt (prisant-labs/windows-explorer-powerpane#379).
    /// </summary>
    internal static class WorkQueue
    {
        private static readonly WorkLane General = new WorkLane("PowerPaneWorker");
        private static readonly WorkLane Navigation = new WorkLane("PowerPaneNavigator");

        // settings.json writes get a lane of their own too. App exit, session end, and a backup wait
        // for the pending write with a bounded Flush, and on the general lane that wait would sit
        // behind a group scan or a probe of a dead share, the same stall #38 took clicks off it for
        // (prisant-labs/windows-explorer-powerpane#163).
        private static readonly WorkLane SettingsWrites = new WorkLane("PowerPaneSettingsWriter");

        // The Recent query's lane (#374). STA like every lane, which the query needs: the lookup of a
        // tab's handle fails from an MTA thread.
        private static readonly WorkLane ExplorerQueries = new WorkLane("PowerPaneExplorerQuery");

        // Program starts (#379). STA like every lane, which shell launches expect.
        private static readonly WorkLane Launches = new WorkLane("PowerPaneLauncher");

        /// <summary>Queue work on the general worker. Never blocks the caller. <paramref name="job"/>
        /// names the work in the slow-job line, the stalled-job line, and the failure line (#375), here
        /// and in the four methods below. Pass a fixed lower-case literal, never text that holds a path
        /// or anything a user typed. scripts/check-rules.ps1 fails on anything else.</summary>
        public static void Post(string job, Action work) { General.Post(job, work); }

        /// <summary>Queue a settings.json write. Only <see cref="SettingsStore"/> posts here, so a
        /// Flush waits for that write and nothing else.</summary>
        public static void PostSettingsWrite(string job, Action work) { SettingsWrites.Post(job, work); }

        /// <summary>Queue a navigation the user asked for: driving an Explorer window or a file
        /// dialog to a folder. Never blocks the caller. Keep anything else off this lane, so a click
        /// only ever waits for an earlier click.</summary>
        public static void PostNavigation(string job, Action work) { Navigation.Post(job, work); }

        /// <summary>Queue the background question of which folder Explorer shows. Only RecentTracker
        /// posts here, and never a user's click: the call has no time limit, so a click queued behind it
        /// could wait for as long as Explorer takes (#374).</summary>
        public static void PostExplorerQuery(string job, Action work) { ExplorerQueries.Post(job, work); }

        /// <summary>Queue the start of a program the user clicked: a file, a web address, or an app.
        /// Only <see cref="Launcher"/> posts here, so a launch waits only for an earlier launch.</summary>
        public static void PostLaunch(string job, Action work) { Launches.Post(job, work); }

        /// <summary>How many lanes <see cref="Snapshot"/> fills.</summary>
        internal const int LaneCount = 6;

        /// <summary>Fills <paramref name="lanes"/> with each lane's waiting depth, job ages, and running
        /// job, by name, for the resource line and the stalled-job check (#361). The caller owns the
        /// array, because the stalled-job check runs every second and keeps one (#375). Reads only what
        /// the lanes publish: it takes no lane lock for long and posts no probe job, so it is safe from a
        /// timer thread.</summary>
        public static void Snapshot(LaneCounters[] lanes)
        {
            lanes[0] = General.Counters("general");
            lanes[1] = Navigation.Counters("nav");
            lanes[2] = SettingsWrites.Counters("settings");
            lanes[3] = UiState.LaneCounters();
            lanes[4] = ExplorerQueries.Counters("query");
            lanes[5] = Launches.Counters("launch");
        }

        /// <summary>Run on the WPF UI thread without waiting for it.</summary>
        public static void PostUI(Action work)
        {
            if (work == null) return;
            var app = System.Windows.Application.Current;
            var disp = app != null ? app.Dispatcher : null;
            if (disp == null || disp.HasShutdownStarted) return;
            disp.BeginInvoke(work);
        }
    }

    /// <summary>A lane's backlog at one moment: jobs waiting, how long the oldest has waited, and how
    /// long the job running now has run. Both ages are 0 when there is no such job (#361).</summary>
    internal struct LaneCounters
    {
        public string Name;
        public int Depth;
        public long OldestWaitingMs;
        public long RunningMs;
        /// <summary>The running job's start timestamp, 0 when idle. It identifies the job: two
        /// snapshots with the same value saw the same job (#361).</summary>
        public long RunStartedAt;
        /// <summary>The running job's name, null when idle. It comes from the same job as
        /// RunStartedAt (#375).</summary>
        public string RunningJob;
    }

    /// <summary>
    /// One background STA thread that runs posted work in order. The thread starts on the first
    /// post, and a failing item is reported without stopping the ones behind it. Failures go to the
    /// log unless a test passes its own handler.
    /// </summary>
    internal sealed class WorkLane
    {
        // A task that runs long enough to matter gets its own log line, so a stalled lane shows up
        // without waiting for someone to notice the symptom (prisant-labs/windows-explorer-powerpane#77).
        private const long SlowTaskMs = 5000;

        // A posted job with its name, the moment it was posted, so the lane can say how long its oldest
        // job has waited (#361), and once it runs, the moment it started. A class, so TryPeek on the
        // backing queue hands back a reference, not a copy.
        private sealed class Entry
        {
            public string Job;
            public Action Work;
            public long PostedAt;
            public long StartedAt;
        }

        // The backing queue is kept as a field so the oldest waiting job can be peeked without taking
        // any lock. Order and blocking behaviour are those of a plain BlockingCollection (#361).
        private readonly ConcurrentQueue<Entry> _entries = new ConcurrentQueue<Entry>();
        private readonly BlockingCollection<Entry> _queue;
        // The running job, null while the lane is idle (#361). One reference, so a reader on another
        // thread takes the name and the start time from the same job (#375). StartedAt is set before the
        // reference is published.
        private Entry _running;
        private readonly object _gate = new object();
        private readonly string _name;
        private readonly Action<string, Exception> _onError;
        private readonly Action<string> _onInfo;
        private Thread _thread;
        private int _nextDepthThreshold = 25;

        public WorkLane(string name, Action<string, Exception> onError = null, Action<string> onInfo = null)
        {
            _name = name;
            _queue = new BlockingCollection<Entry>(_entries);
            _onError = onError ?? Log.Error;
            _onInfo = onInfo ?? Log.Info;
        }

        public void Post(string job, Action work)
        {
            if (work == null) return;
            EnsureThread();
            int depth;
            try { _queue.Add(new Entry { Job = job, Work = work, PostedAt = Stopwatch.GetTimestamp() }); depth = _queue.Count; }
            catch (InvalidOperationException) { /* shutting down */ return; }
            bool report;
            lock (_gate) { report = ShouldReportDepth(depth, ref _nextDepthThreshold); }
            if (report) _onInfo(_name + " queue depth " + depth);
        }

        /// <summary>Waiting depth, job ages, and the running job right now. Called from any thread
        /// (#361).</summary>
        internal LaneCounters Counters(string label)
        {
            long now = Stopwatch.GetTimestamp();
            Entry running = Volatile.Read(ref _running);
            long started = running != null ? running.StartedAt : 0;
            Entry head;
            long waiting = _entries.TryPeek(out head) && head != null ? AgeMs(head.PostedAt, now, Stopwatch.Frequency) : 0;
            return new LaneCounters
            {
                Name = label,
                Depth = _queue.Count,
                OldestWaitingMs = waiting,
                RunningMs = AgeMs(started, now, Stopwatch.Frequency),
                RunStartedAt = started,
                RunningJob = running != null ? running.Job : null
            };
        }

        /// <summary>The line for a job that ran long. The name comes last, so whatever matched the line
        /// before it named the job still does (#375).</summary>
        internal static string FormatSlowLine(string lane, long ms, int waiting, string job)
        {
            return "task on " + lane + " ran " + ms + " ms; " + waiting + " waiting; job " + job;
        }

        /// <summary>Milliseconds from a start timestamp to now. A start of 0 means "no such job" and
        /// reads as 0, and a start after now (a racing read) also reads as 0, never negative.</summary>
        internal static long AgeMs(long startTimestamp, long nowTimestamp, long frequency)
        {
            if (startTimestamp == 0 || frequency <= 0 || nowTimestamp <= startTimestamp) return 0;
            return (long)((nowTimestamp - startTimestamp) * 1000.0 / frequency);
        }

        /// <summary>Whether the backlog just crossed a reporting line: 25, 50, 100, and doubling from
        /// there, so a stalled lane's queue shows up in the log without a line for every single post.
        /// Depth 0 resets the next line back to 25, so the next burst reports from the start again.</summary>
        internal static bool ShouldReportDepth(int depth, ref int nextThreshold)
        {
            if (depth == 0) { nextThreshold = 25; return false; }
            if (depth < nextThreshold) return false;
            while (nextThreshold <= depth) nextThreshold *= 2;
            return true;
        }

        private void EnsureThread()
        {
            if (_thread != null) return;
            lock (_gate)
            {
                if (_thread != null) return;
                var t = new Thread(Loop) { IsBackground = true, Name = _name };
                // STA so the shell COM used here (IShellLink, Shell.Application, SHGetFileInfo)
                // behaves the way it does on the UI thread.
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                _thread = t;
            }
        }

        private void Loop()
        {
            var sw = new Stopwatch();
            var trace = PerfTrace.Instance;
            foreach (var entry in _queue.GetConsumingEnumerable())
            {
                var work = entry.Work;
                // Checked per job, so a trace started while the lane runs picks it up at the next job.
                bool traced = trace.IsEnabled();
                if (traced) trace.LaneJobStart(_name, _queue.Count);
                bool failed = false;
                sw.Restart();
                entry.StartedAt = Stopwatch.GetTimestamp();
                Volatile.Write(ref _running, entry);
                try { work(); }
                catch (Exception ex)
                {
                    failed = true;
                    _onError("background work failed on " + _name + " (job " + entry.Job + ")", ex);
                }
                // In a finally, so an error handler that throws cannot leave a job that looks as if it
                // is still running, which the stall check would then report (#361).
                finally { Volatile.Write(ref _running, null); }
                var ms = sw.ElapsedMilliseconds;
                if (traced) trace.LaneJobStop(_name, ms, failed);
                var waiting = _queue.Count;
                if (ms > SlowTaskMs)
                    _onInfo(FormatSlowLine(_name, ms, waiting, entry.Job));
                if (waiting == 0) lock (_gate) { ShouldReportDepth(0, ref _nextDepthThreshold); }
            }
        }
    }

    /// <summary>
    /// Merges every Request() that arrives while a run is queued or in flight into the one about to
    /// run, instead of posting a new run for each. The groups watcher used to re-arm a 250 ms timer on
    /// every change and post a fresh full scan each time it fired, so separate bursts during a stalled
    /// lane stacked up scans that each walked every pin again
    /// (prisant-labs/windows-explorer-powerpane#77). Clearing the pending flag before running work means
    /// a Request() that arrives mid-run is not lost: it schedules exactly one more run after this one.
    /// </summary>
    internal sealed class CoalescedPost
    {
        private readonly Action _work;
        private readonly Action<Action> _post;
        private int _pending;

        public CoalescedPost(Action work, Action<Action> post)
        {
            _work = work;
            _post = post;
        }

        public void Request()
        {
            if (Interlocked.CompareExchange(ref _pending, 1, 0) != 0) return;
            _post(Run);
        }

        private void Run()
        {
            Interlocked.Exchange(ref _pending, 0);
            _work();
        }
    }
}
