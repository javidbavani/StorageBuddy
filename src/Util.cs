using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Windows.Forms;

namespace StorageBuddy
{
    internal static class Util
    {
        static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

        /// <summary>DPI scale factor (1.0 at 96 DPI). Pixel sizes in code go through S().</summary>
        public static float Scale = 1f;
        public static int S(int px) { return (int)Math.Round(px * Scale); }

        public static string FormatSize(long bytes)
        {
            if (bytes < 0) return "";
            if (bytes < 1024) return bytes.ToString(CultureInfo.CurrentCulture) + " B";
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
            string fmt = v < 10 ? "0.00" : (v < 100 ? "0.0" : "0");
            return v.ToString(fmt, CultureInfo.CurrentCulture) + " " + Units[i];
        }

        public static string FormatCount(long n)
        {
            return n.ToString("N0", CultureInfo.CurrentCulture);
        }

        public static string FormatPercent(double fraction)
        {
            if (double.IsNaN(fraction) || double.IsInfinity(fraction)) return "";
            double p = fraction * 100;
            return p.ToString(p < 10 ? "0.0" : "0", CultureInfo.CurrentCulture) + " %";
        }

        static bool? _admin;
        public const string Version = "0.8.0";

        public static bool IsAdmin
        {
            get
            {
                if (!_admin.HasValue)
                {
                    try
                    {
                        using (var id = WindowsIdentity.GetCurrent())
                            _admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                    catch { _admin = false; }
                }
                return _admin.Value;
            }
        }

        public static void RestartAsAdmin()
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" };
                Process.Start(psi);
                Application.Exit();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // user cancelled the UAC prompt
            }
        }

        public static void OpenInExplorer(string path, bool select)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (select && (File.Exists(path) || Directory.Exists(path)))
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path))
                    Process.Start("explorer.exe", "\"" + path + "\"");
                else
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not open Explorer: " + ex.Message, "StorageBuddy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Opens a file with its default app. When StorageBuddy runs elevated the file is handed to Explorer,
        /// so the app opens with normal rights instead of inheriting administrator rights.</summary>
        public static void OpenFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (IsAdmin) Process.Start("explorer.exe", "\"" + path + "\"");
                else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) });
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not open the file: " + ex.Message, "StorageBuddy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct OPENASINFO
        {
            public string pcszFile;
            public string pcszClass;
            public int oaifInFlags;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SHOpenWithDialog(IntPtr hwnd, ref OPENASINFO info);

        /// <summary>The Windows "Open with" dialog.</summary>
        public static void OpenWith(IWin32Window owner, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var info = new OPENASINFO { pcszFile = path, oaifInFlags = 0x1 | 0x4 }; // OAIF_ALLOW_REGISTRATION | OAIF_EXEC
            try { SHOpenWithDialog(owner != null ? owner.Handle : IntPtr.Zero, ref info); }
            catch { Process.Start("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + path); }
        }

        public static void CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); } catch { }
        }

        public static string Env(string name)
        {
            string v = Environment.GetEnvironmentVariable(name);
            return v ?? "";
        }

        public static string LocalAppData { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
        public static string RoamingAppData { get { return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); } }
        public static string ProgramData { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); } }
        public static string WinDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows); } }
        public static string UserProfile { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }
        public static string SystemDrive
        {
            get
            {
                string s = Env("SystemDrive");
                if (s.Length == 0) s = "C:";
                return s + "\\";
            }
        }

        /// <summary>Turns on double buffering for controls that hide the property (ListView, TreeView, panels).</summary>
        public static void DoubleBuffer(Control c)
        {
            try
            {
                typeof(Control).InvokeMember("DoubleBuffered",
                    BindingFlags.SetProperty | BindingFlags.Instance | BindingFlags.NonPublic, null, c, new object[] { true });
            }
            catch { }
        }

        public static void ExplorerTheme(Control c)
        {
            ThemeManager.Track(c);
        }

        /// <summary>Plain Windows search for a term (user-initiated).</summary>
        public static void WebSearch(string term)
        {
            if (string.IsNullOrWhiteSpace(term)) return;
            try { Process.Start("https://www.google.com/search?q=" + Uri.EscapeDataString(term)); } catch { }
        }
    }
}
