using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>
    /// Program starts go through the launch lane (#379). No test starts a program: each passes its own
    /// start, and none calls the public Open or StartProgram, which would. Paths are invented.
    /// </summary>
    [TestFixture]
    public class LauncherTests
    {
        private const string Document = @"C:\Demo\Reference\notes.txt";
        private const string Program = @"C:\Demo\Apps\Editor\editor.exe";

        private readonly List<Action> _posted = new List<Action>();
        private readonly List<ProcessStartInfo> _started = new List<ProcessStartInfo>();
        private readonly List<string> _checked = new List<string>();
        private readonly List<string> _notes = new List<string>();
        private readonly List<Tuple<string, Exception>> _errors = new List<Tuple<string, Exception>>();

        [SetUp]
        public void Clear()
        {
            _posted.Clear();
            _started.Clear();
            _checked.Clear();
            _notes.Clear();
            _errors.Clear();
        }

        private void Open(string target, Action<ProcessStartInfo> start = null)
        {
            Launcher.Open(target, _posted.Add, start ?? _started.Add,
                (message, ex) => _errors.Add(Tuple.Create(message, ex)));
        }

        private void StartProgram(string exePath, string arguments, bool there, Action<ProcessStartInfo> start = null)
        {
            Launcher.StartProgram(exePath, arguments, _posted.Add,
                path => { _checked.Add(path); return there; }, start ?? _started.Add, _notes.Add,
                (message, ex) => _errors.Add(Tuple.Create(message, ex)));
        }

        private void RunPosted()
        {
            foreach (var work in _posted.ToArray()) work();
        }

        [Test]
        public void Open_PostsAndStartsNothingInline()
        {
            Open(Document);

            Assert.That(_started, Is.Empty, "nothing runs on the calling thread");
            Assert.That(_posted.Count, Is.EqualTo(1));

            RunPosted();

            Assert.That(_started.Count, Is.EqualTo(1));
            Assert.That(_started[0].FileName, Is.EqualTo(Document));
            Assert.That(_started[0].UseShellExecute, Is.True);
            Assert.That(_errors, Is.Empty);
        }

        [TestCase(null)]
        [TestCase("")]
        public void Open_EmptyTarget_PostsNothing(string target)
        {
            Open(target);

            Assert.That(_posted, Is.Empty);
        }

        [Test]
        public void Open_StartThrows_ReportsThePath()
        {
            var failure = new InvalidOperationException("invented failure");
            Open(Document, info => { throw failure; });

            Assert.That(RunPosted, Throws.Nothing);

            Assert.That(_errors.Count, Is.EqualTo(1));
            Assert.That(_errors[0].Item1, Does.Contain(Document));
            Assert.That(_errors[0].Item2, Is.SameAs(failure));
        }

        [Test]
        public void StartProgram_MissingExe_StartsNothing()
        {
            StartProgram(Program, null, there: false);

            Assert.That(_checked, Is.Empty, "the disk check runs on the lane, not on the calling thread");

            RunPosted();

            Assert.That(_checked, Is.EqualTo(new[] { Program }));
            Assert.That(_started, Is.Empty);
            Assert.That(_notes, Is.EqualTo(new[] { "\"" + Program + "\" is no longer on disk, so the row did not open it." }));
        }

        [Test]
        public void StartProgram_ExistingExe_StartsItFromItsOwnFolder()
        {
            StartProgram(Program, "--profile=Demo", there: true);

            Assert.That(_started, Is.Empty);
            RunPosted();

            Assert.That(_started.Count, Is.EqualTo(1));
            Assert.That(_started[0].FileName, Is.EqualTo(Program));
            Assert.That(_started[0].Arguments, Is.EqualTo("--profile=Demo"));
            Assert.That(_started[0].UseShellExecute, Is.True);
            Assert.That(_started[0].WorkingDirectory, Is.EqualTo(@"C:\Demo\Apps\Editor"));
            Assert.That(_notes.Count, Is.EqualTo(1));
            Assert.That(_notes[0], Does.StartWith("opening " + Program));
        }

        [Test]
        public void StartProgram_NoPath_SaysSoAndStartsNothing()
        {
            StartProgram("", null, there: true);
            RunPosted();

            Assert.That(_started, Is.Empty);
            Assert.That(_notes, Is.EqualTo(new[] { "a recent app row carried no path." }));
        }

        [Test]
        public void StartProgram_StartThrows_ReportsThePath()
        {
            var failure = new InvalidOperationException("invented failure");
            StartProgram(Program, null, there: true, start: info => { throw failure; });

            Assert.That(RunPosted, Throws.Nothing);

            Assert.That(_errors.Count, Is.EqualTo(1));
            Assert.That(_errors[0].Item1, Does.Contain(Program));
            Assert.That(_errors[0].Item2, Is.SameAs(failure));
        }

        // This covers the two default posts only. No test calls the public Open or StartProgram, so
        // rule 13 in scripts/check-rules.ps1 checks in the source that each passes its post.
        [Test]
        public void DefaultPost_RunsOnTheLaunchLane()
        {
            Assert.That(ThreadOf(Launcher.DefaultOpenPost), Is.EqualTo("PowerPaneLauncher"));
            Assert.That(ThreadOf(Launcher.DefaultStartPost), Is.EqualTo("PowerPaneLauncher"));
        }

        private static string ThreadOf(Action<Action> post)
        {
            string name = null;
            var done = new ManualResetEventSlim();
            post(() => { name = Thread.CurrentThread.Name; done.Set(); });
            Assert.That(done.Wait(5000), Is.True);
            return name;
        }
    }
}
