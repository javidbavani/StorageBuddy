using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace StorageBuddy
{
    /// <summary>Squarified treemap of a folder's contents (two levels deep).</summary>
    public sealed class TreemapView : Control
    {
        sealed class Cell
        {
            public RectangleF Rect;
            public DirNode Node;      // null = loose files of Owner
            public DirNode Owner;
            public int Depth;
            public Color Fill;
            public string Label;
            public long Size;
        }

        DirNode _root;
        readonly List<Cell> _cells = new List<Cell>();
        Cell _hover;
        readonly ToolTip _tip = new ToolTip { InitialDelay = 200, ReshowDelay = 100, AutoPopDelay = 15000 };
        bool _dirty = true;

        public event Action<DirNode> NodeClicked;
        public event Action<DirNode> NodeActivated;

        public TreemapView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
        }

        public DirNode Root
        {
            get { return _root; }
            set { _root = value; _dirty = true; _hover = null; Invalidate(); }
        }

        /// <summary>Re-computes colors (after a theme change).</summary>
        public void Rebuild()
        {
            BackColor = Theme.Surface;
            _dirty = true;
            Invalidate();
        }

        public DirNode NodeAt(Point p)
        {
            var c = CellAt(p);
            return c == null ? null : (c.Node ?? c.Owner);
        }

        protected override void OnResize(EventArgs e)
        {
            _dirty = true;
            base.OnResize(e);
        }

        struct Item { public long Size; public DirNode Node; public string Label; }

        static List<Item> ItemsOf(DirNode n)
        {
            var list = new List<Item>();
            if (n == null) return list;
            if (n.Children != null)
                foreach (var c in n.Children)
                    if (c.Size > 0) list.Add(new Item { Size = c.Size, Node = c, Label = c.DisplayName });
            if (n.OwnSize > 0) list.Add(new Item { Size = n.OwnSize, Node = null, Label = "Files (" + Util.FormatCount(n.OwnFiles) + ")" });
            list.Sort((a, b) => b.Size.CompareTo(a.Size));
            return list;
        }

        void Build()
        {
            _cells.Clear();
            _dirty = false;
            if (_root == null) return;
            var area = new RectangleF(2, 2, Width - 4, Height - 4);
            if (area.Width < 10 || area.Height < 10) return;

            var items = ItemsOf(_root);
            var rects = Squarify(items, area);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var r = rects[i];
                if (r.Width < 1 || r.Height < 1) continue;
                // fixed categorical order for the 8 largest; the rest fold into neutral gray, loose files gray too
                Color fill = (it.Node != null && i < Theme.Series.Length) ? Theme.Series[i] : Theme.Other;
                var cell = new Cell { Rect = r, Node = it.Node, Owner = _root, Depth = 0, Fill = fill, Label = it.Label, Size = it.Size };
                _cells.Add(cell);

                // second level inside sufficiently large cells
                if (it.Node != null && r.Width > Util.S(70) && r.Height > Util.S(50) && it.Node.Children != null)
                {
                    var inner = new RectangleF(r.X + 3, r.Y + Util.S(21), r.Width - 6, r.Height - Util.S(21) - 3);
                    var sub = ItemsOf(it.Node);
                    var subRects = Squarify(sub, inner);
                    for (int j = 0; j < sub.Count; j++)
                    {
                        var sr = subRects[j];
                        if (sr.Width < 2 || sr.Height < 2) continue;
                        float shade = 0.35f + 0.45f * Math.Min(1f, j / 8f);
                        _cells.Add(new Cell
                        {
                            Rect = sr, Node = sub[j].Node, Owner = it.Node, Depth = 1,
                            Fill = Theme.Tint(fill, sub[j].Node == null ? 0.85f : shade),
                            Label = sub[j].Label, Size = sub[j].Size
                        });
                    }
                }
            }
        }

        static List<RectangleF> Squarify(List<Item> items, RectangleF rect)
        {
            var result = new List<RectangleF>(items.Count);
            double total = 0;
            foreach (var it in items) total += it.Size;
            if (total <= 0 || rect.Width <= 0 || rect.Height <= 0)
            {
                foreach (var it in items) result.Add(RectangleF.Empty);
                return result;
            }
            double scale = rect.Width * (double)rect.Height / total;
            var v = new double[items.Count];
            for (int i = 0; i < v.Length; i++) v[i] = items[i].Size * scale;

            double x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
            int start = 0;
            while (start < v.Length)
            {
                double side = Math.Min(w, h);
                if (side <= 0) { while (result.Count < v.Length) result.Add(RectangleF.Empty); break; }
                int end = start;
                double sum = 0, worst = double.MaxValue;
                while (end < v.Length)
                {
                    double ns = sum + v[end];
                    double vmax = v[start], vmin = v[end];
                    double s2 = side * side, ns2 = ns * ns;
                    double wr = Math.Max(s2 * vmax / ns2, ns2 / (s2 * Math.Max(vmin, 1e-9)));
                    if (wr > worst) break;
                    worst = wr;
                    sum = ns;
                    end++;
                }
                if (w >= h)
                {
                    double colW = sum / h;
                    double yy = y;
                    for (int k = start; k < end; k++)
                    {
                        double hh = v[k] / colW;
                        result.Add(new RectangleF((float)x, (float)yy, (float)colW, (float)hh));
                        yy += hh;
                    }
                    x += colW; w -= colW;
                }
                else
                {
                    double rowH = sum / w;
                    double xx = x;
                    for (int k = start; k < end; k++)
                    {
                        double ww = v[k] / rowH;
                        result.Add(new RectangleF((float)xx, (float)y, (float)ww, (float)rowH));
                        xx += ww;
                    }
                    y += rowH; h -= rowH;
                }
                start = end;
            }
            return result;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_dirty) Build();
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_root == null || _cells.Count == 0)
            {
                TextRenderer.DrawText(g, _root == null ? "Run a scan to see the treemap." : "This folder is empty.",
                    Font, ClientRectangle, Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            g.SmoothingMode = SmoothingMode.None;
            using (var gap = new Pen(BackColor, 2f))
            using (var small = new Font(Font.FontFamily, Font.Size * 0.9f))
            {
                foreach (var c in _cells)
                {
                    var r = Rectangle.Round(c.Rect);
                    using (var b = new SolidBrush(c.Fill)) g.FillRectangle(b, r);
                    g.DrawRectangle(gap, r);

                    Color text = c.Depth == 0 ? Theme.TextOn(c.Fill) : Theme.TextPrimary;

                    if (c.Depth == 0 && r.Width > 40 && r.Height > 16)
                    {
                        string label = c.Label + "  " + Util.FormatSize(c.Size);
                        TextRenderer.DrawText(g, label, Font, new Rectangle(r.X + 4, r.Y + 2, r.Width - 8, Util.S(18)), text,
                            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                    else if (c.Depth == 1 && r.Width > 50 && r.Height > 30)
                    {
                        TextRenderer.DrawText(g, c.Label + "\n" + Util.FormatSize(c.Size), small, new Rectangle(r.X + 3, r.Y + 2, r.Width - 6, r.Height - 4), text,
                            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
                    }
                }
                if (_hover != null)
                {
                    using (var p = new Pen(Theme.TextPrimary, 2f)) g.DrawRectangle(p, Rectangle.Round(_hover.Rect));
                }
            }
        }

        Cell CellAt(Point p)
        {
            if (_dirty) Build();
            // deepest cell wins
            for (int i = _cells.Count - 1; i >= 0; i--)
                if (_cells[i].Rect.Contains(p)) return _cells[i];
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var c = CellAt(e.Location);
            if (c != _hover)
            {
                _hover = c;
                Invalidate();
                if (c != null)
                {
                    string path = c.Node != null ? c.Node.FullPath : c.Owner.FullPath + "  (loose files)";
                    double frac = _root.Size > 0 ? (double)c.Size / _root.Size : 0;
                    _tip.SetToolTip(this, path + "\n" + Util.FormatSize(c.Size) + "  ·  " + Util.FormatPercent(frac) + " of " + _root.DisplayName);
                }
                else _tip.SetToolTip(this, null);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = null;
            _tip.SetToolTip(this, null);
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var c = CellAt(e.Location);
            if (c != null && c.Node != null && NodeClicked != null && e.Button == MouseButtons.Left) NodeClicked(c.Node);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            var c = CellAt(e.Location);
            if (c == null || e.Button != MouseButtons.Left) return;
            // drill into the top-level folder that contains the clicked cell
            DirNode target = c.Depth == 1 ? c.Owner : c.Node;
            if (target != null && target.Children != null && NodeActivated != null) NodeActivated(target);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }
}
