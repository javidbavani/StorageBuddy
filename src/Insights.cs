using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace StorageBuddy
{
    public sealed class Insight
    {
        public string Title;
        public string Category;
        public string Location;
        public long Size;
        public string Advice;
        public bool Partial; // some content could not be read
    }

    /// <summary>Known, frequently large consumers of disk space. Read-only.</summary>
    internal static class Insights
    {
        public static List<Insight> Collect(CancellationToken ct, Action<string> progress)
        {
            var list = new List<Insight>();
            string sys = Util.SystemDrive;
            string win = Util.WinDir;

            Action<string> step = s => { if (progress != null) progress(s); };

            // --- system files on every fixed drive
            foreach (var d in SafeDrives())
            {
                string root = d.RootDirectory.FullName;
                AddFile(list, "Hibernation file", "Windows", Path.Combine(root, "hiberfil.sys"),
                    "Used by hibernate and Fast Startup. If you never hibernate, an admin can run 'powercfg /h off' to remove it (or 'powercfg /h /type reduced' to shrink it).");
                AddFile(list, "Page file (virtual memory)", "Windows", Path.Combine(root, "pagefile.sys"),
                    "Managed by Windows. Can be resized under System > About > Advanced system settings > Performance > Virtual memory. Don't disable it entirely.");
                AddFile(list, "Swap file", "Windows", Path.Combine(root, "swapfile.sys"), "Used by Store apps. Managed together with the page file.");
                AddFile(list, "Memory dump", "Windows", Path.Combine(root, "MEMORY.DMP"), "Crash dump from a blue screen. Safe to remove (see Cleanup tab).");
            }
            if (ct.IsCancellationRequested) return list;

            step("Previous Windows installations...");
            AddFolder(list, ct, "Previous Windows installation", "Windows", Path.Combine(sys, "Windows.old"),
                "Kept for ~10 days after a feature update to allow rollback. Remove via Settings > System > Storage > Temporary files > 'Previous Windows installation(s)'.");
            AddFolder(list, ct, "Windows upgrade leftovers", "Windows", Path.Combine(sys, "$WINDOWS.~BT"),
                "Temporary files from a Windows upgrade. Remove via Settings > Storage > Temporary files ('Temporary Windows installation files').");
            AddFolder(list, ct, "Windows upgrade leftovers", "Windows", Path.Combine(sys, "$WINDOWS.~WS"), "Temporary files from a Windows upgrade (Media Creation Tool).");
            AddFolder(list, ct, "Windows upgrade leftovers", "Windows", Path.Combine(sys, "$GetCurrent"), "Leftovers from the Windows update assistant.");
            AddFolder(list, ct, "Windows setup media (ESD)", "Windows", Path.Combine(sys, "ESD"), "Downloaded Windows installation images. Usually removable via Disk Cleanup.");

            step("Component store (WinSxS)...");
            AddFolder(list, ct, "Component store (WinSxS)", "Windows", Path.Combine(win, "WinSxS"),
                "Size shown is inflated: many files are hard links shared with System32. Never delete by hand. An admin can trim it with 'Dism /Online /Cleanup-Image /StartComponentCleanup'.");
            step("Windows Installer cache...");
            AddFolder(list, ct, "Windows Installer cache", "Windows", Path.Combine(win, "Installer"),
                "Needed to repair/uninstall MSI programs. Do NOT delete manually; uninstalling unused programs shrinks it.");
            AddFolder(list, ct, "Windows Update downloads", "Windows", Path.Combine(win, @"SoftwareDistribution\Download"),
                "Downloaded update packages. Safe to clear (Cleanup tab, needs admin).");
            AddFolder(list, ct, "Delivery Optimization cache", "Windows", Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),
                "Update pieces shared with other PCs. Safe to clear (Cleanup tab, needs admin).");
            AddFolder(list, ct, "Driver store", "Windows", Path.Combine(win, @"System32\DriverStore\FileRepository"),
                "Copies of every installed driver package, including old versions (GPU drivers are big). Old ones can be removed with tools like 'pnputil'; don't delete by hand.");
            if (ct.IsCancellationRequested) return list;

            // --- restore points
            step("System Restore...");
            AddShadowStorage(list);

            // --- recycle bin
            try
            {
                var info = new Native.SHQUERYRBINFO();
                info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.SHQUERYRBINFO));
                if (Native.SHQueryRecycleBinW(null, ref info) == 0 && info.i64Size > 0)
                    list.Add(new Insight
                    {
                        Title = "Recycle Bin (" + Util.FormatCount(info.i64NumItems) + " items)", Category = "User", Location = "All drives",
                        Size = info.i64Size, Advice = "Deleted files still occupy space until the bin is emptied (Cleanup tab)."
                    });
            }
            catch { }

            // --- user folders
            step("User folders...");
            string downloads = Native.GetKnownFolder(Native.FOLDERID_Downloads) ?? Path.Combine(Util.UserProfile, "Downloads");
            AddFolder(list, ct, "Downloads folder", "User", downloads, "Old installers and archives tend to pile up here. Review and remove what you no longer need.");
            AddFolder(list, ct, "Temporary files (yours)", "User", Path.GetTempPath().TrimEnd('\\'), "Safe to clean (Cleanup tab).");
            AddFolder(list, ct, "Package installer cache", "Apps", Path.Combine(Util.ProgramData, "Package Cache"),
                "Installer copies kept by Visual Studio/.NET/Visual C++ setups for repair. Not recommended to delete manually.");

            // --- virtualization / dev
            step("WSL & Docker...");
            AddWsl(list);
            AddFolder(list, ct, "Docker Desktop data", "Developer", Path.Combine(Util.LocalAppData, @"Docker\wsl"),
                "Docker images/containers live in a virtual disk. Run 'docker system prune' and compact the disk to reclaim space.");
            AddFolder(list, ct, "Android emulator images", "Developer", Path.Combine(Util.UserProfile, @".android\avd"), "Android Virtual Devices. Delete unused ones from Android Studio's Device Manager.");
            AddFolder(list, ct, "NuGet package cache", "Developer", Path.Combine(Util.UserProfile, @".nuget\packages"), "Re-downloadable. 'dotnet nuget locals all --clear' empties it.");
            AddFolder(list, ct, "Gradle caches", "Developer", Path.Combine(Util.UserProfile, @".gradle\caches"), "Re-downloadable build cache.");
            AddFolder(list, ct, "Maven repository", "Developer", Path.Combine(Util.UserProfile, @".m2\repository"), "Re-downloadable Java dependencies.");
            AddFolder(list, ct, "Cargo registry", "Developer", Path.Combine(Util.UserProfile, @".cargo\registry"), "Re-downloadable Rust crates.");
            AddFolder(list, ct, "npm cache", "Developer", Path.Combine(Util.LocalAppData, "npm-cache"), "Re-downloadable (Cleanup tab).");
            AddFolder(list, ct, "Conda / Anaconda packages", "Developer", Path.Combine(Util.UserProfile, @"anaconda3\pkgs"), "'conda clean --all' removes unused packages.");
            if (ct.IsCancellationRequested) return list;

            // --- games
            step("Game libraries...");
            AddSteam(list, ct);
            AddFolder(list, ct, "Epic Games", "Games", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Epic Games"), "Uninstall games you no longer play from the Epic launcher.");
            AddFolder(list, ct, "Xbox / Game Pass games", "Games", Path.Combine(sys, "XboxGames"), "Uninstall from the Xbox app.");

            // --- apps
            step("App data...");
            AddFolder(list, ct, "OneDrive (stored locally)", "User", Util.Env("OneDrive"),
                "Only files kept on this device count. Right-click files > 'Free up space' to make them online-only.");
            AddFolder(list, ct, "iTunes / Apple device backups", "User", Path.Combine(Util.RoamingAppData, @"Apple Computer\MobileSync\Backup"),
                "Old iPhone/iPad backups. Manage them in iTunes or the Apple Devices app.");
            AddFolder(list, ct, "Apple device backups", "User", Path.Combine(Util.UserProfile, @"Apple\MobileSync\Backup"), "Old iPhone/iPad backups. Manage them in the Apple Devices app.");
            AddFolder(list, ct, "Outlook data files", "User", Path.Combine(Util.LocalAppData, @"Microsoft\Outlook"), "Offline mailbox caches (.ost). Reduce 'Mail to keep offline' in Outlook account settings.");

            return list.Where(i => i.Size > 0).OrderByDescending(i => i.Size).ToList();
        }

        static IEnumerable<DriveInfo> SafeDrives()
        {
            var list = new List<DriveInfo>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try { if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add(d); } catch { }
                }
            }
            catch { }
            return list;
        }

        static void AddFile(List<Insight> list, string title, string cat, string path, string advice)
        {
            long size = Scanner.FileSizeOf(path);
            if (size > 0) list.Add(new Insight { Title = title, Category = cat, Location = path, Size = size, Advice = advice });
        }

        static void AddFolder(List<Insight> list, CancellationToken ct, string title, string cat, string path, string advice)
        {
            if (string.IsNullOrEmpty(path) || ct.IsCancellationRequested) return;
            try { if (!Directory.Exists(path)) return; } catch { return; }
            long size = Scanner.MeasureFolder(path, ct);
            if (size < 0)
            {
                list.Add(new Insight { Title = title, Category = cat, Location = path, Size = 0, Advice = advice + "  (Folder exists but can't be read without admin rights.)", Partial = true });
                return;
            }
            list.Add(new Insight { Title = title, Category = cat, Location = path, Size = size, Advice = advice });
        }

        static void AddShadowStorage(List<Insight> list)
        {
            // Win32_ShadowStorage needs admin; silently skip otherwise.
            try
            {
                using (var searcher = new System.Management.ManagementObjectSearcher(@"root\cimv2", "SELECT UsedSpace, Volume FROM Win32_ShadowStorage"))
                {
                    foreach (System.Management.ManagementObject mo in searcher.Get())
                    {
                        long used = Convert.ToInt64(mo["UsedSpace"]);
                        if (used <= 0) continue;
                        string vol = Convert.ToString(mo["Volume"]);
                        string letter = VolumeToLetter(vol);
                        list.Add(new Insight
                        {
                            Title = "System Restore points / shadow copies", Category = "Windows", Location = letter ?? "Volume", Size = used,
                            Advice = "Configure in System Properties > System Protection > Configure (lower the max usage or delete old restore points)."
                        });
                    }
                }
            }
            catch { }
        }

        static string VolumeToLetter(string wmiRef)
        {
            // Win32_Volume.DeviceID="\\\\?\\Volume{guid}\\"
            try
            {
                var m = Regex.Match(wmiRef ?? "", @"Volume\{[0-9a-fA-F\-]+\}");
                if (!m.Success) return null;
                using (var s = new System.Management.ManagementObjectSearcher(@"root\cimv2", "SELECT DriveLetter, DeviceID FROM Win32_Volume"))
                {
                    foreach (System.Management.ManagementObject v in s.Get())
                    {
                        string id = Convert.ToString(v["DeviceID"]);
                        if (id.IndexOf(m.Value, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string dl = Convert.ToString(v["DriveLetter"]);
                            return string.IsNullOrEmpty(dl) ? null : dl + "\\";
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        static void AddWsl(List<Insight> list)
        {
            try
            {
                using (var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                {
                    if (lxss == null) return;
                    foreach (string id in lxss.GetSubKeyNames())
                    {
                        using (var k = lxss.OpenSubKey(id))
                        {
                            if (k == null) continue;
                            string name = k.GetValue("DistributionName") as string ?? id;
                            string basePath = k.GetValue("BasePath") as string;
                            if (string.IsNullOrEmpty(basePath)) continue;
                            if (basePath.StartsWith(@"\\?\")) basePath = basePath.Substring(4);
                            string vhd = Path.Combine(basePath, "ext4.vhdx");
                            long size = Scanner.FileSizeOf(vhd);
                            if (size > 0)
                                list.Add(new Insight
                                {
                                    Title = "WSL distribution: " + name, Category = "Developer", Location = vhd, Size = size,
                                    Advice = "Linux virtual disks grow but never shrink on their own. Clean inside Linux, then compact (e.g. 'wsl --manage " + name + " --set-sparse true' or Optimize-VHD)."
                                });
                        }
                    }
                }
            }
            catch { }
        }

        static void AddSteam(List<Insight> list, CancellationToken ct)
        {
            try
            {
                string steam = null;
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    if (k != null) steam = k.GetValue("SteamPath") as string;
                if (string.IsNullOrEmpty(steam)) return;
                steam = steam.Replace('/', '\\');
                var libs = new List<string> { steam };
                string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                foreach (string lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string common = Path.Combine(lib, @"steamapps\common");
                    if (!Directory.Exists(common)) continue;
                    foreach (string game in Directory.GetDirectories(common))
                    {
                        if (ct.IsCancellationRequested) return;
                        long size = Scanner.MeasureFolder(game, ct);
                        if (size > 1024L * 1024 * 1024) // only list games over 1 GB individually
                            list.Add(new Insight
                            {
                                Title = "Steam game: " + Path.GetFileName(game), Category = "Games", Location = game, Size = size,
                                Advice = "Uninstall from Steam if you no longer play it (you can reinstall any time)."
                            });
                    }
                }
            }
            catch { }
        }
    }
}
