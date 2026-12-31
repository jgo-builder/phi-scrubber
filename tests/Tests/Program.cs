using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using PhiScrubber.Core;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

// All data below is synthetic.
static class T {
  static int pass = 0, fail = 0;
  static void Check(string name, bool ok) { if (ok) pass++; else { fail++; Console.WriteLine("FAIL: " + name); } }
  static int Main(string[] a) {
    string keyPath = a[0], samples = a[1], refOut = a[2];
    // 1. token match vs existing PhiTok.cs
    var tok = Tokenizer.TryLoad(keyPath, out var prob);
    Check("key loads", tok != null);
    var lines = File.ReadAllLines(refOut).Where(l => l.Length > 0).ToList();
    int same = 0;
    foreach (var l in lines) {
      var p = l.Split('\t'); var ns = p[0] == "<EMPTY>" ? "" : p[0];
      if (tok.Tok(ns, p[1]) == p[2]) same++;
    }
    Console.WriteLine($"token-match: {same}/{lines.Count} identical to existing PhiTok.cs");
    Check("token match all", same == lines.Count && lines.Count > 0);

    // key missing / wrong size refused
    var none = Tokenizer.TryLoad(keyPath + ".missing", out var p1); Check("missing key refused", none == null && p1 != null);
    string bad = Path.Combine(Path.GetDirectoryName(keyPath), "short.key"); File.WriteAllBytes(bad, new byte[10]);
    var sh = Tokenizer.TryLoad(bad, out var p2); Check("short key refused", sh == null && p2 != null); File.Delete(bad);

    // 2. detectors
    var cases = new (string text, string[] labels)[] {
      ("MRN: 00000001", new[]{"MRN"}),
      ("Medical Record Number 00000002", new[]{"MRN"}),
      ("Patient # 00000003 admitted", new[]{"MRN"}),
      ("DOB: 01/02/1950", new[]{"DOB"}),
      ("DOB 1/2/50", new[]{"DOB"}),
      ("Date of Birth: Jan 2, 1950", new[]{"DOB"}),
      ("Seen on 03/04/2026 for follow up", new string[0]),
      ("Appointment December 3, 2026", new string[0]),
      // only DOB is removed; other dates stay
      ("Date of service: 03/04/2026", new string[0]),
      ("Admit 03/04/2026, discharge 2026-03-09", new string[0]),
      ("DOS 3/4/26", new string[0]),
      ("Filled 4 Mar 2026", new string[0]),
      ("Next visit March 3rd, 2026", new string[0]),
      ("DOB 1950-01-02", new[]{"DOB"}),
      ("D.O.B. 1/2/1950", new[]{"DOB"}),
      ("Birth Date: 2 Jan 1950", new[]{"DOB"}),
      ("Birthdate 01-02-1950", new[]{"DOB"}),
      ("Born on January 2, 1950", new[]{"DOB"}),
      ("Birthday: 01/02/1950", new[]{"DOB"}),
      ("Phone: (555) 010-0001", new[]{"PHONE"}),
      ("call 555-010-0002 please", new[]{"PHONE"}),
      ("Fax 555.010.0003", new[]{"FAX"}),
      ("SSN 000-00-0001", new[]{"SSN"}),
      ("SSN: 000000002", new[]{"SSN"}),
      ("email test.patient@example.com", new[]{"EMAIL"}),
      ("Lives at 123 Test Street, Apt 4", new[]{"ADDRESS"}),
      ("Sampletown, OH 70001", new[]{"ZIP"}),
      ("ZIP: 70808", new[]{"ZIP"}),
      ("Member ID: TST0000123", new[]{"MEMBER"}),
      ("Policy # ABC12345", new[]{"MEMBER"}),
      ("Subscriber ID 998877665", new[]{"MEMBER"}),
      ("Rx # 1234567", new[]{"RX"}),
      ("Account Number: 5550001", new[]{"ACCT"}),
      ("PID: 123456", new[]{"ONCOPID"}),
      ("TEST PATIENT has no ids here", new string[0]),
      ("Dose 50 mg given at 10 units, room 3", new string[0]),
      ("Member: Yes", new string[0]),
    };
    int dc = 0;
    foreach (var c in cases) {
      var got = Detector.Detect(c.text, tok).Select(h => h.Label).ToArray();
      bool ok = got.SequenceEqual(c.labels);
      if (ok) dc++; else Console.WriteLine("  detector mismatch in case #" + Array.IndexOf(cases, c) + ": got [" + string.Join(",", got) + "]");
      Check("detect " + c.text, ok);
    }
    Console.WriteLine($"detectors: {dc}/{cases.Length} synthetic cases correct");

    // 3. replacement format, names, unmark
    string txt = "TEST PATIENT, MRN 00000001, DOB 01/02/1950. test patient called.";
    var hits = Detector.Detect(txt, tok);
    Detector.AddNames(txt, hits, new[] { "TEST PATIENT" }, tok);
    string clean = Detector.Apply(txt, hits);
    string mrnTok = tok.Tok("", "00000001"), nameTok = tok.Tok("NAME|", "TEST PATIENT");
    Check("mrn replaced labeled", clean.Contains("[MRN " + mrnTok + "]"));
    Check("dob removed", clean.Contains("[DOB removed]"));
    { string mk = "[NAME " + nameTok + "]"; Check("name both occurrences", (clean.Length - clean.Replace(mk, "").Length) / mk.Length == 2); }
    Check("no raw values left", !clean.Contains("00000001") && !clean.Contains("1950") && !clean.ToUpper().Contains("TEST PATIENT"));
    foreach (var h in hits.Where(h => h.Label == "DOB")) h.Suppressed = true;
    // unlabelled/other-labelled dates remain in clean output; labelled DOB removed
    string d2 = "TEST PATIENT DOB: Jan 2, 1950, Date of service 03/04/2026, admit 03/01/2026";
    string c2 = Detector.Apply(d2, Detector.Detect(d2, tok));
    Check("dob removed keeps other dates", c2.Contains("[DOB removed]") && c2.Contains("03/04/2026") && c2.Contains("03/01/2026") && !c2.Contains("1950"));
    Check("unmark restores", Detector.Apply(txt, hits).Contains("01/02/1950"));
    Console.WriteLine("sample clean output shape: " + System.Text.RegularExpressions.Regex.Replace(clean, @"tok_[0-9a-f]{16}", "tok_<16hex>"));
    var cnt = Detector.Counts(hits); Console.WriteLine("counts: " + string.Join(", ", cnt.Select(k => k.Value + " " + k.Key)));


    // 4. Restore (synthetic data only)
    {
      var map = new SessionMap();
      // text-mode round trip
      string orig = "TEST PATIENT A, MRN: 00000001, Account Number: 5550001, Member ID: TST0000123, Rx # 1234567, PID: 123456, DOB 01/02/1950";
      var h = Detector.Detect(orig, tok);
      Detector.AddNames(orig, h, new[] { "TEST PATIENT A" }, tok);
      map.Remember(h);
      string cl = Detector.Apply(orig, h);
      // bot-style reply: labelled tokens, bare tokens, name token
      string reply = "Summary for [NAME " + tok.Tok("NAME|", "TEST PATIENT A") + "]: " + cl.Substring(cl.IndexOf("[MRN")) ;
      var rr = Restorer.Restore(reply, map);
      Check("restore labelled+name", rr.Text.Contains("TEST PATIENT A") && rr.Text.Contains("00000001") && rr.Text.Contains("5550001") && rr.Text.Contains("TST0000123") && rr.Text.Contains("1234567") && rr.Text.Contains("123456"));
      Check("restore no tokens left", !rr.Text.Contains("tok_"));
      Check("restore spans counted", rr.RestoredCount == rr.Restored.Count && rr.RestoredCount >= 6);
      string bare = "ids " + tok.Tok("", "00000001") + " and " + tok.Tok("MEMBER|", "TST0000123") + ".";
      var rb = Restorer.Restore(bare, map);
      Check("restore bare tokens", rb.Text == "ids 00000001 and TST0000123.");
      // each type via lookup
      int types = 0, eq = 0, rt = 0;
      var vals = new[] { "00000042", "MBR000777", "7654321", "654321", "TEST PATIENT B" };
      for (int i = 0; i < Lookup.Types.Length; i++) {
        var t = Lookup.Types[i]; types++;
        string tk = tok.Tok(t.Ns, vals[i]);
        if (tk.StartsWith("tok_") && tk.Length == 20) eq++;
        var m2 = new SessionMap(); m2.Add(tk, t.Label, vals[i]);
        var x1 = Restorer.Restore("[" + t.Label + " " + tk + "]", m2);
        var x2 = Restorer.Restore(tk, m2);
        if (x1.Text == vals[i] && x2.Text == vals[i]) rt++;
      }
      Console.WriteLine($"restore lookup types: {types}, token well-formed: {eq}, round-trip ok: {rt}");
      Check("lookup all types round trip", types == 5 && rt == 5);
      // lookup-computed token equals tokenizer output for the detector namespaces
      Check("lookup MRN ns == detector MRN", tok.Tok(Lookup.Types[0].Ns, "00000001") == tok.Tok("", "00000001"));
      Check("lookup member ns == detector", Detector.Detect("Member ID: TST0000123", tok)[0].Token == tok.Tok(Lookup.Types[1].Ns, "TST0000123"));
      Check("lookup rx ns == detector", Detector.Detect("Rx # 1234567", tok)[0].Token == tok.Tok(Lookup.Types[2].Ns, "1234567"));
      Check("lookup pid ns == detector", Detector.Detect("PID: 123456", tok)[0].Token == tok.Tok(Lookup.Types[3].Ns, "123456"));
      Check("lookup acct ns == detector", Detector.Detect("Account Number: 5550001", tok)[0].Token == tok.Tok(Lookup.Types[0].Ns, "5550001"));
      var hn = new System.Collections.Generic.List<Hit>(); Detector.AddNames("TEST PATIENT B", hn, new[] { "TEST PATIENT B" }, tok);
      Check("lookup name ns == marked name", hn[0].Token == tok.Tok(Lookup.Types[4].Ns, "TEST PATIENT B"));
      // unknown tokens left alone
      string unk = "unknown [MRN tok_0000000000000000] and tok_ffffffffffffffff stay";
      var ru = Restorer.Restore(unk, map);
      Check("unknown left alone", ru.Text == unk && ru.Unknown.Count == 2 && ru.RestoredCount == 0);
      // removed items (DOB) have no token and are not mapped
      Check("dob not mapped", !cl.Contains("01/02/1950"));
      // forget all
      int before = map.Count; map.Clear();
      Check("forget all empties map", before > 0 && map.Count == 0);
      var ra = Restorer.Restore(bare, map);
      Check("after forget nothing restored", ra.Text == bare && ra.Unknown.Count == 2);
      Console.WriteLine($"restore: map held {before} tokens before Forget all");
    }


    // 5. Whole-file scrubbing (synthetic files in a temp folder)
    if (a.Length > 3) {
      string src = a[3];
      string dir = Path.Combine(Path.GetTempPath(), "phiscrub_files_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dir);
      foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
      var names = new[] { "TEST PATIENT A", "TEST PATIENT B" };
      int fp = 0, ft = 0;
      Func<string, bool> gone = (t) => !t.Contains("00000001") && !t.Contains("00000002") && !t.Contains("00000003") && !t.Contains("1950") && !t.Contains("1960") && !t.ToUpper().Contains("TEST PATIENT") && !t.Contains("010-0001") && !t.Contains("010-0002") && !t.Contains("TST0000123") && !t.Contains("TST0000456");
      Action<string, bool> FC = (n, ok) => { ft++; if (ok) fp++; Check("file " + n, ok); };

      // txt
      var map = new SessionMap(); ScrubStats st;
      string o = FileScrubber.ScrubFile(Path.Combine(dir, "syn.txt"), tok, names, map, out st);
      string t = File.ReadAllText(o);
      FC("txt name", Path.GetFileName(o) == "syn_scrubbed.txt");
      FC("txt values gone", gone(t));
      FC("txt service date kept", t.Contains("03/04/2026"));
      FC("txt labels present", t.Contains("[MRN " + tok.Tok("", "00000001") + "]") && t.Contains("[DOB removed]"));
      FC("txt original unchanged", File.ReadAllText(Path.Combine(dir, "syn.txt")).Contains("00000001"));
      FC("txt tokens remembered", map.Count >= 2);
      string o2 = FileScrubber.ScrubFile(Path.Combine(dir, "syn.txt"), tok, names, map, out st);
      FC("no overwrite: second copy", Path.GetFileName(o2) == "syn_scrubbed_2.txt" && File.Exists(o));

      // csv
      o = FileScrubber.ScrubFile(Path.Combine(dir, "syn.csv"), tok, names, map, out st);
      t = File.ReadAllText(o);
      FC("csv values gone", gone(t));
      FC("csv structure kept", t.Split('\n').Length == File.ReadAllText(Path.Combine(dir, "syn.csv")).Split('\n').Length && t.Contains("03/05/2026"));

      // xlsx
      o = FileScrubber.ScrubFile(Path.Combine(dir, "syn.xlsx"), tok, names, map, out st);
      string all = ZipHelp.ZipText(o);
      FC("xlsx name", Path.GetFileName(o) == "syn_scrubbed.xlsx");
      FC("xlsx values gone (cells, header, props)", gone(all));
      FC("xlsx service dates kept", all.Contains("03/04/2026"));
      FC("xlsx opens in openpyxl-compatible zip (has workbook)", ZipHelp.ZipHas(o, "xl/workbook.xml"));
      FC("xlsx original unchanged", ZipHelp.ZipText(Path.Combine(dir, "syn.xlsx")).Contains("00000001"));

      // docx with value split across runs
      o = FileScrubber.ScrubFile(Path.Combine(dir, "syn.docx"), tok, names, map, out st);
      all = ZipHelp.ZipText(o);
      string docText = ZipHelp.DocxText(o);
      FC("docx name", Path.GetFileName(o) == "syn_scrubbed.docx");
      FC("docx values gone (split runs, table, header, props)", gone(docText) && !all.Contains("TEST PATIENT"));
      FC("docx visit date kept", docText.Contains("03/04/2026"));
      FC("docx MRN token", docText.Contains("[MRN " + tok.Tok("", "00000001") + "]"));

      // pdf (plain and flate) -> text
      foreach (var pn in new[] { "syn.pdf", "syn_flate.pdf" }) {
        o = FileScrubber.ScrubFile(Path.Combine(dir, pn), tok, names, map, out st);
        t = File.ReadAllText(o);
        FC(pn + " output is _scrubbed.txt (got " + Path.GetFileName(o) + ")", Path.GetFileName(o).StartsWith(Path.GetFileNameWithoutExtension(pn) + "_scrubbed") && Path.GetFileName(o).EndsWith(".txt"));
        FC(pn + " text extracted", st.Parts >= 1);
        FC(pn + " values gone", gone(t) && t.Contains("[MRN"));
        FC(pn + " service date kept", t.Contains("03/04/2026"));
      }
      // numeric cell: unlabeled number is not flagged (no unlabeled-MRN rule), so stays
      o = FileScrubber.ScrubFile(Path.Combine(dir, "syn_num.xlsx"), tok, names, map, out st);
      FC("numeric cells left alone", ZipHelp.ZipText(o).Contains("10000001"));
      // unsupported type refused
      File.WriteAllText(Path.Combine(dir, "x.bin"), "x");
      bool refused = false; try { FileScrubber.ScrubFile(Path.Combine(dir, "x.bin"), tok, names, map, out st); } catch (NotSupportedException) { refused = true; }
      FC("unsupported type refused", refused);
      Console.WriteLine($"file scrubbing: {fp}/{ft} checks passed");
      Directory.Delete(dir, true);
    }

    // 6. Parquet input (synthetic files; optional 5th argument = folder with syn_*.parquet)
    if (a.Length > 4) {
      string src = a[4];
      string dir = Path.Combine(Path.GetTempPath(), "phiscrub_pq_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dir);
      foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
      var names = new[] { "Test Patient A", "Test Patient B", "Test Patient C" };
      int qp = 0, qt = 0;
      Action<string, bool> QC = (n, ok) => { qt++; if (ok) qp++; Check("parquet " + n, ok); };
      Func<string, string> rd = (f) => File.ReadAllText(f);
      Func<string, bool> gone = (t) => !t.Contains("00000001") && !t.Contains("00000002") && !t.Contains("00000003") && !t.Contains("195") && !t.Contains("196") && !t.Contains("Test Patient") && !t.Contains("010-000") && !t.Contains("10000001") && !t.Contains("10000002");
      var outs = new Dictionary<string, string>();
      foreach (var comp in new[] { "zstd", "snappy", "gzip", "none" }) {
        string inp = Path.Combine(dir, "syn_" + comp + ".parquet");
        byte[] before = File.ReadAllBytes(inp);
        ScrubStats st;
        string o = FileScrubber.ScrubFile(inp, tok, names, new SessionMap(), out st);
        outs[comp] = o;
        QC(comp + " output is _scrubbed.csv", Path.GetFileName(o) == "syn_" + comp + "_scrubbed.csv");
        QC(comp + " original unchanged", before.SequenceEqual(File.ReadAllBytes(inp)));
        string t = rd(o);
        QC(comp + " PHI gone", gone(t));
        QC(comp + " tokens/removed present", t.Contains("[MRN tok_") && t.Contains("[DOB removed]") && t.Contains("[NAME tok_"));
        QC(comp + " header kept", t.TrimStart('\uFEFF').StartsWith("Patient Name,MRN,DOB,Phone,Visit Date,Drug,Note"));
        QC(comp + " non-DOB date kept", t.Contains("03/05/2026"));
        QC(comp + " quoting kept", t.Contains("quoted"));
        QC(comp + " note says CSV copy", st.Notes.Any(x => x.Contains("CSV copy")));
      }
      QC("same output for zstd/snappy/gzip/none", rd(outs["zstd"]) == rd(outs["snappy"]) && rd(outs["zstd"]) == rd(outs["gzip"]) && rd(outs["zstd"]) == rd(outs["none"]));
      // same content scrubbed as CSV gives the same rows (compare parsed, ignoring newline style/BOM)
      string csvCopy = Path.Combine(dir, "syn_ref.csv");
      ScrubStats stc; string oc = FileScrubber.ScrubFile(csvCopy, tok, names, new SessionMap(), out stc);
      Func<string, string> norm = (t) => t.TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd('\n');
      QC("parquet output equals the same table scrubbed as CSV", norm(rd(outs["zstd"])) == norm(rd(oc)));
      // second run does not overwrite
      ScrubStats st2; string o2 = FileScrubber.ScrubFile(Path.Combine(dir, "syn_zstd.parquet"), tok, names, new SessionMap(), out st2);
      QC("second copy is _scrubbed_2.csv", Path.GetFileName(o2) == "syn_zstd_scrubbed_2.csv" && File.Exists(outs["zstd"]));
      // typed columns
      ScrubStats st3; string o3 = FileScrubber.ScrubFile(Path.Combine(dir, "syn_typed_zstd.parquet"), tok, names, new SessionMap(), out st3);
      string t3 = rd(o3);
      QC("typed: MRN ints tokenized", !t3.Contains("10000001") && !t3.Contains("10000002") && t3.Contains("[MRN tok_"));
      QC("typed: DOB dates removed", !t3.Contains("1950-01-02") && !t3.Contains("1961-03-04") && t3.Contains("[DOB removed]"));
      QC("typed: names tokenized", !t3.Contains("Test Patient"));
      QC("typed: numbers/flags kept", t3.Contains("1.5") && t3.Contains("2.25") && t3.Contains("true"));
      QC("typed: timestamp kept", t3.Contains("2026-03-05 09:30"));
      // no PHI headers: labelled values still scrubbed
      ScrubStats st4; string o4 = FileScrubber.ScrubFile(Path.Combine(dir, "syn_nohdr.parquet"), tok, names, new SessionMap(), out st4);
      QC("no-PHI-header: labelled values scrubbed", gone(rd(o4)));
      // empty file: header only
      ScrubStats st5; string o5 = FileScrubber.ScrubFile(Path.Combine(dir, "syn_empty.parquet"), tok, names, new SessionMap(), out st5);
      QC("empty file gives header-only CSV", norm(rd(o5)).Split('\n').Length == 1 && rd(o5).Contains("Patient Name"));
      // nested refused
      bool nested = false; try { ScrubStats stx; FileScrubber.ScrubFile(Path.Combine(dir, "syn_nested.parquet"), tok, names, new SessionMap(), out stx); } catch (NotSupportedException) { nested = true; }
      QC("nested columns refused", nested && !File.Exists(Path.Combine(dir, "syn_nested_scrubbed.csv")));
      // corrupt file refused cleanly
      File.WriteAllBytes(Path.Combine(dir, "syn_bad.parquet"), new byte[] { 1, 2, 3, 4, 5 });
      bool pqbad = false; try { ScrubStats stx; FileScrubber.ScrubFile(Path.Combine(dir, "syn_bad.parquet"), tok, names, new SessionMap(), out stx); } catch (InvalidDataException) { pqbad = true; } catch (NotSupportedException) { pqbad = true; }
      QC("corrupt file refused", pqbad);
      // big file: 200k rows
      string big = Path.Combine(dir, "syn_big_zstd.parquet");
      GC.Collect(); long m0 = GC.GetTotalMemory(true);
      var sw = System.Diagnostics.Stopwatch.StartNew();
      ScrubStats stb; string ob = FileScrubber.ScrubFile(big, tok, names, new SessionMap(), out stb);
      sw.Stop();
      long peak = System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64;
      string tb = rd(ob);
      int pqlines = norm(tb).Split('\n').Length;
      QC("big: 200000 rows + header", pqlines == 200001);
      QC("big: PHI gone", gone(tb));
      Console.WriteLine($"parquet big: 200000 rows in {sw.Elapsed.TotalSeconds:0.00} s, output {new FileInfo(ob).Length} bytes, peak working set {peak / (1024 * 1024)} MB");
      Directory.Delete(dir, true);
      Console.WriteLine($"parquet: {qp}/{qt} checks passed");
    }

    Console.WriteLine($"TOTAL pass={pass} fail={fail}");
    return fail == 0 ? 0 : 1;
  }
}

static class ZipHelp {
  public static string ZipText(string path) {
    var sb = new System.Text.StringBuilder();
    using (var z = ZipFile.OpenRead(path)) foreach (var e in z.Entries) { using (var r = new StreamReader(e.Open())) sb.Append(r.ReadToEnd()).Append('\n'); }
    return sb.ToString();
  }
  public static bool ZipHas(string path, string name) { using (var z = ZipFile.OpenRead(path)) return z.GetEntry(name) != null; }
  public static string DocxText(string path) {
    var sb = new System.Text.StringBuilder();
    using (var z = ZipFile.OpenRead(path)) foreach (var e in z.Entries) if (e.FullName.StartsWith("word/") && e.FullName.EndsWith(".xml")) {
      XDocument d; using (var s = e.Open()) d = XDocument.Load(s);
      XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
      foreach (var p in d.Descendants(w + "p")) { foreach (var tt in p.Descendants(w + "t")) sb.Append(tt.Value); sb.Append('\n'); }
    }
    return sb.ToString();
  }
}
