using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace StorageBuddy
{
    /// <summary>One location to clean: files matching Pattern inside Dir.</summary>
    public sealed class CleanPath
    {
        public string Dir;
        public string Pattern = "*";
        public bool Recursive = true;
        public CleanPath(string dir) { Dir = dir; }
        public CleanPath(string dir, string pattern, bool recursive) { Dir = dir; Pattern = pattern; Recursive = recursive; }
    }

    public sealed class CleanTarget
    {
        public string Id;
        public string Name;
        public string Group;
        public string Description;
        public bool NeedsAdmin;
        public bool DefaultOn;
        public bool UseAgeFilter;           // skip recently modified files (temp folders)
        public bool IsRecycleBin;
        public string[] Processes;          // apps that should be closed first
        public Func<List<CleanPath>> Resolve;

        // results
        public long Bytes;
        public long Files;
        public bool Analyzed;
        public bool Present;
        public string RunningApp;
    }

    public sealed class CleanStats
    {
        public long Bytes;
        public long Files;
        public long Failed;
    }

    internal static class Cleaner
    {
        public static List<CleanTarget> BuildTargets()
        {
            string local = Util.LocalAppData, roaming = Util.RoamingAppData, win = Util.WinDir, pd = Util.ProgramData, home = Util.UserProfile;
            var t = new List<CleanTarget>();

            // ---------------- Windows
            t.Add(new CleanTarget
            {
                Id = "usertemp", Group = "Windows", Name = "Temporary files (your account)", DefaultOn = true, UseAgeFilter = true,
                Description = "Leftovers from installers and apps in %TEMP%.",
                Resolve = () => Paths(Path.GetTempPath())
            });
            t.Add(new CleanTarget
            {
                Id = "wintemp", Group = "Windows", Name = "Windows temporary files", DefaultOn = true, UseAgeFilter = true, NeedsAdmin = true,
                Description = "System-wide temp folder (C:\\Windows\\Temp).",
                Resolve = () => Paths(Path.Combine(win, "Temp"))
            });
            t.Add(new CleanTarget
            {
                Id = "wu", Group = "Windows", Name = "Windows Update download cache", DefaultOn = true, NeedsAdmin = true,
                Description = "Update packages that were already installed. Windows re-downloads anything it still needs.",
                Resolve = () => Paths(Path.Combine(win, @"SoftwareDistribution\Download"))
            });
            t.Add(new CleanTarget
            {
                Id = "do", Group = "Windows", Name = "Delivery Optimization files", DefaultOn = true, NeedsAdmin = true,
                Description = "Update pieces cached to share with other PCs.",
                Resolve = () => Paths(Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"))
            });
            t.Add(new CleanTarget
            {
                Id = "wer", Group = "Windows", Name = "Windows error reports", DefaultOn = true,
                Description = "Diagnostic reports already sent (or queued) to Microsoft.",
                Resolve = () => Paths(Path.Combine(pd, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(pd, @"Microsoft\Windows\WER\ReportQueue"),
                                      Path.Combine(pd, @"Microsoft\Windows\WER\Temp"), Path.Combine(local, @"Microsoft\Windows\WER"))
            });
            t.Add(new CleanTarget
            {
                Id = "dumps", Group = "Windows", Name = "Crash dumps", DefaultOn = true,
                Description = "Memory dumps written when apps or Windows crashed. Only useful for debugging.",
                Resolve = () =>
                {
                    var l = Paths(Path.Combine(local, "CrashDumps"), Path.Combine(win, "Minidump"), Path.Combine(win, "LiveKernelReports"));
                    l.Add(new CleanPath(win, "MEMORY.DMP", false));
                    return l;
                }
            });
            t.Add(new CleanTarget
            {
                Id = "inet", Group = "Windows", Name = "Internet cache (legacy)", DefaultOn = true,
                Description = "Web cache used by Windows components and older apps (INetCache).",
                Resolve = () => Paths(Path.Combine(local, @"Microsoft\Windows\INetCache"))
            });
            t.Add(new CleanTarget
            {
                Id = "thumbs", Group = "Windows", Name = "Thumbnail cache", DefaultOn = false,
                Description = "Explorer rebuilds thumbnails when needed (folders may load slower at first).",
                Resolve = () => new List<CleanPath> { new CleanPath(Path.Combine(local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db", false) }
            });
            t.Add(new CleanTarget
            {
                Id = "shader", Group = "Windows", Name = "DirectX & GPU shader caches", DefaultOn = false,
                Description = "Rebuilt automatically; games may stutter briefly on next launch.",
                Resolve = () => Paths(Path.Combine(local, "D3DSCache"), Path.Combine(local, @"NVIDIA\DXCache"), Path.Combine(local, @"NVIDIA\GLCache"),
                                      Path.Combine(local, @"NVIDIA Corporation\NV_Cache"), Path.Combine(local, @"AMD\DxCache"), Path.Combine(local, @"AMD\DxcCache"),
                                      Path.Combine(local, @"AMD\GLCache"), Path.Combine(local, @"AMD\VkCache"), Path.Combine(local, @"Intel\ShaderCache"))
            });
            t.Add(new CleanTarget
            {
                Id = "recycle", Group = "Windows", Name = "Recycle Bin", DefaultOn = false, IsRecycleBin = true,
                Description = "Permanently removes everything in the Recycle Bin on all drives.",
                Resolve = () => new List<CleanPath>()
            });

            // ---------------- Browsers (cache only - never cookies, history, passwords)
            AddChromium(t, "chrome", "Google Chrome", Path.Combine(local, @"Google\Chrome\User Data"), new[] { "chrome" });
            AddChromium(t, "edge", "Microsoft Edge", Path.Combine(local, @"Microsoft\Edge\User Data"), new[] { "msedge" });
            AddChromium(t, "brave", "Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), new[] { "brave" });
            AddChromium(t, "vivaldi", "Vivaldi", Path.Combine(local, @"Vivaldi\User Data"), new[] { "vivaldi" });
            AddChromium(t, "opera", "Opera", Path.Combine(roaming, @"Opera Software\Opera Stable"), new[] { "opera" }, Path.Combine(local, @"Opera Software\Opera Stable"));
            AddChromium(t, "operagx", "Opera GX", Path.Combine(roaming, @"Opera Software\Opera GX Stable"), new[] { "opera" }, Path.Combine(local, @"Opera Software\Opera GX Stable"));
            t.Add(new CleanTarget
            {
                Id = "firefox", Group = "Browsers", Name = "Mozilla Firefox cache", DefaultOn = true, Processes = new[] { "firefox" },
                Description = "Cached web pages and images. Logins, history and bookmarks are kept.",
                Resolve = () =>
                {
                    var l = new List<CleanPath>();
                    string profiles = Path.Combine(local, @"Mozilla\Firefox\Profiles");
                    foreach (string p in SafeDirs(profiles))
                    {
                        l.Add(new CleanPath(Path.Combine(p, "cache2")));
                        l.Add(new CleanPath(Path.Combine(p, "startupCache")));
                        l.Add(new CleanPath(Path.Combine(p, "thumbnails")));
                    }
                    return l;
                }
            });

            // ---------------- Apps
            t.Add(Electron("discord", "Discord cache", Path.Combine(roaming, "discord"), new[] { "Discord" }));
            t.Add(Electron("slack", "Slack cache", Path.Combine(roaming, "Slack"), new[] { "slack" }));
            t.Add(Electron("teamsclassic", "Microsoft Teams (classic) cache", Path.Combine(roaming, @"Microsoft\Teams"), new[] { "Teams" }));
            t.Add(Electron("teams", "Microsoft Teams cache", Path.Combine(local, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default"), new[] { "ms-teams" }));
            t.Add(new CleanTarget
            {
                Id = "vscode", Group = "Apps", Name = "Visual Studio Code cache", DefaultOn = true, Processes = new[] { "Code" },
                Description = "Editor caches and downloaded extension packages. Settings and extensions are kept.",
                Resolve = () =>
                {
                    string c = Path.Combine(roaming, "Code");
                    return Paths(Path.Combine(c, "Cache"), Path.Combine(c, "CachedData"), Path.Combine(c, "Code Cache"), Path.Combine(c, "GPUCache"),
                                 Path.Combine(c, "CachedExtensionVSIXs"), Path.Combine(c, "Service Worker\\CacheStorage"));
                }
            });
            t.Add(new CleanTarget
            {
                Id = "spotify", Group = "Apps", Name = "Spotify streaming cache", DefaultOn = true, Processes = new[] { "Spotify" },
                Description = "Cached songs (not your downloaded playlists).",
                Resolve = () => Paths(Path.Combine(local, @"Spotify\Data"), Path.Combine(local, @"Spotify\Browser\Cache"),
                                      Path.Combine(local, @"Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\LocalCache\Spotify\Data"))
            });
            t.Add(new CleanTarget
            {
                Id = "steam", Group = "Apps", Name = "Steam web browser cache", DefaultOn = true, Processes = new[] { "steam", "steamwebhelper" },
                Description = "Cache of the Steam store/community pages. Games are not touched.",
                Resolve = () => Paths(Path.Combine(local, @"Steam\htmlcache"))
            });

            // ---------------- Developer (off by default; all re-downloadable)
            t.Add(Dev("npm", "npm cache", "Packages npm re-downloads on demand.", Path.Combine(local, @"npm-cache\_cacache")));
            t.Add(Dev("yarn", "Yarn cache", "Packages Yarn re-downloads on demand.", Path.Combine(local, @"Yarn\Cache")));
            t.Add(Dev("pnpm", "pnpm store", "Packages pnpm re-downloads on demand (projects must re-install).", Path.Combine(local, @"pnpm\store")));
            t.Add(Dev("pip", "pip cache", "Downloaded Python wheels.", Path.Combine(local, @"pip\Cache")));
            t.Add(Dev("nuget", "NuGet HTTP cache", "Downloaded .nupkg files (the global packages folder is kept).", Path.Combine(local, @"NuGet\v3-cache"), Path.Combine(local, @"NuGet\plugins-cache")));
            t.Add(Dev("gobuild", "Go build cache", "Compiled build artifacts; rebuilt as needed.", Path.Combine(local, "go-build")));
            t.Add(Dev("cargo", "Cargo download cache", "Downloaded crate archives (sources are kept).", Path.Combine(home, @".cargo\registry\cache")));

            return t;
        }

        static void AddChromium(List<CleanTarget> t, string id, string name, string userData, string[] procs, string extraCacheRoot = null)
        {
            t.Add(new CleanTarget
            {
                Id = id, Group = "Browsers", Name = name + " cache", DefaultOn = true, Processes = procs,
                Description = "Cached web pages, images and scripts. Logins, history, bookmarks and passwords are kept.",
                Resolve = () =>
                {
                    var l = new List<CleanPath>();
                    var roots = new List<string> { userData };
                    if (extraCacheRoot != null) roots.Add(extraCacheRoot);
                    foreach (string root in roots)
                    {
                        if (!Directory.Exists(root)) continue;
                        // the root itself (Opera) and each profile folder
                        var profiles = new List<string> { root };
                        profiles.AddRange(SafeDirs(root).Where(p =>
                        {
                            string n = Path.GetFileName(p);
                            return n == "Default" || n.StartsWith("Profile ") || n == "Guest Profile" || n == "System Profile";
                        }));
                        foreach (string p in profiles)
                        {
                            foreach (string sub in new[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache" })
                                l.Add(new CleanPath(Path.Combine(p, sub)));
                        }
                        l.Add(new CleanPath(Path.Combine(root, "ShaderCache")));
                        l.Add(new CleanPath(Path.Combine(root, "GrShaderCache")));
                        l.Add(new CleanPath(Path.Combine(root, "GraphiteDawnCache")));
                    }
                    return l;
                }
            });
        }

        static CleanTarget Electron(string id, string name, string root, string[] procs)
        {
            return new CleanTarget
            {
                Id = id, Group = "Apps", Name = name, DefaultOn = true, Processes = procs,
                Description = "Web caches of the app. You stay signed in.",
                Resolve = () => Paths(Path.Combine(root, "Cache"), Path.Combine(root, "Code Cache"), Path.Combine(root, "GPUCache"),
                                      Path.Combine(root, "DawnCache"), Path.Combine(root, "DawnGraphiteCache"))
            };
        }

        static CleanTarget Dev(string id, string name, string desc, params string[] dirs)
        {
            return new CleanTarget { Id = id, Group = "Developer", Name = name, Description = desc, DefaultOn = false, Resolve = () => Paths(dirs) };
        }

        static List<CleanPath> Paths(params string[] dirs)
        {
            return dirs.Where(d => !string.IsNullOrEmpty(d)).Select(d => new CleanPath(d.TrimEnd('\\'))).ToList();
        }

        static IEnumerable<string> SafeDirs(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : new string[0]; }
            catch { return new string[0]; }
        }

        public static string FindRunning(CleanTarget t)
        {
            if (t.Processes == null) return null;
            foreach (string p in t.Processes)
            {
                try
                {
                    var procs = Process.GetProcessesByName(p);
                    bool any = procs.Length > 0;
                    foreach (var x in procs) x.Dispose();
                    if (any) return p;
                }
                catch { }
            }
            return null;
        }

        /// <summary>Measures (dryRun) or deletes the target's files.</summary>
        public static CleanStats Run(CleanTarget t, bool dryRun, bool ageFilter, CancellationToken ct)
        {
            var stats = new CleanStats();
            if (t.IsRecycleBin)
            {
                var info = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(Native.SHQUERYRBINFO)) };
                if (Native.SHQueryRecycleBinW(null, ref info) == 0) { stats.Bytes = info.i64Size; stats.Files = info.i64NumItems; }
                if (!dryRun && stats.Files > 0)
                {
                    int hr = Native.SHEmptyRecycleBinW(IntPtr.Zero, null, Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND);
                    if (hr != 0) { stats.Failed = stats.Files; stats.Bytes = 0; stats.Files = 0; }
                }
                return stats;
            }

            DateTime cutoff = (ageFilter && t.UseAgeFilter) ? DateTime.Now.AddHours(-24) : DateTime.MaxValue;
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cp in t.Resolve())
            {
                if (ct.IsCancellationRequested) break;
                if (!done.Add(cp.Dir + "|" + cp.Pattern)) continue;
                if (!IsSafeRoot(cp.Dir)) continue;
                bool exists;
                try { exists = Directory.Exists(cp.Dir); } catch { exists = false; }
                if (!exists) continue;
                ProcessDir(cp.Dir, cp.Pattern, cp.Recursive, cutoff, dryRun, true, stats, ct);
            }
            return stats;
        }

        /// <summary>Guards against ever cleaning a drive root or an important folder by mistake.</summary>
        static bool IsSafeRoot(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            string d = dir.TrimEnd('\\');
            if (d.Length <= 3) return false;
            string[] forbidden =
            {
                Util.WinDir, Util.UserProfile, Util.LocalAppData, Util.RoamingAppData, Util.ProgramData,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            foreach (var f in forbidden)
                if (!string.IsNullOrEmpty(f) && string.Equals(d, f.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }

        // returns true when the directory ended up empty
        static bool ProcessDir(string dir, string pattern, bool recursive, DateTime cutoff, bool dryRun, bool isRoot, CleanStats stats, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return false;
            Native.WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileExW(Native.SearchPattern(dir, pattern == "*" ? "*" : pattern), Native.FindExInfoBasic, out fd,
                Native.FindExSearchNameMatch, IntPtr.Zero, Native.FIND_FIRST_EX_LARGE_FETCH);
            if (h == Native.INVALID_HANDLE_VALUE) return false;

            bool empty = true;
            var subdirs = new List<string>();
            try
            {
                do
                {
                    string name = fd.cFileName;
                    string full = Native.Combine(dir, name);
                    if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0)
                    {
                        if (name == "." || name == "..") continue;
                        if (!recursive || Native.IsNameSurrogate(ref fd) || (fd.dwFileAttributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                        {
                            empty = false; // never follow or remove links
                            continue;
                        }
                        subdirs.Add(full);
                        continue;
                    }

                    long size = Native.FileSize(ref fd);
                    DateTime modified = Native.FileTime(fd.ftLastWriteTime);
                    if (cutoff != DateTime.MaxValue && modified > cutoff) { empty = false; continue; }

                    if (dryRun)
                    {
                        stats.Bytes += size;
                        stats.Files++;
                        empty = false;
                    }
                    else
                    {
                        string lp = Native.LongPath(full);
                        if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_READONLY) != 0)
                            Native.SetFileAttributesW(lp, Native.FILE_ATTRIBUTE_NORMAL);
                        if (Native.DeleteFileW(lp)) { stats.Bytes += size; stats.Files++; }
                        else { stats.Failed++; empty = false; }
                    }
                } while (Native.FindNextFileW(h, out fd));
            }
            finally { Native.FindClose(h); }

            foreach (string sub in subdirs)
            {
                if (ct.IsCancellationRequested) return false;
                bool subEmpty = ProcessDir(sub, "*", true, cutoff, dryRun, false, stats, ct);
                if (subEmpty && !dryRun)
                {
                    if (!Native.RemoveDirectoryW(Native.LongPath(sub))) empty = false;
                }
                else empty = false;
            }
            return empty && !isRoot;
        }
    }
}
