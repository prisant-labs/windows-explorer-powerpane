using System;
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
    /// </summary>
    internal static class ResourceLog
    {
        private static readonly object Gate = new object();
        private static Timer _timer;
        private static bool _errorLogged;

        private const int FirstDelayMs = 60 * 1000;
        private const int PeriodMs = 30 * 60 * 1000;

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
            }
        }

        /// <summary>Stops the timer, so no line is written during shutdown.</summary>
        public static void Stop()
        {
            lock (Gate)
            {
                try { if (_timer != null) _timer.Dispose(); } catch { }
                _timer = null;
            }
        }

        private static void Tick()
        {
            try
            {
                using (var p = Process.GetCurrentProcess())
                {
                    int gdi = (int)NativeMethods.GetGuiResources(p.Handle, GrGdiObjects);
                    int user = (int)NativeMethods.GetGuiResources(p.Handle, GrUserObjects);
                    Log.Info(Format(
                        p.PrivateMemorySize64,
                        p.WorkingSet64,
                        GC.GetTotalMemory(false),
                        p.HandleCount,
                        p.Threads.Count,
                        gdi,
                        user,
                        GC.CollectionCount(2),
                        DateTime.Now - p.StartTime));
                }
            }
            catch (Exception ex)
            {
                // Once is enough: the same failure every 30 minutes would only add noise.
                if (_errorLogged) return;
                _errorLogged = true;
                try { Log.Error("resource log", ex); } catch { }
            }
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
