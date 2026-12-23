using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using PowerPane.Interop;

namespace PowerPane.Services
{
    /// <summary>
    /// Writes one line to debug.log every 30 minutes with PowerPane's own memory, handle, thread, and
    /// GDI and USER object counts (#352). PowerPane runs for days, so a slow leak shows only as a trend,
    /// and comparing the managed heap with private bytes tells managed growth from native growth.
    ///
    /// The tick reads this process only: no COM, no other process, no UI thread, no work lane. Anything
    /// that goes wrong is swallowed, because a diagnostic must never be able to take the app down.
    ///
    /// The line also carries the pane counts and each work lane's depth and job ages (#361), read from
    /// numbers the owners publish, never from their collections. A second timer checks every second
    /// for a lane whose running job has passed 5 seconds, because the lane's own slow-job line is written
    /// only after the job returns, so a job that never returns never logs.
    /// </summary>
    internal static class ResourceLog
    {
        private static readonly object Gate = new object();
        private static Timer _timer;
        private static Timer _stallTimer;
        private static bool _errorLogged;
        internal static readonly object StallGate = new object();
        // The stalled-job check runs 86,400 times a day, so it keeps its arrays. Only StallTick uses
        // them, under StallGate. BuildLine takes its own, because WriteNow runs it on another thread.
        private static readonly LaneCounters[] _stallLanes = new LaneCounters[WorkQueue.LaneCount];
        private static readonly long[] _stallReported = new long[WorkQueue.LaneCount];

        private const int FirstDelayMs = 60 * 1000;
        private const int PeriodMs = 30 * 60 * 1000;

        // A running job is seen only if a tick lands after the limit and before the job ends. A check
        // every 5 seconds saw a 7 second job less than half the time (#375). A check every second sees a
        // job of about 6 seconds, even when a tick fires a little late, and the slow-job line still covers
        // a job that ran between 5 and 6 seconds.
        internal const int StallPeriodMs = 1000;
        internal const long StallAfterMs = 5 * 1000;

        private const uint GrGdiObjects = 0;
        private const uint GrUserObjects = 1;

        /// <summary>Starts the timer. The first line comes one minute after start, the rest every 30
        /// minutes. Calling it again does nothing.</summary>
        public static void Start()
        {
            lock (Gate)
            {
                if (_timer != null) return;
                _timer = new Timer(delegate { Tick(); }, null, FirstDelayMs, PeriodMs);
                _stallTimer = new Timer(delegate { StallTick(); }, null, StallPeriodMs, StallPeriodMs);
            }
        }

        /// <summary>Stops the timer, so no line is written during shutdown.</summary>
        public static void Stop()
        {
            lock (Gate)
            {
                try { if (_timer != null) _timer.Dispose(); } catch { }
                _timer = null;
                try { if (_stallTimer != null) _stallTimer.Dispose(); } catch { }
                _stallTimer = null;
            }
        }

        private static void Tick()
        {
            try { Log.Info(BuildLine()); }
            catch (Exception ex)
            {
                // Once is enough: the same failure every 30 minutes would only add noise.
                if (_errorLogged) return;
                _errorLogged = true;
                try { Log.Error("resource log", ex); } catch { }
            }
        }

        /// <summary>Writes the resource line now, for a moment the user marked (#361). The caller may be
        /// the UI thread, so the reading and the write happen on the thread pool, and the caller returns
        /// at once. The reason is added to the end of the line, after every normal field.</summary>
        internal static void WriteNow(string reason)
        {
            try
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { Log.Info(BuildLine() + ", reason " + reason); }
                    catch (Exception ex)
                    {
                        if (_errorLogged) return;
                        _errorLogged = true;
                        try { Log.Error("resource log", ex); } catch { }
                    }
                });
            }
            catch { }
        }

        private static string BuildLine()
        {
            var lanes = new LaneCounters[WorkQueue.LaneCount];
            WorkQueue.Snapshot(lanes);
            using (var p = Process.GetCurrentProcess())
            {
                int gdi = (int)NativeMethods.GetGuiResources(p.Handle, GrGdiObjects);
                int user = (int)NativeMethods.GetGuiResources(p.Handle, GrUserObjects);
                return Format(
                    p.PrivateMemorySize64,
                    p.WorkingSet64,
                    GC.GetTotalMemory(false),
                    p.HandleCount,
                    p.Threads.Count,
                    gdi,
                    user,
                    GC.CollectionCount(2),
                    DateTime.Now - p.StartTime,
                    PaneCounts.Inside,
                    PaneCounts.Beside,
                    PaneCounts.FollowedTabs,
                    lanes);
            }
        }

        internal static void StallTick()
        {
            // A tick writes the log under the gate. A tick that finds the gate taken is dropped, not
            // queued: with a log disk that does not answer, every waiting tick would hold one more
            // thread-pool thread each second. The next tick still sees a job that is still running.
            if (!Monitor.TryEnter(StallGate)) return;
            try
            {
                WorkQueue.Snapshot(_stallLanes);
                var stalled = StalledLanes(_stallLanes, _stallReported, StallAfterMs);
                for (int n = 0; n < stalled.Count; n++)
                    Log.Event("lane", FormatStallLine(_stallLanes[stalled[n]]));
            }
            catch { }
            finally { Monitor.Exit(StallGate); }
        }

        /// <summary>The event text for a job that is still running past the limit. The name comes last,
        /// so whatever matched the line before it named the job still does (#375).</summary>
        internal static string FormatStallLine(LaneCounters lane)
        {
            return lane.Name + " lane job has run " + lane.RunningMs + " ms, " + lane.Depth + " waiting, job "
                + lane.RunningJob;
        }

        /// <summary>The indexes of lanes whose running job passed the limit and has not been reported yet.
        /// reportedStart remembers, per lane, the start timestamp of the job that last got a line, so one
        /// stalled job gives one line however many ticks it spans. It remembers the job and not merely
        /// "this lane is stalled": a timer tick that fires late can find a second stalled job where the
        /// first one was, and that job needs its own line.</summary>
        internal static IList<int> StalledLanes(LaneCounters[] lanes, long[] reportedStart, long limitMs)
        {
            // Made only when there is something to report, which is almost never.
            List<int> result = null;
            for (int i = 0; i < lanes.Length && i < reportedStart.Length; i++)
            {
                if (lanes[i].RunningMs <= limitMs) continue;
                if (lanes[i].RunStartedAt == reportedStart[i]) continue;
                reportedStart[i] = lanes[i].RunStartedAt;
                if (result == null) result = new List<int>();
                result.Add(i);
            }
            if (result == null) return Array.Empty<int>();
            return result;
        }

        /// <summary>Builds the log line. Megabytes are whole numbers, and the uptime is in minutes under an
        /// hour, hours under a day, and days with one decimal beyond that. Invariant culture, so a
        /// comma-decimal locale cannot change the text.</summary>
        internal static string Format(long privateBytes, long workingSetBytes, long managedBytes,
            int handles, int threads, int gdi, int user, int gen2Collections, TimeSpan uptime)
        {
            var c = CultureInfo.InvariantCulture;
            return "[resources] private " + Megabytes(privateBytes).ToString(c)
                + " MB, working set " + Megabytes(workingSetBytes).ToString(c)
                + " MB, managed " + Megabytes(managedBytes).ToString(c)
                + " MB, handles " + handles.ToString(c)
                + ", threads " + threads.ToString(c)
                + ", GDI " + gdi.ToString(c)
                + ", USER " + user.ToString(c)
                + ", gen2 collections " + gen2Collections.ToString(c)
                + ", up " + Uptime(uptime);
        }

        /// <summary>The same line with the pane counts and lane counters added after every existing field:
        /// "panes inside N beside N, tabs N, lanes general D/Wms/Rms nav D/Wms/Rms settings D/Wms/Rms
        /// uistate D/Wms/Rms query D/Wms/Rms launch D/Wms/Rms". D is the waiting depth, W the oldest waiting job's age, R the
        /// running job's age, in whole milliseconds (#361).</summary>
        internal static string Format(long privateBytes, long workingSetBytes, long managedBytes,
            int handles, int threads, int gdi, int user, int gen2Collections, TimeSpan uptime,
            int panesInside, int panesBeside, int followedTabs, LaneCounters[] lanes)
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder(Format(privateBytes, workingSetBytes, managedBytes,
                handles, threads, gdi, user, gen2Collections, uptime));
            sb.Append(", panes inside ").Append(panesInside.ToString(c))
              .Append(" beside ").Append(panesBeside.ToString(c))
              .Append(", tabs ").Append(followedTabs.ToString(c))
              .Append(", lanes");
            if (lanes != null)
                foreach (var l in lanes)
                    sb.Append(' ').Append(l.Name)
                      .Append(' ').Append(l.Depth.ToString(c))
                      .Append('/').Append(l.OldestWaitingMs.ToString(c))
                      .Append("ms/").Append(l.RunningMs.ToString(c)).Append("ms");
            return sb.ToString();
        }

        private static long Megabytes(long bytes)
        {
            return (long)Math.Round(bytes / (1024.0 * 1024.0), MidpointRounding.AwayFromZero);
        }

        private static string Uptime(TimeSpan up)
        {
            var c = CultureInfo.InvariantCulture;
            if (up < TimeSpan.Zero) up = TimeSpan.Zero;
            if (up < TimeSpan.FromHours(1)) return ((long)up.TotalMinutes).ToString(c) + " min";
            if (up < TimeSpan.FromDays(1)) return ((long)up.TotalHours).ToString(c) + " h";
            return up.TotalDays.ToString("0.0", c) + " d";
        }
    }
}
