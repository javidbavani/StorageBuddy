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
    public sealed class CleanupTab : UserControl
    {
        readonly BarListView _list;
        readonly Button _analyze, _clean;
        readonly CheckBox _age;
        readonly Label _status, _selected;
        readonly TextBox _log;
        readonly List<CleanTarget> _targets;
        readonly Dictionary<CleanTarget, ListViewItem> _items = new Dictionary<CleanTarget, ListViewItem>();
        bool _busy, _loaded, _filling;

        public CleanupTab()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Window;
            _targets = Cleaner.BuildTargets();

            var bar = new ToolBar();
            _analyze = Theme.MakeButton("Analyze", false);
            _analyze.Click += delegate { Analyze(); };
            bar.Controls.Add(_analyze);
            _clean = Theme.MakeButton("Clean selected", true);
            _clean.Click += delegate { Clean(); };
            bar.Controls.Add(_clean);
            _age = new CheckBox { Text = "Keep temp files changed in the last 24 hours (recommended)", Checked = true, AutoSize = true, Margin = new Padding(Util.S(4), Util.S(5), Util.S(12), 0) };
            _age.CheckedChanged += delegate { if (_loaded) Analyze(); };
            bar.Controls.Add(_age);
            _selected = new Label { AutoSize = true, Margin = new Padding(0, Util.S(6), Util.S(12), 0), ForeColor = Theme.TextPrimary, Font = new Font(Font, FontStyle.Bold) };
            bar.Controls.Add(_selected);
            _status = new Label { AutoSize = true, Margin = new Padding(0, Util.S(6), 0, 0), ForeColor = Theme.TextSecondary };
            bar.Controls.Add(_status);

            var info = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = Util.S(30), BackColor = Theme.Window, ForeColor = Theme.TextSecondary,
                Padding = new Padding(Util.S(10), Util.S(7), Util.S(10), 0),
                Text = "Only caches and temporary data that programs recreate on their own. Personal files, logins, history and settings are never touched. Files in use are skipped."
            };

            _list = new BarListView { DefaultItems = true };
            _list.CheckBoxes = true;
            _list.Columns.Add("What", Util.S(330));
            _list.Columns.Add("Size", Util.S(100), HorizontalAlignment.Right);
            _list.Columns.Add("Files", Util.S(80), HorizontalAlignment.Right);
            _list.Columns.Add("Details", Util.S(640));
            _list.ItemCheck += (s, e) =>
            {
                if (_filling) return;
                var t = _list.Items[e.Index].Tag as CleanTarget;
                if (t != null && t.NeedsAdmin && !Util.IsAdmin) e.NewValue = CheckState.Unchecked;
            };
            _list.ItemChecked += delegate { if (!_filling) UpdateSelectedTotal(); };

            _log = new TextBox
            {
                Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = Util.S(110),
                BorderStyle = BorderStyle.None, BackColor = Theme.Surface, Font = new Font("Consolas", 9f)
            };
            var logLabel = new Label { Dock = DockStyle.Bottom, Text = "Log", AutoSize = false, Height = Util.S(22), Padding = new Padding(Util.S(10), Util.S(4), 0, 0), ForeColor = Theme.TextSecondary };

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            host.Controls.Add(_list);
            Controls.Add(host);
            Controls.Add(logLabel);
            Controls.Add(_log);
            Controls.Add(info);
            Controls.Add(bar);

            Fill();
        }

        void Fill()
        {
            _filling = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Groups.Clear();
            _items.Clear();
            var groups = new Dictionary<string, ListViewGroup>();
            foreach (string g in new[] { "Windows", "Browsers", "Apps", "Developer" })
            {
                var lg = new ListViewGroup(g, g == "Developer" ? "Developer caches (re-downloaded when needed)" : g);
                groups[g] = lg;
                _list.Groups.Add(lg);
            }
            foreach (var t in _targets)
            {
                // hide apps/browsers that aren't installed once we know
                if (t.Analyzed && !t.Present && t.Group != "Windows") continue;
                var it = new ListViewItem(t.Name) { Tag = t, Group = groups[t.Group] };
                it.SubItems.Add("");
                it.SubItems.Add("");
                it.SubItems.Add("");
                it.Checked = t.DefaultOn && (!t.NeedsAdmin || Util.IsAdmin);
                _items[t] = it;
                UpdateItem(t);
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            _filling = false;
            UpdateSelectedTotal();
        }

        void UpdateItem(CleanTarget t)
        {
            ListViewItem it;
            if (!_items.TryGetValue(t, out it)) return;
            bool locked = t.NeedsAdmin && !Util.IsAdmin;
            it.SubItems[1].Text = locked ? "-" : (t.Analyzed ? Util.FormatSize(t.Bytes) : "...");
            it.SubItems[2].Text = !locked && t.Analyzed ? Util.FormatCount(t.Files) : "";
            string details = t.Description;
            if (locked) details = "Requires administrator. " + details;
            if (t.RunningApp != null) details = "⚠ " + t.RunningApp + " is running: close it to clean everything.  " + details;
            it.SubItems[3].Text = details;
            it.ForeColor = locked ? Theme.TextSecondary : (t.Analyzed && t.Bytes == 0 ? Theme.TextSecondary : Theme.TextPrimary);
        }

        void UpdateSelectedTotal()
        {
            long sel = 0, all = 0;
            foreach (var kv in _items)
            {
                if (!kv.Key.Analyzed) continue;
                all += kv.Key.Bytes;
                if (kv.Value.Checked) sel += kv.Key.Bytes;
            }
            _selected.Text = "Selected: " + Util.FormatSize(sel);
            _clean.Enabled = !_busy && sel > 0;
        }

        public void EnsureLoaded()
        {
            if (!_loaded) { _loaded = true; Analyze(); }
        }

        async void Analyze()
        {
            if (_busy) return;
            SetBusy(true);
            _status.Text = "Analyzing...";
            bool age = _age.Checked;
            var targets = _targets.ToList();
            await Task.Run(() =>
            {
                Parallel.ForEach(targets, new ParallelOptions { MaxDegreeOfParallelism = 4 }, t =>
                {
                    try
                    {
                        var paths = t.IsRecycleBin ? null : t.Resolve();
                        t.Present = t.IsRecycleBin || paths.Any(p => { try { return Directory.Exists(p.Dir); } catch { return false; } });
                        t.RunningApp = Cleaner.FindRunning(t);
                        if (t.NeedsAdmin && !Util.IsAdmin) { t.Bytes = 0; t.Files = 0; t.Analyzed = true; return; }
                        var st = Cleaner.Run(t, true, age, CancellationToken.None);
                        t.Bytes = st.Bytes;
                        t.Files = st.Files;
                    }
                    catch { t.Bytes = 0; t.Files = 0; }
                    t.Analyzed = true;
                });
            });
            // remember the user's current check marks across the refill
            var checkedIds = new HashSet<string>(_items.Where(kv => kv.Value.Checked).Select(kv => kv.Key.Id));
            bool firstRun = !_analyzedOnce;
            Fill();
            if (!firstRun)
            {
                _filling = true;
                foreach (var kv in _items) kv.Value.Checked = checkedIds.Contains(kv.Key.Id) && (!kv.Key.NeedsAdmin || Util.IsAdmin);
                _filling = false;
            }
            _analyzedOnce = true;
            SetBusy(false);
            long total = _targets.Where(t => t.Analyzed && (!t.NeedsAdmin || Util.IsAdmin)).Sum(t => t.Bytes);
            _status.Text = "Up to " + Util.FormatSize(total) + " can be freed" + (Util.IsAdmin ? "" : "   ·   restart as administrator to include Windows system caches");
            UpdateSelectedTotal();
        }

        bool _analyzedOnce;

        async void Clean()
        {
            if (_busy) return;
            var chosen = _items.Where(kv => kv.Value.Checked && (!kv.Key.NeedsAdmin || Util.IsAdmin)).Select(kv => kv.Key).ToList();
            if (chosen.Count == 0) return;
            long bytes = chosen.Sum(t => t.Bytes);

            var running = chosen.Select(Cleaner.FindRunning).Where(r => r != null).Distinct().ToList();
            string msg = "Permanently delete about " + Util.FormatSize(bytes) + " from " + chosen.Count + " selected item(s)?\n\n"
                + string.Join("\n", chosen.Select(t => "  •  " + t.Name + "  (" + Util.FormatSize(t.Bytes) + ")"));
            if (running.Count > 0) msg += "\n\nStill running: " + string.Join(", ", running) + ". Files they have open will be skipped, so close them first if you can.";
            if (MessageBox.Show(this, msg, "Clean up", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            SetBusy(true);
            bool age = _age.Checked;
            long freed = 0, failed = 0;
            Log("Cleaning started " + DateTime.Now.ToString("T"));
            foreach (var t in chosen)
            {
                _status.Text = "Cleaning " + t.Name + "...";
                var target = t;
                CleanStats st;
                try { st = await Task.Run(() => Cleaner.Run(target, false, age, CancellationToken.None)); }
                catch (Exception ex) { Log("  ✗ " + t.Name + ": " + ex.Message); continue; }
                freed += st.Bytes;
                failed += st.Failed;
                Log("  ✓ " + t.Name + ": freed " + Util.FormatSize(st.Bytes) + " (" + Util.FormatCount(st.Files) + " files)"
                    + (st.Failed > 0 ? ", " + Util.FormatCount(st.Failed) + " skipped (in use or protected)" : ""));
            }
            Log("Done. Freed " + Util.FormatSize(freed) + (failed > 0 ? "; " + Util.FormatCount(failed) + " files were skipped." : "."));
            SetBusy(false);
            Analyze();
            _status.Text = "Freed " + Util.FormatSize(freed);
        }

        void Log(string line)
        {
            _log.AppendText(line + Environment.NewLine);
        }

        void SetBusy(bool busy)
        {
            _busy = busy;
            _analyze.Enabled = !busy;
            _age.Enabled = !busy;
            _list.Enabled = !busy;
            if (busy) _clean.Enabled = false;
            Cursor = busy ? Cursors.AppStarting : Cursors.Default;
        }
    }
}
