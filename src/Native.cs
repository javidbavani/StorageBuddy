using System;
using System.Runtime.InteropServices;
using System.Text;
using ComFILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace StorageBuddy
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public ComFILETIME ftCreationTime;
            public ComFILETIME ftLastAccessTime;
            public ComFILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        public const int FindExInfoBasic = 1;
        public const int FindExSearchNameMatch = 0;
        public const int FIND_FIRST_EX_LARGE_FETCH = 2;

        public const uint FILE_ATTRIBUTE_READONLY = 0x1;
        public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        public const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        public const uint FILE_ATTRIBUTE_OFFLINE = 0x1000;
        public const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x40000;
        public const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x400000;

        public const int ERROR_ACCESS_DENIED = 5;

        public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindFirstFileExW(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATA lpFindFileData,
            int fSearchOp, IntPtr lpSearchFilter, int dwAdditionalFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATA lpFindFileData);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindClose(IntPtr hFindFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteFileW(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RemoveDirectoryW(string lpPathName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetFileAttributesW(string lpFileName, uint dwFileAttributes);

        public const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetFileAttributesW(string lpFileName);

        // Recycle bin
        [StructLayout(LayoutKind.Sequential)]
        public struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHQueryRecycleBinW(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHEmptyRecycleBinW(IntPtr hwnd, string pszRootPath, uint dwFlags);

        public const uint SHERB_NOCONFIRMATION = 0x1;
        public const uint SHERB_NOPROGRESSUI = 0x2;
        public const uint SHERB_NOSOUND = 0x4;

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

        [DllImport("shell32.dll")]
        public static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public const int LVM_GETHEADER = 0x101F;

        // process snapshot (parent ids work even for elevated processes)
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 pe);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 pe);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        /// <summary>pid -> (parent pid, exe name) for all running processes.</summary>
        public static System.Collections.Generic.Dictionary<int, System.Collections.Generic.KeyValuePair<int, string>> ProcessTree()
        {
            var map = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.KeyValuePair<int, string>>();
            IntPtr snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
            if (snap == INVALID_HANDLE_VALUE) return map;
            try
            {
                var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
                if (Process32FirstW(snap, ref pe))
                    do { map[(int)pe.th32ProcessID] = new System.Collections.Generic.KeyValuePair<int, string>((int)pe.th32ParentProcessID, pe.szExeFile); }
                    while (Process32NextW(snap, ref pe));
            }
            finally { CloseHandle(snap); }
            return map;
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MoveFileExW(string existing, string newName, int flags);

        public const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

        // Undocumented uxtheme entry points used by Explorer for dark scrollbars/menus (Windows 10 1903+). Missing on older systems.
        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        static extern int SetPreferredAppModeRaw(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#133")]
        static extern bool AllowDarkModeForWindowRaw(IntPtr hwnd, bool allow);
        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        static extern void FlushMenuThemesRaw();

        static bool _darkApi = Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 18362;

        public static void SetPreferredAppMode(bool dark)
        {
            if (!_darkApi) return;
            try { SetPreferredAppModeRaw(dark ? 2 /* ForceDark */ : 3 /* ForceLight */); FlushMenuThemesRaw(); } catch { _darkApi = false; }
        }

        public static void AllowDarkModeForWindow(IntPtr hwnd, bool allow)
        {
            if (!_darkApi) return;
            try { AllowDarkModeForWindowRaw(hwnd, allow); } catch { _darkApi = false; }
        }

        public static readonly Guid FOLDERID_Downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");

        public static string GetKnownFolder(Guid id)
        {
            IntPtr p;
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out p) == 0)
            {
                string s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return s;
            }
            return null;
        }

        public static string LoadIndirectString(string src)
        {
            if (string.IsNullOrEmpty(src) || src[0] != '@') return src;
            var sb = new StringBuilder(1024);
            try
            {
                if (SHLoadIndirectString(src, sb, sb.Capacity, IntPtr.Zero) == 0) return sb.ToString();
            }
            catch { }
            return null;
        }

        public static long FileSize(ref WIN32_FIND_DATA fd)
        {
            return ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
        }

        public static DateTime FileTime(ComFILETIME ft)
        {
            long v = ((long)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
            if (v <= 0) return DateTime.MinValue;
            try { return DateTime.FromFileTime(v); } catch { return DateTime.MinValue; }
        }

        /// <summary>A directory reparse point that redirects elsewhere (junction / symlink). Never followed.</summary>
        public static bool IsNameSurrogate(ref WIN32_FIND_DATA fd)
        {
            if ((fd.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0) return false;
            return (fd.dwReserved0 & 0x20000000) != 0;
        }

        /// <summary>Cloud placeholder (e.g. OneDrive "online-only"): occupies (almost) nothing locally.</summary>
        public static bool IsCloudOnly(uint attrs)
        {
            return (attrs & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | FILE_ATTRIBUTE_RECALL_ON_OPEN)) != 0;
        }

        /// <summary>Converts a normal path to an extended-length path for Win32 calls.</summary>
        public static string LongPath(string path)
        {
            if (path.StartsWith(@"\\?\")) return path;
            if (path.StartsWith(@"\\")) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        public static string SearchPattern(string dir, string pattern)
        {
            string p = dir.EndsWith("\\") ? dir : dir + "\\";
            return LongPath(p + pattern);
        }

        public static string Combine(string dir, string name)
        {
            return dir.EndsWith("\\") ? dir + name : dir + "\\" + name;
        }
    }
}
