using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace StorageBuddy
{
    internal sealed class Palette
    {
        public Color Window, Surface, Border, Track, TextPrimary, TextSecondary, Banner, SelBack, Accent, AccentHover, Critical, Other;
        public Color[] Series;
    }

    /// <summary>Colors of the current theme. Categorical order is fixed (validated palette); extras fold to neutral gray.</summary>
    internal static class Theme
    {
        static Color H(string s) { return ColorTranslator.FromHtml(s); }

        public static readonly Palette Light = new Palette
        {
            Window = H("#f4f6f9"), Surface = Color.FromArgb(255, 255, 255), Border = H("#dde1e7"), Track = H("#e6e9ee"),
            TextPrimary = H("#191919"), TextSecondary = H("#666666"), Banner = H("#fff6dc"), SelBack = H("#cce8ff"),
            Accent = H("#257de0"), AccentHover = H("#1b64be"), Critical = H("#d03b3b"), Other = H("#b4b4b4"),
            Series = new[] { H("#257de0"), H("#f47230"), H("#00b894"), H("#f2a600"), H("#ee7fac"), H("#008a17"), H("#6a4ce2"), H("#ec4647") },
        };

        public static readonly Palette Dark = new Palette
        {
            Window = H("#1c1c1c"), Surface = H("#262626"), Border = H("#3f3f3f"), Track = H("#383838"),
            TextPrimary = H("#efefef"), TextSecondary = H("#a3a3a3"), Banner = H("#3a321e"), SelBack = H("#24496f"),
            Accent = H("#338ced"), AccentHover = H("#519ced"), Critical = H("#eb6263"), Other = H("#6b6b6b"),
            Series = new[] { H("#338ced"), H("#e76624"), H("#00a888"), H("#d28e05"), H("#e24d8b"), H("#0aac23"), H("#9887ef"), H("#eb6263") },
        };

        static Palette _p = Light;
        public static Palette Current { get { return _p; } }
        public static bool IsDark { get { return _p == Dark; } }

        public static Color Window { get { return _p.Window; } }
        public static Color Surface { get { return _p.Surface; } }
        public static Color Border { get { return _p.Border; } }
        public static Color Track { get { return _p.Track; } }
        public static Color TextPrimary { get { return _p.TextPrimary; } }
        public static Color TextSecondary { get { return _p.TextSecondary; } }
        public static Color Banner { get { return _p.Banner; } }
        public static Color SelBack { get { return _p.SelBack; } }
        public static Color Accent { get { return _p.Accent; } }
        public static Color AccentDark { get { return _p.AccentHover; } }
        public static Color Critical { get { return _p.Critical; } }
        public static Color Other { get { return _p.Other; } }
        public static Color[] Series { get { return _p.Series; } }

        public static void SetPalette(bool dark) { _p = dark ? Dark : Light; }

        // ---- preference (HKCU\Software\StorageBuddy\Theme = dark | light; default follows Windows)
        const string PrefKey = @"Software\StorageBuddy";

        public static bool LoadDarkPreference()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(PrefKey))
                {
                    string v = k == null ? null : k.GetValue("Theme") as string;
                    if (v == "dark") return true;
                    if (v == "light") return false;
                }
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    if (v is int) return (int)v == 0;
                }
            }
            catch { }
            return false;
        }

        public static void SaveDarkPreference(bool dark)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(PrefKey))
                    if (k != null) k.SetValue("Theme", dark ? "dark" : "light");
            }
            catch { }
        }

        /// <summary>Mixes a color toward the surface (amount 0 = original, 1 = surface).</summary>
        public static Color Tint(Color c, float amount)
        {
            Color s = Surface;
            return Color.FromArgb(
                (int)(c.R + (s.R - c.R) * amount),
                (int)(c.G + (s.G - c.G) * amount),
                (int)(c.B + (s.B - c.B) * amount));
        }

        /// <summary>Readable text color (near-black or white) for a fill.</summary>
        public static Color TextOn(Color fill)
        {
            double l = 0.2126 * Lin(fill.R) + 0.7152 * Lin(fill.G) + 0.0722 * Lin(fill.B);
            return l > 0.36 ? Light.TextPrimary : Color.FromArgb(255, 255, 255);
        }

        static double Lin(int c)
        {
            double v = c / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        public static Button MakeButton(string text, bool primary)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat,
                Padding = new Padding(10, 3, 10, 3),
                Margin = new Padding(0, 0, 8, 0),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
                Tag = primary ? "primary" : "secondary",
            };
            StyleButton(b, primary);
            b.EnabledChanged += delegate { StyleButton(b, primary); };
            return b;
        }

        public static void StyleButton(Button b, bool primary)
        {
            if (!b.Enabled)
            {
                b.BackColor = IsDark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(236, 238, 241);
                b.ForeColor = TextSecondary;
                b.FlatAppearance.BorderColor = Border;
                return;
            }
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = Color.FromArgb(255, 255, 255);
                b.FlatAppearance.BorderColor = AccentDark;
                b.FlatAppearance.MouseOverBackColor = AccentDark;
                b.FlatAppearance.MouseDownBackColor = AccentDark;
            }
            else
            {
                b.BackColor = Surface;
                b.ForeColor = TextPrimary;
                b.FlatAppearance.BorderColor = Border;
                b.FlatAppearance.MouseOverBackColor = Tint(Accent, IsDark ? 0.7f : 0.88f);
                b.FlatAppearance.MouseDownBackColor = Tint(Accent, IsDark ? 0.6f : 0.8f);
            }
        }

        public static void DrawBar(Graphics g, Rectangle r, double fraction, Color fill)
        {
            using (var b = new SolidBrush(Track)) g.FillRectangle(b, r);
            if (fraction <= 0) return;
            if (fraction > 1) fraction = 1;
            int w = Math.Max(1, (int)Math.Round(r.Width * fraction));
            using (var b = new SolidBrush(fill)) g.FillRectangle(b, r.X, r.Y, w, r.Height);
        }
    }

    /// <summary>Re-colors a control tree from one palette to another and applies native dark/light visuals.</summary>
    internal static class ThemeManager
    {
        public static void Apply(Control root, Palette from, Palette to)
        {
            var map = new Dictionary<int, Color>();
            Action<Color, Color> add = (a, b) => { int k = a.ToArgb(); if (!map.ContainsKey(k)) map[k] = b; };
            add(from.Surface, to.Surface); add(from.Window, to.Window); add(from.Border, to.Border); add(from.Track, to.Track);
            add(from.TextPrimary, to.TextPrimary); add(from.TextSecondary, to.TextSecondary); add(from.Banner, to.Banner);
            add(from.SelBack, to.SelBack); add(from.Accent, to.Accent); add(from.AccentHover, to.AccentHover); add(from.Critical, to.Critical);
            add(SystemColors.Window, to.Surface); add(SystemColors.WindowText, to.TextPrimary); add(SystemColors.ControlText, to.TextPrimary);
            add(SystemColors.Control, to.Window); add(SystemColors.GrayText, to.TextSecondary);

            root.SuspendLayout();
            Walk(root, map, to == Theme.Dark);
            root.ResumeLayout(true);
            root.Invalidate(true);
        }

        static Color M(Dictionary<int, Color> map, Color c)
        {
            Color r;
            return c.A != 0 && map.TryGetValue(c.ToArgb(), out r) ? r : c;
        }

        static void Walk(Control c, Dictionary<int, Color> map, bool dark)
        {
            var b = c as Button;
            string tag = b != null ? b.Tag as string : null;
            if (tag == "primary" || tag == "secondary") Theme.StyleButton(b, tag == "primary");
            else
            {
                Color nb = M(map, c.BackColor);
                if (nb.ToArgb() != c.BackColor.ToArgb()) { try { c.BackColor = nb; } catch { } }
                Color nf = M(map, c.ForeColor);
                if (nf.ToArgb() != c.ForeColor.ToArgb()) c.ForeColor = nf;
            }

            var lv = c as ListView;
            if (lv != null && !lv.VirtualMode)
                foreach (ListViewItem it in lv.Items)
                {
                    Color f = M(map, it.ForeColor);
                    if (f.ToArgb() != it.ForeColor.ToArgb()) it.ForeColor = f;
                }

            var tv = c as TreeView;
            if (tv != null)
            {
                tv.LineColor = Theme.TextSecondary;
                MapNodes(tv.Nodes, map);
            }

            var tm = c as TreemapView;
            if (tm != null) tm.Rebuild();

            var form = c as Form;
            if (form != null) SetTitleBar(form, dark);

            if (c.IsHandleCreated) NativeTheme(c, dark);
            else if (c is TextBox || c is ComboBox || c is ScrollableControl) c.HandleCreated += delegate { NativeTheme(c, Theme.IsDark); };

            foreach (Control ch in c.Controls) Walk(ch, map, dark);
        }

        static void MapNodes(TreeNodeCollection nodes, Dictionary<int, Color> map)
        {
            foreach (TreeNode n in nodes)
            {
                if (!n.ForeColor.IsEmpty) n.ForeColor = M(map, n.ForeColor);
                if (n.Nodes.Count > 0) MapNodes(n.Nodes, map);
            }
        }

        /// <summary>Native theme (scrollbars, headers, combo boxes) for one control. Also called when handles are created.</summary>
        public static void NativeTheme(Control c, bool dark)
        {
            try
            {
                if (c is ListView || c is TreeView)
                {
                    Native.AllowDarkModeForWindow(c.Handle, dark);
                    Native.SetWindowTheme(c.Handle, dark ? (c is ListView && ((ListView)c).Groups.Count > 0 ? "DarkMode_ItemsView" : "DarkMode_Explorer") : "Explorer", null);
                    var lv = c as ListView;
                    if (lv != null)
                    {
                        IntPtr hdr = Native.SendMessage(lv.Handle, Native.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                        if (hdr != IntPtr.Zero) Native.SetWindowTheme(hdr, dark ? "DarkMode_ItemsView" : "ItemsView", null);
                    }
                }
                else if (c is ComboBox)
                {
                    ((ComboBox)c).FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
                    Native.SetWindowTheme(c.Handle, dark ? "DarkMode_CFD" : null, null);
                }
                else if (c is TextBox && ((TextBox)c).Multiline)
                {
                    Native.SetWindowTheme(c.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
                }
                else if (c is ScrollableControl && ((ScrollableControl)c).AutoScroll)
                {
                    Native.SetWindowTheme(c.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
                }
            }
            catch { }
        }

        /// <summary>Hooks a control so its native theme follows the current palette whenever its handle is (re)created.</summary>
        public static void Track(Control c)
        {
            c.HandleCreated += delegate { NativeTheme(c, Theme.IsDark); };
        }

        public static void SetTitleBar(Form f, bool dark)
        {
            if (!f.IsHandleCreated) { f.HandleCreated += delegate { SetTitleBar(f, Theme.IsDark); }; return; }
            try
            {
                int v = dark ? 1 : 0;
                if (Native.DwmSetWindowAttribute(f.Handle, 20, ref v, 4) != 0)
                    Native.DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
                // nudge the non-client area to repaint
                if (f.Visible)
                {
                    Native.SendMessage(f.Handle, 0x0086 /* WM_NCACTIVATE */, IntPtr.Zero, IntPtr.Zero);
                    Native.SendMessage(f.Handle, 0x0086, new IntPtr(1), IntPtr.Zero);
                }
            }
            catch { }
        }
    }

    /// <summary>Menu renderer that follows the current palette.</summary>
    internal sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
    {
        sealed class Colors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color MenuItemBorder { get { return Theme.SelBack; } }
            public override Color MenuItemSelected { get { return Theme.SelBack; } }
            public override Color MenuItemSelectedGradientBegin { get { return Theme.SelBack; } }
            public override Color MenuItemSelectedGradientEnd { get { return Theme.SelBack; } }
            public override Color SeparatorDark { get { return Theme.Border; } }
            public override Color SeparatorLight { get { return Theme.Border; } }
        }

        public ThemedMenuRenderer() : base(new Colors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.TextPrimary : Theme.TextSecondary;
            base.OnRenderItemText(e);
        }
    }
}
