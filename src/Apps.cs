using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace StorageBuddy
{
    public sealed class AppInfo
    {
        public string Name;
        public string Publisher;
        public string Version;
        public DateTime? InstallDate;
        public long ReportedBytes = -1;   // EstimatedSize from the installer (often missing / stale)
        public long MeasuredBytes = -1;   // real size of the install folder
        public bool Measuring;
        public string Location;
        public bool LocationGuessed;
        public string Kind;               // "Desktop", "Store", "Per-user"
        public int NestedCount;           // other listed apps installed inside this one's folder

        // uninstall data
        public string UninstallString;
        public string QuietUninstallString;
        public bool IsMsi;
        public string ProductCode;        // MSI product code {GUID}
        public RegistryHive Hive;
        public RegistryView View;
        public string KeyName;            // sub-key under ...\Uninstall (null for Store apps)
        public string PackageFullName;    // Store apps

        public bool IsStore { get { return PackageFullName != null; } }
        public bool IsMachineWide { get { return Hive == RegistryHive.LocalMachine && !IsStore; } }

        public string UninstallKeyPath { get { return KeyName == null ? null : @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + KeyName; } }

        /// <summary>Path as shown in Registry Editor.</summary>
        public string RegeditPath
        {
            get
            {
                if (KeyName == null) return null;
                if (Hive == RegistryHive.CurrentUser) return @"HKEY_CURRENT_USER\" + UninstallKeyPath;
                string sub = View == RegistryView.Registry32 && Environment.Is64BitOperatingSystem
                    ? @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\" + KeyName
                    : UninstallKeyPath;
                return @"HKEY_LOCAL_MACHINE\" + sub;
            }
        }

        public long BestSize { get { return MeasuredBytes >= 0 ? MeasuredBytes : ReportedBytes; } }
    }

    internal static class AppInventory
    {
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        public static List<AppInfo> Load()
        {
            var list = new List<AppInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ReadHive(RegistryHive.LocalMachine, RegistryView.Registry64, "Desktop", list, seen);
            ReadHive(RegistryHive.LocalMachine, RegistryView.Registry32, "Desktop", list, seen);
            ReadHive(RegistryHive.CurrentUser, RegistryView.Registry64, "Per-user", list, seen);
            ReadHive(RegistryHive.CurrentUser, RegistryView.Registry32, "Per-user", list, seen);
            try { ReadStoreApps(list); } catch { }
            return list;
        }

        static void ReadHive(RegistryHive hive, RegistryView view, string kind, List<AppInfo> list, HashSet<string> seen)
        {
            RegistryKey baseKey = null, key = null;
            try
            {
                baseKey = RegistryKey.OpenBaseKey(hive, view);
                key = baseKey.OpenSubKey(UninstallKey);
                if (key == null) return;
                foreach (string sub in key.GetSubKeyNames())
                {
                    try
                    {
                        using (var k = key.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            string name = k.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            if (Convert.ToInt32(k.GetValue("SystemComponent", 0)) == 1) continue;
                            if (k.GetValue("ParentKeyName") != null) continue;
                            string rel = k.GetValue("ReleaseType") as string ?? "";
                            if (rel.IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0 || rel.IndexOf("Hotfix", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                            string version = k.GetValue("DisplayVersion") as string ?? "";
                            string dedupe = name.Trim() + "|" + version;
                            if (!seen.Add(dedupe)) continue;

                            var app = new AppInfo
                            {
                                Name = name.Trim(),
                                Publisher = (k.GetValue("Publisher") as string ?? "").Trim(),
                                Version = version,
                                Kind = kind,
                                Hive = hive,
                                View = view,
                                KeyName = sub,
                                UninstallString = (k.GetValue("UninstallString") as string ?? "").Trim(),
                                QuietUninstallString = (k.GetValue("QuietUninstallString") as string ?? "").Trim(),
                            };
                            object wi = k.GetValue("WindowsInstaller");
                            var guid = System.Text.RegularExpressions.Regex.Match(sub + " " + app.UninstallString, @"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}");
                            app.IsMsi = ((wi is int && (int)wi == 1) || app.UninstallString.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0) && guid.Success;
                            if (app.IsMsi) app.ProductCode = guid.Value.ToUpperInvariant();

                            object est = k.GetValue("EstimatedSize");
                            if (est is int) app.ReportedBytes = (long)(uint)(int)est * 1024L;

                            string date = k.GetValue("InstallDate") as string;
                            DateTime dt;
                            if (date != null && DateTime.TryParseExact(date.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                                app.InstallDate = dt;

                            string loc = CleanPath(k.GetValue("InstallLocation") as string);
                            if (IsUsableLocation(loc)) app.Location = loc;
                            else
                            {
                                string guess = GuessFromExe(k.GetValue("DisplayIcon") as string) ?? GuessFromExe(k.GetValue("UninstallString") as string);
                                if (guess != null) { app.Location = guess; app.LocationGuessed = true; }
                            }
                            list.Add(app);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                if (key != null) key.Dispose();
                if (baseKey != null) baseKey.Dispose();
            }
        }

        static string CleanPath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"').Trim());
            if (p.Length > 3) p = p.TrimEnd('\\');
            return p;
        }

        static readonly string[] TooGeneric;

        static AppInventory()
        {
            var g = new List<string>
            {
                Util.WinDir, Path.Combine(Util.WinDir, "System32"), Path.Combine(Util.WinDir, "SysWOW64"), Path.Combine(Util.WinDir, "Installer"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
                Util.ProgramData, Util.LocalAppData, Util.RoamingAppData, Util.UserProfile,
                Path.Combine(Util.LocalAppData, "Programs"), Path.Combine(Util.ProgramData, "Package Cache"),
            };
            TooGeneric = g.Where(s => !string.IsNullOrEmpty(s)).Select(s => s.TrimEnd('\\')).ToArray();
        }

        static bool IsUsableLocation(string p)
        {
            if (string.IsNullOrEmpty(p) || p.Length <= 3) return false;
            try
            {
                if (!Path.IsPathRooted(p) || !Directory.Exists(p)) return false;
            }
            catch { return false; }
            foreach (var g in TooGeneric)
                if (string.Equals(p, g, StringComparison.OrdinalIgnoreCase)) return false;
            if (p.StartsWith(Util.WinDir + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            if (p.IndexOf(@"\Package Cache\", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return true;
        }

        static string GuessFromExe(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            if (s.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            string exe;
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                exe = end > 0 ? s.Substring(1, end - 1) : s.Trim('"');
            }
            else
            {
                int idx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                exe = idx > 0 ? s.Substring(0, idx + 4) : s.Split(',')[0];
            }
            try
            {
                exe = Environment.ExpandEnvironmentVariables(exe);
                string dir = Path.GetDirectoryName(exe);
                if (dir == null) return null;
                // uninstallers often live in a sub-folder like "uninst" or "Uninstall"
                string leaf = Path.GetFileName(dir);
                if (leaf.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || leaf.Equals("Uninstall", StringComparison.OrdinalIgnoreCase))
                    dir = Path.GetDirectoryName(dir);
                dir = CleanPath(dir);
                return IsUsableLocation(dir) ? dir : null;
            }
            catch { return null; }
        }

        static void ReadStoreApps(List<AppInfo> list)
        {
            const string repo = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            using (var key = Registry.CurrentUser.OpenSubKey(repo))
            {
                if (key == null) return;
                var byFamily = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (string full in key.GetSubKeyNames())
                {
                    try
                    {
                        using (var k = key.OpenSubKey(full))
                        {
                            if (k == null) continue;
                            string root = k.GetValue("PackageRootFolder") as string;
                            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                            if (root.StartsWith(Util.WinDir + "\\", StringComparison.OrdinalIgnoreCase)) continue; // OS components (SystemApps)

                            string[] parts = full.Split('_');
                            string family = parts[0];
                            if (family.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase)) continue;
                            Guid tmp;
                            if (Guid.TryParse(family, out tmp)) continue;
                            if (!IsUserFacingPackage(root)) continue;

                            string display = ResolveDisplayName(k.GetValue("DisplayName") as string, full, family);
                            if (string.IsNullOrWhiteSpace(display)) display = family;

                            var app = new AppInfo
                            {
                                Name = display.Trim(),
                                Publisher = PublisherFromPackage(family),
                                Version = parts.Length > 1 ? parts[1] : "",
                                Location = root,
                                Kind = "Store",
                                PackageFullName = full,
                                Hive = RegistryHive.CurrentUser,
                            };
                            // one entry per package family (old versions can linger in the repository)
                            byFamily[family] = app;
                        }
                    }
                    catch { }
                }
                list.AddRange(byFamily.Values);
            }
        }

        /// <summary>True for packages with at least one app visible in the Start menu (not frameworks, codecs or hidden helpers).</summary>
        static bool IsUserFacingPackage(string root)
        {
            try
            {
                string manifest = Path.Combine(root, "AppxManifest.xml");
                if (!File.Exists(manifest)) return false;
                string text = File.ReadAllText(manifest);
                if (text.IndexOf("<Framework>true</Framework>", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (text.IndexOf("<ResourcePackage>true</ResourcePackage>", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                int apps = System.Text.RegularExpressions.Regex.Matches(text, @"<Application\s").Count;
                int hidden = System.Text.RegularExpressions.Regex.Matches(text, "AppListEntry\\s*=\\s*\"none\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
                return apps > 0 && hidden < apps;
            }
            catch { return false; }
        }

        static string ResolveDisplayName(string raw, string fullName, string name)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (raw.StartsWith("@")) return Clean(Native.LoadIndirectString(raw));
            if (!raw.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return raw;

            string res = raw.Substring("ms-resource:".Length);
            var candidates = new List<string>();
            if (res.StartsWith("//")) candidates.Add("ms-resource:" + res);
            else if (res.StartsWith("/")) candidates.Add("ms-resource://" + name + res);
            else
            {
                candidates.Add("ms-resource://" + name + "/resources/" + res);
                candidates.Add("ms-resource://" + name + "/" + res);
            }
            foreach (string uri in candidates)
            {
                string s = Clean(Native.LoadIndirectString("@{" + fullName + "?" + uri + "}"));
                if (s != null) return s;
            }
            return null;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase) || s.StartsWith("@")) return null;
            return s.Trim();
        }

        static string PublisherFromPackage(string family)
        {
            int dot = family.IndexOf('.');
            return dot > 0 ? family.Substring(0, dot) : "";
        }
    }
}
