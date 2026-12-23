using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace PowerPane.Interop
{
    /// <summary>What one entry of the list of Explorer windows said. Numbers only, because a COM object
    /// belongs to the thread that made it, and that thread ends with the answer.</summary>
    internal struct EntryAnswer
    {
        public int Index;
        public long Hwnd;
        /// <summary>The entry's ShellTabWindowClass handle. 0 when it was not asked for or not found.</summary>
        public long Tab;
        public EntryVerdict Verdict;
    }

    /// <summary>
    /// Finds one Explorer window in Explorer's list while another one is hung. Reading an entry waits for
    /// as long as its window is hung, so the navigation lane, which read one entry after another, stopped
    /// at the hung window and no click in any window landed
    /// (prisant-labs/windows-explorer-powerpane#377). Here each entry is read on a thread of its own, and
    /// the lane takes the first answers that settle which entry to use.
    ///
    /// A thread that waits on a hung window cannot be stopped. It ends when the window recovers or its
    /// process does, so the threads are counted across all clicks and their number is capped. That count is
    /// why there is one instance for the whole app. The class knows nothing about COM: it gets a delegate
    /// that reads one entry.
    /// </summary>
    internal sealed class WindowListLookup
    {
        /// <summary>The longest that all reads for one click may take together. The caller keeps the time.</summary>
        internal const int BudgetMs = 5000;

        /// <summary>The most lookup threads at one time, whichever click started them.</summary>
        internal const int MaxWaitingThreads = 64;

        // An answer that took longer than this is logged. It shows that a click got past a hung window.
        private const int SlowAnswerMs = 1000;

        // A thread makes a few calls and no deep ones, and up to 64 of them may wait for a long time.
        private const int StackBytes = 256 * 1024;

        private readonly Func<int, long, bool, EntryAnswer> _readEntry;
        private readonly int _maxWaiting;
        private readonly Action<string> _log;
        private readonly Action<Thread> _start;

        // Guards the fields below and every Answers object, and is pulsed when a thread is done. One lock
        // for all lookups, because a slot that an earlier click gives back can be used by the current one.
        private readonly object _gate = new object();
        private int _waiting;
        private bool _fullLogged;

        /// <summary>The answers to one Run. A thread writes only to the Run that started it, so an answer
        /// that comes after that Run ended is seen by nobody.</summary>
        private sealed class Answers
        {
            public readonly List<EntryAnswer> Arrived = new List<EntryAnswer>();
            public int Running;
        }

        /// <param name="readEntry">Reads one entry on the calling thread and leaves nothing behind there. It
        /// gets the list index, the target window, and whether to read the entry's tab handle too when the
        /// entry is the target's.</param>
        /// <param name="maxWaiting">The most threads at one time.</param>
        /// <param name="log">Writes one line. Called from the lookup threads too.</param>
        /// <param name="start">Starts a thread. A test passes one that fails.</param>
        public WindowListLookup(Func<int, long, bool, EntryAnswer> readEntry, int maxWaiting, Action<string> log, Action<Thread> start = null)
        {
            _readEntry = readEntry;
            _maxWaiting = maxWaiting;
            _log = log;
            _start = start ?? (t => t.Start());
        }

        /// <summary>The lookup threads that have not returned yet, of all clicks.</summary>
        internal int Waiting { get { lock (_gate) return _waiting; } }

        /// <summary>
        /// Asks every entry which window it is and returns as soon as the answers settle it, or when
        /// <paramref name="remainingMs"/> is over. <paramref name="chosen"/> is the entry to use, or has the
        /// handle 0 when there is none. Complete then says whether every entry gave a usable answer.
        ///
        /// A window with one tab takes its first match. With several, only the tab in front will do, because
        /// moving another tab is worse than moving none. The first match of the list stands in for it, as
        /// PickActiveTab has always chosen, but only once no answer that matters can still come: every tab of
        /// the window, or every entry of the list, has answered. The tab in front is read again after each
        /// answer, because the user can switch tabs meanwhile (#72).
        /// </summary>
        public ListRead Run(int count, long target, int targetTabs, Func<long> activeTab, int remainingMs, out EntryAnswer chosen)
        {
            chosen = new EntryAnswer();
            var read = new ListRead { Entries = count, Unanswered = count };
            if (remainingMs <= 0) return read;

            var clock = Stopwatch.StartNew();
            var answers = new Answers();
            var matches = new List<EntryAnswer>();
            int next = 0, taken = 0, notStarted = 0;
            while (true)
            {
                // Read first, so the last look below comes after every answer that arrived in time.
                bool timeIsUp = clock.ElapsedMilliseconds >= remainingMs;
                int before = taken;
                lock (_gate)
                {
                    for (; taken < answers.Arrived.Count; taken++)
                    {
                        var answer = answers.Arrived[taken];
                        read.Unanswered--;
                        if (answer.Verdict == EntryVerdict.Unreadable) read.Unreadable++;
                        if (answer.Hwnd == target) matches.Add(answer);
                    }
                }
                if (matches.Count > 0 && (taken > before || timeIsUp) &&
                    TryChoose(matches, targetTabs, read.Unanswered == 0, activeTab, out chosen)) return read;
                if (read.Unanswered == 0)
                {
                    read.Complete = read.Unreadable == 0;
                    return read;
                }
                if (timeIsUp) break;

                // One start for each look at the answers, so a target that answers early leaves no thread
                // behind for the entries after it.
                if (next < count && TryTakeSlot(answers))
                {
                    if (!Start(next++, target, targetTabs > 1, answers)) notStarted++;
                    continue;
                }

                lock (_gate)
                {
                    if (answers.Arrived.Count > taken) continue;
                    if (next < count && _waiting < _maxWaiting) continue;
                    if (answers.Running == 0) break;   // nobody is left to wait for
                    long left = remainingMs - clock.ElapsedMilliseconds;
                    if (left > 0) Monitor.Wait(_gate, (int)left);
                }
            }
            LogUnanswered(read, count - next, notStarted);
            return read;
        }

        /// <summary>The entry to use, once the matches so far settle it.</summary>
        private static bool TryChoose(List<EntryAnswer> matches, int targetTabs, bool allAnswered, Func<long> activeTab, out EntryAnswer chosen)
        {
            chosen = matches[0];
            if (targetTabs <= 1) return true;
            // The answers come in any order, and "first" has to mean the first of the list.
            matches.Sort((a, b) => a.Index.CompareTo(b.Index));
            var tabs = new long[matches.Count];
            for (int i = 0; i < tabs.Length; i++) tabs[i] = matches[i].Tab;
            long active = activeTab();
            chosen = matches[ExplorerNavigator.PickActiveTab(tabs, active)];
            if ((active != 0 && chosen.Tab == active) || allAnswered || matches.Count >= targetTabs) return true;
            chosen = new EntryAnswer();
            return false;
        }

        private bool TryTakeSlot(Answers answers)
        {
            lock (_gate)
            {
                if (_waiting >= _maxWaiting) return false;
                _waiting++;
                answers.Running++;
                return true;
            }
        }

        private void FreeSlot(Answers answers)
        {
            _waiting--;
            answers.Running--;
            _fullLogged = false;
            Monitor.PulseAll(_gate);
        }

        /// <summary>Asks one entry on a new thread, which already has its slot. False when Windows gave no
        /// thread.</summary>
        private bool Start(int index, long target, bool readTab, Answers answers)
        {
            try
            {
                // STA, because the tab handle cannot be read from an MTA thread. See NavigationListener.
                var thread = new Thread(() => Ask(index, target, readTab, answers), StackBytes)
                {
                    IsBackground = true,
                    Name = "PowerPaneLookup"
                };
                thread.SetApartmentState(ApartmentState.STA);
                _start(thread);
                return true;
            }
            catch
            {
                lock (_gate) FreeSlot(answers);
                return false;
            }
        }

        /// <summary>The body of a lookup thread. Nothing may leave it, because an exception that leaves a
        /// thread ends the program.</summary>
        private void Ask(int index, long target, bool readTab, Answers answers)
        {
            var clock = Stopwatch.StartNew();
            var answer = new EntryAnswer { Index = index, Verdict = EntryVerdict.Unreadable };
            int waiting = 0;
            try { answer = _readEntry(index, target, readTab); }
            catch { }
            finally
            {
                lock (_gate)
                {
                    answers.Arrived.Add(answer);
                    FreeSlot(answers);
                    waiting = _waiting;
                }
            }
            long ms = clock.ElapsedMilliseconds;
            if (ms <= SlowAnswerMs) return;
            try { _log("an entry answered after " + ms + " ms; " + waiting + " threads still waiting."); }
            catch { }
        }

        /// <summary>Says why a read ended without an answer from every entry. The caller's own line about the
        /// click gives the total.</summary>
        private void LogUnanswered(ListRead read, int notAsked, int notStarted)
        {
            string of = " of " + read.Entries + " entries ";
            int silent = read.Unanswered - notAsked - notStarted;
            if (silent > 0) _log(silent + of + "did not answer within " + BudgetMs + " ms.");
            if (notStarted > 0) _log(notStarted + of + "were not asked, because a lookup thread could not start.");
            if (notAsked <= 0) return;
            lock (_gate)
            {
                // Once until a thread returns. Every click asks up to three times, and nothing has changed.
                if (_waiting < _maxWaiting || _fullLogged) return;
                _fullLogged = true;
            }
            _log(_maxWaiting + " lookup threads are already waiting, so " + notAsked + of + "were not asked.");
        }
    }
}
