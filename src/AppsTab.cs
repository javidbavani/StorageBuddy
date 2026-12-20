using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StorageBuddy
{
    public sealed class AppsTab : UserControl
    {
        readonly BarListView _list;
        readonly TextBox _filter;
        readonly CheckBox _store;
        readonly Button _refresh, _uninstall, _force;
        readonly Label _status;
        readonly ContextMenuStrip _menu;
        List<AppInfo> _apps = new List<AppInfo>();
        readonly Dictionary<AppInfo, ListViewItem> _items = new Dictionary<AppInfo, ListViewItem>();
        CancellationTokenSource _cts;
        long _max = 1;
        int _sortCol = 1;
        bool _sortDesc = true;
        bool _loaded;

        public AppsTab()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Window;

            var bar = new ToolBar();
            _uninstall = Theme.MakeButton("Uninstall", true);
            _uninstall.Click += delegate { DoUninstall(false); };
            bar.Controls.Add(_uninstall);
            _force = Theme.MakeButton("Force removal", false);
            _force.Click += delegate { DoUninstall(true); };
            bar.Controls.Add(_force);
            _refresh = Theme.MakeButton("Refresh", false);
            _refresh.Click += delegate { Reload(); };
            bar.Controls.Add(_refresh);
            bar.AddLabel("Filter:");
            _filter = new TextBox { BorderStyle = BorderStyle.FixedSingle, Width = Util.S(220), Margin = new Padding(0, Util.S(3), Util.S(12), 0) };
            _filter.TextChanged += delegate { Fill(); };
            bar.Controls.Add(_filter);
            _store = new CheckBox { Text = "Include Microsoft Store apps", Checked = true, AutoSize = true, Margin = new Padding(0, Util.S(5), Util.S(12), 0) };
            _store.CheckedChanged += delegate { Fill(); };
            bar.Controls.Add(_store);
            var settings = Theme.MakeButton("Open Windows 'Installed apps'", false);
            settings.Click += delegate { try { Process.Start("ms-settings:appsfeatures"); } catch { } };
            bar.Controls.Add(settings);
            _status = new Label { AutoSize = true, Margin = new Padding(Util.S(4), Util.S(6), 0, 0), ForeColor = Theme.TextSecondary };
            bar.Controls.Add(_status);

            var note = new Label
            {
                Dock = DockStyle.Bottom, AutoSize = false, Height = Util.S(26), Padding = new Padding(Util.S(10), Util.S(5), 0, 0),
                ForeColor = Theme.TextSecondary, BackColor = Theme.Window,
                Text = "Right-click a program for more options (Del = uninstall, Shift+Del = force removal).   'Size' is measured from the install folder; '~' marks the installer's own estimate. Data kept elsewhere (AppData, saves) isn't included."
            };

            _list = new BarListView { BarColumn = 1 };
            _list.Columns.Add("Program", Util.S(300));
            _list.Columns.Add("Size", Util.S(170));
            _list.Columns.Add("Installer says", Util.S(95), HorizontalAlignment.Right);
            _list.Columns.Add("Type", Util.S(75));
            _list.Columns.Add("Publisher", Util.S(180));
            _list.Columns.Add("Version", Util.S(110));
            _list.Columns.Add("Installed", Util.S(90));
            _list.Columns.Add("Location", Util.S(380));
            _list.BarFraction = it =>
            {
                var a = it.Tag as AppInfo;
                return a == null || a.BestSize <= 0 ? 0 : (double)a.BestSize / _max;
            };
            _list.BarColor = it =>
            {
                var a = it.Tag as AppInfo;
                return a != null && a.MeasuredBytes < 0 ? Theme.Other : Theme.Accent;
            };
            _list.ColumnClick += (s, e) =>
            {
                if (_sortCol == e.Column) _sortDesc = !_sortDesc;
                else { _sortCol = e.Column; _sortDesc = e.Column == 1 || e.Column == 2 || e.Column == 6; }
                Fill();
            };

            _menu = new ContextMenuStrip();
            _menu.Items.Add("Uninstall...", null, delegate { DoUninstall(false); });
            _menu.Items.Add("Force removal...", null, delegate { DoUninstall(true); });
            var removeEntry = _menu.Items.Add("Remove entry from list...", null, delegate
            {
                var a = Selected();
                if (a == null) return;
                UninstallFlow.RemoveEntry(FindForm(), a);
                Reload();
            });
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Open install folder", null, delegate { var a = Selected(); if (a != null) Util.OpenInExplorer(a.Location, false); });
            var regItem = _menu.Items.Add("Open registry key", null, delegate { var a = Selected(); if (a != null) UninstallFlow.OpenInRegedit(a.RegeditPath); });
            _menu.Items.Add("Search online", null, delegate { var a = Selected(); if (a != null) Util.WebSearch(a.Name + " " + (a.Publisher ?? "")); });
            _menu.Opening += delegate
            {
                var a = Selected();
                removeEntry.Enabled = a != null && a.KeyName != null;
                regItem.Enabled = a != null && a.KeyName != null;
            };
            _menu.Items.Add("Copy name", null, delegate { var a = Selected(); if (a != null) Util.CopyText(a.Name); });
            _menu.Items.Add("Copy install path", null, delegate { var a = Selected(); if (a != null) Util.CopyText(a.Location); });
            _list.MouseClick += (s, e) => { if (e.Button == MouseButtons.Right && Selected() != null) _menu.Show(_list, e.Location); };
            _list.DoubleClick += delegate { var a = Selected(); if (a != null && a.Location != null) Util.OpenInExplorer(a.Location, false); };
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) DoUninstall(e.Shift); };
            _list.SelectedIndexChanged += delegate { UpdateButtons(); };
            UpdateButtons();

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            host.Controls.Add(_list);
            Controls.Add(host);
            Controls.Add(note);
            Controls.Add(bar);
        }

        void UpdateButtons()
        {
            bool any = Selected() != null;
            _uninstall.Enabled = any;
            _force.Enabled = any;
        }

        void DoUninstall(bool force)
        {
            var a = Selected();
            if (a == null) return;
            var all = _apps.ToList();
            if (force) UninstallFlow.ForceRemove(FindForm(), a, all);
            else UninstallFlow.Uninstall(FindForm(), a, all);
            Reload();
        }

        AppInfo Selected()
        {
            return _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as AppInfo : null;
        }

        public void EnsureLoaded()
        {
            if (!_loaded) { _loaded = true; Reload(); }
        }

        async void Reload()
        {
            if (_cts != null) _cts.Cancel();
            var cts = new CancellationTokenSource();
            _cts = cts;
            _refresh.Enabled = false;
            _status.Text = "Reading installed programs...";
            List<AppInfo> apps;
            try { apps = await Task.Run(() => AppInventory.Load()); }
            catch (Exception ex) { _status.Text = "Failed: " + ex.Message; _refresh.Enabled = true; return; }
            if (cts.IsCancellationRequested) return;
            _apps = apps;
            foreach (var a in _apps) if (a.Location != null) a.Measuring = true;
            Fill();

            // measure install folders in the background
            var toMeasure = _apps.Where(a => a.Location != null).ToList();
            int done = 0;
            var cache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _status.Text = "Measuring install folders... 0 / " + toMeasure.Count;
            await Task.Run(() =>
            {
                Parallel.ForEach(toMeasure, new ParallelOptions { MaxDegreeOfParallelism = 4 }, a =>
                {
                    if (cts.IsCancellationRequested) return;
                    long size;
                    bool cached;
                    lock (cache) cached = cache.TryGetValue(a.Location, out size);
                    if (!cached)
                    {
                        size = Scanner.MeasureFolder(a.Location, cts.Token);
                        lock (cache) cache[a.Location] = size;
                    }
                    a.MeasuredBytes = size;
                    a.Measuring = false;
                    int n = Interlocked.Increment(ref done);
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (cts.IsCancellationRequested) return;
                            UpdateItem(a);
                            _status.Text = "Measuring install folders... " + n + " / " + toMeasure.Count;
                        }));
                    }
                    catch { }
                });
            });
            if (cts.IsCancellationRequested) return;
            _refresh.Enabled = true;
            _cts = null;
            Fill();
        }

        void Fill()
        {
            string f = _filter.Text.Trim();
            IEnumerable<AppInfo> q = _apps;
            if (!_store.Checked) q = q.Where(a => a.Kind != "Store");
            if (f.Length > 0)
                q = q.Where(a => a.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0
                              || (a.Publisher ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0);
            var list = q.ToList();
            foreach (var a in _apps)
            {
                a.NestedCount = 0;
                if (a.Location == null) continue;
                string loc = a.Location.TrimEnd('\\') + "\\";
                foreach (var b in _apps)
                    if (b != a && b.Location != null && b.Location.Length > a.Location.Length
                        && (b.Location.TrimEnd('\\') + "\\").StartsWith(loc, StringComparison.OrdinalIgnoreCase))
                        a.NestedCount++;
            }
            Comparison<AppInfo> cmp;
            switch (_sortCol)
            {
                case 0: cmp = (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
                case 2: cmp = (a, b) => a.ReportedBytes.CompareTo(b.ReportedBytes); break;
                case 3: cmp = (a, b) => string.Compare(a.Kind, b.Kind, StringComparison.Ordinal); break;
                case 4: cmp = (a, b) => string.Compare(a.Publisher, b.Publisher, StringComparison.CurrentCultureIgnoreCase); break;
                case 5: cmp = (a, b) => string.Compare(a.Version, b.Version, StringComparison.Ordinal); break;
                case 6: cmp = (a, b) => Nullable.Compare(a.InstallDate, b.InstallDate); break;
                case 7: cmp = (a, b) => string.Compare(a.Location, b.Location, StringComparison.CurrentCultureIgnoreCase); break;
                default: cmp = (a, b) => a.BestSize.CompareTo(b.BestSize); break;
            }
            bool desc = _sortDesc;
            list.Sort((a, b) => desc ? cmp(b, a) : cmp(a, b));
            _max = Math.Max(1, _apps.Count == 0 ? 1 : _apps.Max(a => a.BestSize));

            _list.BeginUpdate();
            _list.Items.Clear();
            _items.Clear();
            foreach (var a in list)
            {
                var it = new ListViewItem(a.Name) { Tag = a };
                for (int i = 1; i < 8; i++) it.SubItems.Add("");
                _items[a] = it;
                SetTexts(it, a);
                _list.Items.Add(it);
            }
            _list.EndUpdate();

            // count each folder once: an app installed inside another listed app's folder (e.g. Steam games) isn't added twice
            long total = 0;
            var counted = new List<string>();
            foreach (var a in list.Where(x => x.MeasuredBytes > 0 && x.Location != null).OrderBy(x => x.Location.Length))
            {
                string loc = a.Location.TrimEnd('\\') + "\\";
                if (counted.Any(c => loc.StartsWith(c, StringComparison.OrdinalIgnoreCase))) continue;
                counted.Add(loc);
                total += a.MeasuredBytes;
            }
            if (_cts == null || _refresh.Enabled)
                _status.Text = Util.FormatCount(list.Count) + " programs   ·   " + Util.FormatSize(total) + " measured in install folders";
        }

        void UpdateItem(AppInfo a)
        {
            ListViewItem it;
            if (a.BestSize > _max) { _max = a.BestSize; _list.Invalidate(); }
            if (_items.TryGetValue(a, out it)) SetTexts(it, a);
        }

        static void SetTexts(ListViewItem it, AppInfo a)
        {
            string size;
            if (a.MeasuredBytes >= 0) size = Util.FormatSize(a.MeasuredBytes);
            else if (a.Measuring) size = "measuring...";
            else if (a.ReportedBytes >= 0) size = "~" + Util.FormatSize(a.ReportedBytes);
            else size = "-";
            it.SubItems[1].Text = size;
            it.SubItems[2].Text = a.ReportedBytes >= 0 ? Util.FormatSize(a.ReportedBytes) : "";
            it.SubItems[3].Text = a.Kind;
            it.SubItems[4].Text = a.Publisher;
            it.SubItems[5].Text = a.Version;
            it.SubItems[6].Text = a.InstallDate.HasValue ? a.InstallDate.Value.ToShortDateString() : "";
            it.SubItems[7].Text = a.Location == null ? "" : a.Location + (a.LocationGuessed ? "  (guessed)" : "")
                + (a.NestedCount > 0 ? "  (includes " + a.NestedCount + " other listed app" + (a.NestedCount == 1 ? "" : "s") + ")" : "");
            it.ForeColor = a.BestSize < 0 ? Theme.TextSecondary : Theme.TextPrimary;
        }
    }
}
