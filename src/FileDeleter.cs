using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace StorageBuddy
{
    /// <summary>
    /// Deletes files and folders picked in the analyzer, the way Explorer's Delete and Shift+Delete do.
    /// Recycling never falls back to a permanent delete on its own: when an item is too big for the
    /// Recycle Bin, Windows asks first (FOF_WANTNUKEWARNING).
    /// </summary>
    public static class FileDeleter
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

        const uint FO_DELETE = 3;
        const ushort FOF_NOCONFIRMATION = 0x0010;
        const ushort FOF_ALLOWUNDO = 0x0040;
        const ushort FOF_WANTNUKEWARNING = 0x4000;

        static readonly string[] RootSystemNames =
        {
            "System Volume Information", "Recovery", "Boot", "EFI", "Config.Msi", "Documents and Settings",
            "pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "BOOTNXT", "DumpStack.log", "DumpStack.log.tmp",
        };

        /// <summary>Null when the path may be deleted, otherwise the reason it may not.</summary>
        public static string WhyProtected(string path)
        {
            if (string.IsNullOrEmpty(path)) return "no path";
            string p = path.TrimEnd('\\');
            if (Leftovers.IsProtectedPath(p)) return "it's a Windows or system folder, or contains one";
            string root = Path.GetPathRoot(p) ?? "";
            if (root.Length > 0 && p.Length > root.Length)
            {
                string first = p.Substring(root.TrimEnd('\\').Length + 1).Split('\\')[0];
                if (first.StartsWith("$") || RootSystemNames.Contains(first, StringComparer.OrdinalIgnoreCase))
                    return "it belongs to Windows (" + first + ")";
            }
            string exeDir = Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath).TrimEnd('\\');
            if (exeDir.Equals(p, StringComparison.OrdinalIgnoreCase) || exeDir.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
                return "StorageBuddy itself is running from there";
            return null;
        }

        public static bool Exists(string path)
        {
            return Native.GetFileAttributesW(Native.LongPath(path)) != Native.INVALID_FILE_ATTRIBUTES;
        }

        /// <summary>
        /// Moves the items to the Recycle Bin with the normal Windows progress and error dialogs.
        /// Returns false when the user cancelled. Must run on the UI thread (owner window).
        /// </summary>
        public static bool Recycle(IntPtr owner, IList<string> paths)
        {
            if (paths.Count == 0) return true;
            var op = new SHFILEOPSTRUCT
            {
                hwnd = owner,
                wFunc = FO_DELETE,
                pFrom = string.Join("\0", paths) + "\0\0",
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING),
            };
            int rc = SHFileOperationW(ref op);
            return rc == 0 && op.fAnyOperationsAborted == 0;
        }

        /// <summary>Permanently deletes a file or folder tree. Links are removed as links, never followed.</summary>
        public static int DeletePermanently(string path, CancellationToken ct, Action<string> status)
        {
            int failed = 0;
            string lp = Native.LongPath(path);
            uint attrs = Native.GetFileAttributesW(lp);
            if (attrs == Native.INVALID_FILE_ATTRIBUTES) return 0;
            if ((attrs & Native.FILE_ATTRIBUTE_DIRECTORY) == 0)
            {
                if ((attrs & Native.FILE_ATTRIBUTE_READONLY) != 0) Native.SetFileAttributesW(lp, Native.FILE_ATTRIBUTE_NORMAL);
                if (!Native.DeleteFileW(lp)) failed++;
            }
            else if ((attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                if (!Native.RemoveDirectoryW(lp)) failed++;
            }
            else DeleteTree(path, ref failed, ct, status);
            return failed;
        }

        static void DeleteTree(string dir, ref int failed, CancellationToken ct, Action<string> status)
        {
            if (ct.IsCancellationRequested) { failed++; return; }
            if (status != null) status(dir);
            Native.WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileExW(Native.SearchPattern(dir, "*"), Native.FindExInfoBasic, out fd, Native.FindExSearchNameMatch, IntPtr.Zero, Native.FIND_FIRST_EX_LARGE_FETCH);
            if (h != Native.INVALID_HANDLE_VALUE)
            {
                var subs = new List<string>();
                try
                {
                    do
                    {
                        string name = fd.cFileName;
                        if (name == "." || name == "..") continue;
                        string full = Native.Combine(dir, name);
                        string lp = Native.LongPath(full);
                        if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0)
                        {
                            if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0) { if (!Native.RemoveDirectoryW(lp)) failed++; }
                            else subs.Add(full);
                        }
                        else
                        {
                            if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_READONLY) != 0) Native.SetFileAttributesW(lp, Native.FILE_ATTRIBUTE_NORMAL);
                            if (!Native.DeleteFileW(lp)) failed++;
                        }
                    } while (Native.FindNextFileW(h, out fd));
                }
                finally { Native.FindClose(h); }
                foreach (string s in subs) DeleteTree(s, ref failed, ct, status);
            }
            string ld = Native.LongPath(dir);
            Native.SetFileAttributesW(ld, Native.FILE_ATTRIBUTE_NORMAL);
            if (!Native.RemoveDirectoryW(ld)) failed++;
        }
    }
}
