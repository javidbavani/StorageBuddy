using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace StorageBuddy
{
    /// <summary>Details ListView that can draw a proportional bar in one column, with a themed header.</summary>
    public class BarListView : ListView
    {
        public int BarColumn = -1;
        public Func<ListViewItem, double> BarFraction;
        public Func<ListViewItem, Color> BarColor;
        /// <summary>Let Windows draw the rows (needed for check boxes and groups); only the header is custom.</summary>
        public bool DefaultItems;

        Func<ListViewItem, Image> _iconFor;
        /// <summary>Small icon drawn before the first column's text (null: none, the space is kept).
        /// The item's IndentCount indents icon and text.</summary>
        public Func<ListViewItem, Image> IconFor
        {
            get { return _iconFor; }
            set
            {
                _iconFor = value;
                // an image list is the only way to make Details rows taller than the font
                if (value != null && SmallImageList == null)
                    SmallImageList = new ImageList { ImageSize = new Size(1, ShellIcons.Size + Util.S(3)) };
            }
        }

        public BarListView()
        {
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            OwnerDraw = true;
            Dock = DockStyle.Fill;
            BorderStyle = BorderStyle.None;
            DoubleBuffered = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ThemeManager.NativeTheme(this, Theme.IsDark);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            var g = e.Graphics;
            var r = e.Bounds;
            using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, r);
            using (var p = new Pen(Theme.Border))
            {
                g.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
                g.DrawLine(p, r.Right - 1, r.Top + Util.S(5), r.Right - 1, r.Bottom - Util.S(6));
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (e.Header != null && e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
            var tr = new Rectangle(r.X + Util.S(6), r.Y, r.Width - Util.S(12), r.Height);
            TextRenderer.DrawText(g, e.Header == null ? "" : e.Header.Text, Font, tr, Theme.TextSecondary, flags);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            e.DrawDefault = DefaultItems; // otherwise sub-items do the drawing
            base.OnDrawItem(e);
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            if (e.Item == null || e.ColumnIndex >= Columns.Count) { e.DrawDefault = true; base.OnDrawSubItem(e); return; }
            var g = e.Graphics;
            var r = e.Bounds;
            if (e.ColumnIndex == 0) r = new Rectangle(r.X, r.Y, Columns[0].Width, r.Height); // sub-item 0 reports the whole row
            using (var bg = new SolidBrush(e.Item.Selected ? Theme.SelBack : BackColor)) g.FillRectangle(bg, r);
            Color fore = e.Item.ForeColor;

            if (e.ColumnIndex == BarColumn && BarFraction != null)
            {
                double frac = BarFraction(e.Item);
                int textW = Math.Min(Util.S(72), r.Width / 2);
                int barW = r.Width - textW - Util.S(10);
                if (barW > Util.S(12) && frac >= 0)
                {
                    var bar = new Rectangle(r.X + Util.S(4), r.Y + r.Height / 2 - Util.S(4), barW, Util.S(8));
                    Theme.DrawBar(g, bar, frac, BarColor != null ? BarColor(e.Item) : Theme.Accent);
                }
                var tr = new Rectangle(r.Right - textW - Util.S(4), r.Y, textW, r.Height);
                TextRenderer.DrawText(g, e.SubItem.Text, Font, tr, fore,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
            int left = Util.S(5);
            if (e.ColumnIndex == 0 && _iconFor != null)
            {
                int size = ShellIcons.Size;
                int x = r.X + Util.S(4) + e.Item.IndentCount * Util.S(20);
                var img = _iconFor(e.Item);
                if (img != null && x + size <= r.Right)
                    g.DrawImage(img, new Rectangle(x, r.Y + (r.Height - size) / 2, size, size));
                left = x - r.X + size + Util.S(6);
            }
            var rect = new Rectangle(r.X + left, r.Y, r.Width - left - Util.S(5), r.Height);
            TextRenderer.DrawText(g, e.SubItem.Text, Font, rect, fore, flags);
        }
    }

    /// <summary>Flat tab strip + page host (WinForms' TabControl can't be themed dark).</summary>
    public sealed class PageView : Panel
    {
        sealed class TabButton : Control
        {
            public bool Selected;
            bool _hover;
            public TabButton()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
            }
            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
                Color text = Selected || _hover ? Theme.TextPrimary : Theme.TextSecondary;
                TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height - Util.S(3)), text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                if (Selected)
                    using (var b = new SolidBrush(Theme.Accent))
                        g.FillRectangle(b, Util.S(8), Height - Util.S(3), Width - Util.S(16), Util.S(3));
            }
        }

        readonly Panel _header;
        readonly Panel _body;
        readonly List<TabButton> _tabs = new List<TabButton>();
        readonly List<Control> _pages = new List<Control>();
        readonly bool _large;
        Control _right;
        int _selected = -1;

        public event EventHandler SelectedIndexChanged;

        public PageView(bool large)
        {
            _large = large;
            Dock = DockStyle.Fill;
            _body = new Panel { Dock = DockStyle.Fill };
            _header = new Panel { Dock = DockStyle.Top, Height = Util.S(large ? 42 : 34), BackColor = large ? Theme.Window : Theme.Surface };
            Util.DoubleBuffer(_header);
            _header.Paint += (s, e) =>
            {
                using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, _header.Height - 1, _header.Width, _header.Height - 1);
            };
            _header.Layout += delegate { LayoutTabs(); };
            Controls.Add(_body);
            Controls.Add(_header);
        }

        public int AddPage(string title, Control content)
        {
            var t = new TabButton { Text = title };
            if (_large) t.Font = new Font("Segoe UI", 10f);
            int index = _tabs.Count;
            t.Click += delegate { SelectedIndex = index; };
            _tabs.Add(t);
            _header.Controls.Add(t);
            content.Dock = DockStyle.Fill;
            content.Visible = false;
            _pages.Add(content);
            _body.Controls.Add(content);
            if (_selected < 0) SelectedIndex = 0;
            LayoutTabs();
            return index;
        }

        public void SetRightControl(Control c)
        {
            _right = c;
            _header.Controls.Add(c);
            LayoutTabs();
        }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                if (value < 0 || value >= _pages.Count || value == _selected) return;
                _selected = value;
                for (int i = 0; i < _pages.Count; i++)
                {
                    _tabs[i].Selected = i == value;
                    _tabs[i].Invalidate();
                }
                _pages[value].Visible = true;
                _pages[value].BringToFront();
                for (int i = 0; i < _pages.Count; i++) if (i != value) _pages[i].Visible = false;
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        void LayoutTabs()
        {
            int x = Util.S(_large ? 12 : 6);
            foreach (var t in _tabs)
            {
                int w = TextRenderer.MeasureText(t.Text, t.Font).Width + Util.S(_large ? 30 : 24);
                t.Bounds = new Rectangle(x, 0, w, _header.Height - 1);
                x += w;
            }
            if (_right != null)
                _right.Location = new Point(_header.Width - _right.Width - Util.S(12), (_header.Height - _right.Height) / 2);
        }
    }

    public sealed class DriveData
    {
        public string Root;
        public string Label;
        public string Format;
        public DriveType Type;
        public long Total;
        public long Free;
        public bool Ready;
        public long Used { get { return Total - Free; } }

        public string Title
        {
            get
            {
                string name = string.IsNullOrEmpty(Label) ? TypeName : Label;
                return name + " (" + Root.TrimEnd('\\') + ")";
            }
        }

        public string TypeName
        {
            get
            {
                switch (Type)
                {
                    case DriveType.Fixed: return "Local Disk";
                    case DriveType.Removable: return "Removable Disk";
                    case DriveType.Network: return "Network Drive";
                    case DriveType.CDRom: return "Optical Drive";
                    case DriveType.Ram: return "RAM Disk";
                    default: return "Drive";
                }
            }
        }

        public static System.Collections.Generic.List<DriveData> Load()
        {
            var list = new System.Collections.Generic.List<DriveData>();
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); } catch { return list; }
            foreach (var d in drives)
            {
                try
                {
                    if (d.DriveType == DriveType.CDRom || d.DriveType == DriveType.NoRootDirectory || d.DriveType == DriveType.Unknown) continue;
                    var dd = new DriveData { Root = d.Name, Type = d.DriveType };
                    if (d.IsReady)
                    {
                        dd.Ready = true;
                        dd.Label = d.VolumeLabel;
                        dd.Format = d.DriveFormat;
                        dd.Total = d.TotalSize;
                        dd.Free = d.TotalFreeSpace;
                    }
                    if (dd.Ready) list.Add(dd);
                }
                catch { }
            }
            return list;
        }
    }

    /// <summary>A card showing one drive's usage.</summary>
    public sealed class DriveCard : Control
    {
        public readonly DriveData Drive;
        readonly Button _analyze;
        public event Action<DriveData> AnalyzeClicked;

        public DriveCard(DriveData d)
        {
            Drive = d;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(Util.S(360), Util.S(138));
            Margin = new Padding(0, 0, Util.S(14), Util.S(14));
            BackColor = Theme.Surface;

            _analyze = Theme.MakeButton("Analyze " + d.Root.TrimEnd('\\'), true);
            Controls.Add(_analyze);
            _analyze.Click += delegate { if (AnalyzeClicked != null) AnalyzeClicked(Drive); };
            Layout += delegate
            {
                _analyze.Location = new Point(Width - _analyze.Width - Util.S(14), Height - _analyze.Height - Util.S(12));
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using (var p = new Pen(Theme.Border)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);

            int x = Util.S(16), y = Util.S(12);
            using (var big = new Font(Font.FontFamily, Font.Size * 1.25f, FontStyle.Bold))
            {
                TextRenderer.DrawText(g, Drive.Title, big, new Rectangle(x, y, Width - 2 * x, Util.S(24)), Theme.TextPrimary,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            y += Util.S(26);
            string sub = Drive.TypeName + (string.IsNullOrEmpty(Drive.Format) ? "" : "  ·  " + Drive.Format) + "  ·  " + Util.FormatSize(Drive.Total);
            TextRenderer.DrawText(g, sub, Font, new Point(x, y), Theme.TextSecondary);
            y += Util.S(26);

            double frac = Drive.Total > 0 ? (double)Drive.Used / Drive.Total : 0;
            bool low = frac >= 0.9;
            var bar = new Rectangle(x, y, Width - 2 * x, Util.S(12));
            Theme.DrawBar(g, bar, frac, low ? Theme.Critical : Theme.Accent);
            y += Util.S(20);

            string line = Util.FormatSize(Drive.Free) + " free of " + Util.FormatSize(Drive.Total);
            TextRenderer.DrawText(g, line, Font, new Point(x, y), Theme.TextPrimary);
            string pct = Util.FormatPercent(frac) + " used" + (low ? "  ⚠ almost full" : "");
            TextRenderer.DrawText(g, pct, Font, new Point(x, y + Util.S(20)), low ? Theme.Critical : Theme.TextSecondary);
        }
    }

    /// <summary>Small horizontal toolbar (flow layout) docked at the top.</summary>
    public sealed class ToolBar : FlowLayoutPanel
    {
        public ToolBar()
        {
            Dock = DockStyle.Top;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WrapContents = true;
            Padding = new Padding(Util.S(10), Util.S(8), Util.S(10), Util.S(8));
            BackColor = Theme.Surface;
        }

        public Label AddLabel(string text)
        {
            var l = new Label { Text = text, AutoSize = true, Margin = new Padding(0, Util.S(6), Util.S(8), 0), ForeColor = Theme.TextSecondary };
            Controls.Add(l);
            return l;
        }
    }
}
