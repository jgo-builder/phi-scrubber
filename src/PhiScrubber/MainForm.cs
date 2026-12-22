using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PhiScrubber.Core;

namespace PhiScrubber
{
    public partial class MainForm : Form
    {
        Tokenizer _tok;
        string _keyProblem;
        readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 10f) };

        // ---- text mode
        readonly TextBox _in = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11f), AcceptsReturn = true };
        readonly RichTextBox _prev = new RichTextBox { ReadOnly = true, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11f), DetectUrls = false, HideSelection = false };
        List<Hit> _hits = new List<Hit>();
        string _scanned;                       // text that _hits refer to
        readonly List<string> _names = new List<string>();
        readonly List<(int start, int len, Hit hit)> _prevMap = new List<(int, int, Hit)>();

        // ---- image mode
        readonly ImagePanel _pic = new ImagePanel { Dock = DockStyle.Fill, BackColor = Color.Gainsboro };
        readonly ListBox _legend = new ListBox { Dock = DockStyle.Fill, Font = new Font("Consolas", 10f) };
        readonly RadioButton _modeName = new RadioButton { Text = "Drag = mark a NAME", Checked = true, AutoSize = true, Font = new Font("Segoe UI", 10f) };
        readonly RadioButton _modeBox = new RadioButton { Text = "Drag = plain black box", AutoSize = true, Font = new Font("Segoe UI", 10f) };
        Bitmap _img;            // working copy (no metadata)
        Bitmap _clean;          // flattened redacted copy after last clean copy
        readonly List<Box> _boxes = new List<Box>();
        bool _ocrBusy;

        public MainForm()
        {
            Text = "PHI Scrubber — stays on this PC";
            Width = 1200; Height = 800; Font = new Font("Segoe UI", 10f);
            KeyPreview = true;
            _tok = Tokenizer.TryLoad(Tokenizer.DefaultKeyPath, out _keyProblem);
            Theme.Load();
            BuildTextTab(); BuildImageTab(); BuildRestoreTab(); BuildFilesTab();
            Controls.Add(_tabs); Controls.Add(_status);
            BuildChrome();
            if (_tok == null) { _status.Text = _keyProblem; _status.ForeColor = Color.DarkRed; }
            else _status.Text = "Ready. Paste text, or paste / drop a screenshot. Nothing is saved to disk or sent anywhere.";
            FormClosed += (s, e) => { WipeAll(); ClearRestore(); _map.Clear(); _tok?.Dispose(); };
        }

        static Button Big(string text, EventHandler onClick)
        {
            var b = new Button { Text = text, AutoSize = false, Height = 44, Width = 190, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Margin = new Padding(6) };
            b.Click += onClick; return b;
        }

        // ======================= TEXT MODE =======================
        void BuildTextTab()
        {
            var tab = new TabPage("1. Text");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 58 };
            bar.Controls.Add(Big("Paste text", (s, e) => { try { if (Clipboard.ContainsText()) { _in.Text = Clipboard.GetText(); Scan(); } } catch { } }));
            bar.Controls.Add(Big("Find PHI", (s, e) => Scan()));
            bar.Controls.Add(Big("Mark as name", (s, e) => MarkName()));
            bar.Controls.Add(Big("Copy clean text", (s, e) => CopyCleanText()));
            bar.Controls.Add(Big("Clear", (s, e) => ClearText()));
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 320 };
            var l1 = new Label { Text = "Original (paste here). To mark a name: highlight it, then click \"Mark as name\".", Dock = DockStyle.Top, Height = 24 };
            var l2 = new Label { Text = "Clean preview. Click a highlighted item to unmark it (keep it) or mark it again.", Dock = DockStyle.Top, Height = 24 };
            var p1 = new Panel { Dock = DockStyle.Fill }; p1.Controls.Add(_in); p1.Controls.Add(l1);
            var p2 = new Panel { Dock = DockStyle.Fill }; p2.Controls.Add(_prev); p2.Controls.Add(l2);
            split.Panel1.Controls.Add(p1); split.Panel2.Controls.Add(p2);
            _in.TextChanged += (s, e) => { if (_scanned != null && _in.Text != _scanned) { _hits.Clear(); _scanned = null; _prev.Clear(); } };
            _prev.MouseUp += (s, e) => ToggleAt(_prev.GetCharIndexFromPosition(e.Location));
            tab.Controls.Add(split); tab.Controls.Add(bar);
            _tabs.TabPages.Add(tab);
        }

        bool KeyOk() { if (_tok != null) return true; MessageBox.Show(_keyProblem, "PHI Scrubber"); return false; }

        void Scan()
        {
            if (!KeyOk()) return;
            _scanned = _in.Text;
            _hits = Detector.Detect(_scanned, _tok);
            Detector.AddNames(_scanned, _hits, _names, _tok);
            _map.Remember(_hits); UpdateMapCount();
            ShowPreview();
        }

        void MarkName()
        {
            if (!KeyOk()) return;
            string sel = _in.SelectionLength > 0 ? _in.SelectedText : (_prev.SelectionLength > 0 ? _prev.SelectedText : "");
            sel = sel.Trim();
            if (sel.Length < 2 || sel.Contains("[") || sel.Contains("]")) { MessageBox.Show("First highlight the patient's name in the original text, then click \"Mark as name\".", "PHI Scrubber"); return; }
            if (!_names.Any(n => string.Equals(n, sel, StringComparison.OrdinalIgnoreCase))) _names.Add(sel);
            Scan();
        }

        void ShowPreview()
        {
            _prevMap.Clear(); _prev.Clear();
            if (_scanned == null) return;
            int pos = 0;
            foreach (var h in _hits.OrderBy(h => h.Start))
            {
                if (h.Start < pos) continue;
                _prev.AppendText(_scanned.Substring(pos, h.Start - pos));
                string rep = h.Suppressed ? _scanned.Substring(h.Start, h.Length) : h.Replacement;
                int st = _prev.TextLength;
                _prev.SelectionStart = st; _prev.SelectionLength = 0;
                _prev.SelectionBackColor = h.Suppressed ? Color.LightGray : (h.Kind == Kind.Name ? Color.Khaki : Color.Gold);
                _prev.AppendText(rep);
                _prev.SelectionBackColor = _prev.BackColor;
                _prevMap.Add((st, rep.Length, h));
                pos = h.End;
            }
            _prev.AppendText(_scanned.Substring(pos));
            var c = Detector.Counts(_hits);
            _status.ForeColor = Color.Black;
            _status.Text = "Replaced: " + (c.Count == 0 ? "none found" : string.Join(", ", c.Select(k => k.Value + " " + k.Key))) + ".  Check the preview, and mark any names yourself.";
        }

        void ToggleAt(int idx)
        {
            foreach (var m in _prevMap) if (idx >= m.start && idx < m.start + m.len) { m.hit.Suppressed = !m.hit.Suppressed; ShowPreview(); return; }
        }

        string CleanText() => _scanned == null ? null : Detector.Apply(_scanned, _hits);

        void CopyCleanText()
        {
            if (_scanned == null || _in.Text != _scanned) Scan();
            if (_scanned == null) return;
            var r = MessageBox.Show("Did you mark every patient name? Names are not found automatically.\n\nYes = copy clean text.  No = go back and mark names.", "PHI Scrubber", MessageBoxButtons.YesNo);
            if (r != DialogResult.Yes) return;
            string clean = CleanText();
            try { Clipboard.SetText(clean); } catch { MessageBox.Show("Could not use the clipboard. Try again.", "PHI Scrubber"); return; }
            // raw text is gone from the window; the clipboard now holds only the clean text
            _in.Clear(); _scanned = null; _hits.Clear();
            _prev.Text = clean;
            _status.Text = "Clean text copied. The original was cleared. Paste it to the bot now. Click Clear when done.";
        }

        void ClearText()
        {
            _in.Clear(); _prev.Clear(); _hits.Clear(); _names.Clear(); _scanned = null; _prevMap.Clear();
            _status.Text = "Cleared.";
        }

        // ======================= IMAGE MODE =======================
        void BuildImageTab()
        {
            var tab = new TabPage("2. Screenshot");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 58 };
            bar.Controls.Add(Big("Paste screenshot", (s, e) => PasteImage()));
            bar.Controls.Add(Big("Find PHI again", async (s, e) => await RunOcr()));
            bar.Controls.Add(Big("Copy clean image", (s, e) => CopyCleanImage()));
            bar.Controls.Add(Big("Clear", (s, e) => ClearImage()));
            bar.Controls.Add(_modeName); bar.Controls.Add(_modeBox);
            var side = new Panel { Dock = DockStyle.Right, Width = 280 };
            side.Controls.Add(_legend);
            side.Controls.Add(new Label { Dock = DockStyle.Top, Height = 60, Text = "Legend (tokens only).\r\nDrag over a name to hide it. Click a box to remove it." });
            _pic.AllowDrop = true;
            _pic.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            _pic.DragDrop += (s, e) => { var f = (string[])e.Data.GetData(DataFormats.FileDrop); if (f != null && f.Length > 0) LoadImageFile(f[0]); };
            _pic.BoxDrawn += OnDrag;
            _pic.BoxClicked += OnClickBox;
            _pic.PaintImage += PaintBoxes;
            tab.Controls.Add(_pic); tab.Controls.Add(side); tab.Controls.Add(bar);
            _tabs.TabPages.Add(tab);
            AllowDrop = true;
            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) => { var f = (string[])e.Data.GetData(DataFormats.FileDrop); if (f != null && f.Length > 0) { _tabs.SelectedIndex = 1; LoadImageFile(f[0]); } };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1) { HelpDialogs.HowTo(this, _logo, _icon); return true; }
            if (keyData == (Keys.Control | Keys.V) && _tabs.SelectedIndex == 1)
            {
                try { if (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList()) { PasteImage(); return true; } } catch { }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Copies pixels only into a fresh 24bpp bitmap: no metadata carried over.
        static Bitmap PixelsOnly(Image src)
        {
            var b = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
            b.SetResolution(96, 96);
            using (var g = Graphics.FromImage(b)) { g.Clear(Color.White); g.DrawImage(src, 0, 0, src.Width, src.Height); }
            return b;
        }

        void SetImage(Image src)
        {
            ClearImage();
            _img = PixelsOnly(src);
            _pic.Image = _img; _pic.Invalidate();
        }

        async void PasteImage()
        {
            try
            {
                if (Clipboard.ContainsImage()) { using (var i = Clipboard.GetImage()) SetImage(i); }
                else if (Clipboard.ContainsFileDropList()) { var l = Clipboard.GetFileDropList(); if (l.Count > 0) { LoadImageFile(l[0]); return; } }
                else { MessageBox.Show("No screenshot on the clipboard. Copy a screenshot first (for example Win+Shift+S), then click Paste screenshot.", "PHI Scrubber"); return; }
            }
            catch { MessageBox.Show("Could not read the clipboard image.", "PHI Scrubber"); return; }
            await RunOcr();
        }

        async void LoadImageFile(string path)
        {
            try
            {
                string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".bmp") { MessageBox.Show("Please drop a PNG or JPG image.", "PHI Scrubber"); return; }
                using (var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read))
                using (var i = Image.FromStream(fs)) SetImage(i);
            }
            catch { MessageBox.Show("Could not open that image.", "PHI Scrubber"); return; }
            await RunOcr();
        }

        async System.Threading.Tasks.Task RunOcr()
        {
            if (_img == null || _ocrBusy) return;
            if (!KeyOk()) return;
            _ocrBusy = true; _status.Text = "Reading the screenshot on this PC...";
            try
            {
                _boxes.RemoveAll(b => b.Auto);
                var words = await Ocr.ReadAsync(_img);
                foreach (var line in words)
                {
                    // join words with single spaces, remember each word's char span
                    string text = ""; var spans = new List<(int s, int e, Rectangle r)>();
                    foreach (var w in line)
                    {
                        if (text.Length > 0) text += " ";
                        int st = text.Length; text += w.Text; spans.Add((st, text.Length, w.Rect));
                    }
                    var hits = Detector.Detect(text, _tok);
                    Detector.AddNames(text, hits, _names, _tok);
                    _map.Remember(hits);
                    foreach (var h in hits)
                    {
                        var cover = spans.Where(p => h.Start < p.e && p.s < h.End).ToList();
                        if (cover.Count == 0) continue;
                        var rc = cover[0].r; foreach (var p in cover) rc = Rectangle.Union(rc, p.r);
                        rc.Inflate(2, 2); rc.Intersect(new Rectangle(0, 0, _img.Width, _img.Height));
                        _boxes.Add(new Box { Rect = rc, Kind = h.Kind, Label = h.ShortLabel, Legend = h.Replacement, Auto = true });
                    }
                }
                _status.ForeColor = Color.Black;
                _status.Text = "Found " + _boxes.Count(b => b.Auto) + " item(s) to hide. Drag over every patient NAME (names are not found automatically). Click a box to remove it.";
            }
            catch { _status.Text = "Windows text reading (OCR) is not available. You can still drag black boxes over PHI by hand."; }
            _ocrBusy = false;
            RefreshLegend(); _pic.Invalidate();
        }

        void OnDrag(Rectangle rc)
        {
            if (_img == null || rc.Width < 3 || rc.Height < 3) return;
            rc.Intersect(new Rectangle(0, 0, _img.Width, _img.Height));
            if (_modeName.Checked)
            {
                string typed = AskName();
                if (typed == null) return; // cancelled
                typed = typed.Trim();
                var b = new Box { Rect = rc, Kind = Kind.Name };
                if (typed.Length > 0)
                {
                    string t = _tok != null ? _tok.Tok("NAME|", typed) : null;
                    if (t != null) { b.Label = "NAME " + t; b.Legend = "[NAME " + t + "]";
                        if (!_names.Any(n => string.Equals(n, typed, StringComparison.OrdinalIgnoreCase))) _names.Add(typed);
                        _map.Add(t, "NAME", typed); UpdateMapCount(); }
                    else { b.Label = "NAME"; b.Legend = "[NAME]"; }
                }
                else { b.Label = "NAME"; b.Legend = "[NAME]"; }
                typed = null;
                _boxes.Add(b);
            }
            else _boxes.Add(new Box { Rect = rc, Kind = Kind.Manual, Label = "", Legend = "[black box]" });
            RefreshLegend(); _pic.Invalidate();
        }

        // Optional name entry. The typed text is used only to compute the token and is never stored.
        string AskName()
        {
            using (var f = new Form { Text = "Name (optional)", Width = 460, Height = 190, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
            {
                var l = new Label { Left = 12, Top = 10, Width = 420, Height = 50, Text = "Optional: type the name under the box so it gets the same token every time.\r\nLeave blank for a plain NAME box." };
                var t = new TextBox { Left = 12, Top = 64, Width = 420 };
                var ok = new Button { Text = "OK", Left = 250, Top = 100, Width = 85, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel box", Left = 345, Top = 100, Width = 90, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, t, ok, cancel }); f.AcceptButton = ok; f.CancelButton = cancel;
                var r = f.ShowDialog(this);
                string v = r == DialogResult.OK ? t.Text : null;
                t.Clear();
                return v;
            }
        }

        void OnClickBox(Point p)
        {
            for (int i = _boxes.Count - 1; i >= 0; i--) if (_boxes[i].Rect.Contains(p)) { _boxes.RemoveAt(i); RefreshLegend(); _pic.Invalidate(); return; }
        }

        void RefreshLegend()
        {
            _legend.Items.Clear();
            int n = 1;
            foreach (var b in _boxes) _legend.Items.Add((n++) + ". " + b.Legend);
        }

        void PaintBoxes(Graphics g)
        {
            foreach (var b in _boxes) DrawBox(g, b);
        }

        static void DrawBox(Graphics g, Box b)
        {
            using (var br = new SolidBrush(Color.Black)) g.FillRectangle(br, b.Rect);
            if (string.IsNullOrEmpty(b.Label)) return;
            float size = Math.Max(6f, Math.Min(14f, b.Rect.Height * 0.6f));
            string txt = b.Label;
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                Font f = null;
                while (true)
                {
                    f = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                    var sz = g.MeasureString(txt, f);
                    if (sz.Width <= b.Rect.Width - 2 || size <= 6f) break;
                    f.Dispose(); size -= 1f;
                }
                if (g.MeasureString(txt, f).Width > b.Rect.Width - 2)
                {
                    // fall back to short label; full token stays in the legend
                    txt = b.Kind == Kind.Name ? "NAME" : b.Label.Split(' ')[0];
                }
                g.DrawString(txt, f, Brushes.White, b.Rect, fmt);
                f.Dispose();
            }
        }

        void CopyCleanImage()
        {
            if (_img == null) return;
            var r = MessageBox.Show("Did you cover every patient name? Names are not found automatically.\n\nYes = copy clean image.  No = go back.", "PHI Scrubber", MessageBoxButtons.YesNo);
            if (r != DialogResult.Yes) return;
            var clean = new Bitmap(_img.Width, _img.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(clean)) { g.DrawImageUnscaled(_img, 0, 0); foreach (var b in _boxes) DrawBox(g, b); }
            // legend text (tokens only) goes along as text so the bot can read full tokens
            string legend = string.Join("\r\n", _boxes.Select((b, i) => (i + 1) + ". " + b.Legend));
            try
            {
                // fresh PNG bytes: re-encoded, metadata-free
                using (var ms = new System.IO.MemoryStream())
                {
                    clean.Save(ms, ImageFormat.Png); ms.Position = 0;
                    var d = new DataObject();
                    d.SetData("PNG", false, ms);
                    d.SetImage(clean);
                    if (legend.Length > 0) d.SetText("Redacted image legend (tokens only):\r\n" + legend);
                    Clipboard.SetDataObject(d, true);
                }
            }
            catch { MessageBox.Show("Could not use the clipboard. Try again.", "PHI Scrubber"); clean.Dispose(); return; }
            // burn: drop the original, keep only the redacted copy on screen
            _img.Dispose(); _img = clean; _clean = clean;
            _boxes.Clear();
            _pic.Image = _img; _pic.Invalidate();
            _status.Text = "Clean image copied (the legend with tokens is copied as text too). The original screenshot was cleared. Click Clear when done.";
        }

        void ClearImage()
        {
            _pic.Image = null;
            _img?.Dispose(); _img = null; _clean = null;
            _boxes.Clear(); _legend.Items.Clear(); _pic.Invalidate();
        }

        void WipeAll() { ClearText(); ClearImage(); ClearFiles(); _names.Clear(); }
    }

    public class Box { public Rectangle Rect; public Kind Kind; public string Label; public string Legend; public bool Auto; }

    // PictureBox-like panel that scales the image to fit and reports drags/clicks in image pixels.
    public class ImagePanel : Panel
    {
        public Image Image;
        public event Action<Rectangle> BoxDrawn;
        public event Action<Point> BoxClicked;
        public event Action<Graphics> PaintImage;
        Point _down; Rectangle _rubber; bool _dragging;

        public ImagePanel() { DoubleBuffered = true; ResizeRedraw = true; }

        float Scale() => Image == null ? 1f : Math.Min((float)Width / Image.Width, (float)Height / Image.Height);
        Point ToImg(Point p) { float s = Scale(); return new Point((int)(p.X / s), (int)(p.Y / s)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Image == null) { e.Graphics.DrawString("Paste a screenshot with Ctrl+V, click \"Paste screenshot\", or drop a PNG/JPG here.", Font, Brushes.Black, 20, 20); return; }
            float s = Scale();
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(Image, 0, 0, Image.Width * s, Image.Height * s);
            var st = e.Graphics.Save();
            e.Graphics.ScaleTransform(s, s);
            PaintImage?.Invoke(e.Graphics);
            e.Graphics.Restore(st);
            if (_dragging) e.Graphics.DrawRectangle(Pens.Red, _rubber);
        }
        protected override void OnMouseDown(MouseEventArgs e) { _down = e.Location; _dragging = true; _rubber = new Rectangle(e.Location, Size.Empty); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_dragging) return;
            _rubber = Rectangle.FromLTRB(Math.Min(_down.X, e.X), Math.Min(_down.Y, e.Y), Math.Max(_down.X, e.X), Math.Max(_down.Y, e.Y));
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            if (Math.Abs(e.X - _down.X) < 4 && Math.Abs(e.Y - _down.Y) < 4) BoxClicked?.Invoke(ToImg(e.Location));
            else
            {
                var a = ToImg(_rubber.Location); var b = ToImg(new Point(_rubber.Right, _rubber.Bottom));
                BoxDrawn?.Invoke(Rectangle.FromLTRB(a.X, a.Y, b.X, b.Y));
            }
            Invalidate();
        }
    }
}
