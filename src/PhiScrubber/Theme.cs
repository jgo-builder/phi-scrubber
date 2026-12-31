using System;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PhiScrubber
{
    // Neutral styling with the fonts that come with Windows (Segoe UI, Georgia).
    public static class Theme
    {
        public static readonly Color Accent = ColorTranslator.FromHtml("#1f4e79");
        public static readonly Color DarkAccent = ColorTranslator.FromHtml("#163a5a");
        public static readonly Color Grey = ColorTranslator.FromHtml("#78797C");
        public static readonly Color Body = ColorTranslator.FromHtml("#1d1b1c");
        public static readonly Color Page = ColorTranslator.FromHtml("#f5f4f4");
        public static readonly Color Border = ColorTranslator.FromHtml("#e2dfe0");
        public static readonly Color Tint = ColorTranslator.FromHtml("#e8eef5");
        public static readonly Color FooterBg = ColorTranslator.FromHtml("#12293d");
        public static readonly Color FooterFg = ColorTranslator.FromHtml("#dce6f0");
        public static readonly Color Orange = ColorTranslator.FromHtml("#F99D1C");

        static readonly PrivateFontCollection _pfc = new PrivateFontCollection();
        static readonly System.Collections.Generic.List<IntPtr> _pins = new System.Collections.Generic.List<IntPtr>();
        static FontFamily _book, _bold, _serif;
        public static bool FontsEmbedded { get; private set; }

        public static void Load()
        {
            try
            {
                _book = null;
                _bold = null;
                _serif = null;
                FontsEmbedded = false;
            }
            catch { FontsEmbedded = false; }
        }

        static FontFamily LoadFamily(string file)
        {
            var asm = Assembly.GetExecutingAssembly();
            string name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(file, StringComparison.OrdinalIgnoreCase));
            if (name == null) return null;
            using (var s = asm.GetManifestResourceStream(name))
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                byte[] b = ms.ToArray();
                IntPtr p = Marshal.AllocCoTaskMem(b.Length);
                Marshal.Copy(b, 0, p, b.Length);
                _pins.Add(p);
                int before = _pfc.Families.Length;
                _pfc.AddMemoryFont(p, b.Length);
                var fams = _pfc.Families;
                return fams.Length > before ? fams[fams.Length - 1] : null;
            }
        }

        static Font Make(FontFamily fam, string fallback, float size, FontStyle style)
        {
            try { if (fam != null) return new Font(fam, size, fam.IsStyleAvailable(style) ? style : FontStyle.Regular); } catch { }
            return new Font(fallback, size, style);
        }
        public static Font Book(float size) => Make(_book, "Segoe UI", size, FontStyle.Regular);
        public static Font Bold(float size) => Make(_bold ?? _book, "Segoe UI", size, _bold != null ? FontStyle.Regular : FontStyle.Bold);
        public static Font Serif(float size) => Make(_serif, "Georgia", size, FontStyle.Regular);

        public static Image Logo() => null; // the public copy has no logo

        public static Icon AppIcon()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("phi-scrubber.ico", StringComparison.OrdinalIgnoreCase));
                if (name != null) using (var s = asm.GetManifestResourceStream(name)) return new Icon(s);
            }
            catch { }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { return null; }
        }

        // Apply the app font to a control tree (keeps Consolas for token lists).
        public static void ApplyFonts(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c.Font != null && c.Font.Name != "Consolas" && !(c is ToolStrip))
                {
                    bool bold = c.Font.Bold;
                    c.Font = bold ? Bold(c.Font.Size) : Book(c.Font.Size);
                }
                if (c is Button b && b.Tag as string != "keep")
                {
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderColor = Accent;
                    b.BackColor = Accent; b.ForeColor = Color.White;
                    b.FlatAppearance.MouseOverBackColor = DarkAccent;
                    b.Cursor = Cursors.Hand;
                }
                if (c is TabPage tp) tp.BackColor = Color.White;
                ApplyFonts(c);
            }
        }
    }

    public static class AppInfo
    {
        public const string Version = "1.3.2";
        public const string BuildDate = "12/20/2026";
        public const string Credit = "Maintained by the PHI Scrubber authors";
    }
}
