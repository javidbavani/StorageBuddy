using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("StorageBuddy")]
[assembly: AssemblyDescription("Disk space analyzer and safe cleanup tool")]
[assembly: AssemblyProduct("StorageBuddy")]
[assembly: AssemblyVersion("0.7.0.0")]
[assembly: AssemblyFileVersion("0.7.0.0")]
[assembly: AssemblyInformationalVersion("0.7.0")]

namespace StorageBuddy
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) Util.Scale = g.DpiX / 96f;
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            bool dark = Theme.LoadDarkPreference();
            Theme.SetPalette(dark);
            Native.SetPreferredAppMode(dark);
            ToolStripManager.Renderer = new ThemedMenuRenderer();

            Application.ThreadException += (s, e) => ShowError(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ShowError(e.ExceptionObject as Exception);
            Application.Run(new MainForm());
        }

        static void ShowError(Exception ex)
        {
            try
            {
                MessageBox.Show("Something went wrong:\n\n" + (ex == null ? "unknown error" : ex.Message + "\n\n" + ex.StackTrace),
                    "StorageBuddy", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
