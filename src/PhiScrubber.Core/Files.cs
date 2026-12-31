using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PhiScrubber.Core
{
    public sealed class ScrubStats
    {
        public Dictionary<string, int> Counts = new Dictionary<string, int>();
        public int Parts;          // sheets / pages / paragraphs processed
        public List<string> Notes = new List<string>();
        public void Add(Dictionary<string, int> c) { foreach (var kv in c) Counts[kv.Key] = Counts.TryGetValue(kv.Key, out var v) ? v + kv.Value : kv.Value; }
        public string Summary() => Counts.Count == 0 ? "none found" : string.Join(", ", Counts.OrderBy(k => k.Key).Select(k => k.Value + " " + k.Key));
    }

    // Whole-file scrubbing. Reads the original, writes a NEW "*_scrubbed" copy beside it. Never overwrites anything.
    public static class FileScrubber
    {
        public static readonly string[] Supported = { ".txt", ".csv", ".tsv", ".xlsx", ".docx", ".pdf", ".parquet" };

        public static bool IsSupported(string path) => Supported.Contains(Path.GetExtension(path).ToLowerInvariant());

        // name_scrubbed.ext, or name_scrubbed_2.ext ... ; PDF output is text: name_scrubbed.txt; Parquet output is CSV: name_scrubbed.csv
        public static string OutputPath(string input)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(input));
            string stem = Path.GetFileNameWithoutExtension(input);
            string ext = Path.GetExtension(input);
            if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) ext = ".txt";
            if (ext.Equals(".parquet", StringComparison.OrdinalIgnoreCase)) ext = ".csv";
            string p = Path.Combine(dir, stem + "_scrubbed" + ext);
            int n = 2;
            while (File.Exists(p)) { p = Path.Combine(dir, stem + "_scrubbed_" + n + ext); n++; }
            return p;
        }

        // Scrub one piece of text. names = names you typed (may be empty). Records tokens in the session map.
        public static string ScrubText(string text, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            var hits = Detector.Detect(text, tok);
            Detector.AddNames(text, hits, names ?? Enumerable.Empty<string>(), tok);
            map?.Remember(hits);
            st?.Add(Detector.Counts(hits));
            return Detector.Apply(text, hits);
        }

        public static string ScrubFile(string input, Tokenizer tok, IEnumerable<string> names, SessionMap map, out ScrubStats stats)
        {
            stats = new ScrubStats();
            string ext = Path.GetExtension(input).ToLowerInvariant();
            if (!IsSupported(input)) throw new NotSupportedException("Unsupported file type. Use txt, csv, tsv, xlsx, docx, pdf or parquet.");
            string outPath = OutputPath(input);
            byte[] data;
            switch (ext)
            {
                case ".txt": data = ScrubPlain(File.ReadAllBytes(input), tok, names, map, stats); break;
                case ".csv": data = ScrubDelimited(File.ReadAllBytes(input), ',', tok, names, map, stats); break;
                case ".tsv": data = ScrubDelimited(File.ReadAllBytes(input), '\t', tok, names, map, stats); break;
                case ".xlsx": data = ScrubXlsx(input, tok, names, map, stats); break;
                case ".docx": data = ScrubDocx(input, tok, names, map, stats); break;
                case ".pdf": data = ScrubPlainText(PdfText.Extract(input, stats), tok, names, map, stats); break;
                case ".parquet": data = ParquetScrub.ScrubToCsv(input, tok, names, map, stats); break;
                default: throw new NotSupportedException();
            }
            // CreateNew: never overwrite an existing file.
            using (var fs = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write)) fs.Write(data, 0, data.Length);
            return outPath;
        }

        // ---------- plain text ----------
        static Encoding DetectEncoding(byte[] b, out int bom)
        {
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) { bom = 3; return new UTF8Encoding(true); }
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) { bom = 2; return Encoding.Unicode; }
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) { bom = 2; return Encoding.BigEndianUnicode; }
            bom = 0; return new UTF8Encoding(false);
        }

        static byte[] ScrubPlain(byte[] raw, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            var enc = DetectEncoding(raw, out int bom);
            string text;
            try { text = enc.GetString(raw, bom, raw.Length - bom); }
            catch { text = Encoding.Default.GetString(raw, bom, raw.Length - bom); }
            // UTF-8 that fails to decode shows replacement chars; fall back to Windows-1252 (common for Excel CSV)
            if (bom == 0 && text.Contains('\uFFFD'))
            {
                try { text = new UTF8Encoding(false, true).GetString(raw); }
                catch { text = Decode1252(raw); st.Notes.Add("read as Windows-1252"); }
            }
            string clean = ScrubText(text, tok, names, map, st);
            st.Parts = 1;
            byte[] body = enc.GetBytes(clean);
            if (bom == 0) return body;
            byte[] pre = raw.Take(bom).ToArray();
            return pre.Concat(body).ToArray();
        }

        static string Decode1252(byte[] raw)
        {
            var sb = new StringBuilder(raw.Length);
            foreach (byte b in raw)
            {
                if (b < 0x80 || b > 0x9F) { sb.Append((char)b > 0xFF ? '?' : Encoding.GetEncoding(28591).GetChars(new[] { b })[0]); continue; }
                string map = "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";
                sb.Append(map[b - 0x80]);
            }
            return sb.ToString();
        }

        static byte[] ScrubPlainText(string text, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            string clean = ScrubText(text, tok, names, map, st);
            return new UTF8Encoding(true).GetBytes(clean);
        }


        // ---------- delimited (csv/tsv): column-aware using the header row ----------
        public static List<List<string>> ParseDelimited(string text, char delim)
        {
            var rows = new List<List<string>>(); var row = new List<string>(); var f = new StringBuilder();
            bool q = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (q)
                {
                    if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { f.Append('"'); i++; } else q = false; }
                    else f.Append(c);
                }
                else if (c == '"' && f.Length == 0) q = true;
                else if (c == delim) { row.Add(f.ToString()); f.Clear(); }
                else if (c == '\r') { }
                else if (c == '\n') { row.Add(f.ToString()); f.Clear(); rows.Add(row); row = new List<string>(); }
                else f.Append(c);
            }
            if (f.Length > 0 || row.Count > 0) { row.Add(f.ToString()); rows.Add(row); }
            return rows;
        }

        static string WriteDelimited(List<List<string>> rows, char delim, string newline)
        {
            var sb = new StringBuilder();
            foreach (var r in rows)
            {
                for (int i = 0; i < r.Count; i++)
                {
                    if (i > 0) sb.Append(delim);
                    string v = r[i];
                    if (v.IndexOf(delim) >= 0 || v.IndexOf('"') >= 0 || v.IndexOf('\n') >= 0 || v.IndexOf('\r') >= 0) sb.Append('"').Append(v.Replace("\"", "\"\"")).Append('"');
                    else sb.Append(v);
                }
                sb.Append(newline);
            }
            return sb.ToString();
        }

        // Column kind from a header cell, following Tokenize-PHI.config.json drop/tokenize choices.
        // Returns null when the header is not a PHI column.
        // Column kind from a header cell, following Tokenize-PHI.config.json drop/tokenize choices.
        // Returns null when the header is not a PHI column.
        public static string ColumnKind(string header)
        {
            string h = Regex.Replace((header ?? "").Replace("\uFEFF", " "), @"\s+", " ").Trim().ToLowerInvariant();
            if (h.Length == 0) return null;
            if (Regex.IsMatch(h, @"^(patient )?account ?(number|no\.?|#)?$|^acct ?(number|no\.?|#)?$")) return "ACCT";
            if (Regex.IsMatch(h, @"^(mrn|mr #|mrn #|medical record( number| no\.?| #)?|patient (number|no\.?|#|id)|pt (#|id)|chart (#|number)|s?patient ?(number|id)\d*)$")) return "MRN";
            if (Regex.IsMatch(h, @"^(member ?id|subscriber ?(id|number|#)?|policy ?(number|no\.?|#|id)?|insurance id|medicaid ?(id|number)?|medicare ?(id|number)?|mbi)$")) return "MEMBER";
            if (Regex.IsMatch(h, @"^(rx ?(number|no\.?|#)|prescription ?(number|no\.?|#))$")) return "RX";
            if (Regex.IsMatch(h, @"^(pid|onco(emr)? ?(patient )?id)$")) return "ONCOPID";
            if (Regex.IsMatch(h, @"dob|birth")) return "DOB";
            if (Regex.IsMatch(h, @"address|street|^city$|^zip|postal")) return "ADDRESS";
            if (Regex.IsMatch(h, @"phone|mobile|cell")) return "PHONE";
            if (Regex.IsMatch(h, @"fax")) return "FAX";
            if (Regex.IsMatch(h, @"e-?mail")) return "EMAIL";
            if (Regex.IsMatch(h, @"\bssn\b|social sec")) return "SSN";
            if (Regex.IsMatch(h, @"patient ?name|^(first|last|middle|full) ?name$|^s?(first|last)name\d*$|^name$|guarantor")) return "NAME";
            return null;
        }

        static string NsFor(string kind) => kind == "MEMBER" ? "MEMBER|" : kind == "RX" ? "RX|" : kind == "ONCOPID" ? "ONCOPID|" : "";

        // Scrub one cell whose column is a PHI column. Names in a name column are tokenized (column says it is a name).
        static string ScrubColumnCell(string v, string kind, Tokenizer tok, SessionMap map, ScrubStats st)
        {
            if (string.IsNullOrWhiteSpace(v)) return v;
            string trim = v.Trim();
            if (trim.StartsWith("[") && trim.EndsWith("]")) return v; // already scrubbed
            string rep;
            if (kind == "MRN" || kind == "ACCT" || kind == "MEMBER" || kind == "RX" || kind == "ONCOPID" || kind == "NAME")
            {
                string ns = kind == "NAME" ? "NAME|" : NsFor(kind);   // ACCT uses "" like MRN (Patient Account = patient_token)
                string t = tok.Tok(ns, trim);
                map?.Add(t, kind, trim);
                rep = "[" + kind + " " + t + "]";
            }
            else rep = "[" + kind + " removed]";
            st?.Add(new Dictionary<string, int> { { kind, 1 } });
            return rep;
        }

        static byte[] ScrubDelimited(byte[] raw, char delim, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            var enc = DetectEncoding(raw, out int bom);
            string text;
            try { text = bom == 0 ? new UTF8Encoding(false, true).GetString(raw) : enc.GetString(raw, bom, raw.Length - bom); }
            catch { text = Decode1252(raw); st.Notes.Add("read as Windows-1252"); }
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var rows = ParseDelimited(text, delim);
            ScrubRowList(rows, tok, names, map, st);
            string clean = WriteDelimited(rows, delim, nl);
            byte[] body = (bom == 0 && enc is UTF8Encoding ? new UTF8Encoding(false) : enc).GetBytes(clean);
            if (bom == 0) return body;
            return raw.Take(bom).Concat(body).ToArray();
        }

        // Same column/header rules for any table of rows (csv, tsv, and Parquet read as rows). Changes rows in place.
        internal static void ScrubRowList(List<List<string>> rows, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            // header = first row (within first 40) that has at least one PHI column
            int hdr = -1;
            for (int r = 0; r < Math.Min(40, rows.Count); r++) if (rows[r].Any(c => ColumnKind(c) != null)) { hdr = r; break; }
            var kinds = new Dictionary<int, string>();
            if (hdr >= 0)
                for (int c = 0; c < rows[hdr].Count; c++) { var k = ColumnKind(rows[hdr][c]); if (k != null) kinds[c] = k; }
            for (int r = 0; r < rows.Count; r++)
            {
                for (int c = 0; c < rows[r].Count; c++)
                {
                    string v = rows[r][c];
                    if (hdr >= 0 && r > hdr && kinds.ContainsKey(c))
                    {
                        string k = kinds[c];
                        rows[r][c] = ScrubColumnCell(v, k, tok, map, st);
                    }
                    else rows[r][c] = ScrubText(v, tok, names, map, st);
                }
            }
            st.Parts = rows.Count;
            if (hdr < 0) st.Notes.Add("no header row with PHI column names found; only labelled values were scrubbed");
            else st.Notes.Add("PHI columns scrubbed by header: " + string.Join(", ", kinds.OrderBy(k => k.Key).Select(k => rows[hdr][k.Key].Trim())));
        }

        // Rows -> CSV bytes (UTF-8 with BOM, CRLF), scrubbed with the csv rules.
        internal static byte[] ScrubRowsToCsv(List<List<string>> rows, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            ScrubRowList(rows, tok, names, map, st);
            return new UTF8Encoding(true).GetBytes(WriteDelimited(rows, ',', "\r\n"));
        }

        // ---------- zip helpers ----------
        static XDocument LoadXml(ZipArchiveEntry e)
        {
            using (var s = e.Open())
                return XDocument.Load(s, LoadOptions.PreserveWhitespace);
        }
        static void SaveXml(ZipArchiveEntry e, XDocument d)
        {
            using (var s = e.Open())
            {
                s.SetLength(0);
                var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = d.Declaration == null };
                using (var w = XmlWriter.Create(s, settings)) d.Save(w);
            }
        }
        // Copy input zip to memory, modify, return bytes. Input file is only read.
        static byte[] EditZip(string input, Func<ZipArchive, ScrubStats, bool> edit, ScrubStats st)
        {
            var ms = new MemoryStream();
            using (var src = File.OpenRead(input)) src.CopyTo(ms);
            ms.Position = 0;
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true)) edit(zip, st);
            return ms.ToArray();
        }

        // ---------- xlsx ----------
        static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        static int ColOf(string cellRef)
        {
            int c = 0;
            foreach (char ch in cellRef ?? "") { if (ch >= 'A' && ch <= 'Z') c = c * 26 + (ch - 'A' + 1); else if (ch >= 'a' && ch <= 'z') c = c * 26 + (ch - 'a' + 1); else break; }
            return c - 1;
        }
        static int RowOf(string cellRef) { var m = Regex.Match(cellRef ?? "", @"\d+"); return m.Success ? int.Parse(m.Value) : -1; }

        static string CellText(XElement c, List<string> shared)
        {
            string t = (string)c.Attribute("t") ?? "";
            if (t == "s") { var v = c.Element(S + "v"); int i; if (v != null && int.TryParse(v.Value, out i) && i >= 0 && i < shared.Count) return shared[i]; return ""; }
            if (t == "inlineStr") { var is_ = c.Element(S + "is"); return is_ == null ? "" : string.Concat(is_.Descendants(S + "t").Select(x => x.Value)); }
            var vv = c.Element(S + "v"); return vv == null ? "" : vv.Value;
        }

        static void SetInline(XElement c, string text)
        {
            c.SetAttributeValue("t", "inlineStr");
            c.Elements(S + "v").Remove(); c.Elements(S + "is").Remove();
            c.Add(new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
        }

        static byte[] ScrubXlsx(string input, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            return EditZip(input, (zip, stats) =>
            {
                var shared = new List<string>();
                var sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
                XDocument sharedDoc = null;
                if (sharedEntry != null)
                {
                    sharedDoc = LoadXml(sharedEntry);
                    foreach (var si in sharedDoc.Root.Elements(S + "si")) shared.Add(string.Concat(si.Descendants(S + "t").Select(x => x.Value)));
                }
                int sheets = 0; bool anyHeader = false;
                foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    var d = LoadXml(e);
                    sheets++;
                    var cells = d.Descendants(S + "c").ToList();
                    // header row: first row (within the first 40 rows) with a PHI column header
                    int hdr = -1; var kinds = new Dictionary<int, string>();
                    foreach (var row in d.Descendants(S + "row"))
                    {
                        int rn; if (!int.TryParse((string)row.Attribute("r") ?? "", out rn) || rn > 40) continue;
                        var k = new Dictionary<int, string>();
                        foreach (var c in row.Elements(S + "c")) { string kk = ColumnKind(CellText(c, shared)); if (kk != null) k[ColOf((string)c.Attribute("r"))] = kk; }
                        if (k.Count > 0) { hdr = rn; kinds = k; break; }
                    }
                    if (hdr >= 0) anyHeader = true;
                    foreach (var c in cells)
                    {
                        string rf = (string)c.Attribute("r") ?? "";
                        int rn = RowOf(rf), cn = ColOf(rf);
                        string t = (string)c.Attribute("t") ?? "";
                        string val = CellText(c, shared);
                        if (val.Length == 0) continue;
                        if (hdr >= 0 && rn == hdr)
                        {
                            // header row: keep column names, but scrub labelled PHI typed into a header cell
                            if (ColumnKind(val) == null && (t == "s" || t == "inlineStr" || t == "str")) { string hv = ScrubText(val, tok, names, map, stats); if (hv != val) SetInline(c, hv); }
                            continue;
                        }
                        if (hdr >= 0 && rn > hdr && kinds.ContainsKey(cn))
                        {
                            string nv = ScrubColumnCell(val, kinds[cn], tok, map, stats);
                            if (nv != val) SetInline(c, nv);
                            continue;
                        }
                        // other cells: scrub labelled values inside text; bare numbers are left alone
                        if (t == "s" || t == "inlineStr" || t == "str")
                        {
                            string nv = ScrubText(val, tok, names, map, stats);
                            if (nv != val) SetInline(c, nv);
                        }
                    }
                    foreach (var hf in d.Descendants().Where(x => x.Name == S + "oddHeader" || x.Name == S + "evenHeader" || x.Name == S + "firstHeader" || x.Name == S + "oddFooter" || x.Name == S + "evenFooter" || x.Name == S + "firstFooter")) {
                        // Excel header/footer codes (&L &C &R) can sit right before a label, e.g. "&CMRN:"; separate them with a space
                        string hv0 = Regex.Replace(hf.Value, @"(&[LCR])(?=[A-Za-z])", "$1 ");
                        hf.Value = ScrubText(hv0, tok, names, map, stats);
                    }
                    SaveXml(e, d);
                }
                // Shared strings that no cell uses any more (cells were rewritten as inline text) still sit in the file:
                // blank them, and scrub labelled PHI / typed names in the ones still used.
                if (sharedDoc != null)
                {
                    var used = new HashSet<int>();
                    foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        var d = LoadXml(e);
                        foreach (var c in d.Descendants(S + "c")) if (((string)c.Attribute("t") ?? "") == "s") { var v = c.Element(S + "v"); int i; if (v != null && int.TryParse(v.Value, out i)) used.Add(i); }
                    }
                    int idx = 0;
                    foreach (var si in sharedDoc.Root.Elements(S + "si"))
                    {
                        if (!used.Contains(idx)) { foreach (var t in si.Descendants(S + "t")) t.Value = ""; }
                        else ScrubRuns(si, S + "t", tok, names, map, stats);
                        idx++;
                    }
                    SaveXml(sharedEntry, sharedDoc);
                }
                stats.Parts = sheets;
                if (!anyHeader) stats.Notes.Add("no header row with PHI column names found; only labelled values were scrubbed");
                ScrubCoreProps(zip, tok, names, map, stats);
                stats.Notes.Add("Cell comments, embedded images and drawings are not scrubbed; check them yourself.");
                return true;
            }, st);
        }

        // Scrub the concatenated text of runs (t elements) inside a container; result goes into the first run.
        static void ScrubRuns(XElement container, XName tName, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            var ts = container.Descendants(tName).ToList();
            if (ts.Count == 0) return;
            string joined = string.Concat(ts.Select(t => t.Value));
            if (joined.Length == 0) return;
            string clean = ScrubText(joined, tok, names, map, st);
            if (clean == joined) return;
            ts[0].Value = clean;
            ts[0].SetAttributeValue(XNamespace.Xml + "space", "preserve");
            for (int i = 1; i < ts.Count; i++) ts[i].Value = "";
        }

        static void ScrubCoreProps(ZipArchive zip, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            var e = zip.GetEntry("docProps/core.xml");
            if (e == null) return;
            var d = LoadXml(e);
            foreach (var el in d.Root.Elements().ToList())
                if (!el.HasElements) el.Value = ScrubText(el.Value, tok, names, map, st);
            SaveXml(e, d);
        }

        // ---------- docx ----------
        static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        static byte[] ScrubDocx(string input, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            return EditZip(input, (zip, stats) =>
            {
                var parts = zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"^word/(document|header\d*|footer\d*|footnotes|endnotes|comments)\.xml$", RegexOptions.IgnoreCase)).ToList();
                foreach (var e in parts)
                {
                    var d = LoadXml(e);
                    foreach (var p in d.Descendants(W + "p")) { ScrubRuns(p, W + "t", tok, names, map, stats); stats.Parts++; }
                    SaveXml(e, d);
                }
                ScrubCoreProps(zip, tok, names, map, stats);
                stats.Notes.Add("Images in the document are not scrubbed; check them yourself.");
                return true;
            }, st);
        }
    }

    // ---------- PDF text extraction (text PDFs only; no OCR) ----------
    public static class PdfText
    {
        public static string Extract(string path, ScrubStats st)
        {
            byte[] b = File.ReadAllBytes(path);
            string raw = Encoding.GetEncoding(28591).GetString(b);
            if (Regex.IsMatch(raw, @"/Encrypt\b")) throw new NotSupportedException("This PDF is password-protected; it was not opened.");
            var sb = new StringBuilder();
            int pages = 0, skipped = 0;
            foreach (Match m in Regex.Matches(raw, @"<<(?<dict>(?:[^<>]|<(?!<)|>(?!>))*)>>\s*stream\r?\n", RegexOptions.Singleline))
            {
                string dict = m.Groups["dict"].Value;
                int start = m.Index + m.Length;
                int end = raw.IndexOf("endstream", start, StringComparison.Ordinal);
                if (end < 0) continue;
                if (Regex.IsMatch(dict, @"/(Subtype\s*/Image|/FontFile|/ObjStm|/XRef|/Metadata)")) continue;
                byte[] data = new byte[end - start];
                Array.Copy(b, start, data, 0, data.Length);
                if (Regex.IsMatch(dict, @"/Filter"))
                {
                    if (!Regex.IsMatch(dict, @"/Filter\s*(/FlateDecode|\[\s*/FlateDecode\s*\])")) { skipped++; continue; }
                    try { data = Inflate(data); } catch { skipped++; continue; }
                }
                string content = Encoding.GetEncoding(28591).GetString(data);
                if (!content.Contains("BT")) continue;
                string t = ExtractFromContent(content);
                if (t.Trim().Length > 0) { sb.Append(t.TrimEnd()).Append("\r\n\r\n"); pages++; }
            }
            st.Parts = pages;
            if (skipped > 0) st.Notes.Add(skipped + " part(s) of the PDF used a compression this program can't read");
            if (pages == 0) st.Notes.Add("No readable text found. Scanned PDFs (pictures of pages) are not supported; use the Screenshot tab instead.");
            st.Notes.Add("PDF output is a text copy; layout is not kept.");
            return sb.ToString();
        }

        static byte[] Inflate(byte[] data)
        {
            // skip 2-byte zlib header
            using (var inp = new MemoryStream(data, 2, data.Length - 2))
            using (var ds = new DeflateStream(inp, CompressionMode.Decompress))
            using (var outp = new MemoryStream()) { ds.CopyTo(outp); return outp.ToArray(); }
        }

        static string ExtractFromContent(string c)
        {
            var sb = new StringBuilder();
            int i = 0;
            var operands = new List<object>();
            while (i < c.Length)
            {
                char ch = c[i];
                if (char.IsWhiteSpace(ch)) { i++; continue; }
                if (ch == '(') { operands.Add(ReadLiteral(c, ref i)); continue; }
                if (ch == '<' && i + 1 < c.Length && c[i + 1] == '<') { i += 2; continue; }
                if (ch == '<') { operands.Add(ReadHex(c, ref i)); continue; }
                if (ch == '[') { i++; var arr = new List<string>();
                    while (i < c.Length && c[i] != ']')
                    {
                        if (c[i] == '(') arr.Add(ReadLiteral(c, ref i));
                        else if (c[i] == '<') arr.Add(ReadHex(c, ref i));
                        else if (c[i] == '-' || char.IsDigit(c[i])) { int s = i; while (i < c.Length && (c[i] == '-' || c[i] == '.' || char.IsDigit(c[i]))) i++; double n; if (double.TryParse(c.Substring(s, i - s), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out n) && n < -150) arr.Add(" "); }
                        else i++;
                    }
                    i++; operands.Add(arr); continue; }
                if (ch == '%') { while (i < c.Length && c[i] != '\n') i++; continue; }
                if (ch == '/') { i++; while (i < c.Length && !char.IsWhiteSpace(c[i]) && "[]<>()/".IndexOf(c[i]) < 0) i++; continue; }
                // token
                int st = i;
                while (i < c.Length && !char.IsWhiteSpace(c[i]) && "[]<>()/".IndexOf(c[i]) < 0) i++;
                if (i == st) { i++; continue; }
                string op = c.Substring(st, i - st);
                switch (op)
                {
                    case "Tj": case "'": case "\"":
                        if (op != "Tj") sb.Append("\r\n");
                        foreach (var o in operands) if (o is string) sb.Append((string)o);
                        operands.Clear(); break;
                    case "TJ":
                        foreach (var o in operands) if (o is List<string>) foreach (var s in (List<string>)o) sb.Append(s);
                        operands.Clear(); break;
                    case "T*": case "Td": case "TD": case "ET":
                        if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append("\r\n");
                        operands.Clear(); break;
                    default:
                        if (!Regex.IsMatch(op, @"^[-+.\d]+$")) operands.Clear();
                        break;
                }
            }
            return sb.ToString();
        }

        static string ReadLiteral(string c, ref int i)
        {
            var sb = new StringBuilder(); int depth = 0; i++; // skip (
            while (i < c.Length)
            {
                char ch = c[i++];
                if (ch == '\\')
                {
                    if (i >= c.Length) break;
                    char e = c[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': case 'f': break;
                        case '\r': if (i < c.Length && c[i] == '\n') i++; break;
                        case '\n': break;
                        default:
                            if (e >= '0' && e <= '7')
                            {
                                int v = e - '0'; int k = 0;
                                while (k < 2 && i < c.Length && c[i] >= '0' && c[i] <= '7') { v = v * 8 + (c[i++] - '0'); k++; }
                                sb.Append((char)v);
                            }
                            else sb.Append(e);
                            break;
                    }
                    continue;
                }
                if (ch == '(') { depth++; sb.Append(ch); continue; }
                if (ch == ')') { if (depth == 0) break; depth--; sb.Append(ch); continue; }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        static string ReadHex(string c, ref int i)
        {
            i++; int s = i;
            while (i < c.Length && c[i] != '>') i++;
            string h = Regex.Replace(c.Substring(s, i - s), @"\s", ""); i++;
            if (h.Length % 2 == 1) h += "0";
            var sb = new StringBuilder();
            bool utf16 = h.StartsWith("FEFF", StringComparison.OrdinalIgnoreCase);
            if (utf16) { for (int k = 4; k + 3 < h.Length; k += 4) sb.Append((char)Convert.ToInt32(h.Substring(k, 4), 16)); }
            else for (int k = 0; k + 1 < h.Length; k += 2) sb.Append((char)Convert.ToInt32(h.Substring(k, 2), 16));
            return sb.ToString();
        }
    }
}
