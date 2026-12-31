using System;
using System.Drawing;
using System.Windows.Forms;

namespace PhiScrubber
{
    public partial class MainForm
    {
        Image _logo;
        Icon _icon;
        readonly ToolTip _tips = new ToolTip { AutoPopDelay = 12000, InitialDelay = 500, ReshowDelay = 200 };

        void BuildChrome()
        {
            _logo = Theme.Logo();
            _icon = Theme.AppIcon();
            if (_icon != null) Icon = _icon;

            // Help menu
            var menu = new MenuStrip { Font = Theme.Book(10f), BackColor = Color.White };
            var help = new ToolStripMenuItem("&Help");
            help.DropDownItems.Add(new ToolStripMenuItem("&How to use", null, (s, e) => HelpDialogs.HowTo(this, _logo, _icon)) { ShortcutKeys = Keys.F1 });
            help.DropDownItems.Add(new ToolStripMenuItem("&Keyboard shortcuts", null, (s, e) => HelpDialogs.Shortcuts(this, _logo, _icon)));
            help.DropDownItems.Add(new ToolStripSeparator());
            help.DropDownItems.Add(new ToolStripMenuItem("&About PHI Scrubber", null, (s, e) => HelpDialogs.About(this, _logo, _icon)));
            menu.Items.Add(help);
            MainMenuStrip = menu;

            // Brand header: white bar, title; 4px accent bottom border
            var header = new Panel { Dock = DockStyle.Top, Height = 70, BackColor = Color.White };
            int x = 16;
            if (_logo != null)
            {
                header.Controls.Add(new PictureBox { Image = _logo, SizeMode = PictureBoxSizeMode.Zoom, Left = 16, Top = 11, Width = 240, Height = 46 });
                x = 272;
                header.Controls.Add(new Panel { Left = 262, Top = 14, Width = 1, Height = 40, BackColor = Theme.Grey });
            }
            header.Controls.Add(new Label { Text = "PHI SCRUBBER", Left = x, Top = 12, AutoSize = true, Font = Theme.Bold(14f), ForeColor = Theme.Accent });
            header.Controls.Add(new Label { Text = "Stays on this PC  ·  v" + AppInfo.Version, Left = x + 1, Top = 38, AutoSize = true, Font = Theme.Book(9.5f), ForeColor = Theme.Grey });
            header.Paint += (s, e) => { using (var p = new Pen(Theme.Accent, 4)) e.Graphics.DrawLine(p, 0, header.Height - 2, header.Width, header.Height - 2); };

            Controls.Add(header);
            Controls.Add(menu);
            // docking order: last added docks first; put menu at very top, then header
            menu.SendToBack();
            header.SendToBack();
            _tabs.BringToFront();

            // status bar styling (dark footer band like the dashboards)
            _status.BackColor = Theme.FooterBg; _status.ForeColor = Theme.FooterFg; _status.Padding = new Padding(10, 0, 0, 0);
            _status.Font = Theme.Book(9.5f);

            menu.SendToBack();
            header.SendToBack();
            _tabs.BringToFront();

            Theme.ApplyFonts(this);
            foreach (TabPage tp in _tabs.TabPages) tp.Font = Theme.Book(10.5f);
            _tabs.Font = Theme.Bold(10.5f);
            ApplyTips(this);
            Text = "PHI Scrubber — stays on this PC  (v" + AppInfo.Version + ")";
        }

        static readonly System.Collections.Generic.Dictionary<string, string> TipText = new System.Collections.Generic.Dictionary<string, string> {
            { "Paste text", "Paste text from the clipboard and find PHI in it." },
            { "Find PHI", "Find PHI in the text again." },
            { "Mark as name", "Highlight a patient's name in the top box first, then click here. Names are not found automatically." },
            { "Copy clean text", "Copy the clean text (no PHI) to give to a bot." },
            { "Paste screenshot", "Paste a screenshot from the clipboard and find PHI in it." },
            { "Find PHI again", "Read the screenshot again." },
            { "Copy clean image", "Copy the screenshot with the black boxes burned in." },
            { "Paste bot reply", "Paste the bot's reply and restore the tokens." },
            { "Restore", "Turn tokens back into the real values, on this PC only." },
            { "Copy restored text", "Contains PHI — keep on this PC, don't paste to a bot." },
            { "Add to list", "Work out the token for the typed value and remember it for Restore." },
            { "Forget all", "Wipe remembered tokens and clear every tab." },
            { "Add files...", "Choose txt, csv, tsv, xlsx, docx, pdf or parquet files to scrub." },
            { "Scrub files", "Save a scrubbed copy next to each file. Originals are never changed." },
            { "Clear", "Empty this tab. Remembered tokens for Restore are kept (use Forget all to wipe them)." },
        };

        void ApplyTips(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Button b && TipText.TryGetValue(b.Text, out var t)) _tips.SetToolTip(b, t);
                ApplyTips(c);
            }
        }
    }
}
