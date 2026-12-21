using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using IStream = System.Runtime.InteropServices.ComTypes.IStream;

namespace StorageBuddy
{
    /// <summary>Something to preview: a file, or a folder from the scan.</summary>
    public sealed class QuickLookItem
    {
        public string Path;
        public DirNode Folder;     // set for folders
        public long Size;
        public DateTime Modified;
        public bool IsFolder { get { return Folder != null; } }
    }

    /// <summary>
    /// Space-bar preview, like Quick Look on macOS. A floating window that doesn't take the focus, so the list
    /// underneath keeps the keyboard: arrow keys move through the list and the preview follows.
    /// What it shows, in order:
    ///   images (GDI+ formats) and text/code files in built-in viewers that follow the app's theme,
    ///   anything with a Windows preview handler (the same plugins Explorer's preview pane uses: PDF, Office, HTML ...),
    ///   otherwise the shell thumbnail (video frames, WebP/HEIC with codecs) or the big icon, with the details.
    /// It only reads; nothing is written or changed.
    /// </summary>
    internal sealed class QuickLookWindow : Form
    {
        static Rectangle _lastBounds;   // kept for the session

        readonly Panel _body, _foot;
        readonly Label _name, _details;
        readonly Button _open, _reveal;
        readonly System.Windows.Forms.Timer _debounce;
        Control _view;
        QuickLookItem _item, _pending;
        bool _hasItem;
        int _generation;

        /// <summary>Up/Down pressed while the preview window itself has the focus: -1 or +1.</summary>
        public event Action<int> NavigateRequested;
        /// <summary>The control that should get the keyboard back after a preview handler grabbed it.</summary>
        public Control FocusReturn;

        public QuickLookWindow(Form owner)
        {
            Owner = owner;
            Text = "Quick Look";
            Font = owner.Font;
            Icon = owner.Icon;
            ShowInTaskbar = false;
            MinimizeBox = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(Util.S(380), Util.S(300));
            BackColor = Theme.Window;
            ForeColor = Theme.TextPrimary;
            Bounds = InitialBounds(owner);

            _body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };

            _foot = new Panel { Dock = DockStyle.Bottom, Height = Util.S(58), BackColor = Theme.Surface };
            _name = new Label { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = Theme.TextPrimary, Font = new Font(Font, FontStyle.Bold) };
            _details = new Label { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = Theme.TextSecondary };
            _open = Theme.MakeButton("Open", true);
            _reveal = Theme.MakeButton("Show in Explorer", false);
            _open.TabStop = _reveal.TabStop = false;
            _open.Click += delegate { OpenItem(); };
            _reveal.Click += delegate { if (_item != null) Util.OpenInExplorer(_item.Path, true); };
            _foot.Controls.Add(_name);
            _foot.Controls.Add(_details);
            _foot.Controls.Add(_open);
            _foot.Controls.Add(_reveal);
            _foot.Layout += delegate { LayoutFoot(); };
            var line = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Border };

            Controls.Add(_body);
            Controls.Add(line);
            Controls.Add(_foot);

            _debounce = new System.Windows.Forms.Timer { Interval = 90 };
            _debounce.Tick += delegate { _debounce.Stop(); LoadItem(_pending); };

            ThemeManager.Apply(this, Theme.Light, Theme.Current);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        static Rectangle InitialBounds(Form owner)
        {
            if (!_lastBounds.IsEmpty && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(_lastBounds))) return _lastBounds;
            var area = Screen.FromControl(owner).WorkingArea;
            int w = Math.Min(area.Width, Math.Max(Util.S(720), owner.Width * 62 / 100));
            int h = Math.Min(area.Height, Math.Max(Util.S(540), owner.Height * 80 / 100));
            int x = owner.Left + (owner.Width - w) / 2, y = owner.Top + (owner.Height - h) / 2;
            x = Math.Max(area.Left, Math.Min(x, area.Right - w));
            y = Math.Max(area.Top, Math.Min(y, area.Bottom - h));
            return new Rectangle(x, y, w, h);
        }

        void LayoutFoot()
        {
            int pad = Util.S(14), gap = Util.S(8);
            int right = _foot.ClientSize.Width - pad;
            int by = (_foot.ClientSize.Height - _open.Height) / 2;
            _open.Location = new Point(right - _open.Width, by);
            _reveal.Location = new Point(_open.Left - gap - _reveal.Width, by);
            int textW = Math.Max(Util.S(40), _reveal.Left - gap - pad);
            int lh = _name.Font.Height + Util.S(2);
            _name.SetBounds(pad, Util.S(10), textW, lh);
            _details.SetBounds(pad, Util.S(10) + lh + Util.S(1), textW, _details.Font.Height + Util.S(2));
        }

        // ------------------------------------------------------------------ public

        /// <summary>Shows an item; null shows "nothing to preview". Quick changes (holding an arrow key) are coalesced.</summary>
        public void ShowItem(QuickLookItem item)
        {
            if (IsDisposed) return;
            if (_hasItem && Same(_item, item)) { _debounce.Stop(); _pending = item; return; }
            _pending = item;
            if (!Visible)
            {
                Show();
                Update();
                LoadItem(item);
            }
            else
            {
                _debounce.Stop();
                _debounce.Start();
            }
        }

        static bool Same(QuickLookItem a, QuickLookItem b)
        {
            if (a == null || b == null) return a == b;
            return a.IsFolder == b.IsFolder && string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape:
                case Keys.Space:
                    Close();
                    return true;
                case Keys.Enter:
                    OpenItem();
                    return true;
                case Keys.Up:
                case Keys.Down:
                    if (ActiveControl is TextBoxBase) break;
                    if (NavigateRequested != null) NavigateRequested(keyData == Keys.Down ? 1 : -1);
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void OpenItem()
        {
            if (_item == null) return;
            if (_item.IsFolder) Util.OpenInExplorer(_item.Path, false);
            else Util.OpenFile(_item.Path);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (WindowState == FormWindowState.Normal) _lastBounds = Bounds;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _generation++;
                _debounce.Dispose();
                ClearView();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ loading

        static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".bmp", ".dib", ".gif", ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".tif", ".tiff", ".ico",
        };

        static readonly HashSet<string> TextExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".text", ".log", ".md", ".markdown", ".csv", ".tsv", ".json", ".jsonc", ".xml", ".yml", ".yaml", ".toml",
            ".ini", ".cfg", ".conf", ".config", ".properties", ".env", ".cs", ".csproj", ".vbproj", ".props", ".targets", ".sln",
            ".vb", ".fs", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".py", ".pyw", ".rb", ".php", ".java", ".kt", ".kts",
            ".go", ".rs", ".c", ".h", ".cpp", ".hpp", ".cc", ".cxx", ".hh", ".m", ".mm", ".swift", ".lua", ".pl", ".r", ".sql",
            ".sh", ".bash", ".zsh", ".fish", ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".reg", ".css", ".scss", ".sass", ".less",
            ".vue", ".svelte", ".gitignore", ".gitattributes", ".gitmodules", ".editorconfig", ".dockerfile", ".gradle", ".cmake",
            ".mk", ".tex", ".srt", ".vtt", ".ass", ".nfo", ".inf", ".manifest", ".graphql", ".gql", ".proto", ".dart", ".ex",
            ".exs", ".hs", ".clj", ".scala", ".vbs", ".ahk", ".nsi", ".iss", ".patch", ".diff", ".cue", ".m3u", ".m3u8", ".pls",
            ".lst", ".asm", ".s", ".glsl", ".hlsl", ".shader", ".vcxproj", ".filters", ".resx", ".xaml", ".plist", ".url",
        };

        const long MaxImageBytes = 150L * 1024 * 1024;
        const long MaxSniffBytes = 16L * 1024 * 1024;

        void LoadItem(QuickLookItem item)
        {
            _pending = null;
            _item = item;
            _hasItem = true;
            int gen = ++_generation;
            ClearView();

            _open.Enabled = _reveal.Enabled = item != null;
            if (item == null)
            {
                Text = "Quick Look";
                _name.Text = "";
                _details.Text = "";
                SetView(new PreviewPicture { Lines = { "Nothing to preview" } });
                return;
            }

            string name = item.IsFolder ? item.Folder.DisplayName : Path.GetFileName(item.Path);
            Text = name;
            _name.Text = name;
            _details.Text = Details(item);
            _open.Text = item.IsFolder ? "Open folder" : "Open";
            LayoutFoot();

            if (item.IsFolder) { ShowFolder(item, gen); return; }

            string ext = Path.GetExtension(item.Path);
            if (ImageExts.Contains(ext) && item.Size <= MaxImageBytes)
            {
                RunAsync(gen, () => LoadImage(item.Path), img =>
                {
                    if (img == null) { ShowFallback(item, gen); return; }
                    SetView(new PreviewPicture { Image = img, Checker = true });
                });
                return;
            }
            if (TextExts.Contains(ext))
            {
                RunAsync(gen, () => ReadText(item.Path, false), text =>
                {
                    if (text == null) ShowFallback(item, gen); else ShowText(text, ext);
                });
                return;
            }
            if (TryHandler(item.Path)) return;
            if (item.Size <= MaxSniffBytes)
            {
                RunAsync(gen, () => ReadText(item.Path, true), text =>
                {
                    if (text == null) ShowFallback(item, gen); else ShowText(text, ext);
                });
                return;
            }
            ShowFallback(item, gen);
        }

        /// <summary>Runs work off the UI thread and shows the result, unless another item was picked meanwhile.</summary>
        async void RunAsync<T>(int gen, Func<T> work, Action<T> show) where T : class
        {
            T result = null;
            try { result = await Task.Run(work); }
            catch { result = null; }
            if (gen != _generation || IsDisposed)
            {
                var d = result as IDisposable;
                if (d != null) d.Dispose();
                return;
            }
            show(result);
        }

        void ClearView()
        {
            if (_view == null) return;
            var v = _view;
            _view = null;
            _body.Controls.Remove(v);
            v.Dispose();
        }

        void SetView(Control c)
        {
            ClearView();
            c.Dock = DockStyle.Fill;
            if (c.BackColor == DefaultBackColor) c.BackColor = Theme.Window;
            if (c.ForeColor == DefaultForeColor) c.ForeColor = Theme.TextPrimary;
            c.Font = Font;
            _view = c;
            _body.Controls.Add(c);
            ThemeManager.Apply(c, Theme.Light, Theme.Current);
        }

        bool TryHandler(string path)
        {
            var host = new PreviewHost { BackColor = Theme.Surface };
            host.KeyFromPreview += k => { if (!IsDisposed) Close(); };
            SetView(host);
            if (!host.Open(path))
            {
                ClearView();
                return false;
            }
            // some handlers take the focus; give it back to the list so the arrow keys keep working
            if (FocusReturn != null && !FocusReturn.IsDisposed && FocusReturn.CanFocus)
            {
                Owner.Activate();
                FocusReturn.Focus();
            }
            return true;
        }

        void ShowText(string text, string ext)
        {
            bool wrap = ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) || ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
            var tb = new TextBox
            {
                Multiline = true, ReadOnly = true, WordWrap = wrap, ScrollBars = wrap ? ScrollBars.Vertical : ScrollBars.Both,
                BorderStyle = BorderStyle.None, TabStop = false, HideSelection = true, Dock = DockStyle.Fill,
                BackColor = Theme.Surface, ForeColor = Theme.TextPrimary,
            };
            var wrapPanel = new Panel { Padding = new Padding(Util.S(12), Util.S(10), Util.S(4), Util.S(4)), BackColor = Theme.Surface };
            wrapPanel.Controls.Add(tb);
            SetView(wrapPanel);
            tb.Font = new Font("Consolas", 10f);
            tb.Text = text;
            tb.Select(0, 0);
        }

        void ShowFolder(QuickLookItem item, int gen)
        {
            var d = item.Folder;
            var pic = new PreviewPicture();
            pic.Lines.Add(Util.FormatSize(d.Size));
            pic.Lines.Add(Util.FormatCount(d.Files) + " files  ·  " + Util.FormatCount(d.Dirs) + " folders");
            if (d.Denied) pic.Lines.Add("Couldn't be read (access denied)");
            else if (d.IsLink) pic.Lines.Add("Link to another location (not followed by the scan)");

            var rows = new List<KeyValuePair<string, long>>();
            if (d.Children != null) rows.AddRange(d.Children.Select(c => new KeyValuePair<string, long>(c.Name, c.Size)));
            if (d.OwnFiles > 0) rows.Add(new KeyValuePair<string, long>(Util.FormatCount(d.OwnFiles) + (d.OwnFiles == 1 ? " file" : " files") + " in this folder", d.OwnSize));
            rows = rows.OrderByDescending(r => r.Value).Take(10).ToList();
            if (rows.Count > 0)
            {
                pic.TableTitle = "Largest inside";
                pic.Table.AddRange(rows.Select(r => new KeyValuePair<string, string>(r.Key, Util.FormatSize(r.Value))));
            }
            SetView(pic);
            RunAsync(gen, () => ShellImage.Get(item.Path, Util.S(128), true), img => { if (img != null) pic.Image = img; });
        }

        /// <summary>No viewer: the shell thumbnail when there is one (videos, WebP, HEIC ...), else the big icon.</summary>
        void ShowFallback(QuickLookItem item, int gen)
        {
            var pic = new PreviewPicture();
            SetView(pic);
            int want = Math.Max(Util.S(256), Math.Min(1024, Math.Min(_body.Width, _body.Height)));
            RunAsync(gen, () => ShellImage.Get(item.Path, want, false), thumb =>
            {
                if (thumb != null) { pic.Image = thumb; return; }
                pic.Lines.Add(TypeName(item.Path));
                pic.Lines.Add("No preview for this file type. Press Enter to open it.");
                RunAsync(gen, () => ShellImage.Get(item.Path, Util.S(128), true), icon => { if (icon != null) pic.Image = icon; });
            });
        }

        static string Details(QuickLookItem item)
        {
            var parts = new List<string>();
            if (item.IsFolder)
            {
                parts.Add(item.Folder.IsScanRoot ? "Scanned folder" : "Folder");
                parts.Add(Util.FormatSize(item.Size));
            }
            else
            {
                parts.Add(TypeName(item.Path));
                parts.Add(Util.FormatSize(item.Size));
            }
            if (item.Modified > DateTime.MinValue) parts.Add("Modified " + item.Modified.ToString("g"));
            string dir = item.IsFolder ? item.Path : Path.GetDirectoryName(item.Path);
            if (!string.IsNullOrEmpty(dir)) parts.Add(dir);
            return string.Join("   ·   ", parts);
        }

        // ------------------------------------------------------------------ readers (worker threads)

        static Image LoadImage(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            var img = Image.FromStream(new MemoryStream(bytes), false, false);
            try
            {
                if (!ImageAnimator.CanAnimate(img) && Array.IndexOf(img.PropertyIdList, 0x0112) >= 0)
                {
                    RotateFlipType t;
                    switch (img.GetPropertyItem(0x0112).Value[0])
                    {
                        case 2: t = RotateFlipType.RotateNoneFlipX; break;
                        case 3: t = RotateFlipType.Rotate180FlipNone; break;
                        case 4: t = RotateFlipType.Rotate180FlipX; break;
                        case 5: t = RotateFlipType.Rotate90FlipX; break;
                        case 6: t = RotateFlipType.Rotate90FlipNone; break;
                        case 7: t = RotateFlipType.Rotate270FlipX; break;
                        case 8: t = RotateFlipType.Rotate270FlipNone; break;
                        default: t = RotateFlipType.RotateNoneFlipNone; break;
                    }
                    if (t != RotateFlipType.RotateNoneFlipNone) img.RotateFlip(t);
                }
            }
            catch { }
            return img;
        }

        const int MaxTextBytes = 512 * 1024;

        /// <summary>The start of a text file, decoded. With sniff, returns null for files that look binary.</summary>
        static string ReadText(string path, bool sniff)
        {
            byte[] buf;
            long length;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                length = fs.Length;
                buf = new byte[(int)Math.Min(MaxTextBytes, length)];
                int n = 0, r;
                while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
                if (n < buf.Length) Array.Resize(ref buf, n);
            }
            int bomLen;
            Encoding enc = FromBom(buf, out bomLen);
            if (enc == null)
            {
                if (sniff)
                    for (int i = 0; i < Math.Min(buf.Length, 8192); i++)
                        if (buf[i] == 0) return null;
                enc = IsUtf8(buf) ? (Encoding)new UTF8Encoding(false) : Encoding.Default;
            }
            string text = enc.GetString(buf, bomLen, buf.Length - bomLen);
            if (sniff && text.Take(4096).Count(ch => ch < ' ' && ch != '\r' && ch != '\n' && ch != '\t' && ch != '\f') > 8) return null;
            text = NormalizeNewlines(text.Replace("\0", ""));
            if (length > buf.Length)
                text += "\r\n\r\n[Showing the first " + Util.FormatSize(buf.Length) + " of " + Util.FormatSize(length) + "]";
            return text;
        }

        static Encoding FromBom(byte[] b, out int len)
        {
            len = 0;
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) { len = 3; return new UTF8Encoding(false); }
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) { len = 2; return Encoding.Unicode; }
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) { len = 2; return Encoding.BigEndianUnicode; }
            return null;
        }

        static bool IsUtf8(byte[] b)
        {
            // ignore a multi-byte character cut off at the end of the buffer
            int end = b.Length;
            for (int k = 1; k <= 3 && end - k >= 0; k++)
            {
                byte c = b[end - k];
                if ((c & 0xC0) == 0xC0) { end -= k; break; }
                if ((c & 0x80) == 0) break;
            }
            try { new UTF8Encoding(false, true).GetCharCount(b, 0, end); return true; }
            catch (DecoderFallbackException) { return false; }
        }

        static string NormalizeNewlines(string s)
        {
            var sb = new StringBuilder(s.Length + s.Length / 40);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\r') { sb.Append("\r\n"); if (i + 1 < s.Length && s[i + 1] == '\n') i++; }
                else if (c == '\n') sb.Append("\r\n");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ file type name

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref SHFILEINFO info, uint cb, uint flags);

        static string TypeName(string path)
        {
            string ext = Path.GetExtension(path);
            try
            {
                var fi = new SHFILEINFO();
                SHGetFileInfoW("file" + ext, Native.FILE_ATTRIBUTE_NORMAL, ref fi, (uint)Marshal.SizeOf(fi), 0x400 /* TYPENAME */ | 0x10 /* USEFILEATTRIBUTES */);
                if (!string.IsNullOrEmpty(fi.szTypeName)) return fi.szTypeName;
            }
            catch { }
            return string.IsNullOrEmpty(ext) ? "File" : ext.TrimStart('.').ToUpperInvariant() + " file";
        }
    }

    /// <summary>Draws an image scaled to fit (never enlarged), with optional caption lines and a two-column table below.</summary>
    internal sealed class PreviewPicture : Control
    {
        Image _image;
        Bitmap _scaled;
        bool _animating;
        public readonly List<string> Lines = new List<string>();
        public string TableTitle;
        public readonly List<KeyValuePair<string, string>> Table = new List<KeyValuePair<string, string>>();
        public bool Checker;   // checkerboard behind transparent images

        public PreviewPicture()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public Image Image
        {
            get { return _image; }
            set
            {
                StopAnimation();
                if (_image != null && _image != value) _image.Dispose();
                _image = value;
                DropScaled();
                if (_image != null && ImageAnimator.CanAnimate(_image))
                {
                    ImageAnimator.Animate(_image, OnFrame);
                    _animating = true;
                }
                Invalidate();
            }
        }

        void OnFrame(object sender, EventArgs e)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { DropScaled(); Invalidate(); })); } catch { }
        }

        void StopAnimation()
        {
            if (_animating && _image != null) ImageAnimator.StopAnimate(_image, OnFrame);
            _animating = false;
        }

        void DropScaled()
        {
            if (_scaled != null) { _scaled.Dispose(); _scaled = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopAnimation();
                DropScaled();
                if (_image != null) { _image.Dispose(); _image = null; }
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int pad = Util.S(18), gap = Util.S(14);
            var area = new Rectangle(pad, pad, Math.Max(1, Width - 2 * pad), Math.Max(1, Height - 2 * pad));

            int lineH = Font.Height + Util.S(4);
            using (var big = new Font(Font.FontFamily, Font.Size * 1.15f, FontStyle.Regular))
            {
                int textH = Lines.Count * lineH + (Lines.Count > 0 ? Util.S(4) : 0);
                int tableH = Table.Count > 0 ? (Table.Count + 1) * lineH + gap : 0;
                bool textOnly = Lines.Count > 0 || Table.Count > 0;

                // image size: fit into what's left, never enlarged
                Size isz = Size.Empty;
                if (_image != null)
                {
                    if (_animating) ImageAnimator.UpdateFrames(_image);
                    int maxH = Math.Max(1, area.Height - (textOnly ? textH + tableH + gap : 0));
                    double s = Math.Min(1.0, Math.Min((double)area.Width / _image.Width, (double)maxH / _image.Height));
                    isz = new Size(Math.Max(1, (int)(_image.Width * s)), Math.Max(1, (int)(_image.Height * s)));
                }
                int blockH = isz.Height + (textOnly ? (isz.Height > 0 ? gap : 0) + textH + tableH : 0);
                int y = area.Y + Math.Max(0, (area.Height - blockH) / 2);

                if (_image != null)
                {
                    var dest = new Rectangle(area.X + (area.Width - isz.Width) / 2, y, isz.Width, isz.Height);
                    if (Checker && (_image.Flags & (int)ImageFlags.HasAlpha) != 0) DrawChecker(g, dest);
                    if (dest.Size == _image.Size || _animating)
                    {
                        g.InterpolationMode = dest.Size == _image.Size ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
                        g.DrawImage(_image, dest);
                    }
                    else
                    {
                        if (_scaled == null || _scaled.Size != dest.Size)
                        {
                            DropScaled();
                            _scaled = new Bitmap(dest.Width, dest.Height, PixelFormat.Format32bppPArgb);
                            using (var sg = Graphics.FromImage(_scaled))
                            {
                                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                sg.CompositingMode = CompositingMode.SourceCopy;
                                using (var ia = new ImageAttributes())
                                {
                                    ia.SetWrapMode(WrapMode.TileFlipXY);
                                    sg.DrawImage(_image, new Rectangle(Point.Empty, dest.Size), 0, 0, _image.Width, _image.Height, GraphicsUnit.Pixel, ia);
                                }
                            }
                        }
                        g.DrawImageUnscaled(_scaled, dest.Location);
                    }
                    y += isz.Height + (textOnly ? gap : 0);
                }

                for (int i = 0; i < Lines.Count; i++)
                {
                    var f = i == 0 ? big : Font;
                    TextRenderer.DrawText(g, Lines[i], f, new Rectangle(area.X, y, area.Width, lineH + Util.S(4)),
                        i == 0 ? ForeColor : Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    y += lineH + (i == 0 ? Util.S(4) : 0);
                }

                if (Table.Count > 0)
                {
                    y += gap;
                    int tw = Math.Min(area.Width, Util.S(460));
                    int tx = area.X + (area.Width - tw) / 2;
                    int sizeW = Util.S(90);
                    using (var bold = new Font(Font, FontStyle.Bold))
                        TextRenderer.DrawText(g, TableTitle ?? "", bold, new Point(tx, y), ForeColor, TextFormatFlags.NoPrefix);
                    y += lineH;
                    using (var pen = new Pen(Theme.Border))
                        foreach (var row in Table)
                        {
                            g.DrawLine(pen, tx, y, tx + tw, y);
                            TextRenderer.DrawText(g, row.Key, Font, new Rectangle(tx, y + Util.S(2), tw - sizeW - Util.S(8), lineH), ForeColor,
                                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                            TextRenderer.DrawText(g, row.Value, Font, new Rectangle(tx + tw - sizeW, y + Util.S(2), sizeW, lineH), Theme.TextSecondary,
                                TextFormatFlags.Right | TextFormatFlags.NoPrefix);
                            y += lineH;
                        }
                }
            }
        }

        static void DrawChecker(Graphics g, Rectangle r)
        {
            int c = Util.S(8);
            using (var a = new SolidBrush(Theme.IsDark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(235, 235, 235)))
            using (var b = new SolidBrush(Theme.IsDark ? Color.FromArgb(44, 44, 44) : Color.White))
            {
                g.FillRectangle(b, r);
                var old = g.Clip;
                g.SetClip(r);
                for (int y = r.Top, row = 0; y < r.Bottom; y += c, row++)
                    for (int x = r.Left + (row % 2) * c; x < r.Right; x += 2 * c)
                        g.FillRectangle(a, x, y, c, c);
                g.Clip = old;
            }
        }
    }

    /// <summary>Shell thumbnails and big icons (IShellItemImageFactory), with their alpha channel.</summary>
    internal static class ShellImage
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHCreateItemFromParsingName")]
        static extern int CreateFactory(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        const int SIIGBF_ICONONLY = 0x4, SIIGBF_THUMBNAILONLY = 0x8;

        /// <summary>The thumbnail (iconOnly false: null when the file has none) or the icon, at most size × size.</summary>
        public static Bitmap Get(string path, int size, bool iconOnly)
        {
            IShellItemImageFactory f = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                if (CreateFactory(path, IntPtr.Zero, ref iid, out f) != 0 || f == null) return null;
                if (f.GetImage(new SIZE { cx = size, cy = size }, iconOnly ? SIIGBF_ICONONLY : SIIGBF_THUMBNAILONLY, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                return ToBitmap(hbm);
            }
            catch { return null; }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (f != null) Marshal.ReleaseComObject(f);
            }
        }

        static Bitmap ToBitmap(IntPtr hbm)
        {
            BITMAP bm;
            if (GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0) return null;
            var bmi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var bits = new byte[w * h * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(dc, hbm, 0, (uint)h, bits, ref bmi, 0) == 0) return null; }
            finally { ReleaseDC(IntPtr.Zero, dc); }

            // photos often come back with an all-zero alpha channel: treat them as opaque
            bool anyAlpha = false;
            for (int i = 3; i < bits.Length; i += 4) if (bits[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;

            // premultiplied or straight alpha? A color value above its alpha can only be straight.
            bool straight = false;
            for (int i = 0; i < bits.Length && !straight; i += 4)
            {
                byte a = bits[i + 3];
                straight = bits[i] > a || bits[i + 1] > a || bits[i + 2] > a;
            }
            var fmt = straight ? PixelFormat.Format32bppArgb : PixelFormat.Format32bppPArgb;

            var bmp = new Bitmap(w, h, fmt);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, fmt);
            try
            {
                for (int y = 0; y < h; y++) Marshal.Copy(bits, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
            }
            finally { bmp.UnlockBits(data); }
            return bmp;
        }
    }

    /// <summary>
    /// Hosts a Windows preview handler, the plugin Explorer's preview pane uses (PDF readers, Office, HTML ...).
    /// Handlers are started out of process (prevhost.exe), like Explorer does, so a misbehaving one can't take the app down.
    /// </summary>
    internal sealed class PreviewHost : Control
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public int message;
            public IntPtr wParam, lParam;
            public int time, ptX, ptY;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PREVIEWHANDLERFRAMEINFO { public IntPtr haccel; public uint cAccelEntries; }

        [StructLayout(LayoutKind.Sequential)]
        struct ACCEL { public byte fVirt; public ushort key, cmd; }

        [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPreviewHandler
        {
            void SetWindow(IntPtr hwnd, ref RECT rect);
            void SetRect(ref RECT rect);
            void DoPreview();
            void Unload();
            void SetFocus();
            void QueryFocus(out IntPtr phwnd);
            [PreserveSig] int TranslateAccelerator(ref MSG msg);
        }

        [ComImport, Guid("196bf9a5-b346-4ef0-aa1e-5dcdb76768b1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPreviewHandlerVisuals
        {
            [PreserveSig] int SetBackgroundColor(uint color);
            [PreserveSig] int SetFont(IntPtr plf);
            [PreserveSig] int SetTextColor(uint color);
        }

        [ComImport, Guid("fec87aaf-35f9-447a-adb7-20234491401a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IPreviewHandlerFrame
        {
            [PreserveSig] int GetWindowContext(out PREVIEWHANDLERFRAMEINFO info);
            [PreserveSig] int TranslateAccelerator(ref MSG msg);
        }

        [ComImport, Guid("fc4801a3-2ba9-11cf-a229-00aa003d7352"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IObjectWithSite
        {
            void SetSite([MarshalAs(UnmanagedType.IUnknown)] object site);
            void GetSite(ref Guid riid, out IntPtr site);
        }

        [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IInitializeWithStream { void Initialize(IStream stream, uint mode); }

        [ComImport, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IInitializeWithItem { void Initialize(IntPtr shellItem, uint mode); }

        [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IInitializeWithFile { void Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode); }

        [DllImport("ole32.dll")]
        static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryStringW(int flags, int str, string assoc, string extra, StringBuilder outBuf, ref int cch);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IntPtr template, out IStream stream);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHCreateItemFromParsingName")]
        static extern int CreateShellItem(string path, IntPtr pbc, ref Guid riid, out IntPtr item);

        [DllImport("user32.dll")] static extern IntPtr CreateAcceleratorTable([In] ACCEL[] accel, int count);
        [DllImport("user32.dll")] static extern bool DestroyAcceleratorTable(IntPtr h);

        const uint CLSCTX_INPROC_SERVER = 0x1, CLSCTX_LOCAL_SERVER = 0x4;
        const uint STGM_READ = 0x0, STGM_SHARE_DENY_NONE = 0x40;
        const int ASSOCSTR_SHELLEXTENSION = 16;
        const string IID_IPreviewHandler = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
        static readonly Guid IID_IUnknown = new Guid("00000000-0000-0000-C000-000000000046");
        static readonly Guid IID_IShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        object _handler;
        IStream _stream;
        Frame _frame;

        /// <summary>Esc or Space pressed while the preview itself had the keyboard.</summary>
        public event Action<Keys> KeyFromPreview;

        /// <summary>Backups for when the type's own handler is missing or broken (e.g. Adobe's replaced Edge's and fails to start).</summary>
        static readonly Dictionary<string, Guid[]> Backups = new Dictionary<string, Guid[]>(StringComparer.OrdinalIgnoreCase)
        {
            { ".pdf", new[] { new Guid("3A84F9C2-6164-485C-A7D9-4B27F8AC009E") /* Microsoft Edge PDF previewer */ } },
        };

        /// <summary>Handlers that couldn't even be started this session; not tried again.</summary>
        static readonly HashSet<Guid> _broken = new HashSet<Guid>();

        /// <summary>Every preview handler registered for the file's type, the one Explorer would use first.</summary>
        public static List<Guid> HandlersFor(string path)
        {
            var list = new List<Guid>();
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return list;
            Action<string> add = s =>
            {
                Guid g;
                if (!string.IsNullOrEmpty(s) && Guid.TryParse(s, out g) && !list.Contains(g)) list.Add(g);
            };

            var sb = new StringBuilder(64);
            int cch = sb.Capacity;
            if (AssocQueryStringW(0, ASSOCSTR_SHELLEXTENSION, ext, IID_IPreviewHandler, sb, ref cch) == 0) add(sb.ToString());

            try
            {
                var cr = Microsoft.Win32.Registry.ClassesRoot;
                Func<string, string> handlerOf = key =>
                {
                    using (var k = cr.OpenSubKey(key + @"\shellex\" + IID_IPreviewHandler))
                        return k == null ? null : k.GetValue(null) as string;
                };
                add(handlerOf(ext));
                add(handlerOf(@"SystemFileAssociations\" + ext));
                var progIds = new List<string>();
                using (var k = cr.OpenSubKey(ext))
                {
                    if (k != null)
                    {
                        var def = k.GetValue(null) as string;
                        if (!string.IsNullOrEmpty(def)) progIds.Add(def);
                        using (var ow = k.OpenSubKey("OpenWithProgids"))
                            if (ow != null) progIds.AddRange(ow.GetValueNames().Where(n => !string.IsNullOrEmpty(n)));
                        var perceived = k.GetValue("PerceivedType") as string;
                        if (!string.IsNullOrEmpty(perceived)) add(handlerOf(@"SystemFileAssociations\" + perceived));
                    }
                }
                foreach (var p in progIds.Distinct(StringComparer.OrdinalIgnoreCase)) add(handlerOf(p));
            }
            catch { }

            Guid[] backups;
            if (Backups.TryGetValue(ext, out backups))
                foreach (var g in backups)
                    if (!list.Contains(g))
                        using (var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\" + g.ToString("B")))
                            if (k != null) list.Add(g);
            return list;
        }

        /// <summary>Shows the file with the first handler that works. False when none does.</summary>
        public bool Open(string path)
        {
            foreach (var clsid in HandlersFor(path))
            {
                if (_broken.Contains(clsid)) continue;
                bool started;
                if (OpenWith(clsid, path, out started)) return true;
                if (!started) _broken.Add(clsid);
            }
            return false;
        }

        bool OpenWith(Guid clsid, string path, out bool started)
        {
            started = false;
            object obj = null;
            try
            {
                var iid = IID_IUnknown;
                if (CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref iid, out obj) != 0 || obj == null)
                {
                    obj = null;
                    if (CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out obj) != 0 || obj == null) return false;
                }
                var handler = obj as IPreviewHandler;
                if (handler == null) { Release(ref obj); return false; }
                started = true;

                var site = obj as IObjectWithSite;
                if (site != null)
                {
                    try
                    {
                        _frame = new Frame(this);
                        site.SetSite(_frame);
                    }
                    catch { }
                }
                if (!Initialize(obj, path)) { Release(ref obj); ReleaseStream(); DropFrame(); return false; }

                var visuals = obj as IPreviewHandlerVisuals;
                if (visuals != null)
                {
                    try
                    {
                        visuals.SetBackgroundColor((uint)ColorTranslator.ToWin32(Theme.Surface));
                        visuals.SetTextColor((uint)ColorTranslator.ToWin32(Theme.TextPrimary));
                    }
                    catch { }
                }

                var r = ClientRect();
                handler.SetWindow(Handle, ref r);
                handler.DoPreview();
                _handler = obj;
                return true;
            }
            catch
            {
                if (obj != null) { try { ((IPreviewHandler)obj).Unload(); } catch { } }
                Release(ref obj);
                ReleaseStream();
                DropFrame();
                return false;
            }
        }

        bool Initialize(object obj, string path)
        {
            // the same order Explorer uses: stream, shell item, file path
            var ws = obj as IInitializeWithStream;
            if (ws != null)
            {
                try
                {
                    IStream stm;
                    if (SHCreateStreamOnFileEx(path, STGM_READ | STGM_SHARE_DENY_NONE, 0, false, IntPtr.Zero, out stm) == 0 && stm != null)
                    {
                        _stream = stm;
                        ws.Initialize(stm, STGM_READ);
                        return true;
                    }
                }
                catch { ReleaseStream(); }
            }
            var wi = obj as IInitializeWithItem;
            if (wi != null)
            {
                IntPtr item = IntPtr.Zero;
                try
                {
                    var iid = IID_IShellItem;
                    if (CreateShellItem(path, IntPtr.Zero, ref iid, out item) == 0 && item != IntPtr.Zero)
                    {
                        wi.Initialize(item, STGM_READ);
                        return true;
                    }
                }
                catch { }
                finally { if (item != IntPtr.Zero) Marshal.Release(item); }
            }
            var wf = obj as IInitializeWithFile;
            if (wf != null)
            {
                try { wf.Initialize(path, STGM_READ); return true; }
                catch { }
            }
            return false;
        }

        RECT ClientRect()
        {
            return new RECT { Left = 0, Top = 0, Right = ClientSize.Width, Bottom = ClientSize.Height };
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            var h = _handler as IPreviewHandler;
            if (h == null) return;
            try { var r = ClientRect(); h.SetRect(ref r); } catch { }
        }

        public void Unload()
        {
            if (_handler != null)
            {
                try { ((IPreviewHandler)_handler).Unload(); } catch { }
                try { var s = _handler as IObjectWithSite; if (s != null) s.SetSite(null); } catch { }
                Release(ref _handler);
            }
            ReleaseStream();
            DropFrame();
        }

        void DropFrame()
        {
            if (_frame != null) { _frame.Dispose(); _frame = null; }
        }

        static void Release(ref object o)
        {
            if (o != null) { try { Marshal.FinalReleaseComObject(o); } catch { } }
            o = null;
        }

        void ReleaseStream()
        {
            if (_stream != null) { try { Marshal.FinalReleaseComObject(_stream); } catch { } }
            _stream = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Unload();
            base.Dispose(disposing);
        }

        void RaiseKey(Keys k)
        {
            var h = KeyFromPreview;
            if (h != null) h(k);
        }

        /// <summary>The frame the handler talks back to: it hands us Esc and Space when the preview has the keyboard.</summary>
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class Frame : IPreviewHandlerFrame, IDisposable
        {
            readonly PreviewHost _host;
            IntPtr _accel;

            public Frame(PreviewHost host)
            {
                _host = host;
                _accel = CreateAcceleratorTable(new[]
                {
                    new ACCEL { fVirt = 1 /* FVIRTKEY */, key = 0x1B /* Esc */, cmd = 1 },
                    new ACCEL { fVirt = 1, key = 0x20 /* Space */, cmd = 2 },
                }, 2);
            }

            public int GetWindowContext(out PREVIEWHANDLERFRAMEINFO info)
            {
                info = new PREVIEWHANDLERFRAMEINFO { haccel = _accel, cAccelEntries = _accel == IntPtr.Zero ? 0u : 2u };
                return 0;
            }

            public int TranslateAccelerator(ref MSG msg)
            {
                const int WM_KEYDOWN = 0x100;
                if (msg.message == WM_KEYDOWN)
                {
                    long vk = msg.wParam.ToInt64();
                    if (vk == 0x1B || vk == 0x20)
                    {
                        var k = vk == 0x1B ? Keys.Escape : Keys.Space;
                        try { if (!_host.IsDisposed) _host.BeginInvoke((Action)(() => _host.RaiseKey(k))); } catch { }
                        return 0; // S_OK: handled
                    }
                }
                return 1; // S_FALSE
            }

            public void Dispose()
            {
                if (_accel != IntPtr.Zero) { DestroyAcceleratorTable(_accel); _accel = IntPtr.Zero; }
            }
        }
    }
}
