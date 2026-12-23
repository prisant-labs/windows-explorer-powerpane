using System;
using System.Collections.Generic;
using NUnit.Framework;
using PowerPane.Interop;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers NewWindowFallback, which opens a folder in a new window when Explorer does not list the
    /// window the click was meant for (#373). Opening, the clock and the log are stand-ins, so no
    /// window or process starts.
    /// </summary>
    [TestFixture]
    public class NewWindowFallbackTests
    {
        private const string Projects = @"C:\Demo\Projects", Clients = @"C:\Demo\Clients";
        private static readonly IntPtr WindowA = new IntPtr(0xA1), WindowB = new IntPtr(0xB2);

        private long _now;
        private bool _openWorks;
        private List<string> _opened, _log;
        private NewWindowFallback _fallback;

        [SetUp]
        public void SetUp()
        {
            _now = 1000;   // a second after Windows started, when a "never opened" of 0 would look recent
            _openWorks = true;
            _opened = new List<string>();
            _log = new List<string>();
            _fallback = new NewWindowFallback(path => { _opened.Add(path); return _openWorks; }, () => _now, _log.Add);
        }

        /// <summary>A click whose job runs at runsAt, by default at once.</summary>
        private void Click(IntPtr target, string path, long clickedAt, long? runsAt = null)
        {
            _now = runsAt ?? clickedAt;
            _fallback.After(NavigateOutcome.Missing, target, path, clickedAt);
        }

        [Test]
        public void After_OnlyMissingOpens()
        {
            foreach (NavigateOutcome outcome in Enum.GetValues(typeof(NavigateOutcome)))
                if (outcome != NavigateOutcome.Missing) _fallback.After(outcome, WindowA, Projects, _now);
            Assert.That(_opened, Is.Empty);
            Assert.That(_log, Is.Empty);

            _fallback.After(NavigateOutcome.Missing, WindowA, Projects, _now);
            Assert.That(_opened, Is.EqualTo(new[] { Projects }));
            Assert.That(_log, Is.EqualTo(new[] { @"opened 'C:\Demo\Projects' in a new window instead." }));
        }

        [Test]
        public void After_RepeatClicks_OpenOnce()
        {
            // A double click. The first job is still opening the window when the second click is made.
            Click(WindowA, Projects, clickedAt: 1000, runsAt: 1900);
            Click(WindowA, Projects, clickedAt: 1200, runsAt: 2700);
            Assert.That(_opened.Count, Is.EqualTo(1));
            Assert.That(_log[1], Is.EqualTo(@"a new window for 'C:\Demo\Projects' was opened a moment ago, so this click opened no other."));

            // Nine clicks queued behind a slow Explorer. The last job runs a minute later, and its click
            // was still made before the window opened. The clicks span 16 seconds, so 5 seconds counted from
            // the first click instead of from the opening would open more. Windows paths ignore case.
            SetUp();
            for (int i = 0; i < 9; i++)
                Click(WindowA, i % 2 == 0 ? Projects : Projects.ToUpperInvariant(), clickedAt: 1000 + i * 2000, runsAt: 20000 + i * 8000);
            Assert.That(_opened.Count, Is.EqualTo(1));
        }

        [Test]
        public void After_NineClicksIn18Seconds_OpenAtMostThree()
        {
            // The clicks in the log that this fix is for: nine in 18 seconds, in one window.
            for (int i = 0; i < 9; i++) Click(WindowA, Projects, clickedAt: 1000 + i * 2250);
            Assert.That(_opened.Count, Is.InRange(1, 3));
        }

        [Test]
        public void After_NotARepeat_Opens()
        {
            Click(WindowA, Projects, clickedAt: 1000, runsAt: 1500);
            Click(WindowA, Projects, clickedAt: 1500 + NewWindowFallback.RepeatMs);
            Assert.That(_opened.Count, Is.EqualTo(2), "5 seconds after the window opened");

            SetUp();
            Click(WindowA, Projects, clickedAt: 1000);
            Click(WindowA, Clients, clickedAt: 1100);
            Assert.That(_opened, Is.EqualTo(new[] { Projects, Clients }), "another folder");

            SetUp();
            Click(WindowA, Projects, clickedAt: 1000);
            Click(WindowB, Projects, clickedAt: 1100);
            Assert.That(_opened.Count, Is.EqualTo(2), "another window");

            SetUp();
            _openWorks = false;
            Click(WindowA, Projects, clickedAt: 1000);
            Assert.That(_log, Is.Empty, "a failed start is not reported as a rescue");
            _openWorks = true;
            Click(WindowA, Projects, clickedAt: 1100);
            Assert.That(_opened.Count, Is.EqualTo(2), "after a failed start");
        }

        [Test]
        public void IsRepeat_ComparesTheClickWithTheOpening()
        {
            Assert.That(NewWindowFallback.IsRepeat(true, 1000, 20000), Is.True, "clicked before the window opened");
            Assert.That(NewWindowFallback.IsRepeat(true, 24999, 20000), Is.True);
            Assert.That(NewWindowFallback.IsRepeat(true, 25000, 20000), Is.False);
            Assert.That(NewWindowFallback.IsRepeat(false, 20001, 20000), Is.False);
        }
    }
}
