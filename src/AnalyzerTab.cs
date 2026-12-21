using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StorageBuddy
{
    public sealed class AnalyzerTab : UserControl
    {
        sealed class Target
        {
            public string Text;
            public List<string> Roots;
            public bool PickFolder;
            public long ExpectedBytes;
            public override string ToString() { return Text; }
        }

        sealed class Row
        {
            public DirNode Node;   // null for pseudo rows
            public string Name;
            public long Size;
            public long Files;
            public long Dirs;
            public DateTime Modified;
            public int Kind;       // 0 folder, 1 loose-files group, 2 unaccounted, 3 single file
            public bool Recycled;  // the "moved to the Recycle Bin" row
            public string Path;
        }

        sealed class DelTarget
        {
            public string Path;
            public DirNode Node;     // folders
            public FileEntry File;   // files from "Largest files"
            public long Size;
            public bool IsDir { get { return Node != null; } }
        }

        readonly ComboBox _target;
        readonly Button _scan, _cancel, _up;
        readonly ProgressBar _progress;
        readonly Label _status, _crumb, _summary;
        readonly TreeView _tree;
        readonly BarListView _contents;
        readonly TreemapView _treemap;
        readonly BarListView _files;
        readonly BarListView _types;
        readonly System.Windows.Forms.Timer _timer;
        readonly ContextMenuStrip _menu;

        CancellationTokenSource _cts;
        Scanner _scanner;
        long _expected;
        ScanResult _result;
        DirNode _current;
        List<Row> _rows = new List<Row>();
        int _sortCol = 1;
        bool _sortDesc = true;
        bool _syncing;
        Dictionary<string, DriveData> _drives = new Dictionary<string, DriveData>(StringComparer.OrdinalIgnoreCase);
        string _menuPath;
        List<DelTarget> _menuTargets = new List<DelTarget>();
        readonly ToolStripMenuItem _miDelete, _miDeletePerm;
        readonly Dictionary<string, long> _recycled = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        bool _typesStale;
        bool _showFiles;
        readonly CheckBox _showFilesBox;
        readonly ToolStripItem _miOpen, _miOpenWith, _miOpenSep, _miOpenExplorer;
        readonly ToolStripMenuItem _miQuickLook;
        Control _menuSource;
        QuickLookWindow _ql;
        Control _qlSource;

        public AnalyzerTab()
        {
            BackColor = Theme.Window;
            Dock = DockStyle.Fill;

            // ---- toolbar
            var bar = new ToolBar();
            bar.AddLabel("Scan:");
            _target = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Util.S(330), Margin = new Padding(0, Util.S(2), Util.S(8), 0) };
            _target.SelectedIndexChanged += OnTargetChanged;
            bar.Controls.Add(_target);
            _scan = Theme.MakeButton("Scan", true);
            _scan.Click += delegate { StartSelected(); };
            bar.Controls.Add(_scan);
            _cancel = Theme.MakeButton("Cancel", false);
            _cancel.Enabled = false;
            _cancel.Click += delegate { if (_cts != null) _cts.Cancel(); };
            bar.Controls.Add(_cancel);
            _progress = new ProgressBar { Width = Util.S(160), Height = Util.S(14), Margin = new Padding(Util.S(4), Util.S(8), Util.S(10), 0), Visible = false };
            bar.Controls.Add(_progress);
            _status = new Label { AutoSize = true, Margin = new Padding(0, Util.S(6), 0, 0), ForeColor = Theme.TextSecondary, Text = "Pick a drive or folder and press Scan." };
            bar.Controls.Add(_status);

            // ---- breadcrumb row
            var crumbRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, BackColor = Theme.Window, Padding = new Padding(Util.S(10), Util.S(6), Util.S(10), Util.S(6)) };
            crumbRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            crumbRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            crumbRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            crumbRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _up = Theme.MakeButton("↑ Up", false);
            _up.Enabled = false;
            _up.Click += delegate { if (_current != null && _current.Parent != null) Navigate(_current.Parent, true); };
            crumbRow.Controls.Add(_up, 0, 0);
            _crumb = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(Util.S(4), 0, 0, 0), Font = new Font(Font.FontFamily, Font.Size * 1.1f, FontStyle.Bold), ForeColor = Theme.TextPrimary, AutoEllipsis = true };
            crumbRow.Controls.Add(_crumb, 1, 0);
            _summary = new Label { AutoSize = true, Margin = new Padding(0, Util.S(7), 0, 0), ForeColor = Theme.TextSecondary };
            _showFilesBox = new CheckBox { Text = "List individual files", AutoSize = true, Margin = new Padding(Util.S(12), Util.S(5), Util.S(16), 0), ForeColor = Theme.TextPrimary };
            _showFilesBox.CheckedChanged += delegate { if (_showFiles != _showFilesBox.Checked) SetShowFiles(_showFilesBox.Checked); };
            crumbRow.Controls.Add(_showFilesBox, 2, 0);
            crumbRow.Controls.Add(_summary, 3, 0);
            // fixed height so the path column can shrink (with "...") instead of pushing the rest off-screen
            crumbRow.AutoSize = false;
            crumbRow.Height = _up.PreferredSize.Height + _up.Margin.Vertical + crumbRow.Padding.Vertical;
            crumbRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // ---- context menu
            _menu = new ContextMenuStrip();
            _miOpen = _menu.Items.Add("Open", null, delegate { Util.OpenFile(_menuPath); });
            ((ToolStripMenuItem)_miOpen).Font = new Font(_menu.Font, FontStyle.Bold);
            _miOpenWith = _menu.Items.Add("Open with...", null, delegate { Util.OpenWith(FindForm(), _menuPath); });
            _miQuickLook = new ToolStripMenuItem("Quick look", null, delegate { if (_menuSource != null) ToggleQuickLook(_menuSource); }) { ShortcutKeyDisplayString = "Space" };
            _menu.Items.Add(_miQuickLook);
            _miOpenSep = new ToolStripSeparator();
            _menu.Items.Add(_miOpenSep);
            _miOpenExplorer = _menu.Items.Add("Open in Explorer", null, delegate { Util.OpenInExplorer(_menuPath, false); });
            _menu.Items.Add("Show in Explorer (select)", null, delegate { Util.OpenInExplorer(_menuPath, true); });
            _menu.Items.Add("Copy path", null, delegate { Util.CopyText(_menuPath); });
            _menu.Items.Add(new ToolStripSeparator());
            _miDelete = new ToolStripMenuItem("Delete (Recycle Bin)", null, delegate { DeleteTargets(_menuTargets, false); }) { ShortcutKeyDisplayString = "Del" };
            _miDeletePerm = new ToolStripMenuItem("Delete permanently...", null, delegate { DeleteTargets(_menuTargets, true); }) { ShortcutKeyDisplayString = "Shift+Del" };
            _menu.Items.Add(_miDelete);
            _menu.Items.Add(_miDeletePerm);

            // ---- tree
            _tree = new TreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, ShowLines = false, FullRowSelect = true, ItemHeight = Util.S(22) };
            _tree.ImageList = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(ShellIcons.Size, ShellIcons.Size) };
            _tree.ImageList.Images.Add("blank", new Bitmap(ShellIcons.Size, ShellIcons.Size)); // index 0: nodes without an icon
            Util.ExplorerTheme(_tree);
            Util.DoubleBuffer(_tree);
            _tree.BeforeExpand += (s, e) => Populate(e.Node);
            _tree.AfterSelect += (s, e) =>
            {
                if (_syncing) return;
                var d = e.Node.Tag as DirNode;
                if (d != null) Navigate(d, false);
            };
            _tree.NodeMouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var d = e.Node.Tag as DirNode;
                if (d == null || d.IsVirtualRoot) return;
                _tree.SelectedNode = e.Node;
                ShowMenu(_tree, e.Location, d.FullPath, false, new List<DelTarget> { FromNode(d) });
            };
            _tree.AfterSelect += delegate { UpdateQuickLook(_tree); };
            _tree.KeyDown += (s, e) =>
            {
                if (QuickLookKey(_tree, e)) return;
                if (e.KeyCode != Keys.Delete || _tree.SelectedNode == null) return;
                var d = _tree.SelectedNode.Tag as DirNode;
                if (d == null || d.IsVirtualRoot) return;
                e.Handled = true;
                DeleteTargets(new List<DelTarget> { FromNode(d) }, e.Shift);
            };

            // ---- contents list (virtual)
            _contents = new BarListView { VirtualMode = true, BarColumn = 2 };
            _contents.Columns.Add("Name", Util.S(330));
            _contents.Columns.Add("Size", Util.S(90), HorizontalAlignment.Right);
            _contents.Columns.Add("Share of folder", Util.S(190));
            _contents.Columns.Add("Files", Util.S(90), HorizontalAlignment.Right);
            _contents.Columns.Add("Folders", Util.S(80), HorizontalAlignment.Right);
            _contents.Columns.Add("Modified", Util.S(130));
            _contents.RetrieveVirtualItem += OnRetrieveRow;
            _contents.IconFor = item =>
            {
                var r = item.Tag as Row;
                if (r == null) return null;
                switch (r.Kind)
                {
                    case 0: return ShellIcons.ForNode(r.Node);
                    case 2: return ShellIcons.Stock(r.Recycled ? ShellIcons.SIID_RECYCLERFULL : ShellIcons.SIID_LOCK);
                    case 3: return ShellIcons.ForFile(r.Path);
                    default: return null;
                }
            };
            _contents.BarFraction = item =>
            {
                var r = item.Tag as Row;
                return (r == null || _current == null || _current.Size <= 0) ? 0 : (double)r.Size / Math.Max(_current.Size, 1);
            };
            _contents.BarColor = item =>
            {
                var r = item.Tag as Row;
                return (r != null && r.Kind != 0) ? Theme.Other : Theme.Accent;
            };
            _contents.ColumnClick += (s, e) =>
            {
                if (_sortCol == e.Column) _sortDesc = !_sortDesc;
                else { _sortCol = e.Column; _sortDesc = e.Column != 0 && e.Column != 5 ? true : e.Column == 5; }
                SortRows();
                _contents.Invalidate();
            };
            _contents.DoubleClick += delegate { DrillSelected(); };
            _contents.SelectedIndexChanged += delegate { UpdateQuickLook(_contents); };
            _contents.KeyDown += (s, e) =>
            {
                if (QuickLookKey(_contents, e)) return;
                if (e.KeyCode == Keys.Enter) DrillSelected();
                else if (e.KeyCode == Keys.Back && _current != null && _current.Parent != null) Navigate(_current.Parent, true);
                else if (e.KeyCode == Keys.Delete) { e.Handled = true; DeleteTargets(ContentsTargets(), e.Shift); }
            };
            _contents.MouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var r = SelectedRow();
                if (r == null || r.Path == null) return;
                ShowMenu(_contents, e.Location, r.Path, r.Kind == 3, ContentsTargets());
            };

            // ---- treemap
            _treemap = new TreemapView { Dock = DockStyle.Fill };
            _treemap.NodeActivated += d => Navigate(d, true);
            _treemap.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var d = _treemap.NodeAt(e.Location);
                if (d == null || d.IsVirtualRoot) return;
                ShowMenu(_treemap, e.Location, d.FullPath, false, new List<DelTarget> { FromNode(d) });
            };

            // ---- largest files
            _files = new BarListView { BarColumn = 1 };
            _files.Columns.Add("File", Util.S(280));
            _files.Columns.Add("Size", Util.S(170));
            _files.Columns.Add("Folder", Util.S(420));
            _files.Columns.Add("Modified", Util.S(130));
            _files.IconFor = item => { var f = item.Tag as FileEntry; return f == null ? null : ShellIcons.ForFile(f.Path); };
            _files.BarFraction = item =>
            {
                var f = item.Tag as FileEntry;
                if (f == null || _result == null || _result.LargestFiles.Count == 0) return 0;
                return (double)f.Size / Math.Max(1, _result.LargestFiles[0].Size);
            };
            _files.MouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Right || _files.SelectedItems.Count == 0) return;
                ShowMenu(_files, e.Location, ((FileEntry)_files.SelectedItems[0].Tag).Path, true, FileTargets());
            };
            _files.SelectedIndexChanged += delegate { UpdateQuickLook(_files); };
            _files.KeyDown += (s, e) =>
            {
                if (QuickLookKey(_files, e)) return;
                if (e.KeyCode == Keys.Enter && _files.SelectedItems.Count > 0) { e.Handled = true; Util.OpenFile(((FileEntry)_files.SelectedItems[0].Tag).Path); return; }
                if (e.KeyCode != Keys.Delete) return;
                e.Handled = true;
                DeleteTargets(FileTargets(), e.Shift);
            };
            _files.DoubleClick += delegate
            {
                if (_files.SelectedItems.Count > 0) Util.OpenFile(((FileEntry)_files.SelectedItems[0].Tag).Path);
            };

            // ---- file types
            _types = new BarListView { BarColumn = 2 };
            _types.Columns.Add("Type", Util.S(140));
            _types.Columns.Add("Size", Util.S(100), HorizontalAlignment.Right);
            _types.Columns.Add("Share", Util.S(200));
            _types.Columns.Add("Files", Util.S(100), HorizontalAlignment.Right);
            _types.Columns.Add("Average size", Util.S(110), HorizontalAlignment.Right);
            _types.IconFor = item => { var es = item.Tag as ExtStat; return es == null ? null : ShellIcons.ForExtension(es.Ext); };
            _types.BarFraction = item =>
            {
                var es = item.Tag as ExtStat;
                if (es == null || _result == null || _result.Root == null || _result.Root.Size <= 0) return 0;
                return (double)es.Size / _result.Root.Size;
            };

            var views = new PageView(false) { BackColor = Theme.Surface };
            views.AddPage("Contents", _contents);
            views.AddPage("Treemap", _treemap);
            views.AddPage("Largest files", _files);
            views.AddPage("File types", _types);

            var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = Theme.Border, SplitterWidth = Util.S(4) };
            split.Panel1.BackColor = Theme.Surface;
            split.Panel2.BackColor = Theme.Window;
            split.Panel1.Controls.Add(_tree);
            split.Panel2.Controls.Add(views);
            split.FixedPanel = FixedPanel.Panel1;
            bool splitSet = false;
            split.SizeChanged += delegate
            {
                if (splitSet || split.Width < Util.S(700)) return;
                splitSet = true;
                try { split.SplitterDistance = Util.S(340); } catch { }
            };

            Controls.Add(split);
            Controls.Add(crumbRow);
            Controls.Add(bar);

            _timer = new System.Windows.Forms.Timer { Interval = 200 };
            _timer.Tick += OnTick;

            VisibleChanged += delegate { if (!Visible) CloseQuickLook(); };
        }

        // ------------------------------------------------------------------ targets

        public void SetDrives(List<DriveData> drives)
        {
            _drives = drives.ToDictionary(d => d.Root, StringComparer.OrdinalIgnoreCase);
            object prev = _target.SelectedItem;
            _target.Items.Clear();
            foreach (var d in drives)
                _target.Items.Add(new Target
                {
                    Text = d.Title + ":  " + Util.FormatSize(d.Used) + " used",
                    Roots = new List<string> { d.Root },
                    ExpectedBytes = d.Used
                });
            if (drives.Count > 1)
                _target.Items.Add(new Target
                {
                    Text = "All drives (" + drives.Count + "):  " + Util.FormatSize(drives.Sum(d => d.Used)) + " used",
                    Roots = drives.Select(d => d.Root).ToList(),
                    ExpectedBytes = drives.Sum(d => d.Used)
                });
            _target.Items.Add(new Target { Text = "Choose a folder...", PickFolder = true });
            if (_target.Items.Count > 0) _target.SelectedIndex = 0;
        }

        int _lastIndex;
        void OnTargetChanged(object sender, EventArgs e)
        {
            var t = _target.SelectedItem as Target;
            if (t != null && t.PickFolder && _cts == null)
            {
                using (var dlg = new FolderBrowserDialog { Description = "Choose a folder to analyze", ShowNewFolderButton = false })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                    {
                        var ft = new Target { Text = dlg.SelectedPath, Roots = new List<string> { dlg.SelectedPath } };
                        _target.Items.Insert(_target.Items.Count - 1, ft);
                        _target.SelectedItem = ft;
                    }
                    else if (_lastIndex < _target.Items.Count) _target.SelectedIndex = _lastIndex;
                }
                return;
            }
            _lastIndex = _target.SelectedIndex;
        }

        void StartSelected()
        {
            var t = _target.SelectedItem as Target;
            if (t == null || t.PickFolder) return;
            StartScan(t.Roots, t.ExpectedBytes);
        }

        public void ScanDrives(List<DriveData> drives)
        {
            if (drives.Count == 0) return;
            // reflect the choice in the combo box
            foreach (Target t in _target.Items)
            {
                if (t.Roots != null && t.Roots.Count == drives.Count && t.Roots.All(r => drives.Any(d => string.Equals(d.Root, r, StringComparison.OrdinalIgnoreCase))))
                {
                    _target.SelectedItem = t;
                    break;
                }
            }
            StartScan(drives.Select(d => d.Root).ToList(), drives.Sum(d => d.Used));
        }

        // ------------------------------------------------------------------ scanning

        public bool Busy { get { return _cts != null; } }

        async void StartScan(List<string> roots, long expected)
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            _scanner = new Scanner(_cts.Token);
            _expected = expected;

            _scan.Enabled = false;
            _target.Enabled = false;
            _cancel.Enabled = true;
            _progress.Visible = true;
            _progress.Style = expected > 0 ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
            _progress.Value = 0;
            _status.Text = "Starting...";
            _timer.Start();

            ScanResult res = null;
            Exception error = null;
            var scanner = _scanner;
            try { res = await Task.Run(() => scanner.Scan(roots)); }
            catch (Exception ex) { error = ex; }

            _timer.Stop();
            _progress.Visible = false;
            _scan.Enabled = true;
            _target.Enabled = true;
            _cancel.Enabled = false;
            _cts.Dispose();
            _cts = null;

            if (error != null) { _status.Text = "Scan failed: " + error.Message; return; }
            if (res == null || res.Cancelled || res.Root == null) { _status.Text = "Scan cancelled."; return; }

            ShowResult(res);
            string denied = res.DeniedCount > 0
                ? "   ·   " + Util.FormatCount(res.DeniedCount) + " folders couldn't be read" + (Util.IsAdmin ? "" : " (run as administrator for full results)")
                : "";
            _status.Text = "Scanned " + Util.FormatCount(res.Root.Files) + " files in " + Util.FormatCount(res.Root.Dirs) + " folders ("
                + Util.FormatSize(res.Root.Size) + ") in " + res.Elapsed.TotalSeconds.ToString("0.0") + " s" + denied;
        }

        void OnTick(object sender, EventArgs e)
        {
            var s = _scanner;
            if (s == null) return;
            long bytes = Interlocked.Read(ref s.BytesScanned);
            if (_expected > 0)
            {
                int pct = (int)Math.Min(99, bytes * 100 / Math.Max(1, _expected));
                if (pct > _progress.Value) _progress.Value = pct;
            }
            string path = s.CurrentPath ?? "";
            if (path.Length > 70) path = "..." + path.Substring(path.Length - 69);
            _status.Text = Util.FormatCount(Interlocked.Read(ref s.FilesScanned)) + " files  ·  " + Util.FormatSize(bytes) + "  ·  " + path;
        }

        // ------------------------------------------------------------------ results

        void ShowResult(ScanResult res)
        {
            _result = res;
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            var rootNode = MakeTreeNode(res.Root);
            _tree.Nodes.Add(rootNode);
            rootNode.Expand();
            _tree.EndUpdate();

            _recycled.Clear();
            _typesStale = false;
            FillFiles();
            FillTypes();
            Navigate(res.Root, true);
        }

        void FillFiles()
        {
            var res = _result;
            _files.BeginUpdate();
            _files.Items.Clear();
            foreach (var f in res.LargestFiles)
            {
                var it = new ListViewItem(Path.GetFileName(f.Path)) { Tag = f };
                it.SubItems.Add(Util.FormatSize(f.Size));
                it.SubItems.Add(Path.GetDirectoryName(f.Path));
                it.SubItems.Add(f.Modified == DateTime.MinValue ? "" : f.Modified.ToString("g"));
                _files.Items.Add(it);
            }
            _files.EndUpdate();
        }

        void FillTypes()
        {
            var res = _result;
            _types.BeginUpdate();
            _types.Items.Clear();
            foreach (var es in res.Extensions.Take(500))
            {
                var it = new ListViewItem(es.Ext) { Tag = es };
                it.SubItems.Add(Util.FormatSize(es.Size));
                it.SubItems.Add(Util.FormatPercent(res.Root.Size > 0 ? (double)es.Size / res.Root.Size : 0));
                it.SubItems.Add(Util.FormatCount(es.Count));
                it.SubItems.Add(Util.FormatSize(es.Count > 0 ? es.Size / es.Count : 0));
                _types.Items.Add(it);
            }
            _types.EndUpdate();
        }

        static string TreeText(DirNode d)
        {
            string s = d.DisplayName + "   " + Util.FormatSize(d.Size);
            if (d.IsLink) s = d.DisplayName + "   (link, not followed)";
            else if (d.Denied) s += "   (access denied)";
            return s;
        }

        TreeNode MakeTreeNode(DirNode d)
        {
            var tn = new TreeNode(TreeText(d)) { Tag = d };
            SetTreeIcon(tn, d);
            if (d.Denied || d.IsLink) tn.ForeColor = Theme.TextSecondary;
            if (d.Children != null && d.Children.Count > 0) tn.Nodes.Add(new TreeNode("..."));
            return tn;
        }

        void SetTreeIcon(TreeNode tn, DirNode d)
        {
            string key = d.IsVirtualRoot ? "pc" : d.IsScanRoot && d.RootPath.TrimEnd('\\').Length <= 2 ? "drive:" + d.RootPath : "folder";
            if (!_tree.ImageList.Images.ContainsKey(key))
            {
                var img = ShellIcons.ForNode(d);
                if (img == null) key = "blank";
                else _tree.ImageList.Images.Add(key, img);
            }
            tn.ImageKey = tn.SelectedImageKey = key;
        }

        const int MaxTreeChildren = 300;

        void Populate(TreeNode tn)
        {
            var d = tn.Tag as DirNode;
            if (d == null || d.Children == null) return;
            if (tn.Nodes.Count == 1 && tn.Nodes[0].Tag == null && tn.Nodes[0].Text == "...")
            {
                _tree.BeginUpdate();
                tn.Nodes.Clear();
                int n = 0;
                foreach (var c in d.Children)
                {
                    if (n++ >= MaxTreeChildren)
                    {
                        long rest = d.Children.Skip(MaxTreeChildren).Sum(x => x.Size);
                        tn.Nodes.Add(new TreeNode("... " + Util.FormatCount(d.Children.Count - MaxTreeChildren) + " smaller folders (" + Util.FormatSize(rest) + ")")
                        { ForeColor = Theme.TextSecondary, Tag = "more" });
                        break;
                    }
                    tn.Nodes.Add(MakeTreeNode(c));
                }
                _tree.EndUpdate();
            }
        }

        void Navigate(DirNode d, bool syncTree)
        {
            if (d == null) return;
            _current = d;
            _crumb.Text = d.IsVirtualRoot ? "This PC" : d.FullPath;
            _up.Enabled = d.Parent != null;
            _summary.Text = Util.FormatSize(d.Size) + "   ·   " + Util.FormatCount(d.Files) + " files   ·   " + Util.FormatCount(d.Dirs) + " folders";
            BuildRows(d);
            _treemap.Root = d;
            if (syncTree) SelectInTree(d);
        }

        void SelectInTree(DirNode d)
        {
            if (_tree.Nodes.Count == 0) return;
            var chain = new List<DirNode>();
            for (var x = d; x != null; x = x.Parent) chain.Insert(0, x);
            TreeNode tn = _tree.Nodes[0];
            if (tn.Tag != chain[0]) return;
            _syncing = true;
            try
            {
                for (int i = 1; i < chain.Count; i++)
                {
                    Populate(tn);
                    tn.Expand();
                    TreeNode next = null;
                    foreach (TreeNode c in tn.Nodes) if (c.Tag == chain[i]) { next = c; break; }
                    if (next == null) break;
                    tn = next;
                }
                _tree.SelectedNode = tn;
                tn.EnsureVisible();
            }
            finally { _syncing = false; }
        }

        void BuildRows(DirNode d)
        {
            var rows = new List<Row>();
            if (d.Children != null)
                foreach (var c in d.Children)
                    rows.Add(new Row
                    {
                        Node = c,
                        Name = c.DisplayName + (c.IsLink ? "  (link)" : c.Denied ? "  (access denied)" : ""),
                        Size = c.Size, Files = c.Files, Dirs = c.Dirs, Modified = c.Modified, Kind = 0, Path = c.FullPath
                    });
            if (d.OwnFiles > 0)
            {
                string count = Util.FormatCount(d.OwnFiles) + (d.OwnFiles == 1 ? " file" : " files") + " in this folder";
                rows.Add(new Row
                {
                    Name = _showFiles ? "⏷  " + count : "⏵  " + count + "   (double-click to list them)",
                    Size = d.OwnSize, Files = d.OwnFiles, Kind = 1, Path = d.IsVirtualRoot ? null : d.FullPath
                });
                if (_showFiles && !d.IsVirtualRoot) rows.AddRange(ListFiles(d.FullPath));
            }

            // drive roots: show what the scan couldn't see (system metadata, restricted folders, restore points)
            if (d.IsScanRoot)
            {
                DriveData dd;
                if (_drives.TryGetValue(d.RootPath, out dd))
                {
                    long recycled;
                    _recycled.TryGetValue(d.RootPath, out recycled);
                    if (recycled > 0)
                        rows.Add(new Row { Name = "[Moved to the Recycle Bin since the scan: freed once you empty it]", Size = recycled, Kind = 2, Recycled = true });
                    long gap = dd.Used - d.Size - recycled;
                    if (gap > 64L * 1024 * 1024)
                        rows.Add(new Row { Name = "[Not visible to the scan: system data, restricted folders, restore points]", Size = gap, Kind = 2 });
                }
            }
            _rows = rows;
            SortRows();
            _contents.VirtualListSize = 0;
            _contents.VirtualListSize = _rows.Count;
            _contents.Invalidate();
        }

        void SortRows()
        {
            Comparison<Row> cmp;
            switch (_sortCol)
            {
                case 0: cmp = (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
                case 3: cmp = (a, b) => a.Files.CompareTo(b.Files); break;
                case 4: cmp = (a, b) => a.Dirs.CompareTo(b.Dirs); break;
                case 5: cmp = (a, b) => a.Modified.CompareTo(b.Modified); break;
                default: cmp = (a, b) => a.Size.CompareTo(b.Size); break;
            }
            bool desc = _sortDesc;
            _rows.Sort((a, b) =>
            {
                // folders, then the files group with its files, then the "not visible" row
                if (a.Kind != b.Kind) return KindOrder(a.Kind).CompareTo(KindOrder(b.Kind));
                int r = cmp(a, b);
                return desc ? -r : r;
            });
        }

        static int KindOrder(int kind)
        {
            switch (kind) { case 0: return 0; case 1: return 1; case 3: return 2; default: return 3; }
        }

        /// <summary>The files directly inside a folder (the scan keeps only their total).</summary>
        static List<Row> ListFiles(string dir)
        {
            var list = new List<Row>();
            Native.WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileExW(Native.SearchPattern(dir, "*"), Native.FindExInfoBasic, out fd,
                Native.FindExSearchNameMatch, IntPtr.Zero, Native.FIND_FIRST_EX_LARGE_FETCH);
            if (h == Native.INVALID_HANDLE_VALUE) return list;
            try
            {
                do
                {
                    if ((fd.dwFileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0) continue;
                    bool cloud = Native.IsCloudOnly(fd.dwFileAttributes);
                    list.Add(new Row
                    {
                        Name = fd.cFileName + (cloud ? "   (online only)" : ""),
                        Size = cloud ? 0 : Native.FileSize(ref fd),
                        Modified = Native.FileTime(fd.ftLastWriteTime),
                        Kind = 3,
                        Path = Native.Combine(dir, fd.cFileName)
                    });
                } while (Native.FindNextFileW(h, out fd));
            }
            finally { Native.FindClose(h); }
            return list;
        }

        void SetShowFiles(bool show)
        {
            _showFiles = show;
            if (_showFilesBox.Checked != show) _showFilesBox.Checked = show;
            if (_current == null) return;
            int top = _contents.TopItem != null ? _contents.TopItem.Index : 0;
            BuildRows(_current);
            int header = _rows.FindIndex(r => r.Kind == 1);
            if (_rows.Count > 0) { try { _contents.TopItem = _contents.Items[Math.Min(top, _rows.Count - 1)]; } catch { } }
            if (header >= 0)
            {
                _contents.SelectedIndices.Clear();
                _contents.SelectedIndices.Add(header);
                _contents.FocusedItem = _contents.Items[header];
                if (show) _contents.EnsureVisible(Math.Min(_rows.Count - 1, header + Math.Min(5, _rows.Count - header - 1)));
                _contents.EnsureVisible(header);
            }
        }

        void OnRetrieveRow(object sender, RetrieveVirtualItemEventArgs e)
        {
            if (e.ItemIndex < 0 || e.ItemIndex >= _rows.Count) { e.Item = new ListViewItem(""); for (int i = 0; i < 5; i++) e.Item.SubItems.Add(""); return; }
            var r = _rows[e.ItemIndex];
            var it = new ListViewItem(r.Name) { Tag = r, IndentCount = r.Kind == 3 ? 1 : 0 };
            it.SubItems.Add(Util.FormatSize(r.Size));
            it.SubItems.Add(Util.FormatPercent(_current != null && _current.Size > 0 ? (double)r.Size / _current.Size : 0));
            it.SubItems.Add(r.Kind == 2 || r.Kind == 3 ? "" : Util.FormatCount(r.Files));
            it.SubItems.Add(r.Kind != 0 ? "" : Util.FormatCount(r.Dirs));
            it.SubItems.Add(r.Modified == DateTime.MinValue ? "" : r.Modified.ToString("g"));
            if (r.Kind == 1 || r.Kind == 2 || (r.Node != null && (r.Node.Denied || r.Node.IsLink))) it.ForeColor = Theme.TextSecondary;
            e.Item = it;
        }

        Row SelectedRow()
        {
            if (_contents.SelectedIndices.Count == 0) return null;
            int i = _contents.SelectedIndices[0];
            return i >= 0 && i < _rows.Count ? _rows[i] : null;
        }

        void DrillSelected()
        {
            var r = SelectedRow();
            if (r == null) return;
            if (r.Kind == 1 && r.Path != null) SetShowFiles(!_showFiles);
            else if (r.Kind == 3) Util.OpenFile(r.Path);
            else if (r.Node != null && r.Node.CanOpen) Navigate(r.Node, true);
        }

        // ------------------------------------------------------------------ quick look (Space)

        bool QuickLookOpen { get { return _ql != null && !_ql.IsDisposed; } }

        /// <summary>Space toggles the preview, Esc closes it. Returns true when the key was used.</summary>
        bool QuickLookKey(Control source, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && !e.Control && !e.Alt)
            {
                e.Handled = e.SuppressKeyPress = true;
                ToggleQuickLook(source);
                return true;
            }
            if (e.KeyCode == Keys.Escape && QuickLookOpen)
            {
                e.Handled = e.SuppressKeyPress = true;
                CloseQuickLook();
                return true;
            }
            return false;
        }

        void ToggleQuickLook(Control source)
        {
            if (QuickLookOpen && _qlSource == source) { CloseQuickLook(); return; }
            var item = QuickLookItemFor(source);
            if (item == null) return;
            CloseQuickLook();
            var form = FindForm();
            if (form == null) return;
            _qlSource = source;
            var ql = new QuickLookWindow(form) { FocusReturn = source };
            ql.NavigateRequested += delta => MoveSelection(_qlSource, delta);
            ql.FormClosed += delegate
            {
                if (_ql != ql) return;
                _ql = null;
                var f = FindForm();
                if (f != null && !f.IsDisposed && !Disposing && source.CanFocus) { f.Activate(); source.Focus(); }
            };
            _ql = ql;
            ql.ShowItem(item);
        }

        void CloseQuickLook()
        {
            if (!QuickLookOpen) return;
            _ql.Close();
            _ql = null;
        }

        void UpdateQuickLook(Control source)
        {
            if (QuickLookOpen && source == _qlSource) _ql.ShowItem(QuickLookItemFor(source));
        }

        /// <summary>The file or folder selected in a list or the tree; null for summary rows.</summary>
        QuickLookItem QuickLookItemFor(Control source)
        {
            if (source == _contents)
            {
                var r = SelectedRow();
                if (r == null) return null;
                if (r.Kind == 3 && r.Path != null) return new QuickLookItem { Path = r.Path, Size = r.Size, Modified = r.Modified };
                if (r.Kind == 0 && r.Node != null && !r.Node.IsVirtualRoot) return FolderItem(r.Node);
                return null;
            }
            if (source == _files)
            {
                if (_files.SelectedItems.Count == 0) return null;
                var f = _files.SelectedItems[0].Tag as FileEntry;
                return f == null ? null : new QuickLookItem { Path = f.Path, Size = f.Size, Modified = f.Modified };
            }
            if (source == _tree)
            {
                var d = _tree.SelectedNode != null ? _tree.SelectedNode.Tag as DirNode : null;
                return d == null || d.IsVirtualRoot ? null : FolderItem(d);
            }
            return null;
        }

        static QuickLookItem FolderItem(DirNode d)
        {
            return new QuickLookItem { Path = d.FullPath, Folder = d, Size = d.Size, Modified = d.Modified };
        }

        /// <summary>Up/Down pressed in the preview window: move the selection in the list it belongs to.</summary>
        void MoveSelection(Control source, int delta)
        {
            var lv = source as ListView;
            if (lv != null)
            {
                int count = lv.VirtualMode ? lv.VirtualListSize : lv.Items.Count;
                if (count == 0) return;
                int i = lv.SelectedIndices.Count > 0 ? lv.SelectedIndices[0] : -1;
                int j = Math.Max(0, Math.Min(count - 1, i + delta));
                if (j == i) return;
                lv.SelectedIndices.Clear();
                lv.SelectedIndices.Add(j);
                lv.FocusedItem = lv.Items[j];
                lv.EnsureVisible(j);
                return;
            }
            var tv = source as TreeView;
            if (tv != null && tv.SelectedNode != null)
            {
                var n = delta > 0 ? tv.SelectedNode.NextVisibleNode : tv.SelectedNode.PrevVisibleNode;
                if (n != null) tv.SelectedNode = n;
            }
        }

        // ------------------------------------------------------------------ delete

        void ShowMenu(Control c, Point at, string path, bool isFile, List<DelTarget> targets)
        {
            _menuPath = path;
            _miOpen.Visible = _miOpenWith.Visible = _miOpenSep.Visible = isFile;
            _miOpenExplorer.Visible = !isFile;
            _menuSource = c == _treemap ? null : c;
            _miQuickLook.Visible = _menuSource != null && QuickLookItemFor(_menuSource) != null;
            _menuTargets = targets;
            _miDelete.Enabled = _miDeletePerm.Enabled = targets.Count > 0 && !Busy;
            _menu.Show(c, at);
        }

        static DelTarget FromNode(DirNode d)
        {
            return new DelTarget { Path = d.FullPath, Node = d, Size = d.Size };
        }

        List<DelTarget> ContentsTargets()
        {
            var list = new List<DelTarget>();
            foreach (int i in _contents.SelectedIndices)
            {
                if (i < 0 || i >= _rows.Count) continue;
                var r = _rows[i];
                if (r.Kind == 0 && r.Node != null) list.Add(FromNode(r.Node));
                else if (r.Kind == 3) list.Add(new DelTarget { Path = r.Path, File = new FileEntry { Path = r.Path, Size = r.Size, Modified = r.Modified }, Size = r.Size });
            }
            return list;
        }

        List<DelTarget> FileTargets()
        {
            var list = new List<DelTarget>();
            foreach (ListViewItem it in _files.SelectedItems)
            {
                var f = it.Tag as FileEntry;
                if (f != null) list.Add(new DelTarget { Path = f.Path, File = f, Size = f.Size });
            }
            return list;
        }

        static bool IsUnder(string path, string folder)
        {
            return path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static string ItemName(DelTarget t)
        {
            return t.IsDir ? t.Node.DisplayName : Path.GetFileName(t.Path);
        }

        void DeleteTargets(List<DelTarget> picked, bool permanent)
        {
            if (picked == null || picked.Count == 0 || Busy || _result == null) return;
            CloseQuickLook(); // a preview can hold the file open

            // a folder and something inside it: the folder covers both
            var targets = picked.Where(t => !picked.Any(o => o != t && o.IsDir && IsUnder(t.Path, o.Path))).ToList();

            var skipped = new List<string>();
            var ok = new List<DelTarget>();
            foreach (var t in targets)
            {
                string why = null;
                if (t.IsDir && (t.Node.RootPath != null || t.Node.Parent == null)) why = "it's the folder this scan started from";
                else why = FileDeleter.WhyProtected(t.Path);
                if (why == null && !permanent && t.Path.Length >= 260) why = "the path is too long for the Recycle Bin (use Delete permanently)";
                if (why == null && !FileDeleter.Exists(t.Path)) why = "it no longer exists";
                if (why != null) skipped.Add(ItemName(t) + ": " + why);
                else ok.Add(t);
            }
            var owner = FindForm();
            if (ok.Count == 0)
            {
                MessageBox.Show(owner, "Nothing can be deleted here:\n\n" + string.Join("\n", skipped), "StorageBuddy", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // ---- confirm
            long total = ok.Sum(t => t.Size);
            string what;
            if (ok.Count == 1)
            {
                var t = ok[0];
                what = "\"" + ItemName(t) + "\" (" + Util.FormatSize(t.Size)
                    + (t.IsDir ? ", " + Util.FormatCount(t.Node.Files) + " files" : "") + ")";
            }
            else
            {
                what = Util.FormatCount(ok.Count) + " items (" + Util.FormatSize(total) + "):\n"
                    + string.Join("\n", ok.Take(8).Select(t => "   •  " + ItemName(t) + "   " + Util.FormatSize(t.Size)))
                    + (ok.Count > 8 ? "\n   ...and " + (ok.Count - 8) + " more" : "");
            }
            string where = ok.Count == 1 ? "\n\n" + ok[0].Path : "";
            string msg = permanent
                ? "Permanently delete " + what + "?" + where + "\n\nThis can't be undone: the files won't go to the Recycle Bin."
                : "Move " + what + " to the Recycle Bin?" + where + "\n\nYou can restore it from the Recycle Bin. The space is freed once you empty it.";
            if (skipped.Count > 0) msg += "\n\nSkipped:\n" + string.Join("\n", skipped.Take(8));
            var answer = MessageBox.Show(owner, msg, permanent ? "Delete permanently" : "Delete",
                MessageBoxButtons.YesNo, permanent ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                permanent ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1);
            if (answer != DialogResult.Yes) return;

            // ---- delete
            int failed = 0;
            if (permanent)
            {
                failed = BusyDialog.Run(owner, "Deleting permanently", "Stop", (ct, status) =>
                {
                    int f = 0;
                    foreach (var t in ok)
                    {
                        if (ct.IsCancellationRequested) break;
                        f += FileDeleter.DeletePermanently(t.Path, ct, p => status(p.Length > 80 ? "..." + p.Substring(p.Length - 79) : p));
                    }
                    return f;
                });
            }
            else
            {
                Cursor = Cursors.WaitCursor;
                try { FileDeleter.Recycle(owner != null ? owner.Handle : IntPtr.Zero, ok.Select(t => t.Path).ToList()); }
                finally { Cursor = Cursors.Default; }
            }

            // ---- what's actually gone (the user may have cancelled or skipped files in use)
            var gone = ok.Where(t => !FileDeleter.Exists(t.Path)).ToList();
            var partial = ok.Where(t => t.IsDir && FileDeleter.Exists(t.Path)).ToList();
            var rescans = new Dictionary<DelTarget, DirNode>();
            if (partial.Count > 0)
            {
                rescans = BusyDialog.Run(owner, "Updating results", null, (ct, status) =>
                {
                    var map = new Dictionary<DelTarget, DirNode>();
                    foreach (var t in partial)
                    {
                        status(t.Path);
                        var r = new Scanner(ct).Scan(new List<string> { t.Path });
                        if (r != null && r.Root != null && !r.Cancelled) map[t] = r.Root;
                    }
                    return map;
                }) ?? new Dictionary<DelTarget, DirNode>();
            }
            ApplyDeletions(gone, rescans, !permanent);

            long freed = gone.Sum(t => t.Size) + rescans.Sum(kv => Math.Max(0, kv.Key.Size - kv.Value.Size));
            int left = ok.Count - gone.Count;
            string done = (permanent ? "Deleted " : "Moved to the Recycle Bin: ") + Util.FormatSize(freed)
                + " (" + Util.FormatCount(gone.Count) + " of " + Util.FormatCount(ok.Count) + " items)";
            if (left > 0) done += "   ·   " + Util.FormatCount(left) + " not fully deleted (cancelled, in use or access denied)";
            if (_typesStale) done += "   ·   File types update on the next scan";
            _status.Text = done;

            if (left > 0)
            {
                var notGone = ok.Where(t => FileDeleter.Exists(t.Path)).ToList();
                bool cancelled = !permanent && notGone.Count == ok.Count;
                if (!cancelled)
                    MessageBox.Show(owner, Util.FormatCount(notGone.Count) + " item(s) couldn't be fully deleted:\n\n"
                        + string.Join("\n", notGone.Take(8).Select(t => "   •  " + t.Path))
                        + "\n\nFiles may be in use by a running program" + (Util.IsAdmin ? "." : ", or need administrator rights."),
                        "StorageBuddy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Updates the scan results in place so the views reflect the deletion without a rescan.</summary>
        void ApplyDeletions(List<DelTarget> gone, Dictionary<DelTarget, DirNode> rescans, bool recycled)
        {
            var changedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var replaced = new Dictionary<DirNode, DirNode>();
            var removedFolders = new List<string>();
            string curPath = _current == null || _current.IsVirtualRoot ? null : _current.FullPath;

            foreach (var t in gone)
            {
                if (t.IsDir)
                {
                    var d = t.Node;
                    var p = d.Parent;
                    if (p == null) continue;
                    if (p.Children != null) { p.Children.Remove(d); if (p.Children.Count == 0) p.Children = null; }
                    AdjustUp(p, -d.Size, -d.Files, -(d.Dirs + 1));
                    d.Parent = null;
                    _typesStale = true;
                    removedFolders.Add(t.Path);
                    NoteRoot(p, t.Size, recycled, changedRoots);
                }
                else
                {
                    var f = t.File;
                    _result.LargestFiles.RemoveAll(x => string.Equals(x.Path, f.Path, StringComparison.OrdinalIgnoreCase));
                    var dir = FindNode(Path.GetDirectoryName(f.Path));
                    if (dir != null)
                    {
                        dir.OwnSize -= f.Size;
                        dir.OwnFiles -= 1;
                        AdjustUp(dir, -f.Size, -1, 0);
                        NoteRoot(dir, f.Size, recycled, changedRoots);
                    }
                    string ext = Scanner.ExtOf(Path.GetFileName(f.Path));
                    var es = _result.Extensions.FirstOrDefault(x => string.Equals(x.Ext, ext, StringComparison.OrdinalIgnoreCase));
                    if (es != null)
                    {
                        es.Size -= f.Size;
                        es.Count -= 1;
                        if (es.Count <= 0) _result.Extensions.Remove(es);
                        _result.Extensions.Sort((a, b) => b.Size.CompareTo(a.Size));
                    }
                }
            }

            foreach (var kv in rescans)
            {
                var d = kv.Key.Node;
                var n = kv.Value;
                var p = d.Parent;
                if (p == null || p.Children == null) continue;
                int idx = p.Children.IndexOf(d);
                if (idx < 0) continue;
                n.RootPath = null;
                n.Name = d.Name;
                n.Parent = p;
                n.Modified = d.Modified;
                p.Children[idx] = n;
                AdjustUp(p, n.Size - d.Size, n.Files - d.Files, n.Dirs - d.Dirs);
                d.Parent = null;
                replaced[d] = n;
                _typesStale = true;
                removedFolders.Add(kv.Key.Path);
                NoteRoot(p, Math.Max(0, d.Size - n.Size), recycled, changedRoots);
            }

            // largest files that lived in a deleted folder
            if (removedFolders.Count > 0)
                _result.LargestFiles.RemoveAll(f => removedFolders.Any(r => IsUnder(f.Path, r)) && !FileDeleter.Exists(f.Path));

            // drive usage changed: refresh it so the "not visible" row stays right
            foreach (string root in changedRoots)
            {
                DriveData dd;
                if (!_drives.TryGetValue(root, out dd)) continue;
                try { var di = new DriveInfo(root); dd.Free = di.TotalFreeSpace; } catch { }
            }

            // ---- views
            _syncing = true;
            try
            {
                _tree.BeginUpdate();
                RefreshTreeNodes(_tree.Nodes, replaced);
                _tree.EndUpdate();
            }
            finally { _syncing = false; }

            var cur = _current != null && IsAttached(_current) ? _current : (NearestAttached(curPath) ?? _result.Root);
            int top = _contents.TopItem != null ? _contents.TopItem.Index : 0;
            Navigate(cur, true);
            if (_rows.Count > 0) { try { _contents.TopItem = _contents.Items[Math.Min(top, _rows.Count - 1)]; } catch { } }
            FillFiles();
            FillTypes();
        }

        bool IsAttached(DirNode d)
        {
            var x = d;
            while (x.Parent != null) x = x.Parent;
            return x == _result.Root;
        }

        /// <summary>Walks up a detached branch: its old parent chain is gone, so look the path up again.</summary>
        DirNode NearestAttached(string path)
        {
            while (!string.IsNullOrEmpty(path))
            {
                var n = FindNode(path);
                if (n != null) return n;
                path = Path.GetDirectoryName(path);
            }
            return null;
        }

        static void AdjustUp(DirNode from, long size, long files, long dirs)
        {
            for (var a = from; a != null; a = a.Parent)
            {
                a.Size += size;
                a.Files += files;
                a.Dirs += dirs;
                if (a.Parent != null && a.Parent.Children != null)
                    a.Parent.Children.Sort((x, y) => y.Size.CompareTo(x.Size));
            }
        }

        void NoteRoot(DirNode from, long bytes, bool recycled, HashSet<string> changedRoots)
        {
            var x = from;
            while (x != null && !x.IsScanRoot) x = x.Parent;
            if (x == null) return;
            changedRoots.Add(x.RootPath);
            if (recycled)
            {
                long v;
                _recycled.TryGetValue(x.RootPath, out v);
                _recycled[x.RootPath] = v + bytes;
            }
        }

        /// <summary>Finds the scanned folder for a path, or null.</summary>
        DirNode FindNode(string path)
        {
            if (_result == null || _result.Root == null || string.IsNullOrEmpty(path)) return null;
            string p = path.TrimEnd('\\');
            IEnumerable<DirNode> roots = _result.Root.IsVirtualRoot ? (IEnumerable<DirNode>)(_result.Root.Children ?? new List<DirNode>()) : new[] { _result.Root };
            foreach (var r in roots)
            {
                string rp = r.RootPath.TrimEnd('\\');
                if (p.Equals(rp, StringComparison.OrdinalIgnoreCase)) return r;
                if (!IsUnder(p, rp)) continue;
                var node = r;
                foreach (string seg in p.Substring(rp.Length + 1).Split('\\'))
                {
                    if (node.Children == null) return null;
                    node = node.Children.FirstOrDefault(c => string.Equals(c.Name, seg, StringComparison.OrdinalIgnoreCase));
                    if (node == null) return null;
                }
                return node;
            }
            return null;
        }

        void RefreshTreeNodes(TreeNodeCollection nodes, Dictionary<DirNode, DirNode> replaced)
        {
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                var tn = nodes[i];
                var d = tn.Tag as DirNode;
                if (d == null) continue;
                DirNode n;
                if (replaced.TryGetValue(d, out n))
                {
                    tn.Tag = n;
                    SetTreeIcon(tn, n);
                    tn.Collapse();
                    tn.Nodes.Clear();
                    if (n.Children != null && n.Children.Count > 0) tn.Nodes.Add(new TreeNode("..."));
                    tn.Text = TreeText(n);
                    continue;
                }
                if (d != _result.Root && !IsAttached(d)) { tn.Remove(); continue; }
                tn.Text = TreeText(d);
                if (d.Children == null) tn.Nodes.Clear();
                else RefreshTreeNodes(tn.Nodes, replaced);
            }
        }

        public void CancelScan()
        {
            if (_cts != null) _cts.Cancel();
        }
    }
}
