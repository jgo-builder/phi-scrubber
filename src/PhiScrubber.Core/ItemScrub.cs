using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

// v1.2.0 (12/15/2026): item-name scrub shared by PHI Scrubber (Files tab) and Tokenize-PHI.exe.
// Replaces the patient-name part of Nucleus superbill ItemName (.xls, same format, via Excel on this PC) and of the
// 340B reference Item #, ProductID and Package MBU Drug (.xlsx) with the fixed marker PATIENT-OWNED.
// Item numbers and pure numbers are never changed. Writes NEW copies only; it never touches the key. Counts only.
namespace PhiScrubber.Core
{
    public static class NameRules
    {
        public const string MARK = "PATIENT-OWNED";
        static readonly Regex ParenComma = new Regex(@"\(\s*[A-Za-z'\.\-\u2019 ]+,\s*[A-Za-z][^()]*\)");
        static readonly Regex ParenDot = new Regex(@"\(\s*[A-Z][a-z'\-]+\.\s+[A-Z][a-z'\-]+\s*\)");
        static readonly Regex PairSrc = new Regex(@"\(([A-Za-z][A-Za-z'\.\-\u2019 ]*?),\s*([A-Za-z][A-Za-z'\.\-\u2019 ]*?)\)");
        static readonly Regex Numeric = new Regex(@"^\d+(\.0+)?$");
        public static bool IsNumeric(string s) { return s != null && Numeric.IsMatch(s.Trim()); }
        static string T(string w) { return @"(?<![A-Za-z])" + Regex.Escape(w) + @"(?![A-Za-z])"; }

        public static List<string[]> PairsFromSearchColumn(string[][] rows, int hdrIdx)
        {
            var pairs = new List<string[]>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rows == null || hdrIdx < 0 || hdrIdx >= rows.Length) return pairs;
            int col = -1;
            for (int c = 0; c < rows[hdrIdx].Length; c++) if (Hk(rows[hdrIdx][c]) == "search column") { col = c; break; }
            if (col < 0) return pairs;
            for (int r = hdrIdx + 1; r < rows.Length; r++)
            {
                if (col >= rows[r].Length) continue;
                foreach (Match m in PairSrc.Matches(rows[r][col] ?? ""))
                {
                    string L = m.Groups[1].Value.Trim(), F = m.Groups[2].Value.Trim();
                    if (L.Length < 2 || F.Length < 2) continue;
                    if (seen.Add(L + "|" + F)) pairs.Add(new string[] { L, F });
                }
            }
            return pairs;
        }
        public static string Hk(string s) { return Regex.Replace((s ?? "").Trim(), @"\s+", " ").ToLowerInvariant(); }

        public static string Scrub(string s, List<string[]> pairs)
        {
            if (string.IsNullOrEmpty(s) || IsNumeric(s)) return s;
            string o = s;
            if (pairs != null) foreach (var p in pairs)
            {
                string L = p[0], F = p[1];
                if (Regex.IsMatch(o, T(L), RegexOptions.IgnoreCase) && Regex.IsMatch(o, T(F), RegexOptions.IgnoreCase))
                {
                    o = Regex.Replace(o, T(L) + @"[ ,_]*" + T(F) + "|" + T(F) + @"[ ,_]*" + T(L), MARK, RegexOptions.IgnoreCase);
                    o = Regex.Replace(o, T(L), MARK, RegexOptions.IgnoreCase);
                    o = Regex.Replace(o, T(F), MARK, RegexOptions.IgnoreCase);
                }
            }
            o = Regex.Replace(o, Regex.Escape(MARK) + @"(?:[ ,_]*" + Regex.Escape(MARK) + ")+", MARK);
            o = ParenComma.Replace(o, "(" + MARK + ")");
            o = ParenDot.Replace(o, "(" + MARK + ")");
            return o;
        }
        public static bool HasCommaNameShape(string s) { return !string.IsNullOrEmpty(s) && Regex.IsMatch(s, @"\(\s*[A-Za-z'\.\-\u2019 ]+,\s*[A-Za-z]"); }
    }

    public class ItemScrubStats
    {
        public int Sheets, Rows, Cols, ItemNameCols, Changed, Unresolved, Pairs;
        public int OtherCellDiffs, ItemTypeDiffs, ItemNameChangedWithoutMarker;
        public int RefItem, RefProduct, RefPackage, RefNumericSkipped;
        public string Summary()
        {
            return "sheets " + Sheets + ", rows " + Rows + ", columns " + Cols + ", ItemName columns " + ItemNameCols + ", name pairs " + Pairs +
                   ", cells changed " + Changed + ", (Last, First) shapes left " + Unresolved;
        }
        public string RefSummary()
        {
            return "name pairs " + Pairs + ", cells changed Item # " + RefItem + ", ProductID " + RefProduct + ", Package MBU Drug " + RefPackage +
                   "; numeric cells left unchanged " + RefNumericSkipped + "; (Last, First) shapes left " + Unresolved;
        }
        public string VerifySummary()
        {
            return "sheets " + Sheets + ", rows " + Rows + ", columns " + Cols + ", ItemName cells changed " + Changed + ", other-cell differences " + OtherCellDiffs +
                   ", ItemName type differences " + ItemTypeDiffs + ", changed without marker " + ItemNameChangedWithoutMarker + ", (Last, First) shapes left " + Unresolved;
        }
    }

    public static class ItemScrub
    {
        const string M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string RNS = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        public static string DefaultReferencePath()
        {
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string env = Environment.GetEnvironmentVariable("PHI_REFERENCE_XLSX");
            if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            string p = Path.Combine(up, ".phi", "reference.xlsx");
            return File.Exists(p) ? p : "";
        }

        // name_scrubbed.ext, or name_scrubbed_2.ext ...
        public static string NextScrubbedPath(string input)
        {
            string dir = Path.GetDirectoryName(input), stem = Path.GetFileNameWithoutExtension(input), ext = Path.GetExtension(input);
            string p = Path.Combine(dir, stem + "_scrubbed" + ext); int n = 2;
            while (File.Exists(p)) { p = Path.Combine(dir, stem + "_scrubbed_" + n + ext); n++; }
            return p;
        }

        public static string Sha256(string path)
        {
            using (var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "");
        }

        // Deliberate in-place option: backup first (hash-verified), then replace, then hash-verify. Returns the backup path.
        public static string SwapInPlace(string original, string scrubbed, string stamp)
        {
            string bak = original + ".bak-" + stamp + "-scrub";
            if (File.Exists(bak)) throw new IOException("Backup name already exists. Nothing replaced.");
            string h0 = Sha256(original);
            File.Copy(original, bak, false);
            if (Sha256(bak) != h0) { File.Delete(bak); throw new IOException("Backup hash did not match. Original left alone."); }
            if (Sha256(original) != h0) throw new IOException("Original changed while backing up. Nothing replaced.");
            File.Copy(scrubbed, original, true);
            if (Sha256(original) != Sha256(scrubbed)) throw new IOException("Replaced file hash did not match. Restore from " + bak);
            return bak;
        }

        // ---------------- pairs (xlsx reference, Drug Lookup search column) ----------------
        public static List<string[]> PairsFromReference(string referencePath)
        {
            using (var fs = File.Open(referencePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var map = SheetMap(zip);
                if (!map.ContainsKey("Drug Lookup")) throw new InvalidDataException("No Drug Lookup sheet in the reference.");
                var sst = LoadSst(zip);
                var doc = LoadXml(zip, map["Drug Lookup"]);
                var grid = Grid(doc, sst);
                int h = -1;
                for (int r = 0; r < grid.Length && r < 20; r++) if (grid[r].Any(x => NameRules.Hk(x) == "search column")) { h = r; break; }
                return NameRules.PairsFromSearchColumn(grid, h);
            }
        }

        static string[][] Grid(XmlDocument doc, List<string> sst)
        {
            var rows = new List<string[]>();
            foreach (XmlElement row in doc.GetElementsByTagName("row", M).OfType<XmlElement>())
            {
                var cells = new List<string>();
                foreach (XmlElement c in row.ChildNodes.OfType<XmlElement>())
                {
                    int idx = ColNum(ColOf(c));
                    while (cells.Count <= idx) cells.Add("");
                    cells[idx] = CellText(c, sst);
                }
                rows.Add(cells.ToArray());
            }
            return rows.ToArray();
        }

        // ---------------- reference .xlsx scrub (writes a NEW copy) ----------------
        public static ItemScrubStats ScrubReference(string input, string output)
        {
            input = Path.GetFullPath(input); output = Path.GetFullPath(output);
            if (!File.Exists(input)) throw new FileNotFoundException("Reference not found.");
            if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase)) throw new IOException("Output must be a new file.");
            if (File.Exists(output)) throw new IOException("Output already exists. Nothing written.");
            if (!input.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("The 340B reference must be an .xlsx file.");
            var pairs = PairsFromReference(input);
            var st = new ItemScrubStats { Pairs = pairs.Count };
            File.Copy(input, output, false);
            try
            {
                using (var fs = File.Open(output, FileMode.Open, FileAccess.ReadWrite))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Update))
                {
                    var map = SheetMap(zip); var sst = LoadSst(zip);
                    if (map.ContainsKey("Drug Lookup"))
                    {
                        var doc = LoadXml(zip, map["Drug Lookup"]);
                        var res = ScrubSheet(doc, sst, new string[] { "Item #", "ProductID" }, pairs);
                        st.RefItem = res[0]; st.RefProduct = res[1]; st.RefNumericSkipped += res[2]; st.Unresolved += res[3];
                        SaveXml(zip, map["Drug Lookup"], doc);
                    }
                    if (map.ContainsKey("Package MBU"))
                    {
                        var doc = LoadXml(zip, map["Package MBU"]);
                        var res = ScrubSheet(doc, sst, new string[] { "Drug" }, pairs);
                        st.RefPackage = res[0]; st.RefNumericSkipped += res[2]; st.Unresolved += res[3];
                        SaveXml(zip, map["Package MBU"], doc);
                    }
                }
            }
            catch { try { File.Delete(output); } catch { } throw; }
            st.Changed = st.RefItem + st.RefProduct + st.RefPackage;
            return st;
        }

        static Dictionary<string, string> SheetMap(ZipArchive zip)
        {
            var wb = LoadXml(zip, "xl/workbook.xml"); var rel = LoadXml(zip, "xl/_rels/workbook.xml.rels");
            var tg = new Dictionary<string, string>();
            foreach (XmlElement e in rel.DocumentElement.ChildNodes.OfType<XmlElement>())
            {
                string t = e.GetAttribute("Target"); if (t.StartsWith("/")) t = t.Substring(1); else if (!t.StartsWith("xl/")) t = "xl/" + t;
                tg[e.GetAttribute("Id")] = t;
            }
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (XmlElement s in wb.GetElementsByTagName("sheet", M).OfType<XmlElement>())
            { string id = s.GetAttribute("id", RNS); if (tg.ContainsKey(id)) map[s.GetAttribute("name")] = tg[id]; }
            return map;
        }
        static List<string> LoadSst(ZipArchive zip)
        {
            var list = new List<string>();
            if (zip.GetEntry("xl/sharedStrings.xml") == null) return list;
            var d = LoadXml(zip, "xl/sharedStrings.xml");
            foreach (XmlElement si in d.DocumentElement.ChildNodes.OfType<XmlElement>())
            {
                var sb = new StringBuilder();
                foreach (XmlElement t in si.GetElementsByTagName("t", M).OfType<XmlElement>()) if (t.ParentNode.LocalName != "rPh") sb.Append(t.InnerText);
                list.Add(sb.ToString());
            }
            return list;
        }
        static string CellText(XmlElement c, List<string> sst)
        {
            string t = c.GetAttribute("t");
            if (t == "inlineStr") { var sb = new StringBuilder(); foreach (XmlElement x in c.GetElementsByTagName("t", M).OfType<XmlElement>()) sb.Append(x.InnerText); return sb.ToString(); }
            XmlElement v = c.ChildNodes.OfType<XmlElement>().FirstOrDefault(x => x.LocalName == "v");
            if (v == null) return "";
            if (t == "s") { int i; if (int.TryParse(v.InnerText, out i) && i >= 0 && i < sst.Count) return sst[i]; return ""; }
            return v.InnerText;
        }
        static string ColOf(XmlElement c) { return Regex.Match(c.GetAttribute("r"), "^[A-Z]+").Value; }
        static int ColNum(string letters) { int n = 0; foreach (char ch in letters) n = n * 26 + (ch - 'A' + 1); return n - 1; }

        static int[] ScrubSheet(XmlDocument doc, List<string> sst, string[] cols, List<string[]> pairs)
        {
            int[] res = new int[4];
            var rows = doc.GetElementsByTagName("row", M).OfType<XmlElement>().ToList();
            if (rows.Count == 0) return res;
            var colLetter = new Dictionary<string, int>();
            foreach (XmlElement c in rows[0].ChildNodes.OfType<XmlElement>())
            {
                string h = NameRules.Hk(CellText(c, sst));
                for (int k = 0; k < cols.Length; k++) if (h == NameRules.Hk(cols[k])) colLetter[ColOf(c)] = k;
            }
            foreach (var row in rows.Skip(1))
            {
                foreach (XmlElement c in row.ChildNodes.OfType<XmlElement>().ToList())
                {
                    int k; if (!colLetter.TryGetValue(ColOf(c), out k)) continue;
                    string s = CellText(c, sst);
                    if (string.IsNullOrEmpty(s)) continue;
                    if (NameRules.IsNumeric(s)) { res[2]++; continue; }
                    string n = NameRules.Scrub(s, pairs);
                    if (n != s)
                    {
                        foreach (var ch in c.ChildNodes.OfType<XmlElement>().ToList()) c.RemoveChild(ch);
                        c.SetAttribute("t", "inlineStr");
                        var is_ = doc.CreateElement("is", M); var t = doc.CreateElement("t", M);
                        t.InnerText = n; is_.AppendChild(t); c.AppendChild(is_);
                        res[k]++;
                    }
                    if (NameRules.HasCommaNameShape(n)) res[3]++;
                }
            }
            return res;
        }
        static XmlDocument LoadXml(ZipArchive zip, string name)
        {
            var e = zip.GetEntry(name); if (e == null) throw new InvalidDataException("Missing part " + name);
            var d = new XmlDocument(); d.PreserveWhitespace = true;
            using (var s = e.Open()) d.Load(s);
            return d;
        }
        static void SaveXml(ZipArchive zip, string name, XmlDocument d)
        {
            var e = zip.GetEntry(name); if (e != null) e.Delete();
            var n = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var s = n.Open()) { var w = new XmlTextWriter(s, new UTF8Encoding(false)); d.Save(w); w.Flush(); }
        }

        // ---------------- superbill .xls scrub (same format, written by Excel on this PC) ----------------
        static dynamic NewExcel()
        {
            Type t = Type.GetTypeFromProgID("Excel.Application");
            if (t == null) throw new NotSupportedException("Microsoft Excel is needed on this PC to write .xls files in the same format.");
            dynamic xl = Activator.CreateInstance(t);
            xl.Visible = false; xl.DisplayAlerts = false; xl.ScreenUpdating = false;
            return xl;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        static int ExcelPid(dynamic xl) { try { uint pid; GetWindowThreadProcessId(new IntPtr((int)xl.Hwnd), out pid); return (int)pid; } catch { return 0; } }
        // Quit our own Excel and make sure it is gone (only the instance this code started).
        static void EndExcel(object xl, int pid)
        {
            try { ((dynamic)xl).Quit(); } catch { }
            Release(xl);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            if (pid > 0)
            {
                try
                {
                    var p = System.Diagnostics.Process.GetProcessById(pid);
                    if (!p.WaitForExit(3000)) p.Kill();
                }
                catch { }
            }
        }
        static void Release(object o) { try { if (o != null && System.Runtime.InteropServices.Marshal.IsComObject(o)) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(o); } catch { } }

        public static ItemScrubStats ScrubXls(string input, string output, List<string[]> pairs)
        {
            input = Path.GetFullPath(input); output = Path.GetFullPath(output);
            if (!File.Exists(input)) throw new FileNotFoundException("File not found.");
            if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase)) throw new IOException("Output must be a new file.");
            if (File.Exists(output)) throw new IOException("Output already exists. Nothing written.");
            var st = new ItemScrubStats { Pairs = pairs == null ? 0 : pairs.Count };
            dynamic xl = null, wb = null; bool saved = false; string stage = "start"; int xpid = 0;
            try
            {
                stage = "newexcel"; xl = NewExcel(); xpid = ExcelPid(xl);
                stage = "open"; wb = xl.Workbooks.Open(input, 0, true);
                stage = "read";
                int ns = wb.Worksheets.Count; st.Sheets = ns;
                for (int s = 1; s <= ns; s++)
                {
                    dynamic ws = wb.Worksheets.Item(s);
                    dynamic ur = ws.UsedRange;
                    int r0 = ur.Row, c0 = ur.Column, nr = ur.Rows.Count, nc = ur.Columns.Count;
                    if (s == 1) { st.Rows = nr; st.Cols = nc; }
                    object[,] arr = ur.Value2 as object[,];
                    if (arr == null) continue;
                    int lo1 = arr.GetLowerBound(0), lo2 = arr.GetLowerBound(1);
                    int ic = -1;
                    for (int c = 0; c < nc; c++) { string h = arr[lo1, lo2 + c] as string; if (h != null && h.Trim().Equals("ItemName", StringComparison.OrdinalIgnoreCase)) { ic = c; break; } }
                    if (ic < 0) continue;
                    st.ItemNameCols++;
                    for (int r = 1; r < nr; r++)
                    {
                        string v = arr[lo1 + r, lo2 + ic] as string;
                        if (string.IsNullOrEmpty(v)) continue;
                        string n = NameRules.Scrub(v, pairs);
                        if (n != v) { ws.Cells[r0 + r, c0 + ic].Value2 = n; st.Changed++; }
                        if (NameRules.HasCommaNameShape(n)) st.Unresolved++;
                    }
                }
                if (st.ItemNameCols == 0) throw new InvalidDataException("No ItemName column found in this file. Nothing written.");
                stage = "fileformat"; int ff = (int)wb.FileFormat;
                stage = "saveas"; wb.SaveAs(output, ff);
                saved = true;
                stage = "close"; try { wb.Close(false); } catch { }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException) { try { if (!saved && File.Exists(output)) File.Delete(output); } catch { } throw new InvalidOperationException("Excel step '" + stage + "' failed: " + ex.Message); }
            catch { if (!saved) { try { if (File.Exists(output)) File.Delete(output); } catch { } } throw; }
            finally
            {
                try { if (wb != null) { try { wb.Close(false); } catch { } } } catch { }
                Release((object)wb); wb = null;
                if (xl != null) EndExcel((object)xl, xpid);
            }
            return st;
        }

        // Compares the original and the scrubbed .xls: same sheets, rows, columns and cell types; only ItemName may differ (and then must hold the marker).
        public static ItemScrubStats VerifyXls(string original, string scrubbed)
        {
            var st = new ItemScrubStats();
            dynamic xa = null, xb = null, wa = null, wb2 = null; int pa = 0, pb = 0;
            try
            {
                xa = NewExcel(); pa = ExcelPid(xa); xb = NewExcel(); pb = ExcelPid(xb);
                wa = xa.Workbooks.Open(Path.GetFullPath(original), 0, true);
                wb2 = xb.Workbooks.Open(Path.GetFullPath(scrubbed), 0, true);
                int ns = wa.Worksheets.Count; st.Sheets = ns;
                if ((int)wb2.Worksheets.Count != ns) { st.OtherCellDiffs++; return st; }
                for (int s = 1; s <= ns; s++)
                {
                    dynamic a = wa.Worksheets.Item(s), b = wb2.Worksheets.Item(s);
                    if ((string)a.Name != (string)b.Name) st.OtherCellDiffs++;
                    dynamic ua = a.UsedRange, ub = b.UsedRange;
                    int nr = ua.Rows.Count, nc = ua.Columns.Count;
                    if (s == 1) { st.Rows = nr; st.Cols = nc; }
                    if (nr != (int)ub.Rows.Count || nc != (int)ub.Columns.Count || (int)ua.Row != (int)ub.Row || (int)ua.Column != (int)ub.Column) { st.OtherCellDiffs++; continue; }
                    object[,] va = ua.Value2 as object[,], vb = ub.Value2 as object[,];
                    if (va == null || vb == null) continue;
                    int l1 = va.GetLowerBound(0), l2 = va.GetLowerBound(1), m1 = vb.GetLowerBound(0), m2 = vb.GetLowerBound(1);
                    int ic = -1;
                    for (int c = 0; c < nc; c++) { string h = va[l1, l2 + c] as string; if (h != null && h.Trim().Equals("ItemName", StringComparison.OrdinalIgnoreCase)) { ic = c; break; } }
                    for (int r = 0; r < nr; r++)
                        for (int c = 0; c < nc; c++)
                        {
                            object x = va[l1 + r, l2 + c], y = vb[m1 + r, m2 + c];
                            bool same = (x == null && y == null) || (x != null && y != null && x.GetType() == y.GetType() && x.Equals(y));
                            if (c == ic && r > 0)
                            {
                                if (!same)
                                {
                                    if (x == null || y == null || x.GetType() != y.GetType()) st.ItemTypeDiffs++;
                                    else { st.Changed++; if (!((string)y).Contains(NameRules.MARK)) st.ItemNameChangedWithoutMarker++; }
                                }
                                if (y is string && NameRules.HasCommaNameShape((string)y)) st.Unresolved++;
                            }
                            else if (!same) st.OtherCellDiffs++;
                        }
                    if (ic >= 0) st.ItemNameCols++;
                }
            }
            finally
            {
                try { if (wa != null) wa.Close(false); } catch { }
                try { if (wb2 != null) wb2.Close(false); } catch { }
                Release((object)wa); Release((object)wb2); wa = null; wb2 = null;
                if (xa != null) EndExcel((object)xa, pa);
                if (xb != null) EndExcel((object)xb, pb);
            }
            return st;
        }
    }
}
