using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace StorageBuddy
{
    public enum LeftoverKind { Folder, File, RegistryKey, RegistryValue, Service }

    public sealed class Leftover
    {
        public LeftoverKind Kind;
        public string Path;          // file-system path, or display path for registry items
        public RegistryHive Hive;
        public RegistryView View;
        public string SubKey;        // registry key (for values: the key that holds the value)
        public string ValueName;     // registry values / service name
        public long Size = -1;
        public bool Checked = true;
        public string Note;
        public string MatchedName;   // set when found by name (not by location)

        public string Group
        {
            get
            {
                switch (Kind)
                {
                    case LeftoverKind.Folder:
                    case LeftoverKind.File: return "Files and folders";
                    case LeftoverKind.Service: return "Services and startup";
                    case LeftoverKind.RegistryValue: return SubKey != null && SubKey.EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase) ? "Services and startup" : "Registry";
                    default: return "Registry";
                }
            }
        }

        public string KindText
        {
            get
            {
                switch (Kind)
                {
                    case LeftoverKind.Folder: return "Folder";
                    case LeftoverKind.File: return "File";
                    case LeftoverKind.RegistryKey: return "Registry key";
                    case LeftoverKind.RegistryValue: return "Registry value";
                    default: return "Service";
                }
            }
        }
    }

    public sealed class RemovalReport
    {
        public int Removed;
        public int ScheduledForReboot;
        public List<string> Failed = new List<string>();
        public string BackupFolder;
        public long BytesFreed;
    }

    internal static class Leftovers
    {
        // names that are never treated as belonging to one program
        static readonly HashSet<string> Generic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "microsoft", "microsoft corporation", "windows", "common files", "intel", "intel corporation", "nvidia", "nvidia corporation",
            "amd", "advanced micro devices", "advanced micro devices, inc.", "google", "google llc", "apple", "apple inc.", "adobe", "adobe inc.", "adobe systems",
            "mozilla", "oracle", "java", "python", "realtek", "dell", "hp", "lenovo", "asus", "msi", "logitech", "valve", "valve corporation",
            "packages", "programs", "program files", "temp", "tmp", "cache", "caches", "update", "updater", "installer", "installers", "setup", "uninstall",
            "data", "config", "settings", "system", "system32", "users", "public", "default", "software", "classes", "policies", "wow6432node",
            "clients", "drivers", "tools", "games", "documents", "desktop", "downloads", "app", "apps", "application", "applications", "runtime", "runtimes",
            "redistributable", "framework", "sdk", "shared", "plugins", "bin", "lib", "logs", "local", "roaming", "locallow", "crashpad", "crashdumps",
            "start menu", "startup", "accessories", "administrative tools", "maintenance", "system tools", "vendor", "unknown", "launcher", "service", "services",
            "client", "driver", "helper", "agent", "updates", "inc", "llc", "ltd", "gmbh", "corporation", "corp", "company", "studio", "studios", "games studio",
            "visual studio", "dotnet", ".net", "nuget", "npm", "git", "packages cache", "package cache", "regid.1991-06.com.microsoft", "onedrive", "edge",
        };

        // ------------------------------------------------------------------ scanning

        public static List<Leftover> Scan(AppInfo app, List<AppInfo> allApps, bool force, CancellationToken ct)
        {
            var result = new List<Leftover>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var others = allApps.Where(o => o != app && o.Location != null && !SameApp(o, app)).ToList();

            var names = NameCandidates(app);
            var pubs = PublisherCandidates(app.Publisher);

            Action<string, string, bool, string> addFolder = (path, note, check, matched) =>
            {
                if (string.IsNullOrEmpty(path) || ct.IsCancellationRequested) return;
                string full;
                try { full = System.IO.Path.GetFullPath(path).TrimEnd('\\'); } catch { return; }
                if (!seenPaths.Add(full)) return;
                bool isDir = Directory.Exists(full), isFile = !isDir && File.Exists(full);
                if (!isDir && !isFile) return;
                if (IsProtectedPath(full)) return;
                var lo = new Leftover { Kind = isDir ? LeftoverKind.Folder : LeftoverKind.File, Path = full, Note = note, Checked = check, MatchedName = matched };
                if (isDir)
                {
                    // never take another program's folder along silently
                    var inside = others.Where(o => IsSameOrUnder(o.Location, full)).ToList();
                    if (inside.Count > 0)
                    {
                        lo.Checked = false;
                        lo.Note = "⚠ also used by " + string.Join(", ", inside.Select(o => o.Name).Distinct().Take(3)) + (inside.Count > 3 ? " ..." : "") + ", check carefully";
                    }
                    lo.Size = Scanner.MeasureFolder(full, ct);
                }
                else
                {
                    lo.Size = Scanner.FileSizeOf(full);
                }
                result.Add(lo);
            };

            // if a normal uninstall was cancelled, the program is still there: don't pre-select its core parts
            bool still = !force && Uninstaller.StillInstalled(app);

            // 1) install folder (Store apps are removed by Windows itself)
            if (!string.IsNullOrEmpty(app.Location) && !app.IsStore)
                addFolder(app.Location,
                    still ? "Install folder (the program still appears to be installed)"
                          : app.LocationGuessed ? "Install folder (guessed from the uninstaller's location)" : "Install folder",
                    !still && (!app.LocationGuessed || force), null);

            // 2) folders named after the program in the usual places
            var roots = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Util.ProgramData, Util.RoamingAppData, Util.LocalAppData,
                System.IO.Path.Combine(Util.LocalAppData, "Programs"),
                System.IO.Path.Combine(Util.UserProfile, @"AppData\LocalLow"),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + @"\Programs",
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) + @"\Programs",
            };
            foreach (string root in roots.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (ct.IsCancellationRequested) break;
                string note = RootNote(root);
                foreach (string n in names)
                    addFolder(System.IO.Path.Combine(root, n), note, true, n);
                foreach (string p in pubs)
                {
                    string pubDir = System.IO.Path.Combine(root, p);
                    if (!Directory.Exists(pubDir)) continue;
                    foreach (string n in names)
                    {
                        string sub = System.IO.Path.Combine(pubDir, n);
                        if (!Directory.Exists(sub)) continue;
                        // if the publisher folder holds nothing else, offer the publisher folder itself
                        if (!Generic.Contains(p) && OnlyChild(pubDir, sub)) addFolder(pubDir, note + " (publisher folder, nothing else inside)", true, n);
                        else addFolder(sub, note, true, n);
                    }
                }
            }

            // 3) Store app data
            if (app.IsStore)
            {
                string[] parts = app.PackageFullName.Split('_');
                if (parts.Length >= 5)
                    addFolder(System.IO.Path.Combine(Util.LocalAppData, @"Packages\" + parts[0] + "_" + parts[parts.Length - 1]), "App data (settings, cache)", true, null);
            }

            // 4) shortcuts pointing into the install folder or named after the program
            ScanShortcuts(app, names, addFolder);

            if (ct.IsCancellationRequested) return result;

            // 5) registry
            ScanRegistry(app, names, pubs, force, result);

            // 6) another installed program with the same name (e.g. a game from two stores) may share these: never pre-select them
            var owners = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in allApps)
            {
                if (o == app || SameApp(o, app)) continue;
                foreach (string n in NameCandidates(o))
                {
                    List<string> l;
                    if (!owners.TryGetValue(n, out l)) { l = new List<string>(); owners[n] = l; }
                    string label = o.Name + (string.IsNullOrEmpty(o.Publisher) ? "" : " (" + o.Publisher + ")");
                    if (!l.Contains(label)) l.Add(label);
                }
            }
            foreach (var lo in result)
            {
                List<string> who;
                if (lo.MatchedName == null || !owners.TryGetValue(lo.MatchedName, out who)) continue;
                lo.Checked = false;
                lo.Note = "⚠ also matches " + string.Join(", ", who.Take(2)) + (who.Count > 2 ? " ..." : "") + ", which is still installed. It may be shared, check carefully";
            }
            if (still)
                foreach (var lo in result.Where(r => r.Kind == LeftoverKind.RegistryKey && app.KeyName != null && r.SubKey == app.UninstallKeyPath))
                {
                    lo.Checked = false;
                    lo.Note = "Entry in the installed programs list (the program still appears to be installed)";
                }

            return result;
        }

        static string RootNote(string root)
        {
            if (root.IndexOf("Start Menu", StringComparison.OrdinalIgnoreCase) >= 0) return "Start menu folder";
            if (root.Equals(Util.RoamingAppData, StringComparison.OrdinalIgnoreCase)) return "Your settings and data for this program (profiles, saves, logins)";
            if (root.EndsWith("LocalLow", StringComparison.OrdinalIgnoreCase)) return "Your settings and data for this program";
            if (root.Equals(Util.LocalAppData, StringComparison.OrdinalIgnoreCase)) return "Local program data and cache";
            if (root.Equals(Util.ProgramData, StringComparison.OrdinalIgnoreCase)) return "Shared program data (all users)";
            return "Program files";
        }

        static bool SameApp(AppInfo a, AppInfo b)
        {
            return string.Equals(a.Location, b.Location, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }

        static bool OnlyChild(string parent, string child)
        {
            try
            {
                var entries = Directory.GetFileSystemEntries(parent);
                return entries.Length == 1 && string.Equals(entries[0].TrimEnd('\\'), child.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static List<string> NameCandidates(AppInfo app)
        {
            var set = new List<string>();
            Action<string> add = n =>
            {
                if (string.IsNullOrWhiteSpace(n)) return;
                n = n.Trim().TrimEnd('.');
                if (n.Length < 4 || Generic.Contains(n) || char.IsDigit(n[0]) || n.StartsWith("{")) return;
                if (n.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return;
                if (!set.Contains(n, StringComparer.OrdinalIgnoreCase)) set.Add(n);
            };
            add(app.Name);
            add(CleanName(app.Name));
            if (!string.IsNullOrEmpty(app.Location) && !app.LocationGuessed && !app.IsStore) add(System.IO.Path.GetFileName(app.Location.TrimEnd('\\')));
            if (app.KeyName != null && !app.KeyName.StartsWith("{") && !app.KeyName.Contains("_is1") && app.KeyName.Length <= 40) add(app.KeyName);
            if (app.KeyName != null && app.KeyName.EndsWith("_is1")) add(app.KeyName.Substring(0, app.KeyName.Length - 4)); // Inno Setup app id
            // "Publisher Product" -> also "Product"
            if (!string.IsNullOrEmpty(app.Publisher))
                foreach (string p in PublisherCandidates(app.Publisher))
                {
                    string cn = CleanName(app.Name);
                    if (cn.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase)) add(cn.Substring(p.Length + 1));
                }
            return set;
        }

        public static string CleanName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            string n = Regex.Replace(name, @"\s*\((x64|x86|64-bit|32-bit|amd64|arm64|[a-z]{2}-[a-z]{2}|user|machine|remove only)[^)]*\)", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s+(v|version\s*)?\d+(\.\d+)+.*$", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s+(x64|x86|64-bit|32-bit)$", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s+-\s+[a-z]{2}-[a-z]{2}$", "", RegexOptions.IgnoreCase);
            return n.Trim(' ', '-', ',');
        }

        static List<string> PublisherCandidates(string publisher)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(publisher)) return list;
            string p = publisher.Trim();
            list.Add(p);
            string stripped = Regex.Replace(p, @"[,\s]+(inc\.?|llc|ltd\.?|limited|gmbh|corp\.?|corporation|co\.|s\.a\.|ag|b\.v\.|pty)$", "", RegexOptions.IgnoreCase).Trim().TrimEnd('.', ',');
            if (!list.Contains(stripped, StringComparer.OrdinalIgnoreCase)) list.Add(stripped);
            return list.Where(x => x.Length >= 3 && x.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0).ToList();
        }

        static void ScanShortcuts(AppInfo app, List<string> names, Action<string, string, bool, string> addFolder)
        {
            var dirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + @"\Programs",
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) + @"\Programs",
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            };
            object shell = null;
            try { shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); } catch { }
            foreach (string dir in dirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                bool recurse = dir.EndsWith(@"\Programs");
                IEnumerable<string> links;
                try { links = Directory.EnumerateFiles(dir, "*.lnk", recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList(); }
                catch { continue; }
                foreach (string lnk in links)
                {
                    string fileName = System.IO.Path.GetFileNameWithoutExtension(lnk);
                    bool nameMatch = names.Any(n => string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase));
                    string target = shell == null ? null : ShortcutTarget(shell, lnk);
                    bool targetMatch = target != null && !string.IsNullOrEmpty(app.Location) && !app.LocationGuessed && IsSameOrUnder(target, app.Location);
                    bool targetMissing = target != null && target.Length > 3 && !File.Exists(target) && !Directory.Exists(target);
                    if (targetMatch || (nameMatch && (target == null || targetMissing || targetMatch)))
                        addFolder(lnk, targetMissing ? "Shortcut (target no longer exists)" : "Shortcut", true, targetMatch ? null : fileName);
                }
            }
            if (shell != null) try { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); } catch { }
        }

        static string ShortcutTarget(object shell, string lnk)
        {
            try
            {
                object sc = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                string t = sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string;
                System.Runtime.InteropServices.Marshal.ReleaseComObject(sc);
                return string.IsNullOrEmpty(t) ? null : t;
            }
            catch { return null; }
        }

        static void ScanRegistry(AppInfo app, List<string> names, List<string> pubs, bool force, List<Leftover> result)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<RegistryHive, RegistryView, string, string, string> addKeyN = (hive, view, sub, note, matched) =>
            {
                if (!IsSafeRegistryKey(sub)) return;
                using (var b = RegistryKey.OpenBaseKey(hive, view))
                using (var k = b.OpenSubKey(sub))
                {
                    if (k == null) return;
                    string disp = RegDisplay(hive, view, sub);
                    if (!seen.Add(disp)) return;
                    result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Hive = hive, View = view, SubKey = sub, Path = disp, Note = note, MatchedName = matched });
                }
            };
            Action<RegistryHive, RegistryView, string, string> addKey = (hive, view, sub, note) => addKeyN(hive, view, sub, note, null);

            // the program's own uninstall entry
            if (app.KeyName != null)
                try { addKey(app.Hive, app.View, app.UninstallKeyPath, "Entry in the installed programs list"); } catch { }

            var views = Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Default };
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in views)
                {
                    if (hive == RegistryHive.CurrentUser && view == RegistryView.Registry32) continue; // HKCU\Software is shared
                    try
                    {
                        foreach (string n in names) addKeyN(hive, view, @"SOFTWARE\" + n, "Program settings", n);
                        foreach (string p in pubs)
                        {
                            string pubKey = @"SOFTWARE\" + p;
                            using (var b = RegistryKey.OpenBaseKey(hive, view))
                            using (var k = b.OpenSubKey(pubKey))
                            {
                                if (k == null) continue;
                                foreach (string n in names)
                                {
                                    using (var sub = k.OpenSubKey(n))
                                    {
                                        if (sub == null) continue;
                                        bool alone = !Generic.Contains(p) && k.SubKeyCount == 1 && k.ValueCount == 0;
                                        if (alone) addKeyN(hive, view, pubKey, "Program settings (publisher key, nothing else inside)", n);
                                        else addKeyN(hive, view, pubKey + @"\" + n, "Program settings", n);
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

            // startup entries and App Paths pointing into the install folder
            string loc = (!string.IsNullOrEmpty(app.Location) && !app.LocationGuessed && app.Location.Length > 8) ? app.Location : null;
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in views)
                {
                    if (hive == RegistryHive.CurrentUser && view == RegistryView.Registry32) continue;
                    foreach (string runKey in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce" })
                    {
                        try
                        {
                            using (var b = RegistryKey.OpenBaseKey(hive, view))
                            using (var k = b.OpenSubKey(runKey))
                            {
                                if (k == null) continue;
                                foreach (string vn in k.GetValueNames())
                                {
                                    string data = k.GetValue(vn) as string ?? "";
                                    bool match = (loc != null && data.IndexOf(loc, StringComparison.OrdinalIgnoreCase) >= 0)
                                                 || names.Any(n => string.Equals(n, vn, StringComparison.OrdinalIgnoreCase));
                                    if (!match) continue;
                                    string disp = RegDisplay(hive, view, runKey) + "  (value: " + vn + ")";
                                    if (!seen.Add(disp)) continue;
                                    result.Add(new Leftover { Kind = LeftoverKind.RegistryValue, Hive = hive, View = view, SubKey = runKey, ValueName = vn, Path = disp, Note = "Starts with Windows: " + Trim(data, 80) });
                                }
                            }
                        }
                        catch { }
                    }
                    if (loc == null || hive == RegistryHive.CurrentUser) continue;
                    try
                    {
                        const string appPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
                        using (var b = RegistryKey.OpenBaseKey(hive, view))
                        using (var k = b.OpenSubKey(appPaths))
                        {
                            if (k == null) continue;
                            foreach (string sub in k.GetSubKeyNames())
                                using (var s = k.OpenSubKey(sub))
                                {
                                    string target = s == null ? null : s.GetValue("") as string;
                                    if (target != null && target.Trim('"').StartsWith(loc + "\\", StringComparison.OrdinalIgnoreCase))
                                        addKey(hive, view, appPaths + @"\" + sub, "App path registration");
                                }
                        }
                    }
                    catch { }
                }

            // services whose program lives in the install folder
            if (loc != null)
            {
                try
                {
                    using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default))
                    using (var k = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    {
                        if (k != null)
                            foreach (string svc in k.GetSubKeyNames())
                                using (var s = k.OpenSubKey(svc))
                                {
                                    string img = s == null ? null : s.GetValue("ImagePath") as string;
                                    if (img == null) continue;
                                    img = Environment.ExpandEnvironmentVariables(img);
                                    if (img.IndexOf(loc + "\\", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    string disp = (s.GetValue("DisplayName") as string ?? svc);
                                    result.Add(new Leftover { Kind = LeftoverKind.Service, ValueName = svc, Path = "Service: " + (Native.LoadIndirectString(disp) ?? svc), Note = "Runs " + Trim(img, 80) });
                                }
                    }
                }
                catch { }
            }

            // Windows Installer registration (normally removed by msiexec; listed for broken installs)
            if (app.IsMsi && app.ProductCode != null && (force || Uninstaller.StillInstalled(app) == false))
            {
                string packed = PackGuid(app.ProductCode);
                if (packed != null)
                {
                    try { addKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Classes\Installer\Products\" + packed, "Windows Installer product registration"); } catch { }
                    try { addKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData\S-1-5-18\Products\" + packed, "Windows Installer product data"); } catch { }
                    try { addKey(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Installer\Products\" + packed, "Windows Installer product registration (user)"); } catch { }
                }
            }
        }

        static string Trim(string s, int max) { return s.Length <= max ? s : s.Substring(0, max) + "..."; }

        /// <summary>MSI "packed" GUID used under Installer\Products.</summary>
        public static string PackGuid(string guid)
        {
            string g = guid.Trim('{', '}').Replace("-", "");
            if (g.Length != 32) return null;
            var sb = new StringBuilder();
            int[] groups = { 8, 4, 4 };
            int pos = 0;
            foreach (int len in groups) { sb.Append(new string(g.Substring(pos, len).Reverse().ToArray())); pos += len; }
            for (int i = 0; i < 8; i++) { sb.Append(g[pos + 1]); sb.Append(g[pos]); pos += 2; }
            return sb.ToString().ToUpperInvariant();
        }

        public static string RegDisplay(RegistryHive hive, RegistryView view, string sub)
        {
            string root = hive == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER";
            if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 && Environment.Is64BitOperatingSystem
                && sub.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase) && !sub.StartsWith(@"SOFTWARE\Classes", StringComparison.OrdinalIgnoreCase))
                sub = @"SOFTWARE\WOW6432Node\" + sub.Substring(9);
            return root + "\\" + sub;
        }

        // ------------------------------------------------------------------ safety

        static bool IsSameOrUnder(string path, string folder)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return false;
            string p = path.Trim('"').TrimEnd('\\'), f = folder.TrimEnd('\\');
            return p.Equals(f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static List<string> _protected;

        /// <summary>System folders and well-known roots (and anything above them) are never deleted.</summary>
        public static bool IsProtectedPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            string p = path.TrimEnd('\\');
            if (p.Length <= 3) return true; // drive roots
            if (_protected == null)
            {
                var sf = new[]
                {
                    Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86,
                    Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                    Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
                    Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.DesktopDirectory,
                    Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyMusic,
                    Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.StartMenu,
                    Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
                    Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup, Environment.SpecialFolder.Fonts,
                };
                var list = sf.Select(f => { try { return Environment.GetFolderPath(f); } catch { return null; } }).Where(x => !string.IsNullOrEmpty(x)).ToList();
                list.Add(System.IO.Path.Combine(Util.LocalAppData, "Programs"));
                list.Add(System.IO.Path.Combine(Util.LocalAppData, "Packages"));
                list.Add(System.IO.Path.Combine(Util.LocalAppData, "Temp"));
                list.Add(System.IO.Path.Combine(Util.UserProfile, @"AppData\LocalLow"));
                list.Add(System.IO.Path.Combine(Util.UserProfile, "Downloads"));
                list.Add(System.IO.Path.Combine(Util.ProgramData, @"Microsoft"));
                list.Add(System.IO.Path.Combine(Util.RoamingAppData, @"Microsoft"));
                list.Add(System.IO.Path.Combine(Util.LocalAppData, @"Microsoft"));
                list.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"));
                list.Add(System.IO.Path.Combine(System.IO.Path.GetPathRoot(Util.WinDir), "Users"));
                string od = Util.Env("OneDrive");
                if (od.Length > 0) list.Add(od);
                _protected = list.Select(x => x.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            foreach (string q in _protected)
            {
                if (p.Equals(q, StringComparison.OrdinalIgnoreCase)) return true;          // the folder itself
                if (q.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) return true; // an ancestor of it
            }
            if (p.StartsWith(Util.WinDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true; // inside Windows
            return false;
        }

        static readonly string[] ProtectedKeys =
        {
            @"SOFTWARE", @"SOFTWARE\Microsoft", @"SOFTWARE\Classes", @"SOFTWARE\Policies", @"SOFTWARE\WOW6432Node", @"SOFTWARE\Clients",
            @"SOFTWARE\RegisteredApplications", @"SOFTWARE\Microsoft\Windows", @"SOFTWARE\Microsoft\Windows\CurrentVersion",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", @"SOFTWARE\Classes\Installer\Products", @"SYSTEM",
        };

        static bool IsSafeRegistryKey(string sub)
        {
            if (string.IsNullOrEmpty(sub)) return false;
            string s = sub.TrimEnd('\\');
            if (s.Split('\\').Length < 2) return false;
            foreach (string k in ProtectedKeys) if (s.Equals(k, StringComparison.OrdinalIgnoreCase)) return false;
            string second = s.Split('\\')[1];
            return !Generic.Contains(second) || s.Split('\\').Length > 2;
        }

        // ------------------------------------------------------------------ removal

        public static string BackupRoot { get { return System.IO.Path.Combine(Util.LocalAppData, @"StorageBuddy\Registry backups"); } }

        public static RemovalReport Remove(string appName, List<Leftover> items, bool recycle, Action<string> status)
        {
            var report = new RemovalReport();

            // 1) back up every registry key/value first
            var regItems = items.Where(i => i.Kind == LeftoverKind.RegistryKey || i.Kind == LeftoverKind.RegistryValue).ToList();
            if (regItems.Count > 0)
            {
                string safe = new string(appName.Select(ch => System.IO.Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
                report.BackupFolder = System.IO.Path.Combine(BackupRoot, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + " " + safe);
                Directory.CreateDirectory(report.BackupFolder);
                int n = 0;
                foreach (var it in regItems)
                {
                    status("Backing up " + it.Path);
                    string file = System.IO.Path.Combine(report.BackupFolder, (++n).ToString("00") + ".reg");
                    if (!RegExport(it, file))
                    {
                        // without a backup the item is left alone
                        report.Failed.Add(it.Path + " (backup failed, not deleted)");
                        it.Checked = false;
                    }
                }
            }

            // 2) services
            foreach (var it in items.Where(i => i.Kind == LeftoverKind.Service && i.Checked))
            {
                status("Removing service " + it.ValueName);
                RunHidden("sc.exe", "stop \"" + it.ValueName + "\"");
                if (RunHidden("sc.exe", "delete \"" + it.ValueName + "\"") == 0) report.Removed++;
                else report.Failed.Add(it.Path + (Util.IsAdmin ? "" : " (needs administrator)"));
            }

            // 3) files and folders
            foreach (var it in items.Where(i => (i.Kind == LeftoverKind.Folder || i.Kind == LeftoverKind.File) && i.Checked))
            {
                if (IsProtectedPath(it.Path)) { report.Failed.Add(it.Path + " (protected)"); continue; }
                status("Removing " + it.Path);
                bool ok = it.Kind == LeftoverKind.Folder ? DeleteFolder(it.Path, recycle, report) : DeleteFile(it.Path, recycle, report);
                if (ok) { report.Removed++; if (it.Size > 0) report.BytesFreed += it.Size; }
            }

            // 4) registry
            foreach (var it in regItems.Where(i => i.Checked))
            {
                status("Removing " + it.Path);
                try
                {
                    using (var b = RegistryKey.OpenBaseKey(it.Hive, it.View))
                    {
                        if (it.Kind == LeftoverKind.RegistryKey)
                        {
                            if (!IsSafeRegistryKey(it.SubKey)) { report.Failed.Add(it.Path + " (protected)"); continue; }
                            b.DeleteSubKeyTree(it.SubKey, false);
                        }
                        else
                        {
                            using (var k = b.OpenSubKey(it.SubKey, true))
                                if (k != null) k.DeleteValue(it.ValueName, false);
                        }
                    }
                    report.Removed++;
                }
                catch (UnauthorizedAccessException) { report.Failed.Add(it.Path + " (needs administrator)"); }
                catch (System.Security.SecurityException) { report.Failed.Add(it.Path + " (needs administrator)"); }
                catch (Exception ex) { report.Failed.Add(it.Path + " (" + ex.Message + ")"); }
            }
            return report;
        }

        static bool RegExport(Leftover it, string file)
        {
            string root = it.Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
            string args = "export \"" + root + "\\" + it.SubKey + "\" \"" + file + "\" /y";
            if (it.Hive == RegistryHive.LocalMachine && Environment.Is64BitOperatingSystem)
                args += it.View == RegistryView.Registry32 ? " /reg:32" : " /reg:64";
            return RunHidden("reg.exe", args) == 0 && File.Exists(file);
        }

        static int RunHidden(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(30000);
                    return p.HasExited ? p.ExitCode : -1;
                }
            }
            catch { return -1; }
        }

        static bool DeleteFile(string path, bool recycle, RemovalReport report)
        {
            try
            {
                if (recycle)
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                else
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
                if (!File.Exists(path)) return true;
            }
            catch { }
            return ScheduleOrFail(path, report);
        }

        static bool DeleteFolder(string path, bool recycle, RemovalReport report)
        {
            if (recycle)
            {
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                }
                catch { }
                if (!Directory.Exists(path)) return true;
                // fall through: remove what's left permanently (files the shell couldn't move)
            }
            int failed = 0;
            DeleteTree(path, ref failed);
            if (!Directory.Exists(path)) return true;
            return ScheduleOrFail(path, report);
        }

        static void DeleteTree(string dir, ref int failed)
        {
            Native.WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileExW(Native.SearchPattern(dir, "*"), Native.FindExInfoBasic, out fd, Native.FindExSearchNameMatch, IntPtr.Zero, 0);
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
                        if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0)
                        {
                            // links are removed as links, never followed
                            if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0) { if (!Native.RemoveDirectoryW(Native.LongPath(full))) failed++; }
                            else subs.Add(full);
                        }
                        else
                        {
                            string lp = Native.LongPath(full);
                            if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_READONLY) != 0) Native.SetFileAttributesW(lp, Native.FILE_ATTRIBUTE_NORMAL);
                            if (!Native.DeleteFileW(lp)) failed++;
                        }
                    } while (Native.FindNextFileW(h, out fd));
                }
                finally { Native.FindClose(h); }
                foreach (string s in subs) DeleteTree(s, ref failed);
            }
            Native.SetFileAttributesW(Native.LongPath(dir), Native.FILE_ATTRIBUTE_NORMAL);
            if (!Native.RemoveDirectoryW(Native.LongPath(dir))) failed++;
        }

        /// <summary>Files in use: with admin rights Windows can remove them at the next restart.</summary>
        static bool ScheduleOrFail(string path, RemovalReport report)
        {
            if (Util.IsAdmin)
            {
                bool any = false;
                try
                {
                    if (Directory.Exists(path))
                    {
                        foreach (string f in SafeEnum(path, true)) any |= Native.MoveFileExW(f, null, Native.MOVEFILE_DELAY_UNTIL_REBOOT);
                        foreach (string d in SafeEnum(path, false).OrderByDescending(x => x.Length)) any |= Native.MoveFileExW(d, null, Native.MOVEFILE_DELAY_UNTIL_REBOOT);
                        any |= Native.MoveFileExW(path, null, Native.MOVEFILE_DELAY_UNTIL_REBOOT); // also covers a locked, empty folder
                    }
                    else any = Native.MoveFileExW(path, null, Native.MOVEFILE_DELAY_UNTIL_REBOOT);
                }
                catch { }
                if (any) { report.ScheduledForReboot++; return true; }
            }
            report.Failed.Add(path + (Util.IsAdmin ? " (in use)" : " (in use or needs administrator)"));
            return false;
        }

        static IEnumerable<string> SafeEnum(string dir, bool files)
        {
            try { return files ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories) : Directory.GetDirectories(dir, "*", SearchOption.AllDirectories); }
            catch { return new string[0]; }
        }

        /// <summary>Processes running from inside the given folders.</summary>
        public static List<Process> ProcessesIn(IEnumerable<string> folders)
        {
            var list = new List<Process>();
            var fs = folders.Select(f => f.TrimEnd('\\') + "\\").ToList();
            if (fs.Count == 0) return list;
            foreach (var p in Process.GetProcesses())
            {
                string path = null;
                try { path = p.MainModule.FileName; } catch { }
                if (path != null && fs.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase))) list.Add(p);
                else p.Dispose();
            }
            return list;
        }
    }
}
