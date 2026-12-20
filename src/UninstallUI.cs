using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace StorageBuddy
{
    /// <summary>Uninstall / force removal / remove-entry workflows (Geek Uninstaller style).</summary>
    internal static class UninstallFlow
    {
        sealed class Outcome { public bool Started; public string Message; }

        public static void Uninstall(IWin32Window owner, AppInfo app, List<AppInfo> all)
        {
            if (!Uninstaller.HasUninstaller(app))
            {
                if (MessageBox.Show(owner, "No uninstaller is registered for \"" + app.Name + "\".\n\nUse Force removal instead? You'll review everything before it is deleted.",
                        "Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    ForceRemove(owner, app, all);
                return;
            }
            string what = app.IsStore ? "Windows will remove this Store app." : "The program's own uninstaller will start. Follow its steps.";
            if (MessageBox.Show(owner, "Uninstall \"" + app.Name + "\"?\n\n" + what + "\nAfterwards StorageBuddy looks for leftover files and registry entries; you can review them before anything is removed.",
                    "Uninstall", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            var outcome = RunUninstaller(owner, app);
            if (!outcome.Started)
            {
                MessageBox.Show(owner, outcome.Message ?? "The uninstaller could not be started.", "Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ScanAndReview(owner, app, all, false);
        }

        public static void ForceRemove(IWin32Window owner, AppInfo app, List<AppInfo> all)
        {
            if (app.IsMachineWide && !Util.IsAdmin)
            {
                var r = MessageBox.Show(owner, "\"" + app.Name + "\" is installed for all users. Removing its files and registry entries needs administrator rights.\n\n"
                    + "Restart StorageBuddy as administrator now?\n(No = continue anyway; items that need admin will be skipped.)",
                    "Force removal", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.Yes) { Util.RestartAsAdmin(); return; }
            }

            string intro = "Force removal of \"" + app.Name + "\"\n\nThis deletes the program's files and registry entries directly. Use it for programs whose uninstaller is missing or broken. "
                + "You'll see everything that was found and can untick items before anything is deleted.";
            bool runFirst = false;
            if (Uninstaller.HasUninstaller(app))
            {
                var r = MessageBox.Show(owner, intro + "\n\nRun the program's own uninstaller first?\n\nYes = run it, then clean up\nNo = skip it and remove directly",
                    "Force removal", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                if (r == DialogResult.Cancel) return;
                runFirst = r == DialogResult.Yes;
            }
            else if (MessageBox.Show(owner, intro, "Force removal", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            if (runFirst)
            {
                var outcome = RunUninstaller(owner, app);
                if (!outcome.Started)
                    MessageBox.Show(owner, (outcome.Message ?? "The uninstaller could not be started.") + "\n\nContinuing with the force removal.", "Force removal",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            ScanAndReview(owner, app, all, true);
        }

        public static void RemoveEntry(IWin32Window owner, AppInfo app)
        {
            if (app.KeyName == null) return;
            if (MessageBox.Show(owner, "Remove \"" + app.Name + "\" from the installed programs list?\n\nOnly the list entry is deleted (a backup is saved); no program files are touched. "
                    + "Use this for entries of programs that are already gone.", "Remove entry", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            var item = new Leftover
            {
                Kind = LeftoverKind.RegistryKey, Hive = app.Hive, View = app.View, SubKey = app.UninstallKeyPath,
                Path = Leftovers.RegDisplay(app.Hive, app.View, app.UninstallKeyPath)
            };
            var report = BusyDialog.Run(owner, "Removing entry", null, (ct, status) => Leftovers.Remove(app.Name, new List<Leftover> { item }, false, status));
            ShowReport(owner, report);
        }

        static Outcome RunUninstaller(IWin32Window owner, AppInfo app)
        {
            return BusyDialog.Run(owner, "Uninstalling " + app.Name, "The uninstaller has finished", (ct, status) =>
            {
                string msg;
                bool ok = Uninstaller.RunAndWait(app, ct, status, out msg);
                return new Outcome { Started = ok, Message = msg };
            });
        }

        static void ScanAndReview(IWin32Window owner, AppInfo app, List<AppInfo> all, bool force)
        {
            var items = BusyDialog.Run(owner, "Looking for leftovers of " + app.Name, null, (ct, status) =>
            {
                status("Searching folders and the registry...");
                return Leftovers.Scan(app, all, force, ct);
            });
            bool still = Uninstaller.StillInstalled(app);
            if (items == null || items.Count == 0)
            {
                MessageBox.Show(owner, still ? "\"" + app.Name + "\" still appears to be installed (the uninstaller may have been cancelled). No leftovers were found."
                                             : "\"" + app.Name + "\" was removed. No leftovers were found.", "Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var f = new LeftoversForm(app, items, force, still && !force))
                f.ShowDialog(owner);
        }

        public static void ShowReport(IWin32Window owner, RemovalReport r)
        {
            var lines = new List<string>();
            lines.Add("Removed " + r.Removed + " item(s)" + (r.BytesFreed > 0 ? ", freeing about " + Util.FormatSize(r.BytesFreed) : "") + ".");
            if (r.ScheduledForReboot > 0) lines.Add(r.ScheduledForReboot + " item(s) are in use and will be removed when you restart Windows.");
            if (r.Failed.Count > 0)
            {
                lines.Add("");
                lines.Add("Could not remove:");
                lines.AddRange(r.Failed.Take(12).Select(f => "  •  " + f));
                if (r.Failed.Count > 12) lines.Add("  ... and " + (r.Failed.Count - 12) + " more");
            }
            if (r.BackupFolder != null)
            {
                lines.Add("");
                lines.Add("Registry backup (double-click a .reg file to restore):");
                lines.Add(r.BackupFolder);
            }
            MessageBox.Show(owner, string.Join("\n", lines), "Done", MessageBoxButtons.OK, r.Failed.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        public static void OpenInRegedit(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                    if (k != null) k.SetValue("LastKey", "Computer\\" + path);
                Process.Start("regedit.exe");
            }
            catch { }
        }
    }

    /// <summary>Small modal "working..." dialog that runs a background job.</summary>
    internal sealed class BusyDialog : Form
    {
        readonly Label _status;
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        bool _done;

        BusyDialog(string title, string buttonText)
        {
            Text = "StorageBuddy";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Util.S(460), Util.S(buttonText == null ? 120 : 160));
            BackColor = Theme.Surface;
            ForeColor = Theme.TextPrimary;

            var head = new Label { Text = title, AutoSize = false, AutoEllipsis = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Location = new Point(Util.S(18), Util.S(16)), Size = new Size(Util.S(424), Util.S(26)) };
            _status = new Label { Text = "Working...", AutoSize = false, AutoEllipsis = true, ForeColor = Theme.TextSecondary, Location = new Point(Util.S(18), Util.S(48)), Size = new Size(Util.S(424), Util.S(20)) };
            var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(Util.S(18), Util.S(78)), Size = new Size(Util.S(424), Util.S(12)) };
            Controls.Add(head);
            Controls.Add(_status);
            Controls.Add(bar);
            if (buttonText != null)
            {
                var btn = Theme.MakeButton(buttonText, false);
                btn.Location = new Point(Util.S(18), Util.S(108));
                btn.Click += delegate { btn.Enabled = false; _status.Text = "Continuing..."; _cts.Cancel(); };
                Controls.Add(btn);
            }
            if (Theme.IsDark) ThemeManager.Apply(this, Theme.Light, Theme.Dark);
            FormClosing += (s, e) => { if (!_done) { e.Cancel = true; _cts.Cancel(); } };
        }

        void SetStatus(string s)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke((Action)(() => { if (!IsDisposed) _status.Text = s; })); } catch { }
        }

        public static T Run<T>(IWin32Window owner, string title, string buttonText, Func<CancellationToken, Action<string>, T> work)
        {
            using (var d = new BusyDialog(title, buttonText))
            {
                T result = default(T);
                Exception error = null;
                d.Shown += async delegate
                {
                    try { result = await Task.Run(() => work(d._cts.Token, d.SetStatus)); }
                    catch (Exception ex) { error = ex; }
                    d._done = true;
                    d.Close();
                };
                d.ShowDialog(owner);
                if (error != null) MessageBox.Show(owner, error.Message, "StorageBuddy", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return result;
            }
        }
    }

    /// <summary>Review window: everything found, with check boxes. Nothing is deleted until "Remove selected".</summary>
    internal sealed class LeftoversForm : Form
    {
        readonly AppInfo _app;
        readonly List<Leftover> _items;
        readonly BarListView _list;
        readonly CheckBox _recycle;
        readonly Label _summary;
        readonly Button _remove;

        public LeftoversForm(AppInfo app, List<Leftover> items, bool force, bool stillInstalled)
        {
            _app = app;
            _items = items;
            Text = (force ? "Force removal: " : "Leftovers: ") + app.Name;
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(Util.S(1040), Util.S(620));
            MinimumSize = new Size(Util.S(700), Util.S(400));
            ShowInTaskbar = false;
            BackColor = Theme.Window;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // ---- header
            var head = new Panel { Dock = DockStyle.Top, Height = Util.S(stillInstalled || !Util.IsAdmin ? 104 : 84), BackColor = Theme.Window, Padding = new Padding(Util.S(16), Util.S(12), Util.S(16), 0) };
            var title = new Label
            {
                Text = (force ? "Force removal of " : "Leftovers of ") + app.Name, AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Top, Height = Util.S(28),
                Font = new Font("Segoe UI", 13f, FontStyle.Bold), ForeColor = Theme.TextPrimary
            };
            var sub = new Label
            {
                AutoSize = false, Dock = DockStyle.Fill, ForeColor = Theme.TextSecondary,
                Text = items.Count + " item(s) found. Review the list. Unticked items are kept. Registry entries are backed up before removal (" + Leftovers.BackupRoot + ")."
                    + (stillInstalled ? "\n⚠ The program still appears to be installed (its uninstaller may have been cancelled), so its install folder and list entry are not pre-selected." : "")
                    + (!Util.IsAdmin ? "\nNot running as administrator: items in Program Files, ProgramData or HKEY_LOCAL_MACHINE may fail to delete." : "")
            };
            head.Controls.Add(sub);
            head.Controls.Add(title);

            // ---- list
            _list = new BarListView { DefaultItems = true, CheckBoxes = true, BackColor = Theme.Surface };
            _list.Columns.Add("Item", Util.S(500));
            _list.Columns.Add("Size", Util.S(90), HorizontalAlignment.Right);
            _list.Columns.Add("Type", Util.S(100));
            _list.Columns.Add("Note", Util.S(420));
            var groups = new Dictionary<string, ListViewGroup>();
            foreach (string g in new[] { "Files and folders", "Registry", "Services and startup" })
            {
                groups[g] = new ListViewGroup(g, g);
                _list.Groups.Add(groups[g]);
            }
            foreach (var lo in items)
            {
                var it = new ListViewItem(lo.Path) { Tag = lo, Group = groups[lo.Group], Checked = lo.Checked };
                it.SubItems.Add(lo.Size > 0 ? Util.FormatSize(lo.Size) : "");
                it.SubItems.Add(lo.KindText);
                it.SubItems.Add(lo.Note ?? "");
                if (lo.Note != null && lo.Note.StartsWith("⚠")) it.ForeColor = Theme.Critical;
                _list.Items.Add(it);
            }
            _list.ItemChecked += delegate { UpdateSummary(); };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open location", null, delegate { OpenSelected(); });
            menu.Items.Add("Copy path", null, delegate { var lo = SelectedItem(); if (lo != null) Util.CopyText(lo.Path); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Tick all", null, delegate { foreach (ListViewItem i in _list.Items) i.Checked = true; });
            menu.Items.Add("Untick all", null, delegate { foreach (ListViewItem i in _list.Items) i.Checked = false; });
            _list.MouseClick += (s, e) => { if (e.Button == MouseButtons.Right) menu.Show(_list, e.Location); };
            _list.DoubleClick += delegate { OpenSelected(); };

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(Util.S(1)) };
            host.Controls.Add(_list);

            // ---- footer
            var foot = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 4, BackColor = Theme.Window, Padding = new Padding(Util.S(16), Util.S(10), Util.S(16), Util.S(12)) };
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _recycle = new CheckBox { Text = "Move files and folders to the Recycle Bin", Checked = true, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.TextPrimary };
            _summary = new Label { AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.TextSecondary, Margin = new Padding(Util.S(16), 0, 0, 0) };
            _remove = Theme.MakeButton("Remove selected", true);
            var close = Theme.MakeButton("Close", false);
            close.Margin = new Padding(0);
            close.Click += delegate { Close(); };
            _remove.Click += delegate { RemoveSelected(); };
            foot.Controls.Add(_recycle, 0, 0);
            foot.Controls.Add(_summary, 1, 0);
            foot.Controls.Add(_remove, 2, 0);
            foot.Controls.Add(close, 3, 0);

            Controls.Add(host);
            Controls.Add(foot);
            Controls.Add(head);
            CancelButton = close;
            UpdateSummary();
            if (Theme.IsDark) ThemeManager.Apply(this, Theme.Light, Theme.Dark);
        }

        Leftover SelectedItem() { return _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as Leftover : null; }

        void OpenSelected()
        {
            var lo = SelectedItem();
            if (lo == null) return;
            if (lo.Kind == LeftoverKind.Folder || lo.Kind == LeftoverKind.File) Util.OpenInExplorer(lo.Path, true);
            else if (lo.Kind == LeftoverKind.RegistryKey || lo.Kind == LeftoverKind.RegistryValue) UninstallFlow.OpenInRegedit(Leftovers.RegDisplay(lo.Hive, lo.View, lo.SubKey));
        }

        List<Leftover> Checked()
        {
            return _list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (Leftover)i.Tag).ToList();
        }

        void UpdateSummary()
        {
            var c = Checked();
            long bytes = c.Where(x => x.Size > 0).Sum(x => x.Size);
            _summary.Text = c.Count + " of " + _items.Count + " selected" + (bytes > 0 ? "  ·  " + Util.FormatSize(bytes) : "");
            _remove.Enabled = c.Count > 0;
        }

        void RemoveSelected()
        {
            var chosen = Checked();
            if (chosen.Count == 0) return;
            foreach (var lo in _items) lo.Checked = chosen.Contains(lo);

            string msg = "Remove " + chosen.Count + " selected item(s) of \"" + _app.Name + "\"?\n\n"
                + (_recycle.Checked ? "Files and folders go to the Recycle Bin. " : "Files and folders are deleted permanently. ")
                + "Registry entries are backed up first.";
            if (MessageBox.Show(this, msg, "Confirm removal", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            // programs still running from those folders would block deletion
            var folders = chosen.Where(x => x.Kind == LeftoverKind.Folder).Select(x => x.Path).ToList();
            var running = Leftovers.ProcessesIn(folders);
            if (running.Count > 0)
            {
                string names = string.Join(", ", running.Select(p => p.ProcessName).Distinct().Take(8));
                var r = MessageBox.Show(this, "These programs are running from the folders being removed:\n\n" + names + "\n\nClose them now? (Unsaved work in them will be lost.)",
                    "Programs running", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                if (r == DialogResult.Cancel) { foreach (var p in running) p.Dispose(); return; }
                if (r == DialogResult.Yes)
                    foreach (var p in running) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
                foreach (var p in running) p.Dispose();
            }

            bool recycle = _recycle.Checked;
            var items = _items;
            string name = _app.Name;
            var report = BusyDialog.Run(this, "Removing leftovers of " + name, null, (ct, status) => Leftovers.Remove(name, items, recycle, status));
            if (report == null) return;
            UninstallFlow.ShowReport(this, report);
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
