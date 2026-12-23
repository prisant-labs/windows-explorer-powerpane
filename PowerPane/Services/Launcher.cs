using System;
using System.Diagnostics;
using System.IO;

namespace PowerPane.Services
{
    /// <summary>
    /// Where the pane and Settings start a program from: a file or web address the user clicked, or a
    /// recent app. Each start runs on the launch lane, never on the UI thread, which in Inside mode
    /// shares Explorer's input queue (prisant-labs/windows-explorer-powerpane#379). A failed start
    /// shows nothing and writes a log line. The internal overloads take their effects as arguments, so
    /// tests run them without starting anything.
    /// </summary>
    internal static class Launcher
    {
        // The posts the public methods use. There are two, because each post names its job in a literal.
        internal static readonly Action<Action> DefaultOpenPost = a => WorkQueue.PostLaunch("open-file", a);
        internal static readonly Action<Action> DefaultStartPost = a => WorkQueue.PostLaunch("start-program", a);

        /// <summary>Opens a file or a web address with its default program. Returns at once.</summary>
        public static void Open(string target)
        {
            Open(target, DefaultOpenPost, Start, Log.Error);
        }

        /// <summary>Starts a program, after checking on the lane that it is still there.</summary>
        public static void StartProgram(string exePath, string arguments)
        {
            StartProgram(exePath, arguments, DefaultStartPost, File.Exists, Start, Log.Info, Log.Error);
        }

        internal static void Open(string target, Action<Action> post, Action<ProcessStartInfo> start,
            Action<string, Exception> onError)
        {
            if (string.IsNullOrEmpty(target)) return;
            post(() =>
            {
                try { start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                catch (Exception ex) { onError("open '" + target + "'", ex); }
            });
        }

        internal static void StartProgram(string exePath, string arguments, Action<Action> post,
            Func<string, bool> exists, Action<ProcessStartInfo> start, Action<string> onInfo,
            Action<string, Exception> onError)
        {
            post(() =>
            {
                try
                {
                    if (string.IsNullOrEmpty(exePath)) { onInfo("a recent app row carried no path."); return; }
                    if (!exists(exePath))
                    {
                        onInfo("\"" + exePath + "\" is no longer on disk, so the row did not open it.");
                        return;
                    }
                    onInfo("opening " + exePath + " " + (arguments ?? "") + "from the recent apps list.");
                    start(new ProcessStartInfo(exePath)
                    {
                        Arguments = arguments ?? "",
                        UseShellExecute = true,
                        WorkingDirectory = Path.GetDirectoryName(exePath) ?? ""
                    });
                }
                catch (Exception ex) { onError("open '" + exePath + "'", ex); }
            });
        }

        // Process.Start returns null when a program that was already running took the file.
        private static void Start(ProcessStartInfo info)
        {
            using (Process.Start(info)) { }
        }
    }
}
