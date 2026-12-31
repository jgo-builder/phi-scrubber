using System;
using System.Drawing;
using System.Windows.Forms;

namespace PhiScrubber
{
    // Help windows modeled on the Productivity Guru dashboard help pages (how-to, keyboard shortcuts, credit line).
    static class HelpDialogs
    {
        static Form Make(string title, string heading, string body, Image logo, Icon icon, bool about)
        {
            var f = new Form { Text = title + " — PHI Scrubber", Width = 760, Height = 640, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, ShowIcon = icon != null, Icon = icon, BackColor = Color.White, KeyPreview = true };
            var head = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = Color.White };
            int x = 16;
            if (logo != null)
            {
                var pb = new PictureBox { Image = logo, SizeMode = PictureBoxSizeMode.Zoom, Left = 16, Top = 12, Width = 230, Height = 46 };
                head.Controls.Add(pb); x = 262;
            }
            head.Controls.Add(new Label { Text = heading, Left = x, Top = 20, AutoSize = true, Font = Theme.Serif(20f), ForeColor = Theme.Accent });
            head.Paint += (s, e) => { using (var p = new Pen(Theme.Accent, 4)) e.Graphics.DrawLine(p, 0, head.Height - 2, head.Width, head.Height - 2); };
            var txt = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.White, DetectUrls = false, Font = Theme.Book(11f), ForeColor = Theme.Body };
            var body_ = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 12, 12, 8) };
            body_.Controls.Add(txt);
            Fill(txt, body);
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = Theme.FooterBg };
            foot.Controls.Add(new Label { Text = "PHI Scrubber  ·  v" + AppInfo.Version + "  ·  built " + AppInfo.BuildDate + "  ·  " + AppInfo.Credit, ForeColor = Theme.FooterFg, AutoSize = true, Left = 14, Top = 14, Font = Theme.Book(9f) });
            var close = new Button { Text = "Close", Width = 90, Height = 30, Anchor = AnchorStyles.Right | AnchorStyles.Top, DialogResult = DialogResult.OK };
            foot.Controls.Add(close); close.Left = foot.Width - 104; close.Top = 8;
            foot.Resize += (s, e) => close.Left = foot.Width - 104;
            f.Controls.Add(body_); f.Controls.Add(foot); f.Controls.Add(head);
            f.AcceptButton = close; f.CancelButton = close;
            f.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
            return f;
        }

        // Lines starting with "# " are headings.
        static void Fill(RichTextBox t, string body)
        {
            foreach (var raw in body.Replace("\r", "").Split('\n'))
            {
                if (raw.StartsWith("# "))
                {
                    t.SelectionFont = Theme.Bold(12.5f); t.SelectionColor = Theme.Accent;
                    t.AppendText(raw.Substring(2) + "\n");
                }
                else
                {
                    t.SelectionFont = Theme.Book(11f); t.SelectionColor = Theme.Body;
                    t.AppendText(raw + "\n");
                }
            }
            t.SelectionStart = 0; t.ScrollToCaret();
        }

        public static void HowTo(IWin32Window owner, Image logo, Icon icon)
        {
            Make("How to use", "How to use PHI Scrubber", HowToText, logo, icon, false).ShowDialog(owner);
        }
        public static void Shortcuts(IWin32Window owner, Image logo, Icon icon)
        {
            Make("Keyboard shortcuts", "Keyboard shortcuts", KeysText, logo, icon, false).ShowDialog(owner);
        }
        public static void About(IWin32Window owner, Image logo, Icon icon)
        {
            string body = "# PHI Scrubber  v" + AppInfo.Version + "\n" +
                "Built " + AppInfo.BuildDate + ".\n" +
                AppInfo.Credit + "\n\n" +
                "# What it does\n" +
                "Removes patient information (PHI) from text and screenshots before you give them to a bot, and lets you read a bot's reply by turning tokens back into the real values on this PC.\n\n" +
                "# Privacy\n" +
                "Nothing leaves this PC. No files are written. No network is used. No log is kept.\n" +
                "Remembered token values stay in memory only and are wiped by \"Forget all\" or when you close the program.\n" +
                "The secret key is only read from %USERPROFILE%\\.phi\\phi_hmac.key when the program starts.\n" +
                "Tokens are keyed codes, not true de-identification. Always check the clean result before you paste it to a bot.\n\n" +
                "# Questions\n" +
                "Questions about HIPAA rules go to the compliance officer.\n";
            Make("About", "About PHI Scrubber", body, logo, icon, true).ShowDialog(owner);
        }

        const string HowToText =
"# 1. Text tab\n" +
"1. Copy the text that has PHI, then click \"Paste text\" (or paste into the top box with Ctrl+V).\n" +
"2. MRNs, account, member, Rx and OncoEMR IDs are replaced by labeled tokens, e.g. [MRN tok_...]. Dates of birth (only when labelled DOB, Date of Birth, Born, etc.), phone, fax, SSN, email, address and ZIP are removed, e.g. [DOB removed]. Other dates stay.\n" +
"3. Names are NOT found automatically. Highlight a patient's name in the top box and click \"Mark as name\". Every matching occurrence is replaced.\n" +
"4. Check the preview. Click a highlighted item to unmark it (keep it) or to mark it again.\n" +
"5. Click \"Copy clean text\" and paste it to the bot. The original is cleared and replaced on the clipboard.\n" +
"\n# 2. Screenshot tab\n" +
"1. Take a screenshot (Win+Shift+S). On this tab press Ctrl+V, or click \"Paste screenshot\". You can also drop a PNG or JPG on the window.\n" +
"2. The picture is read on this PC and black boxes with labels cover the PHI found.\n" +
"3. Names: drag a rectangle over each patient name. You may type the name so it gets the same token every time (it is never saved).\n" +
"4. Choose \"Drag = plain black box\" to hide anything else. Click a box to remove it.\n" +
"5. Click \"Copy clean image\". The boxes are burned into the picture. The token list (tokens only) is copied as text too.\n" +
"\n# 3. Restore tab (text only)\n" +
"1. Copy the bot's reply and click \"Paste bot reply\", or paste it and click \"Restore\".\n" +
"2. Tokens that this program has seen are replaced by the real value and highlighted in green.\n" +
"3. Tokens it has not seen stay as they are and are listed as unknown. Use \"Look up a value\": type the value, pick its type, click \"Add to list\". The token is worked out with the same key, so tokens from earlier sessions can be restored too.\n" +
"4. Restored text contains PHI. Keep it on this PC and don't paste it to a bot.\n" +
"\n# 4. Files tab\n" +
"1. Drag txt, csv, tsv, xlsx, docx, pdf or parquet files onto the list, or click \"Add files...\". A Parquet file is saved as a CSV copy (<name>_scrubbed.csv), scrubbed with the same column rules as CSV.\n" +
"2. Optional: type patient names to hide, one per line. Names are not found automatically, except in a spreadsheet column whose header is a name column (for example Patient Name).\n" +
"3. Click \"Scrub files\". A new copy is saved next to each original, named <name>_scrubbed (a PDF becomes <name>_scrubbed.txt). If that name already exists, _scrubbed_2 is used. The original is never changed or overwritten.\n" +
"4. In csv, tsv and xlsx files, columns whose header is MRN, Patient Name, DOB, Phone, Address, Member ID and similar are scrubbed by column.\n" +
"5. Check each copy before giving it to a bot. Pictures inside Word or Excel files, comments, and scanned PDFs are not scrubbed.\n" +
"6. New in 1.2.0, item names: click \"Scrub item names (.xls)\" on Nucleus superbill .xls files (add the 843_ and 888_ files). A copy named <name>_scrubbed.xls is saved next to each original, in the same format: the same sheets, columns, rows and cell types. Only the patient-name part of ItemName becomes PATIENT-OWNED. Item numbers stay. Patient Name, DOB and every other column are not changed. This needs Microsoft Excel on this PC.\n" +
"7. Click \"Scrub 340B reference (.xlsx)\" on 340B_Reference.xlsx. It saves <name>_scrubbed.xlsx with the name part of Item #, ProductID and Package MBU Drug replaced the same way.\n" +
"8. \"Name-pairs reference...\" picks the 340B_Reference.xlsx that holds the known patient-name pairs (it is found automatically when it is in the usual folder).\n" +
"9. The box \"Replace the originals in place\" is off by default. If you tick it, each original is first saved as a .bak copy (hash-checked), then replaced only if the check passes (same rows, columns and cell types; no (Last, First) left).\n" +
"\n# Clear and Forget all\n" +
"\"Clear\" empties a tab but keeps the remembered tokens for Restore. \"Forget all\" wipes the remembered tokens and every tab. Closing the program also wipes them.\n";

        const string KeysText =
"Ctrl+V\tPaste. On the Screenshot tab, pastes a screenshot from the clipboard.\n" +
"Ctrl+C\tCopy the selected text in a text box.\n" +
"Ctrl+A\tSelect all text in a text box.\n" +
"Ctrl+Tab / Ctrl+Shift+Tab\tMove to the next / previous tab.\n" +
"Tab / Shift+Tab\tMove between buttons and boxes.\n" +
"Enter or Space\tPress the selected button.\n" +
"Alt+H\tOpen the Help menu.\n" +
"F1\tHow to use.\n" +
"Esc\tClose a Help or About window.\n" +
"Win+Shift+S\tWindows screenshot tool (outside this program).\n";
    }
}
