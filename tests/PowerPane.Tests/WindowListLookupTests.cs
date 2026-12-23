using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using PowerPane.Interop;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers how a click finds its Explorer window while another one is hung (#377). The entries are
    /// answered by a fake reader, and a hung window is a reader that waits for an event, so there is no COM
    /// call and no window. TearDown lets every reader go and waits for its thread to end.
    /// </summary>
    [TestFixture]
    public class WindowListLookupTests
    {
        private const long Target = 0x900, Other = 0x100;
        // Long enough for a busy PC. A test that should not wait this long measures its own time.
        private const int Plenty = 10000;
        // For a read that must run out of time. Every entry that does answer must have done so by then, also
        // on a busy PC: 300 ms was once too short to start three threads.
        private const int Short = 1500;

        private ManualResetEvent _resume;
        private List<string> _log;
        private List<WindowListLookup> _lookups;
        private int _started;

        [SetUp]
        public void SetUp()
        {
            _resume = new ManualResetEvent(false);
            _log = new List<string>();
            _lookups = new List<WindowListLookup>();
            _started = 0;
        }

        [TearDown]
        public void TearDown()
        {
            _resume.Set();
            foreach (var lookup in _lookups) Until(() => lookup.Waiting == 0, "every thread ended");
            _resume.Dispose();
        }

        private static void Until(Func<bool> done, string what)
        {
            Assert.That(SpinWait.SpinUntil(done, Plenty), Is.True, what);
        }

        private WindowListLookup Lookup(Func<int, EntryAnswer> read, int maxWaiting = 64, Action<Thread> start = null)
        {
            var lookup = new WindowListLookup((index, target, readTab) =>
            {
                Interlocked.Increment(ref _started);
                Assert.That(target, Is.EqualTo(Target));
                return read(index);
            }, maxWaiting, line => { lock (_log) _log.Add(line); }, start);
            _lookups.Add(lookup);
            return lookup;
        }

        private static EntryAnswer Entry(int index, long hwnd, long tab = 0)
        {
            return new EntryAnswer { Index = index, Hwnd = hwnd, Tab = tab, Verdict = EntryVerdict.Read };
        }

        /// <summary>An entry of a hung window: no answer until the test ends or lets it go.</summary>
        private EntryAnswer Hung(int index, long hwnd = Other)
        {
            _resume.WaitOne(Plenty * 2);
            return Entry(index, hwnd);
        }

        private string[] Lines() { lock (_log) return _log.ToArray(); }

        private static readonly Func<long> NoActiveTab = () => 0;

        [Test]
        public void Run_OneBlockedEntry_FindsTarget()
        {
            // The hung window comes first, where the reader that took one entry after another stopped.
            var lookup = Lookup(i => i == 0 ? Hung(i) : Entry(i, i == 2 ? Target : Other, tab: 0x10 + i));
            // The fastest of six counts, because on a busy PC the first threads alone once took a second. A
            // lookup that waits for the hung entry is slow every time.
            long fastest = long.MaxValue;
            foreach (int tabs in new[] { 1, 0, 1, 0, 1, 0 })   // a window without Windows 11 tabs has none
            {
                EntryAnswer chosen;
                var clock = Stopwatch.StartNew();
                lookup.Run(3, Target, tabs, () => { Assert.Fail("one tab needs no active tab"); return 0; }, Plenty, out chosen);
                fastest = Math.Min(fastest, clock.ElapsedMilliseconds);
                Assert.That(chosen.Index, Is.EqualTo(2));
                Assert.That(chosen.Hwnd, Is.EqualTo(Target));
            }
            Assert.That(fastest, Is.LessThan(500));
            Assert.That(Lines(), Is.Empty, "a click that landed at once has nothing to log");
        }

        [Test]
        public void Run_SeveralTabs_TakesActiveTab()
        {
            EntryAnswer chosen;
            Func<int, EntryAnswer> threeTabs = i => i == 0 ? Hung(i) : Entry(i, Target, tab: i * 0x10);

            Lookup(threeTabs).Run(4, Target, 3, () => 0x20, Plenty, out chosen);
            Assert.That(chosen.Index, Is.EqualTo(2), "the tab in front, with another window hung");

            // It answers after the others were looked at.
            int looks = 0;
            Func<long> countLooks = () => { Interlocked.Increment(ref looks); return 0x30; };
            Lookup(i =>
            {
                if (i == 3) Until(() => Volatile.Read(ref looks) > 0, "the others were looked at");
                return threeTabs(i);
            }).Run(4, Target, 3, countLooks, Plenty, out chosen);
            Assert.That(chosen.Index, Is.EqualTo(3), "the tab in front answered last");

            // The user switches tabs during the read. Only two of the three tabs have answered, so nothing
            // but the tab in front can end this read.
            looks = 0;
            long inFront = 0x99;
            Lookup(i =>
            {
                if (i != 3) return threeTabs(i);
                Until(() => Volatile.Read(ref looks) > 0, "the others were looked at");
                Interlocked.Exchange(ref inFront, 0x10);
                return Entry(i, Other);
            }).Run(4, Target, 3, () => { Interlocked.Increment(ref looks); return Interlocked.Read(ref inFront); }, Plenty, out chosen);
            Assert.That(chosen.Index, Is.EqualTo(1), "the tab came to the front during the read");
        }

        [Test]
        public void Run_SeveralTabsWithoutActiveMatch_TakesTheLowestIndex()
        {
            // The higher index answers first, and first in the list must still mean the lowest index.
            int looks = 0;
            Func<long> active = () => { Interlocked.Increment(ref looks); return 0x99; };
            Func<int, EntryAnswer> backwards = i =>
            {
                if (i == 1) Until(() => Volatile.Read(ref looks) > 0, "the other tab was looked at");
                return Entry(i, Target, tab: i * 0x10);
            };
            EntryAnswer chosen;
            Lookup(i => i == 0 ? Hung(i) : backwards(i)).Run(3, Target, 2, active, Plenty, out chosen);
            Assert.That(chosen.Index, Is.EqualTo(1), "every tab of the window answered");

            // Explorer lists fewer entries than the window has tabs, so only the end of the list settles it.
            looks = 0;
            Lookup(i => i == 0 ? Entry(i, Other) : backwards(i)).Run(3, Target, 5, active, Plenty, out chosen);
            Assert.That(chosen.Index, Is.EqualTo(1), "every entry answered");
        }

        [Test]
        public void Run_NoMatch_CompleteOnlyWhenAllAnswered()
        {
            EntryAnswer chosen;
            var read = Lookup(i => Entry(i, Other)).Run(3, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(read.Complete, Is.True);
            Assert.That(new[] { read.Entries, read.Unreadable, read.Unanswered }, Is.EqualTo(new[] { 3, 0, 0 }));
            Assert.That(chosen.Hwnd, Is.EqualTo(0));

            read = Lookup(i => Entry(i, Other)).Run(0, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(read.Complete, Is.True, "no windows is an answer");
            Assert.That(Lines(), Is.Empty);

            read = Lookup(i => i == 1 ? Hung(i) : Entry(i, Other)).Run(3, Target, 1, NoActiveTab, Short, out chosen);
            Assert.That(read.Complete, Is.False);
            Assert.That(new[] { read.Entries, read.Unreadable, read.Unanswered }, Is.EqualTo(new[] { 3, 0, 1 }));
            Assert.That(chosen.Hwnd, Is.EqualTo(0));
            Assert.That(Lines(), Is.EqualTo(new[] { "1 of 3 entries did not answer within 5000 ms." }));
        }

        [Test]
        public void Run_TimeLimit_NeverTakesATabThatIsNotInFront()
        {
            // The tab in front has not answered. Moving another one is worse than moving none.
            EntryAnswer chosen;
            Func<int, EntryAnswer> tabs = i => i == 1 ? Hung(i, Target) : Entry(i, Target, tab: 0x10);
            var read = Lookup(tabs).Run(2, Target, 2, () => 0x20, Short, out chosen);
            Assert.That(chosen.Hwnd, Is.EqualTo(0));
            Assert.That(read.Complete, Is.False);
            Assert.That(read.Unanswered, Is.EqualTo(1));

            // The user went back to the tab that had answered, and no later answer came to notice it.
            var clock = Stopwatch.StartNew();
            Lookup(tabs).Run(2, Target, 2, () => clock.ElapsedMilliseconds < Short / 2 ? 0x20 : 0x10, Short, out chosen);
            Assert.That(chosen.Tab, Is.EqualTo(0x10));
        }

        [Test]
        public void Run_CapsWaitingThreads()
        {
            EntryAnswer chosen;
            bool hung = true;
            var lookup = Lookup(i => Volatile.Read(ref hung) ? Hung(i) : Entry(i, Other));

            var read = lookup.Run(70, Target, 1, NoActiveTab, Short * 2, out chosen);
            Assert.That(_started, Is.EqualTo(64), "the 65th thread never starts");
            Assert.That(lookup.Waiting, Is.EqualTo(64));
            Assert.That(read.Complete, Is.False);
            Assert.That(read.Unanswered, Is.EqualTo(70));
            Assert.That(Lines(), Is.EqualTo(new[]
            {
                "64 of 70 entries did not answer within 5000 ms.",
                "64 lookup threads are already waiting, so 6 of 70 entries were not asked."
            }));

            // The next clicks have nobody to wait for. They say so once, not three times for each click.
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) read = lookup.Run(5, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(Plenty / 2));
            Assert.That(read.Complete, Is.False);
            Assert.That(read.Unanswered, Is.EqualTo(5));
            Assert.That(_started, Is.EqualTo(64));
            Assert.That(Lines().Length, Is.EqualTo(2));

            // The windows recover, and every slot comes back.
            Volatile.Write(ref hung, false);
            _resume.Set();
            Until(() => lookup.Waiting == 0, "the threads returned");
            read = lookup.Run(100, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(read.Complete, Is.True);
            Assert.That(_started, Is.EqualTo(164));
        }

        [Test]
        public void Run_FullAgainAfterAThreadReturned_SaysSoAgain()
        {
            EntryAnswer chosen;
            var lookup = Lookup(i => Hung(i), maxWaiting: 1);
            Func<int> fullLines = () => Lines().Count(l => l.Contains("already waiting"));

            lookup.Run(2, Target, 1, NoActiveTab, Short, out chosen);
            lookup.Run(2, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(fullLines(), Is.EqualTo(1), "once while nothing changes");

            // The window recovers and hangs again later. Without a new line, the clicks that fail then
            // would leave no reason in the log.
            _resume.Set();
            Until(() => lookup.Waiting == 0, "the thread returned");
            _resume.Reset();
            lookup.Run(2, Target, 1, NoActiveTab, Short, out chosen);
            Assert.That(fullLines(), Is.EqualTo(2), "again once a thread has returned");
        }

        [Test]
        public void Run_MoreEntriesThanSlots_StartsTheRestAsThreadsReturn()
        {
            int now = 0, most = 0;
            EntryAnswer chosen;
            var read = Lookup(i =>
            {
                int running = Interlocked.Increment(ref now), seen;
                while (running > (seen = Volatile.Read(ref most))) Interlocked.CompareExchange(ref most, running, seen);
                Thread.Sleep(10);
                Interlocked.Decrement(ref now);
                return Entry(i, Other);
            }, maxWaiting: 4).Run(20, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(read.Complete, Is.True);
            Assert.That(_started, Is.EqualTo(20));
            Assert.That(most, Is.InRange(1, 4));
        }

        [Test]
        public void Run_SlotFreedByAnEarlierClick_IsUsed()
        {
            // An earlier click left two threads. The third slot goes to an entry that hangs as well, so the
            // target can be asked only once one of the earlier two returns.
            EntryAnswer chosen;
            using (var earlier = new ManualResetEvent(false))
            {
                int click = 1;
                var lookup = Lookup(i =>
                {
                    if (Volatile.Read(ref click) == 1) { earlier.WaitOne(Plenty * 2); return Entry(i, Target); }
                    if (i == 1) return Entry(i, Target);
                    earlier.Set();
                    return Hung(i);
                }, maxWaiting: 3);
                lookup.Run(2, Target, 1, NoActiveTab, Short, out chosen);
                Assert.That(chosen.Hwnd, Is.EqualTo(0));
                Until(() => _started == 2, "both threads of the first click began");

                Volatile.Write(ref click, 2);
                lookup.Run(2, Target, 1, NoActiveTab, Plenty, out chosen);
                // Not 0: the late answers of the first click name the target too, and must not count here.
                Assert.That(chosen.Index, Is.EqualTo(1));
                Assert.That(_started, Is.EqualTo(4));
                Until(() => lookup.Waiting == 1, "the threads of the first click ended");
            }
        }

        [Test]
        public void Run_EntryThreads_AreStaAndBackground()
        {
            Thread caller = Thread.CurrentThread, seen = null;
            var state = ApartmentState.Unknown;
            bool background = false;
            EntryAnswer chosen;
            Lookup(i =>
            {
                seen = Thread.CurrentThread;
                state = seen.GetApartmentState();
                background = seen.IsBackground;
                return Entry(i, Target);
            }).Run(1, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(chosen.Hwnd, Is.EqualTo(Target));
            Assert.That(seen, Is.Not.SameAs(caller));
            Assert.That(state, Is.EqualTo(ApartmentState.STA), "the tab lookup fails from an MTA thread");
            Assert.That(background, Is.True, "a hung window must not keep the program open");
            Assert.That(seen.Name, Is.EqualTo("PowerPaneLookup"));
        }

        [Test]
        public void Run_AsksForTheTabOnlyWhenThereAreSeveral()
        {
            foreach (int tabs in new[] { 1, 2 })
            {
                bool asked = false;
                EntryAnswer chosen;
                var lookup = new WindowListLookup((i, target, readTab) => { asked = readTab; return Entry(i, target, 0x10); }, 4, line => { });
                _lookups.Add(lookup);
                lookup.Run(1, Target, tabs, () => 0x10, Plenty, out chosen);
                Assert.That(asked, Is.EqualTo(tabs > 1));
            }
        }

        [Test]
        public void Run_ThrowingOrLateEntry()
        {
            EntryAnswer chosen;
            var lookup = Lookup(i => { if (i == 0) throw new InvalidOperationException("sample"); return Entry(i, Other); });
            var read = lookup.Run(2, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(read.Unreadable, Is.EqualTo(1));
            Assert.That(read.Unanswered, Is.EqualTo(0));
            Assert.That(read.Complete, Is.False);
            Until(() => lookup.Waiting == 0, "a throw frees the slot");

            lookup = Lookup(i => i == 0 ? Hung(i) : Entry(i, Target));
            lookup.Run(2, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(chosen.Index, Is.EqualTo(1));
            Until(() => lookup.Waiting == 1, "only the hung entry is left");
            Assert.That(Lines(), Is.Empty);
            Thread.Sleep(1100);
            _resume.Set();
            Until(() => lookup.Waiting == 0, "a late answer frees the slot");
            Until(() => Lines().Length == 1, "a late answer is logged");
            Assert.That(Lines()[0], Does.Match(@"^an entry answered after \d{4,} ms; 0 threads still waiting\.$"));
        }

        [Test]
        public void Run_LogThatThrows_DoesNotEndTheProgram()
        {
            // An exception that leaves a thread ends the process, and with it this test run.
            EntryAnswer chosen;
            bool logged = false;
            var lookup = new WindowListLookup((i, target, readTab) => { Thread.Sleep(1100); return Entry(i, target); }, 4,
                line => { logged = true; throw new InvalidOperationException("sample"); });
            _lookups.Add(lookup);
            lookup.Run(1, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(chosen.Hwnd, Is.EqualTo(Target));
            Until(() => logged, "the late answer was logged");
            Thread.Sleep(100);
        }

        [Test]
        public void Run_NoTimeLeft_StartsNothing()
        {
            var lookup = Lookup(i => Entry(i, Target));
            foreach (int left in new[] { 0, -20 })
            {
                EntryAnswer chosen;
                var read = lookup.Run(3, Target, 1, NoActiveTab, left, out chosen);
                Assert.That(read.Complete, Is.False);
                Assert.That(read.Entries, Is.EqualTo(3));
                Assert.That(read.Unanswered, Is.EqualTo(3));
                Assert.That(chosen.Hwnd, Is.EqualTo(0));
            }
            Assert.That(_started, Is.EqualTo(0));
            Assert.That(Lines(), Is.Empty, "the read that used the time has said so");
        }

        [Test]
        public void Run_ThreadThatCannotStart_CountsAsUnanswered()
        {
            int tries = 0;
            Action<Thread> start = t => { if (Interlocked.Increment(ref tries) == 1) throw new OutOfMemoryException("sample"); t.Start(); };
            var lookup = Lookup(i => Entry(i, Other), start: start);
            EntryAnswer chosen;
            var clock = Stopwatch.StartNew();
            var read = lookup.Run(3, Target, 1, NoActiveTab, Plenty, out chosen);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(Plenty / 2), "nobody waits for a thread that never ran");
            Assert.That(read.Complete, Is.False);
            Assert.That(read.Unanswered, Is.EqualTo(1));
            Assert.That(_started, Is.EqualTo(2), "the others are still asked");
            Assert.That(lookup.Waiting, Is.EqualTo(0), "its slot is free again");
            Assert.That(Lines(), Is.EqualTo(new[] { "1 of 3 entries were not asked, because a lookup thread could not start." }));
        }
    }
}
