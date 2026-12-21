using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StorageBuddy
{
    public sealed class MainForm : Form
    {
        readonly PageView _tabs;
        readonly Panel _overviewPage;
        readonly Button _themeBtn;
        readonly Button _allBtn;
        const int TabOverview = 0, TabAnalyzer = 1, TabApps = 2, TabHogs = 3, TabClean = 4;
        readonly FlowLayoutPanel _cards;
        readonly Label _overviewSummary;
        readonly AnalyzerTab _analyzer;
        readonly AppsTab _apps;
        readonly InsightsTab _hogs;
        readonly CleanupTab _cleanup;
        List<DriveData> _drives = new List<DriveData>();

        public MainForm()
        {
            Text = "StorageBuddy " + Util.Version + (Util.IsAdmin ? "  (Administrator)" : "");
            Font = new Font("Segoe UI", 9f);
            BackColor = Theme.Window;
            Size = new Size(Util.S(1280), Util.S(800));
            MinimumSize = new Size(Util.S(900), Util.S(560));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _tabs = new PageView(true) { BackColor = Theme.Window };
            _overviewPage = new Panel { BackColor = Theme.Window };

            // ---- overview
            var head = new Panel { Dock = DockStyle.Top, Height = Util.S(92), BackColor = Theme.Window, Padding = new Padding(Util.S(20), Util.S(14), Util.S(20), 0) };
            var title = new Label { Text = "Drives", AutoSize = true, Font = new Font(Font.FontFamily, 16f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Location = new Point(Util.S(18), Util.S(12)) };
            _overviewSummary = new Label { AutoSize = true, ForeColor = Theme.TextSecondary, Location = new Point(Util.S(20), Util.S(50)), Text = "Loading drives..." };
            // secondary on purpose: analyzing one drive (the button on each card) is the normal case
            var allBtn = _allBtn = Theme.MakeButton("Analyze all drives", false);
            allBtn.Visible = false;
            var refreshBtn = Theme.MakeButton("Refresh", false);
            var btns = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right, BackColor = Theme.Window, WrapContents = false };
            btns.Controls.Add(refreshBtn);
            btns.Controls.Add(allBtn);
            head.Controls.Add(title);
            head.Controls.Add(_overviewSummary);
            head.Controls.Add(btns);
            head.Layout += delegate { btns.Location = new Point(head.Width - btns.Width - Util.S(20), Util.S(18)); };
            allBtn.Click += delegate { if (_drives.Count > 0) { _tabs.SelectedIndex = TabAnalyzer; _analyzer.ScanDrives(_drives); } };
            refreshBtn.Click += delegate { LoadDrives(); };

            _cards = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(Util.S(20), Util.S(4), Util.S(20), Util.S(20)), BackColor = Theme.Window };
            var tip = new Label
            {
                Dock = DockStyle.Bottom, Height = Util.S(56), AutoSize = false, ForeColor = Theme.TextSecondary, BackColor = Theme.Window,
                Padding = new Padding(Util.S(20), 0, Util.S(20), Util.S(10)),
                Text = "Analyzer: see which folders and files take the most space.   Installed apps: programs ranked by real size.   "
                     + "Space hogs: Windows features, games and tools known to grow large.   Cleanup: safely clear temp files and caches.\n"
                     + "Nothing gets deleted unless you confirm it first."
            };
            _overviewPage.Controls.Add(_cards);
            _overviewPage.Controls.Add(tip);
            _overviewPage.Controls.Add(head);

            // ---- other tabs
            _analyzer = new AnalyzerTab();
            _apps = new AppsTab();
            _hogs = new InsightsTab();
            _cleanup = new CleanupTab();
            _tabs.AddPage("Overview", _overviewPage);
            _tabs.AddPage("Analyzer", _analyzer);
            _tabs.AddPage("Installed apps", _apps);
            _tabs.AddPage("Space hogs", _hogs);
            _tabs.AddPage("Cleanup", _cleanup);

            _themeBtn = Theme.MakeButton(Theme.IsDark ? "Light mode" : "Dark mode", false);
            _themeBtn.Margin = new Padding(0);
            _themeBtn.Click += delegate { ToggleTheme(); };
            _tabs.SetRightControl(_themeBtn);

            _tabs.SelectedIndexChanged += delegate
            {
                if (_tabs.SelectedIndex == TabApps) _apps.EnsureLoaded();
                else if (_tabs.SelectedIndex == TabHogs) _hogs.EnsureLoaded();
                else if (_tabs.SelectedIndex == TabClean) _cleanup.EnsureLoaded();
            };

            Controls.Add(_tabs);

            // ---- admin banner
            if (!Util.IsAdmin)
            {
                var banner = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Theme.Banner, Padding = new Padding(Util.S(12), Util.S(4), Util.S(12), Util.S(4)) };
                banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                banner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var msg = new Label
                {
                    AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.TextPrimary,
                    Text = "Running without administrator rights: some system folders can't be measured and Windows system caches can't be cleaned."
                };
                var elevate = Theme.MakeButton("Restart as administrator", false);
                elevate.Margin = new Padding(0);
                elevate.Click += delegate
                {
                    if (_analyzer.Busy) _analyzer.CancelScan();
                    Util.RestartAsAdmin();
                };
                banner.Controls.Add(msg, 0, 0);
                banner.Controls.Add(elevate, 1, 0);
                Controls.Add(banner);
            }

            if (Theme.IsDark) ThemeManager.Apply(this, Theme.Light, Theme.Dark);
            Shown += delegate { LoadDrives(); };
            FormClosing += delegate { _analyzer.CancelScan(); };
        }

        void ToggleTheme()
        {
            var from = Theme.Current;
            bool dark = !Theme.IsDark;
            Theme.SetPalette(dark);
            Theme.SaveDarkPreference(dark);
            Native.SetPreferredAppMode(dark);
            ThemeManager.Apply(this, from, Theme.Current);
            _themeBtn.Text = dark ? "Light mode" : "Dark mode";
        }

        async void LoadDrives()
        {
            _overviewSummary.Text = "Loading drives...";
            List<DriveData> drives;
            try { drives = await Task.Run(() => DriveData.Load()); }
            catch { drives = new List<DriveData>(); }
            _drives = drives;

            _cards.SuspendLayout();
            foreach (Control c in _cards.Controls.Cast<Control>().ToList()) c.Dispose();
            _cards.Controls.Clear();
            foreach (var d in drives)
            {
                var card = new DriveCard(d) { Font = Font };
                ThemeManager.Apply(card, Theme.Light, Theme.Current);
                card.AnalyzeClicked += dd =>
                {
                    _tabs.SelectedIndex = TabAnalyzer;
                    _analyzer.ScanDrives(new List<DriveData> { dd });
                };
                _cards.Controls.Add(card);
            }
            _cards.ResumeLayout();

            _allBtn.Text = "Analyze all " + drives.Count + " drives";
            _allBtn.Visible = drives.Count > 1;

            long total = drives.Sum(d => d.Total), used = drives.Sum(d => d.Used);
            _overviewSummary.Text = drives.Count + (drives.Count == 1 ? " drive" : " drives") + "   ·   "
                + Util.FormatSize(used) + " used of " + Util.FormatSize(total) + "   ·   " + Util.FormatSize(total - used) + " free";
            if (!_analyzer.Busy) _analyzer.SetDrives(drives);
        }
    }
}
