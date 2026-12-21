using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace StorageBuddy
{
    public sealed class DirNode
    {
        public string Name;
        public DirNode Parent;
        public List<DirNode> Children;   // sorted by size, descending; null when none
        public long Size;                // total bytes (recursive)
        public long Files;               // total files (recursive)
        public long Dirs;                // total sub-folders (recursive)
        public long OwnSize;             // bytes of files directly inside
        public long OwnFiles;            // files directly inside
        public bool Denied;              // could not be listed
        public bool IsLink;              // junction / symlink - not followed
        public bool IsVirtualRoot;       // "This PC" when scanning several drives
        public string RootPath;          // set on scan roots
        public DateTime Modified;

        public string FullPath
        {
            get
            {
                if (RootPath != null) return RootPath;
                if (Parent == null) return Name;
                return Native.Combine(Parent.FullPath, Name);
            }
        }

        public bool IsScanRoot { get { return RootPath != null && !IsVirtualRoot; } }

        /// <summary>Can be opened in the analyzer: anything scanned, also folders with only files (no sub-folders) or nothing at all.
        /// Links weren't followed and denied folders couldn't be listed, so there's nothing to show for those.</summary>
        public bool CanOpen { get { return !IsLink && !Denied; } }

        public string DisplayName
        {
            get { return RootPath != null && !IsVirtualRoot ? RootPath : Name; }
        }
    }

    public sealed class FileEntry
    {
        public string Path;
        public long Size;
        public DateTime Modified;
    }

    public sealed class ExtStat
    {
        public string Ext;
        public long Size;
        public long Count;
    }

    public sealed class ScanResult
    {
        public DirNode Root;
        public List<FileEntry> LargestFiles;
        public List<ExtStat> Extensions;
        public long DeniedCount;
        public TimeSpan Elapsed;
        public bool Cancelled;
    }

    public sealed class Scanner
    {
        public const int TopFileCount = 1000;
        const int ParallelDepth = 3;

        // live progress (read from the UI thread)
        public long FilesScanned;
        public long DirsScanned;
        public long BytesScanned;
        public long DeniedCount;
        public volatile string CurrentPath = "";

        readonly CancellationToken _ct;
        readonly ParallelOptions _po;
        ThreadLocal<LocalStats> _local;

        sealed class LocalStats
        {
            public readonly Dictionary<string, ExtStat> Ext = new Dictionary<string, ExtStat>(StringComparer.OrdinalIgnoreCase);
            public readonly List<FileEntry> Top = new List<FileEntry>();
            public long TopMin;

            public void AddFile(string dir, string name, long size, DateTime modified)
            {
                string ext = ExtOf(name);
                ExtStat es;
                if (!Ext.TryGetValue(ext, out es)) { es = new ExtStat { Ext = ext }; Ext[ext] = es; }
                es.Size += size;
                es.Count++;

                if (size > TopMin || Top.Count < TopFileCount)
                {
                    Top.Add(new FileEntry { Path = Native.Combine(dir, name), Size = size, Modified = modified });
                    if (Top.Count >= TopFileCount * 2) Trim();
                }
            }

            public void Trim()
            {
                Top.Sort((a, b) => b.Size.CompareTo(a.Size));
                if (Top.Count > TopFileCount) Top.RemoveRange(TopFileCount, Top.Count - TopFileCount);
                if (Top.Count >= TopFileCount) TopMin = Top[Top.Count - 1].Size;
            }
        }

        internal static string ExtOf(string name)
        {
            int dot = name.LastIndexOf('.');
            if (dot <= 0 || dot == name.Length - 1) return "(none)";
            string e = name.Substring(dot).ToLowerInvariant();
            return e.Length > 12 ? "(other)" : e;
        }

        public Scanner(CancellationToken ct)
        {
            _ct = ct;
            _po = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Math.Min(Environment.ProcessorCount, 8)) };
        }

        /// <summary>Scans one or more roots. Several roots are grouped under a virtual "This PC" node.</summary>
        public ScanResult Scan(IList<string> roots)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _local = new ThreadLocal<LocalStats>(() => new LocalStats(), true);
            DirNode top;
            try
            {
                if (roots.Count == 1)
                {
                    top = new DirNode { Name = roots[0], RootPath = roots[0] };
                    ScanDir(top, roots[0], 0, _local.Value);
                }
                else
                {
                    top = new DirNode { Name = "This PC", RootPath = "This PC", IsVirtualRoot = true, Children = new List<DirNode>() };
                    foreach (string r in roots)
                    {
                        if (_ct.IsCancellationRequested) break;
                        var n = new DirNode { Name = r, RootPath = r, Parent = top };
                        top.Children.Add(n);
                        ScanDir(n, r, 0, _local.Value);
                    }
                    foreach (var c in top.Children) { top.Size += c.Size; top.Files += c.Files; top.Dirs += 1 + c.Dirs; }
                    top.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
                }
            }
            catch (OperationCanceledException) { top = null; }

            var result = new ScanResult { Root = top, Cancelled = _ct.IsCancellationRequested, DeniedCount = DeniedCount };

            // merge per-thread stats
            var ext = new Dictionary<string, ExtStat>(StringComparer.OrdinalIgnoreCase);
            var files = new List<FileEntry>();
            foreach (var ls in _local.Values)
            {
                foreach (var kv in ls.Ext)
                {
                    ExtStat es;
                    if (!ext.TryGetValue(kv.Key, out es)) { es = new ExtStat { Ext = kv.Key }; ext[kv.Key] = es; }
                    es.Size += kv.Value.Size;
                    es.Count += kv.Value.Count;
                }
                files.AddRange(ls.Top);
            }
            _local.Dispose();
            files.Sort((a, b) => b.Size.CompareTo(a.Size));
            if (files.Count > TopFileCount) files.RemoveRange(TopFileCount, files.Count - TopFileCount);
            result.LargestFiles = files;
            result.Extensions = ext.Values.OrderByDescending(e => e.Size).ToList();
            result.Elapsed = sw.Elapsed;
            return result;
        }

        void ScanDir(DirNode node, string path, int depth, LocalStats local)
        {
            if (_ct.IsCancellationRequested) return;
            Interlocked.Increment(ref DirsScanned);
            CurrentPath = path;

            Native.WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileExW(Native.SearchPattern(path, "*"), Native.FindExInfoBasic, out fd,
                Native.FindExSearchNameMatch, IntPtr.Zero, Native.FIND_FIRST_EX_LARGE_FETCH);
            if (h == Native.INVALID_HANDLE_VALUE)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == Native.ERROR_ACCESS_DENIED) { node.Denied = true; Interlocked.Increment(ref DeniedCount); }
                return;
            }

            List<DirNode> subs = null;
            long ownSize = 0, ownFiles = 0;
            try
            {
                do
                {
                    string name = fd.cFileName;
                    if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0)
                    {
                        if (name == "." || name == "..") continue;
                        if (subs == null) subs = new List<DirNode>();
                        subs.Add(new DirNode
                        {
                            Name = name,
                            Parent = node,
                            IsLink = Native.IsNameSurrogate(ref fd),
                            Modified = Native.FileTime(fd.ftLastWriteTime),
                        });
                    }
                    else
                    {
                        long size = Native.IsCloudOnly(fd.dwFileAttributes) ? 0 : Native.FileSize(ref fd);
                        ownSize += size;
                        ownFiles++;
                        local.AddFile(path, name, size, Native.FileTime(fd.ftLastWriteTime));
                    }
                } while (Native.FindNextFileW(h, out fd));
            }
            finally { Native.FindClose(h); }

            node.OwnSize = ownSize;
            node.OwnFiles = ownFiles;
            Interlocked.Add(ref FilesScanned, ownFiles);
            Interlocked.Add(ref BytesScanned, ownSize);

            if (subs != null)
            {
                node.Children = subs;
                if (depth < ParallelDepth && subs.Count > 1)
                {
                    try
                    {
                        Parallel.ForEach(subs, _po, c =>
                        {
                            if (!c.IsLink) ScanDir(c, Native.Combine(path, c.Name), depth + 1, _local.Value);
                        });
                    }
                    catch (OperationCanceledException) { return; }
                    catch (AggregateException ae)
                    {
                        if (ae.InnerExceptions.All(e => e is OperationCanceledException)) return;
                        throw;
                    }
                }
                else
                {
                    foreach (var c in subs)
                    {
                        if (_ct.IsCancellationRequested) return;
                        if (!c.IsLink) ScanDir(c, Native.Combine(path, c.Name), depth + 1, local);
                    }
                }
            }

            long total = ownSize, files = ownFiles, dirs = 0;
            if (subs != null)
            {
                foreach (var c in subs) { total += c.Size; files += c.Files; dirs += 1 + c.Dirs; }
                subs.Sort((a, b) => b.Size.CompareTo(a.Size));
                subs.TrimExcess();
            }
            node.Size = total;
            node.Files = files;
            node.Dirs = dirs;
        }

        /// <summary>Quick recursive size of a folder (no tree kept). Returns -1 when the folder can't be read at all.</summary>
        public static long MeasureFolder(string path, CancellationToken ct)
        {
            long files;
            return MeasureFolder(path, ct, out files);
        }

        public static long MeasureFolder(string path, CancellationToken ct, out long fileCount)
        {
            long total = 0;
            fileCount = 0;
            bool any = false;
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) break;
                string dir = stack.Pop();
                Native.WIN32_FIND_DATA fd;
                IntPtr h = Native.FindFirstFileExW(Native.SearchPattern(dir, "*"), Native.FindExInfoBasic, out fd,
                    Native.FindExSearchNameMatch, IntPtr.Zero, Native.FIND_FIRST_EX_LARGE_FETCH);
                if (h == Native.INVALID_HANDLE_VALUE) continue;
                any = true;
                try
                {
                    do
                    {
                        string name = fd.cFileName;
                        if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0)
                        {
                            if (name == "." || name == "..") continue;
                            if (!Native.IsNameSurrogate(ref fd)) stack.Push(Native.Combine(dir, name));
                        }
                        else
                        {
                            if (!Native.IsCloudOnly(fd.dwFileAttributes)) total += Native.FileSize(ref fd);
                            fileCount++;
                        }
                    } while (Native.FindNextFileW(h, out fd));
                }
                finally { Native.FindClose(h); }
            }
            return any ? total : -1;
        }

        /// <summary>Size of a single file via its directory entry (works for locked files like pagefile.sys).</summary>
        public static long FileSizeOf(string path)
        {
            Native.WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileExW(Native.LongPath(path), Native.FindExInfoBasic, out fd,
                Native.FindExSearchNameMatch, IntPtr.Zero, 0);
            if (h == Native.INVALID_HANDLE_VALUE) return -1;
            Native.FindClose(h);
            if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0) return -1;
            return Native.FileSize(ref fd);
        }
    }
}
