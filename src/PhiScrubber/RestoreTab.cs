using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using PhiScrubber.Core;

namespace PhiScrubber
{
    public partial class MainForm
    {
        readonly SessionMap _map = new SessionMap();
        readonly TextBox _rIn = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11f), AcceptsReturn = true };
        readonly RichTextBox _rOut = new RichTextBox { ReadOnly = true, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11f), DetectUrls = false };
        readonly ListBox _unknown = new ListBox { Dock = DockStyle.Fill, Font = new Font("Consolas", 10f) };
        readonly TextBox _lookVal = new TextBox { Width = 260, Font = new Font("Segoe UI", 11f) };
        readonly ComboBox _lookType = new ComboBox { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 11f) };
        readonly Label _lookResult = new Label { AutoSize = true, Font = new Font("Segoe UI", 10f), Margin = new Padding(8, 14, 6, 0) };
        readonly Label _warn = new Label { Dock = DockStyle.Top, Height = 26, Text = "Contains PHI — keep on this PC, don't paste to a bot", ForeColor = Color.DarkRed, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
        readonly Label _mapCount = new Label { AutoSize = true, Font = new Font("Segoe UI", 10f), Margin = new Padding(8, 14, 6, 0) };
        string _restored;

        void BuildRestoreTab()
        {
            var tab = new TabPage("3. Restore");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 58 };
            bar.Controls.Add(Big("Paste bot reply", (s, e) => { try { if (Clipboard.ContainsText()) { _rIn.Text = Clipboard.GetText(); DoRestore(); } } catch { } }));
            bar.Controls.Add(Big("Restore", (s, e) => DoRestore()));
            bar.Controls.Add(Big("Copy restored text", (s, e) => CopyRestored()));
            bar.Controls.Add(Big("Clear", (s, e) => ClearRestore()));
            var forget = Big("Forget all", (s, e) => ForgetAll()); forget.BackColor = Color.MistyRose;
            bar.Controls.Add(forget);
            bar.Controls.Add(_mapCount);

            var look = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44 };
            look.Controls.Add(new Label { Text = "Look up a value:", AutoSize = true, Margin = new Padding(8, 14, 4, 0), Font = new Font("Segoe UI", 10f) });
            look.Controls.Add(_lookVal);
            foreach (var t in Lookup.Types) _lookType.Items.Add(t.Name);
            _lookType.SelectedIndex = 0;
            look.Controls.Add(_lookType);
            var lb = new Button { Text = "Add to list", Width = 110, Height = 30, Margin = new Padding(6) };
            lb.Click += (s, e) => DoLookup();
            look.Controls.Add(lb);
            look.Controls.Add(_lookResult);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 280 };
            var p1 = new Panel { Dock = DockStyle.Fill };
            p1.Controls.Add(_rIn);
            p1.Controls.Add(new Label { Text = "Paste the bot's reply here (text with tokens like [MRN tok_...] or tok_...).", Dock = DockStyle.Top, Height = 24 });
            var p2 = new Panel { Dock = DockStyle.Fill };
            var side = new Panel { Dock = DockStyle.Right, Width = 260 };
            side.Controls.Add(_unknown);
            side.Controls.Add(new Label { Text = "Unknown tokens (left as-is):", Dock = DockStyle.Top, Height = 24 });
            p2.Controls.Add(_rOut); p2.Controls.Add(side); p2.Controls.Add(_warn);
            split.Panel1.Controls.Add(p1); split.Panel2.Controls.Add(p2);

            tab.Controls.Add(split); tab.Controls.Add(look); tab.Controls.Add(bar);
            _tabs.TabPages.Add(tab);
            _tabs.SelectedIndexChanged += (s, e) => UpdateMapCount();
            UpdateMapCount();
        }

        void UpdateMapCount() { _mapCount.Text = "Remembered tokens: " + _map.Count; }

        void DoRestore()
        {
            var r = Restorer.Restore(_rIn.Text, _map);
            _restored = r.Text;
            _rOut.Clear();
            int pos = 0;
            foreach (var sp in r.Restored)
            {
                _rOut.AppendText(_restored.Substring(pos, sp.start - pos));
                _rOut.SelectionStart = _rOut.TextLength; _rOut.SelectionLength = 0;
                _rOut.SelectionBackColor = Color.LightGreen;
                _rOut.AppendText(_restored.Substring(sp.start, sp.len));
                _rOut.SelectionBackColor = _rOut.BackColor;
                pos = sp.start + sp.len;
            }
            _rOut.AppendText(_restored.Substring(pos));
            _unknown.Items.Clear();
            foreach (var u in r.Unknown) _unknown.Items.Add(u);
            _status.ForeColor = Color.Black;
            _status.Text = "Restored " + r.RestoredCount + " token(s); " + r.Unknown.Count + " unknown. Contains PHI — keep on this PC, don't paste to a bot.";
            UpdateMapCount();
        }

        // Put text on the clipboard while asking Windows not to keep it in clipboard history (Win+V) or cloud clipboard.
        static void SetClipboardNoHistory(string text)
        {
            var d = new DataObject();
            d.SetText(text);
            d.SetData("CanIncludeInClipboardHistory", false, new System.IO.MemoryStream(BitConverter.GetBytes(0)));
            d.SetData("CanUploadToCloudClipboard", false, new System.IO.MemoryStream(BitConverter.GetBytes(0)));
            d.SetData("ExcludeClipboardContentFromMonitorProcessing", false, new System.IO.MemoryStream(BitConverter.GetBytes(1)));
            Clipboard.SetDataObject(d, true);
        }

        void CopyRestored()
        {
            if (_restored == null) DoRestore();
            if (string.IsNullOrEmpty(_restored)) return;
            var ok = MessageBox.Show("The restored text contains PHI.\n\nContains PHI — keep on this PC, don't paste to a bot.\n\nCopy it anyway?", "PHI Scrubber", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (ok != DialogResult.Yes) return;
            try { SetClipboardNoHistory(_restored); } catch { MessageBox.Show("Could not use the clipboard. Try again.", "PHI Scrubber"); return; }
            _status.Text = "Restored text copied. Contains PHI — keep on this PC, don't paste to a bot.";
        }

        void ClearRestore()
        {
            _rIn.Clear(); _rOut.Clear(); _unknown.Items.Clear(); _lookVal.Clear(); _lookResult.Text = ""; _restored = null;
            _status.Text = "Restore tab cleared. Remembered tokens are kept (use \"Forget all\" to wipe them).";
        }

        void DoLookup()
        {
            if (!KeyOk()) return;
            string v = _lookVal.Text.Trim();
            if (v.Length == 0) { _lookResult.Text = "Type a value first."; return; }
            var t = Lookup.Types[_lookType.SelectedIndex];
            string tok = _tok.Tok(t.Ns, v);
            _map.Add(tok, t.Label, v);
            _lookResult.Text = t.Label + " token: " + tok + " (added)";
            _lookVal.Clear();   // typed value is kept only in the in-memory map
            UpdateMapCount();
            if (_rIn.TextLength > 0) DoRestore();
        }

        void ForgetAll()
        {
            var ok = MessageBox.Show("Forget all remembered tokens and clear every tab?", "PHI Scrubber", MessageBoxButtons.YesNo);
            if (ok != DialogResult.Yes) return;
            _map.Clear();
            WipeAll();
            ClearRestore();
            UpdateMapCount();
            _status.Text = "Forgot all remembered tokens and cleared every tab.";
        }
    }
}
