using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace StorageBuddy
{
    internal static class Uninstaller
    {
        public static bool HasUninstaller(AppInfo a)
        {
            return a.IsStore || a.IsMsi || !string.IsNullOrWhiteSpace(a.UninstallString);
        }

        /// <summary>Whether the program still appears in the installed-programs registry.</summary>
        public static bool StillInstalled(AppInfo a)
        {
            try
            {
                if (a.IsStore)
                {
                    const string repo = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages\";
                    using (var k = Registry.CurrentUser.OpenSubKey(repo + a.PackageFullName))
                        return k != null && Directory.Exists(a.Location ?? "");
                }
                if (a.KeyName == null) return false;
                using (var b = RegistryKey.OpenBaseKey(a.Hive, a.View))
                using (var k = b.OpenSubKey(a.UninstallKeyPath))
                    return k != null;
            }
            catch { return false; }
        }

        public static ProcessStartInfo BuildCommand(AppInfo a)
        {
            if (a.IsStore)
            {
                return new ProcessStartInfo("powershell.exe",
                    "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"Remove-AppxPackage -Package '" + a.PackageFullName.Replace("'", "''") + "'\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
            }
            if (a.IsMsi && a.ProductCode != null)
            {
                // /X = uninstall (the registry often stores /I, which opens the repair/modify dialog)
                return new ProcessStartInfo("msiexec.exe", "/X" + a.ProductCode) { UseShellExecute = true };
            }

            string exe, args;
            SplitCommand(a.UninstallString, out exe, out args);
            exe = Environment.ExpandEnvironmentVariables(exe);
            // working directory = %TEMP%, so neither the uninstaller nor anything it launches keeps the install folder locked
            return new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = Path.GetTempPath() };
        }

        static void SplitCommand(string cmd, out string exe, out string args)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                if (end > 0) { exe = cmd.Substring(1, end - 1); args = cmd.Substring(end + 1).Trim(); return; }
            }
            // unquoted: take the longest prefix that is an existing file, else split after ".exe"
            int pos = -1;
            while ((pos = cmd.IndexOf(' ', pos + 1)) > 0)
            {
                string candidate = Environment.ExpandEnvironmentVariables(cmd.Substring(0, pos));
                if (File.Exists(candidate)) { exe = cmd.Substring(0, pos); args = cmd.Substring(pos + 1).Trim(); return; }
            }
            int idx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (idx > 0) { exe = cmd.Substring(0, idx + 4); args = cmd.Substring(idx + 4).Trim(); return; }
            exe = cmd;
            args = "";
        }

        /// <summary>
        /// Runs the uninstaller and waits until it is really done: the uninstaller and every process it started
        /// (copies in %TEMP%, launchers it hands off to, msiexec...) have exited, or the program is no longer registered.
        /// Returns false if it could not be started (e.g. UAC cancelled or file missing); message explains why.
        /// </summary>
        public static bool RunAndWait(AppInfo a, CancellationToken ct, Action<string> status, out string message)
        {
            message = null;
            var before = new HashSet<int>(Native.ProcessTree().Keys);

            ProcessStartInfo psi = BuildCommand(a);
            Process proc;
            try { proc = Process.Start(psi); }
            catch (Win32Exception ex)
            {
                message = ex.NativeErrorCode == 1223 ? "The administrator prompt was cancelled." : "Could not start the uninstaller: " + ex.Message;
                return false;
            }
            catch (Exception ex) { message = "Could not start the uninstaller: " + ex.Message; return false; }

            var tracked = new HashSet<int>();
            if (proc != null) { try { tracked.Add(proc.Id); } catch { } proc.Dispose(); }

            string temp = Path.GetTempPath().TrimEnd('\\');
            int idle = 0, gone = 0;
            status("Waiting for the uninstaller to finish...");
            while (!ct.IsCancellationRequested)
            {
                var tree = Native.ProcessTree();
                // follow the process tree: anything started by a tracked process is part of the uninstall
                bool added;
                do
                {
                    added = false;
                    foreach (var kv in tree)
                        if (!before.Contains(kv.Key) && !tracked.Contains(kv.Key) && tracked.Contains(kv.Value.Key)) { tracked.Add(kv.Key); added = true; }
                } while (added);
                // helpers started indirectly (e.g. via a service) that look like uninstallers
                foreach (var kv in tree)
                    if (!before.Contains(kv.Key) && !tracked.Contains(kv.Key) && LooksLikeUninstaller(kv.Key, kv.Value.Value, a, temp)) tracked.Add(kv.Key);

                var alive = tracked.Where(tree.ContainsKey).ToList();
                if (alive.Count == 0) { if (++idle >= 4) break; }   // ~2 s with nothing running
                else
                {
                    idle = 0;
                    status("Waiting for " + Path.GetFileNameWithoutExtension(tree[alive[0]].Value) + " to finish...");
                }

                // launchers often stay open after uninstalling: once the program is unregistered, we're done
                if (!StillInstalled(a)) { if (++gone >= 6) break; } else gone = 0;
                Thread.Sleep(500);
            }
            return true;
        }

        static bool LooksLikeUninstaller(int pid, string exe, AppInfo a, string temp)
        {
            string name = Path.GetFileNameWithoutExtension(exe ?? "").ToLowerInvariant();
            if (name.StartsWith("au_") || name.StartsWith("un_") || name.StartsWith("_iu") || name.Contains("unins") || name.Contains("uninst"))
                return true;
            if (name == "msiexec")
            {
                try { using (var p = Process.GetProcessById(pid)) return !IsServiceMsiexec(p); } catch { return false; }
            }
            string path = null;
            try { using (var p = Process.GetProcessById(pid)) path = p.MainModule.FileName; } catch { }
            if (path == null) return false;
            if (path.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && (exe.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.Contains("setup") || name.Contains("tmp") || name.Contains("remove")))
                return true;
            return false;
        }

        static bool IsServiceMsiexec(Process p)
        {
            // the Windows Installer service host runs in session 0
            try { return p.SessionId == 0; } catch { return true; }
        }
    }
}
