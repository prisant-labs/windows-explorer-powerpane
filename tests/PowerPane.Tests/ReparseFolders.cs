using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace PowerPane.Tests
{
    /// <summary>Folders with the reparse-point attribute, for code that must tell a link from a folder
    /// that OneDrive syncs. Both kinds work without an administrator and without OneDrive.</summary>
    internal static class ReparseFolders
    {
        /// <summary>A junction, which needs no administrator, as a symbolic link would.</summary>
        public static void Junction(string link, string target)
        {
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(Path.GetDirectoryName(link));
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = System.Diagnostics.Process.Start(start)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
            Assert.That((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, "the junction was made");
        }

        /// <summary>Marks folders the way OneDrive does, until disposed: the attribute is set, the tag is
        /// not a link's, and the contents read as usual. The tag's 0x10000000 bit is what lets a folder
        /// that is not empty carry it, as OneDrive's own tags do. Dispose it before the temporary folder,
        /// because Directory.Delete does not go into a marked folder.</summary>
        public static IDisposable MarkAsCloud(params string[] folders)
        {
            var marks = new CloudMarks(folders);
            foreach (var folder in folders)
                Assert.That((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0, "marked: " + folder);
            return marks;
        }

        private sealed class CloudMarks : IDisposable
        {
            private const uint Tag = 0x10000123;               // not a Microsoft tag, so it carries a GUID
            private const uint SetPoint = 0x000900A4, DeletePoint = 0x000900AC;
            private static readonly Guid Owner = new Guid("7b1c2f0e-3a55-4a52-9d0b-0d6d6f0c1a11");
            private readonly string[] _folders;

            public CloudMarks(string[] folders)
            {
                _folders = folders;
                foreach (var folder in folders) Control(folder, SetPoint, 4);
            }

            public void Dispose()
            {
                foreach (var folder in _folders) if (Directory.Exists(folder)) Control(folder, DeletePoint, 0);
            }

            // A REPARSE_GUID_DATA_BUFFER: tag, data length, reserved, GUID, data.
            private static void Control(string folder, uint code, ushort dataLength)
            {
                var buffer = new byte[24 + dataLength];
                BitConverter.GetBytes(Tag).CopyTo(buffer, 0);
                BitConverter.GetBytes(dataLength).CopyTo(buffer, 4);
                Owner.ToByteArray().CopyTo(buffer, 8);
                // GENERIC_WRITE, all sharing, OPEN_EXISTING, BACKUP_SEMANTICS and OPEN_REPARSE_POINT.
                var handle = CreateFileW(folder, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                if (handle == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    int returned;
                    if (!DeviceIoControl(handle, code, buffer, buffer.Length, IntPtr.Zero, 0, out returned, IntPtr.Zero))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                finally { CloseHandle(handle); }
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool DeviceIoControl(IntPtr handle, uint code, byte[] input, int inputLength, IntPtr output, int outputLength, out int returned, IntPtr overlapped);

            [DllImport("kernel32.dll")]
            private static extern bool CloseHandle(IntPtr handle);
        }
    }
}
