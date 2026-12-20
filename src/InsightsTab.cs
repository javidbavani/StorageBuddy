using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StorageBuddy
{
    public sealed class InsightsTab : UserControl
    {
        readonly BarListView _list;
        readonly Button _run;
        readonly Label _status, _advice;
        readonly ProgressBar _progress;
        readonly ContextMenuStrip _menu;
        List<Insight> _items = new List<Insight>();
        long _max = 1;
        bool _loaded, _busy;

        public InsightsTab()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Window;

            var bar = new ToolBar();
            _run = Theme.MakeButton("Find space hogs", true);
            _run.Click += delegate { Run(); };
            bar.Controls.Add(_run);
            _progress = new ProgressBar { Style = ProgressBarStyle.Marquee, Width = Util.S(120), Height = Util.S(14), Margin = new Padding(Util.S(4), Util.S(8), Util.S(10), 0), Visible = false };
            bar.Controls.Add(_progress);
            _status = new Label { AutoSize = true, Margin = new Padding(0, Util.S(6), 0, 0), ForeColor = Theme.TextSecondary,
                Text = "Checks well-known places where Windows, apps and games quietly use lots of space. Nothing is changed." };
            bar.Controls.Add(_status);

            _advice = new Label
            {
                Dock = DockStyle.Bottom, AutoSize = false, Height = Util.S(64), BackColor = Theme.Banner, ForeColor = Theme.TextPrimary,
                Padding = new Padding(Util.S(12), Util.S(8), Util.S(12), Util.S(8)),
                Text = "Select an item to see what it is and how to reduce it."
            };

            _list = new BarListView { BarColumn = 1 };
            _list.Columns.Add("Item", Util.S(300));
            _list.Columns.Add("Size", Util.S(170));
            _list.Columns.Add("Category", Util.S(90));
            _list.Columns.Add("Location", Util.S(420));
            _list.Columns.Add("What you can do", Util.S(700));
            _list.BarFraction = it => { var i = it.Tag as Insight; return i == null ? 0 : (double)i.Size / _max; };
            _list.SelectedIndexChanged += delegate
            {
                var i = Selected();
                _advice.Text = i == null ? "Select an item to see what it is and how to reduce it." : i.Title + ":  " + i.Advice;
            };
            _menu = new ContextMenuStrip();
            _menu.Items.Add("Open location", null, delegate { var i = Selected(); if (i != null) Util.OpenInExplorer(i.Location, true); });
            _menu.Items.Add("Copy path", null, delegate { var i = Selected(); if (i != null) Util.CopyText(i.Location); });
            _list.MouseClick += (s, e) => { if (e.Button == MouseButtons.Right && Selected() != null) _menu.Show(_list, e.Location); };
            _list.DoubleClick += delegate { var i = Selected(); if (i != null) Util.OpenInExplorer(i.Location, true); };

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            host.Controls.Add(_list);
            Controls.Add(host);
            Controls.Add(_advice);
            Controls.Add(bar);
        }

        Insight Selected() { return _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as Insight : null; }

        public void EnsureLoaded()
        {
            if (!_loaded) { _loaded = true; Run(); }
        }

        async void Run()
        {
            if (_busy) return;
            _busy = true;
            _run.Enabled = false;
            _progress.Visible = true;
            _status.Text = "Looking...";
            Action<string> progress = s => { try { BeginInvoke((Action)(() => _status.Text = "Checking " + s)); } catch { } };
            try { _items = await Task.Run(() => Insights.Collect(CancellationToken.None, progress)); }
            catch (Exception ex) { _status.Text = "Failed: " + ex.Message; }
            _progress.Visible = false;
            _run.Enabled = true;
            _busy = false;

            _max = Math.Max(1, _items.Count == 0 ? 1 : _items.Max(i => i.Size));
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var i in _items)
            {
                var it = new ListViewItem(i.Title) { Tag = i };
                it.SubItems.Add(Util.FormatSize(i.Size));
                it.SubItems.Add(i.Category);
                it.SubItems.Add(i.Location);
                it.SubItems.Add(i.Advice);
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            _status.Text = _items.Count + " items found   ·   " + Util.FormatSize(_items.Sum(i => i.Size)) + " total"
                + (Util.IsAdmin ? "" : "   ·   run as administrator to also see restore points and protected folders");
        }
    }
}
