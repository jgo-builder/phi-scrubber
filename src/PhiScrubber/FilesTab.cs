using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PhiScrubber.Core;

namespace PhiScrubber
{
    public partial class MainForm
    {
        readonly ListBox _fList = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10f), AllowDrop = true, HorizontalScrollbar = true, SelectionMode = SelectionMode.MultiExtended };
        readonly TextBox _fNames = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11f), AcceptsReturn = true };
        readonly TextBox _fResult = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10f) };
        readonly List<string> _fFiles = new List<string>();
        readonly CheckBox _fInPlace = new CheckBox { Text = "Replace the originals in place (a .bak copy is saved first)", AutoSize = true, Margin = new Padding(12, 14, 6, 0) };
        readonly Label _pairsLbl = new Label { Text = "", AutoSize = true, Margin = new Padding(8, 16, 6, 0) };
        string _pairsRef = "";

        void BuildFilesTab()
        {
            var tab = new TabPage("4. Files") { AllowDrop = true };
            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 58 };
            bar2.Controls.Add(Big("Scrub item names (.xls)", (s, e) => ScrubItemNames(false)));
            bar2.Controls.Add(Big("Scrub 340B reference (.xlsx)", (s, e) => ScrubItemNames(true)));
            bar2.Controls.Add(Big("Name-pairs reference...", (s, e) => PickPairsRef()));
            bar2.Controls.Add(_fInPlace);
            bar2.Controls.Add(_pairsLbl);
            _pairsRef = ItemScrub.DefaultReferencePath();
            _pairsLbl.Text = _pairsRef.Length > 0 ? "Name pairs: " + Path.GetFileName(_pairsRef) : "Name pairs: not chosen";
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 58 };
            bar.Controls.Add(Big("Add files...", (s, e) => AddFilesDialog()));
            bar.Controls.Add(Big("Scrub files", (s, e) => ScrubFiles()));
            bar.Controls.Add(Big("Remove selected", (s, e) => RemoveSelectedFiles()));
            bar.Controls.Add(Big("Clear", (s, e) => ClearFiles()));

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 620 };
            var left = new Panel { Dock = DockStyle.Fill };
            left.Controls.Add(_fList);
            left.Controls.Add(new Label { Text = "Files to scrub (txt, csv, tsv, xlsx, docx, pdf, parquet; .xls for item names). Drag files here or click \"Add files...\".", Dock = DockStyle.Top, Height = 24 });
            var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 220 };
            var rn = new Panel { Dock = DockStyle.Fill };
            rn.Controls.Add(_fNames);
            rn.Controls.Add(new Label { Text = "Patient names to hide, one per line (optional). Names are not found automatically.", Dock = DockStyle.Top, Height = 36 });
            var rr = new Panel { Dock = DockStyle.Fill };
            rr.Controls.Add(_fResult);
            rr.Controls.Add(new Label { Text = "Results (counts only):", Dock = DockStyle.Top, Height = 24 });
            right.Panel1.Controls.Add(rn); right.Panel2.Controls.Add(rr);
            split.Panel1.Controls.Add(left); split.Panel2.Controls.Add(right);

            DragEventHandler enter = (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragEventHandler drop = (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) AddFiles(f); };
            foreach (Control c in new Control[] { tab, _fList, split, left }) { c.AllowDrop = true; c.DragEnter += enter; c.DragDrop += drop; }
            _fList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) { RemoveSelectedFiles(); e.Handled = true; } };

            tab.Controls.Add(split); tab.Controls.Add(bar2); tab.Controls.Add(bar);
            _tabs.TabPages.Add(tab);
        }

        void AddFilesDialog()
        {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "Choose files to scrub", Filter = "Supported files|*.txt;*.csv;*.tsv;*.xlsx;*.xls;*.docx;*.pdf;*.parquet|Parquet files|*.parquet|All files|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) AddFiles(d.FileNames);
        }

        // v1.3.0: take highlighted files off the list (or press Delete). Only the list changes; no file on disk is touched.
        void RemoveSelectedFiles()
        {
            var sel = _fList.SelectedIndices.Cast<int>().OrderByDescending(i => i).ToList();
            if (sel.Count == 0) { _status.Text = "Highlight one or more files in the list first, then click \"Remove selected\" (or press Delete)."; return; }
            foreach (int i in sel) { _fFiles.RemoveAt(i); _fList.Items.RemoveAt(i); }
            _status.Text = "Removed " + sel.Count + " file(s) from the list. The files on disk were not changed.";
        }

        void AddFiles(IEnumerable<string> paths)
        {
            foreach (var p in paths)
            {
                if (Directory.Exists(p))
                {
                    // v1.3.0: a dropped folder adds the supported files directly inside it (not subfolders).
                    try { AddFiles(Directory.GetFiles(p).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()); } catch { }
                    continue;
                }
                if (!File.Exists(p)) continue;
                if (!FileScrubber.IsSupported(p) && !string.Equals(Path.GetExtension(p), ".xls", StringComparison.OrdinalIgnoreCase)) { _fResult.AppendText("Skipped (not txt, csv, tsv, xlsx, docx, pdf or parquet): " + Path.GetFileName(p) + "\r\n"); continue; }
                if (_fFiles.Contains(p, StringComparer.OrdinalIgnoreCase)) continue;
                _fFiles.Add(p); _fList.Items.Add(p);
            }
        }

        void ScrubFiles()
        {
            if (!KeyOk()) return;
            if (_fFiles.Count == 0) { MessageBox.Show("Add one or more files first.", "PHI Scrubber"); return; }
            var names = _fNames.Lines.Select(l => l.Trim()).Where(l => l.Length > 1).ToList();
            if (names.Count == 0)
            {
                var r = MessageBox.Show("No patient names were typed. Names are not found automatically.\n\nYes = scrub anyway.  No = go back and type names.", "PHI Scrubber", MessageBoxButtons.YesNo);
                if (r != DialogResult.Yes) return;
            }
            int ok = 0, bad = 0;
            foreach (var f in _fFiles.ToList())
            {
                if (string.Equals(Path.GetExtension(f), ".xls", StringComparison.OrdinalIgnoreCase)) { _fResult.AppendText(Path.GetFileName(f) + "  ->  skipped here: use \"Scrub item names (.xls)\" for .xls files\r\n"); continue; }
                try
                {
                    ScrubStats st;
                    string outp = FileScrubber.ScrubFile(f, _tok, names, _map, out st);
                    ok++;
                    _fResult.AppendText(Path.GetFileName(f) + "  ->  " + Path.GetFileName(outp) + "\r\n    replaced: " + st.Summary() + (st.Notes.Count > 0 ? "\r\n    note: " + string.Join("; ", st.Notes) : "") + "\r\n");
                }
                catch (Exception ex)
                {
                    bad++;
                    string why = ex is NotSupportedException || ex is InvalidDataException ? ex.Message : "could not read or write this file (" + ex.GetType().Name + ")";
                    _fResult.AppendText(Path.GetFileName(f) + "  ->  NOT scrubbed: " + why + "\r\n");
                }
            }
            foreach (var n in names) if (!_names.Any(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase))) _names.Add(n);
            UpdateMapCount();
            _status.ForeColor = Color.Black;
            _status.Text = "Scrubbed " + ok + " file(s)" + (bad > 0 ? ", " + bad + " not scrubbed" : "") + ". Copies were saved beside the originals; the originals were not changed. Check each copy before giving it to a bot.";
        }


        void PickPairsRef()
        {
            using (var d = new OpenFileDialog { Title = "Choose the 340B_Reference.xlsx that holds the name pairs", Filter = "340B reference|*.xlsx" })
                if (d.ShowDialog(this) == DialogResult.OK) { _pairsRef = d.FileName; _pairsLbl.Text = "Name pairs: " + Path.GetFileName(_pairsRef); }
        }

        // Item-name scrub: writes name_scrubbed.xls / name_scrubbed.xlsx beside each original. In-place is a deliberate checkbox.
        void ScrubItemNames(bool reference)
        {
            string ext = reference ? ".xlsx" : ".xls";
            var files = _fFiles.Where(f => string.Equals(Path.GetExtension(f), ext, StringComparison.OrdinalIgnoreCase)).ToList();
            if (files.Count == 0) { MessageBox.Show("Add one or more " + ext + " files first.", "PHI Scrubber"); return; }
            List<string[]> pairs = null;
            if (!reference)
            {
                if (_pairsRef.Length == 0 || !File.Exists(_pairsRef)) PickPairsRef();
                if (_pairsRef.Length == 0 || !File.Exists(_pairsRef)) return;
                try { pairs = ItemScrub.PairsFromReference(_pairsRef); }
                catch (Exception ex) { _fResult.AppendText("Could not read name pairs (" + ex.GetType().Name + ")\r\n"); return; }
                if (pairs.Count == 0) { _fResult.AppendText("No name pairs found in the chosen reference. Nothing scrubbed.\r\n"); return; }
            }
            bool inPlace = _fInPlace.Checked;
            if (inPlace && MessageBox.Show("Replace the original file(s) with the scrubbed version?\n\nA .bak copy of each original is saved first and checked. Only the item-name text changes.", "PHI Scrubber", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            int ok = 0, bad = 0;
            UseWaitCursor = true;
            foreach (var f in files)
            {
                _status.Text = "Working on " + Path.GetFileName(f) + " ..."; Application.DoEvents();
                string outp = ItemScrub.NextScrubbedPath(f);
                try
                {
                    ItemScrubStats st = reference ? ItemScrub.ScrubReference(f, outp) : ItemScrub.ScrubXls(f, outp, pairs);
                    string line = Path.GetFileName(f) + "  ->  " + Path.GetFileName(outp) + "\r\n    " + (reference ? st.RefSummary() : st.Summary());
                    bool pass = st.Unresolved == 0;
                    if (!reference)
                    {
                        var v = ItemScrub.VerifyXls(f, outp);
                        line += "\r\n    check: " + v.VerifySummary();
                        pass = v.OtherCellDiffs == 0 && v.ItemTypeDiffs == 0 && v.ItemNameChangedWithoutMarker == 0 && v.Unresolved == 0;
                    }
                    if (inPlace)
                    {
                        if (pass) { string bak = ItemScrub.SwapInPlace(f, outp, stamp); File.Delete(outp); line += "\r\n    replaced in place; backup: " + Path.GetFileName(bak); }
                        else line += "\r\n    NOT replaced: the check did not pass; the _scrubbed copy was kept";
                    }
                    _fResult.AppendText(line + "\r\n");
                    ok++;
                }
                catch (Exception ex)
                {
                    bad++;
                    _fResult.AppendText(Path.GetFileName(f) + "  ->  NOT scrubbed: " + (ex is NotSupportedException || ex is InvalidDataException || ex is IOException ? ex.Message : "could not read or write this file (" + ex.GetType().Name + ")") + "\r\n");
                }
            }
            UseWaitCursor = false;
            _status.ForeColor = Color.Black;
            _status.Text = "Item-name scrub: " + ok + " file(s) done" + (bad > 0 ? ", " + bad + " not scrubbed" : "") + (inPlace ? "." : ". Copies were saved beside the originals (_scrubbed); the originals were not changed.");
        }

        void ClearFiles()
        {
            _fFiles.Clear(); _fList.Items.Clear(); _fNames.Clear(); _fResult.Clear();
            _status.Text = "Files tab cleared. Remembered tokens are kept (use \"Forget all\" to wipe them).";
        }
    }
}
