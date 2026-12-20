using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StorageBuddy
{
    /// <summary>
    /// Small Windows shell icons, the same ones Explorer shows. Looked up by extension only
    /// (no disk access, so per-file icons like an exe's own icon show the generic one) and cached.
    /// Call from the UI thread.
    /// </summary>
    public static class ShellIcons
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHSTOCKICONINFO
        {
            public uint cbSize;
            public IntPtr hIcon;
            public int iSysImageIndex;
            public int iIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref SHFILEINFO info, uint cb, uint flags);

        [DllImport("shell32.dll")]
        static extern int SHGetStockIconInfo(int siid, uint flags, ref SHSTOCKICONINFO info);

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int index);

        const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;
        const uint SHGSI_ICON = 0x100, SHGSI_SMALLICON = 0x1;
        public const int SIID_DOCNOASSOC = 0, SIID_FOLDER = 3, SIID_DRIVEFIXED = 8, SIID_RECYCLERFULL = 32, SIID_LOCK = 47, SIID_DESKTOPPC = 94;

        static readonly Dictionary<string, Image> _cache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Small-icon size in pixels for the current DPI (16 at 100 %, 20 at 125 %).</summary>
        public static int Size
        {
            get { int s = GetSystemMetrics(49 /* SM_CXSMICON */); return s > 0 ? s : Util.S(16); }
        }

        static Image FromHandle(IntPtr h)
        {
            if (h == IntPtr.Zero) return null;
            try { using (var ic = Icon.FromHandle(h)) return ic.ToBitmap(); }
            catch { return null; }
            finally { DestroyIcon(h); }
        }

        static Image Cached(string key, Func<Image> load)
        {
            Image img;
            if (_cache.TryGetValue(key, out img)) return img;
            try { img = load(); } catch { img = null; }
            _cache[key] = img;
            return img;
        }

        /// <summary>Icon for a file type, e.g. ".pdf". Empty or unknown gives the generic file icon.</summary>
        public static Image ForExtension(string ext)
        {
            if (string.IsNullOrEmpty(ext) || ext[0] != '.') ext = "";
            return Cached("ext:" + ext, () =>
            {
                var fi = new SHFILEINFO();
                SHGetFileInfoW("file" + ext, Native.FILE_ATTRIBUTE_NORMAL, ref fi, (uint)Marshal.SizeOf(fi), SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
                return FromHandle(fi.hIcon) ?? Stock(SIID_DOCNOASSOC);
            });
        }

        public static Image ForFile(string pathOrName)
        {
            if (string.IsNullOrEmpty(pathOrName)) return ForExtension("");
            int slash = pathOrName.LastIndexOf('\\');
            int dot = pathOrName.LastIndexOf('.');
            return ForExtension(dot > slash + 1 && dot < pathOrName.Length - 1 ? pathOrName.Substring(dot) : "");
        }

        public static Image Folder
        {
            get
            {
                return Cached("folder", () =>
                {
                    var fi = new SHFILEINFO();
                    SHGetFileInfoW("folder", Native.FILE_ATTRIBUTE_DIRECTORY, ref fi, (uint)Marshal.SizeOf(fi), SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
                    return FromHandle(fi.hIcon) ?? Stock(SIID_FOLDER);
                });
            }
        }

        /// <summary>The drive's real icon (the system drive shows the Windows logo).</summary>
        public static Image ForDrive(string root)
        {
            return Cached("drive:" + root, () =>
            {
                var fi = new SHFILEINFO();
                SHGetFileInfoW(root, 0, ref fi, (uint)Marshal.SizeOf(fi), SHGFI_ICON | SHGFI_SMALLICON);
                return FromHandle(fi.hIcon) ?? Stock(SIID_DRIVEFIXED);
            });
        }

        public static Image Stock(int siid)
        {
            return Cached("stock:" + siid, () =>
            {
                var si = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf(typeof(SHSTOCKICONINFO)) };
                if (SHGetStockIconInfo(siid, SHGSI_ICON | SHGSI_SMALLICON, ref si) != 0) return null;
                return FromHandle(si.hIcon);
            });
        }

        /// <summary>Icon for a scanned folder: drives get their drive icon, "This PC" a computer.</summary>
        public static Image ForNode(DirNode d)
        {
            if (d == null) return null;
            if (d.IsVirtualRoot) return Stock(SIID_DESKTOPPC) ?? Stock(SIID_DRIVEFIXED);
            if (d.IsScanRoot && d.RootPath.TrimEnd('\\').Length <= 2) return ForDrive(d.RootPath);
            return Folder;
        }
    }
}
