using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using PowerPane.Interop;

namespace PowerPane.Services
{
    /// <summary>
    /// The known slow work the UI thread is doing now, or null (#375). The freeze watch puts it at the end
    /// of a freeze line. It is always a fixed word, never Log.Activity's text, which holds folder paths.
    /// Only the UI thread may set it. Steps nest, so the caller keeps what Enter returned and gives it to
    /// Leave in a finally block.
    /// </summary>
    internal static class UiStep
    {
        private static volatile string _current;

        public static string Current { get { return _current; } }

        public static string Enter(string step)
        {
            string before = _current;
            _current = step;
            return before;
        }

        public static void Leave(string before) { _current = before; }
    }

    /// <summary>
    /// Logs when the UI thread stops answering, which is what a user feels as a frozen pane (#375). The
    /// work lanes report their own slow jobs, and until this nothing measured the UI thread.
    ///
    /// A timer ticks every 250 ms off the UI thread. When no ping is out it posts one, and the ping does
    /// nothing but store the time it ran. The ping has Loaded priority, the lowest one WPF runs without
    /// yielding to input, so it waits behind the same work as a click, a queue of short jobs included.
    /// Send would jump that queue. Input and Background can starve while the mouse moves, and would
    /// report freezes that nobody had. It is posted and never sent, because a thread that waits inside
    /// SetWindowPos on a hung window still answers sent messages. A posted message does not wait for
    /// input, so this cannot see a stall of the input queue that inside mode shares with Explorer.
    ///
    /// What the 500 ms limit means: a ping can go out up to 250 ms after a freeze begins, so a freeze of
    /// 750 ms or more is always caught, one of 500 to 750 ms often is, and the time in the line can be up
    /// to 250 ms short. A freeze still going on gets one line of its own, at the first tick where its ping
    /// is 2,000 ms old, because a hang that ends with the process would otherwise leave no trace.
    ///
    /// A tick that comes 750 ms or more after the one before means the whole process stood still, as in a
    /// sleep, so the ping that was out says nothing about the UI thread. It is void: counted, not judged.
    /// No new ping goes out until a void one has run, so a hang that starts in that moment is not seen.
    /// Menus, drags and message boxes run loops that keep handling posted messages, so they are no freeze.
    /// One case is an exception: a drag held still right after the mouse move that starts it handles none
    /// until the next move. It is logged, and its step says "drag".
    /// </summary>
    internal sealed class UiFreezeWatch
    {
        internal const int TickMs = 250;
        internal const int LimitMs = 500;
        internal const int LiveMs = 2000;
        internal const int LateTickMs = 750;
        // No ping goes out after this long without input, so an unused PC does no work for the watch.
        internal const int IdleLimitMs = 10 * 1000;
        // The watch waits for the first pane, so start-up work is not reported, but not for ever: a
        // PC with no Explorer window open can still freeze in Settings.
        internal const int ArmAfterMs = 30 * 1000;
        internal const int PeriodMs = 30 * 60 * 1000;
        internal const int MaxLines = 6;
        internal const int LineWindowMs = 10 * 60 * 1000;

        private const long NoAnswer = long.MinValue;

        /// <summary>What a summary line counts. A ping counts once it is judged or void, so the freezes and
        /// the voided pings of a line are always among its pings.</summary>
        private sealed class Tally
        {
            private long _worst, _pings, _freezes, _notWritten, _voided;

            public bool Any { get { return _pings > 0; } }

            public void Void() { _pings++; _voided++; }

            public void Answer(long ms) { _pings++; Slowest(ms); }

            public void Freeze(long ms, bool written)
            {
                _freezes++;
                if (!written) _notWritten++;
                Slowest(ms);
            }

            private void Slowest(long ms) { if (ms > _worst) _worst = ms; }

            public void Clear() { _worst = _pings = _freezes = _notWritten = _voided = 0; }

            public override string ToString()
            {
                return "worst answer " + _worst + " ms, freezes " + _freezes + ", not written " + _notWritten +
                    ", voided " + _voided + ", pings " + _pings;
            }
        }

        private readonly Func<long> _clock;
        private readonly Action<Action> _ping;
        private readonly Func<long> _idleMs;
        private readonly Func<bool> _hasPane;
        private readonly Action<string> _info;
        private readonly Action<string> _freeze;
        private readonly Action _answer;    // one delegate for every ping, so a ping allocates no closure
        private readonly long _startedAt;

        // Any thread.
        private long _lastTickAt;
        private volatile bool _late;        // a tick came late, and no tick has acted on it yet
        private int _busy;                  // 1 while a tick works
        private long _answeredAt = NoAnswer; // written by the UI thread

        // Only the tick that holds _busy.
        private readonly Tally _total = new Tally();
        private readonly Tally _period = new Tally();
        private readonly long[] _lineAt = new long[MaxLines]; // when the last freeze lines were written
        private int _lineNext;                                // the oldest of them
        private bool _armed;
        private long _periodAt;
        private bool _out;                  // a ping was posted and has not run
        private bool _void;                 // the ping that is out is only waited for, not judged
        private long _sentAt;
        private long _ageSeen;              // how old the unanswered ping was at the last tick
        private bool _liveDone, _liveWritten;
        private string _step;
        private bool _errorLogged;

        private Timer _timer;
        private static UiFreezeWatch _current;

        /// <summary>The writers get the text after "[ui] ". info goes to debug.log, freeze to both logs.</summary>
        internal UiFreezeWatch(Func<long> clock, Action<Action> ping, Func<long> idleMs, Func<bool> hasPane,
            Action<string> info, Action<string> freeze)
        {
            _clock = clock;
            _ping = ping;
            _idleMs = idleMs;
            _hasPane = hasPane;
            _info = info;
            _freeze = freeze;
            _answer = () => Volatile.Write(ref _answeredAt, _clock());
            _startedAt = _lastTickAt = _clock();
            for (int i = 0; i < _lineAt.Length; i++) _lineAt[i] = _startedAt - LineWindowMs;
        }

        /// <summary>Starts the watch on this dispatcher's thread. Calling it again does nothing.</summary>
        public static void Start(Dispatcher ui)
        {
            if (_current != null) return;
            var watch = new UiFreezeWatch(ClockMs, PingThrough(ui), IdleMs,
                () => PaneCounts.Inside + PaneCounts.Beside > 0,
                text => Log.Info("[ui] " + text), text => Log.Event("ui", text));
            _current = watch;
            // A debugger stops the UI thread on purpose, so its stops are not freezes.
            watch._timer = new Timer(delegate { watch.Tick(Debugger.IsAttached); }, null, TickMs, TickMs);
        }

        /// <summary>Stops the watch and writes its totals. It runs on the UI thread at exit, in every run
        /// mode, and does nothing in the modes that never started the watch.</summary>
        public static void Stop()
        {
            var watch = _current;
            _current = null;
            if (watch == null) return;
            try { watch._timer.Dispose(); } catch { }
            try { watch.Finish(); } catch { }
        }

        internal static Action<Action> PingThrough(Dispatcher ui)
        {
            return answer => ui.BeginInvoke(DispatcherPriority.Loaded, answer);
        }

        // It keeps counting through a sleep, so the first tick after one is late.
        private static long ClockMs() { return Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000); }

        private static long IdleMs()
        {
            var last = new NativeMethods.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.LASTINPUTINFO)) };
            // Unknown counts as active: a ping too many is cheaper than a watch that is silent.
            if (!NativeMethods.GetLastInputInfo(ref last)) return 0;
            // Unsigned, because the tick count turns negative after 25 days.
            return unchecked((uint)Environment.TickCount - last.dwTime);
        }

        internal void Tick(bool paused = false)
        {
            long now = _clock();
            // Stamped before the tick can be dropped. While one tick waits for a slow log disk, the ones it
            // blocks still show that the process runs, so the wait does not read as a sleep.
            if (now - Interlocked.Exchange(ref _lastTickAt, now) >= LateTickMs || paused) _late = true;
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
            try { Work(now, paused); }
            catch (Exception ex)
            {
                // Once is enough: the same failure four times a second would only add noise.
                if (!_errorLogged) { _errorLogged = true; Log.Error("freeze watch", ex); }
            }
            finally { Volatile.Write(ref _busy, 0); }
        }

        private void Work(long now, bool paused)
        {
            bool late = _late;
            _late = false;
            if (!_armed)
            {
                if (!_hasPane() && now - _startedAt < ArmAfterMs) return;
                _armed = true;
                _periodAt = now;
                _info("freeze watch started: limit " + LimitMs + " ms, tick " + TickMs + " ms");
            }
            if (_out) Judge(now, late);
            if (now - _periodAt >= PeriodMs)
            {
                if (_period.Any) _info("last 30 min: " + _period);
                _period.Clear();
                _periodAt = now;
            }
            if (!_out && !paused && _idleMs() < IdleLimitMs) Send();
        }

        private void Send()
        {
            _void = _liveDone = _liveWritten = false;
            _step = null;
            _ageSeen = 0;
            Volatile.Write(ref _answeredAt, NoAnswer);
            // Read again, because this tick may have waited for the log since it began.
            _sentAt = _clock();
            _out = true;
            try { _ping(_answer); }
            catch { _out = false; throw; }
        }

        /// <summary>Looks at the ping that is out. Whether the tick is late is asked before anything else:
        /// after a sleep the UI thread can answer before this runs or after it, and either way the time
        /// it took means nothing.</summary>
        private void Judge(long now, bool late)
        {
            // The step first, then the answer: a step read while no answer exists belongs to the wait.
            string step = UiStep.Current;
            long answeredAt = Volatile.Read(ref _answeredAt);
            // An answer later than this tick waits for the next one. The process may have been stopped
            // since the tick read its time, and only the next tick can tell.
            bool answered = answeredAt != NoAnswer && answeredAt <= now;

            if (late && !_void)
            {
                _void = true;
                _total.Void();
                _period.Void();
                // Its live line said "so far", so it needs an end. The age at the last good tick is certain.
                if (_liveWritten) EndFreeze(_ageSeen, now);
            }
            if (_void)
            {
                if (answered) _out = false;
                return;
            }
            if (answered)
            {
                _out = false;
                long ms = answeredAt - _sentAt;
                _total.Answer(ms);
                _period.Answer(ms);
                if (ms >= LimitMs) EndFreeze(ms, now);
                return;
            }
            // Not "answered": an answer later than this tick is there already, and the step can be newer.
            if (step != null && answeredAt == NoAnswer) _step = step;
            _ageSeen = now - _sentAt;
            if (_ageSeen < LiveMs || _liveDone) return;
            _liveDone = true;
            _liveWritten = TakeLine(now, false);
            if (_liveWritten) _freeze("the UI thread has not answered for " + _ageSeen + " ms so far, step " + StepText());
        }

        private void EndFreeze(long ms, long now)
        {
            bool written = TakeLine(now, _liveWritten);
            _total.Freeze(ms, written);
            _period.Freeze(ms, written);
            if (written) _freeze("the UI thread did not answer for " + ms + " ms, step " + StepText());
        }

        private string StepText() { return _step ?? "none"; }

        /// <summary>True when one more freeze line may be written: at most six in ten minutes. A line that
        /// must be written takes the place of the oldest one.</summary>
        private bool TakeLine(long now, bool must)
        {
            if (!must && now - _lineAt[_lineNext] < LineWindowMs) return false;
            _lineAt[_lineNext] = now;
            _lineNext = (_lineNext + 1) % MaxLines;
            return true;
        }

        /// <summary>Settles the ping that is out and writes the totals. The caller is the UI thread, so a
        /// freeze that has a live line is over. A ping without one may only be waiting for the exit itself,
        /// which is not watched, so it is dropped.</summary>
        internal void Finish()
        {
            // Taken and never given back, so no tick runs after this. A tick stuck on the log is not
            // waited for long, and then the totals are written as they are.
            if (SpinWait.SpinUntil(() => Interlocked.CompareExchange(ref _busy, 1, 0) == 0, LimitMs) && _out)
            {
                bool answered = Volatile.Read(ref _answeredAt) != NoAnswer;
                if (_liveWritten && !answered) { _answer(); answered = true; }
                long now = _clock();
                bool late = _late || now - Volatile.Read(ref _lastTickAt) >= LateTickMs;
                if (answered || late) Judge(now, late);
            }
            _info("at exit: " + _total);
        }
    }
}
