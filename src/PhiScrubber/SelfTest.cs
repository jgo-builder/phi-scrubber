using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using PhiScrubber.Core;

namespace PhiScrubber
{
    // Hidden test/worker modes (no window). Output goes to the parent console, counts only.
    //   --selftest <throwawayKeyFile>   OCR + detectors + file scrub + clipboard round trip, synthetic data only
    //   --scrub <file> [namesFile]      scrub one file to a *_scrubbed copy (same code as the Files tab)
    static class SelfTest
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        public static bool WantsConsole(string[] args) => args.Length > 0 && (args[0] == "--selftest" || args[0] == "--scrub" || args[0] == "--itemscrub" || args[0] == "--itemcheck");

        public static int Run(string[] args)
        {
            AttachConsole(-1);
            try
            {
                if (args[0] == "--selftest") return Test(args.Length > 1 ? args[1] : null);
                if (args[0] == "--itemscrub" || args[0] == "--itemcheck") return ItemCli(args);
                return Scrub(args);
            }
            catch (Exception e) { Console.WriteLine("ERROR: " + e.GetType().Name + ": " + e.Message); if (e is System.Runtime.InteropServices.COMException) Console.WriteLine(string.Join(" | ", (e.StackTrace ?? "").Split(new[] { (char)10 }).Take(4).Select(x => x.Trim().Split((char)32)[1]))); return 3; }
        }

        // --itemscrub <file.xls|file.xlsx> <pairsReference.xlsx>   writes <name>_scrubbed copy, prints counts only
        // --itemcheck <original.xls> <scrubbed.xls>                  compares same-format copy, prints counts only
        static int ItemCli(string[] args)
        {
            if (args[0] == "--itemcheck")
            {
                if (args.Length < 3) { Console.WriteLine("usage: --itemcheck <original.xls> <scrubbed.xls>"); return 2; }
                Console.WriteLine("check: " + ItemScrub.VerifyXls(args[1], args[2]).VerifySummary()); return 0;
            }
            if (args.Length < 2) { Console.WriteLine("usage: --itemscrub <file> [pairsReference.xlsx]"); return 2; }
            string f = args[1]; string outp = ItemScrub.NextScrubbedPath(f);
            if (f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("reference: " + ItemScrub.ScrubReference(f, outp).RefSummary()); }
            else
            {
                string pr = args.Length > 2 ? args[2] : ItemScrub.DefaultReferencePath();
                var pairs = ItemScrub.PairsFromReference(pr);
                Console.WriteLine("superbill: " + ItemScrub.ScrubXls(f, outp, pairs).Summary());
            }
            Console.WriteLine("output: " + outp); return 0;
        }

        static int Scrub(string[] args)
        {
            if (args.Length < 2) { Console.WriteLine("usage: --scrub <file> [namesFile]"); return 2; }
            var tok = Tokenizer.TryLoad(Tokenizer.DefaultKeyPath, out var problem);
            if (tok == null) { Console.WriteLine(problem); return 2; }
            var names = args.Length > 2 && File.Exists(args[2]) ? File.ReadAllLines(args[2]).Select(l => l.Trim()).Where(l => l.Length > 1).ToList() : new List<string>();
            ScrubStats st;
            string outp = FileScrubber.ScrubFile(args[1], tok, names, new SessionMap(), out st);
            Console.WriteLine("wrote " + Path.GetFileName(outp) + "; replaced: " + st.Summary() + (st.Notes.Count > 0 ? "; notes: " + string.Join("; ", st.Notes) : ""));
            tok.Dispose();
            return 0;
        }

        static int fails = 0;
        static void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }

        static int Test(string keyFile)
        {
            Console.WriteLine();
            Console.WriteLine("PHI Scrubber self-test (synthetic data only). Framework: " + Environment.Version + ", OS: " + Environment.OSVersion.Version);
            if (keyFile == null || !File.Exists(keyFile)) { Console.WriteLine("need a throwaway key file"); return 2; }
            var tok = Tokenizer.TryLoad(keyFile, out var prob);
            if (tok == null) { Console.WriteLine(prob); return 2; }

            // embedded resources
            Check("embedded icon loads", Theme.AppIcon() != null);
            Theme.Load();
            Check("system fonts available", Theme.Book(10f) != null);
            Check("no logo in the public copy", Theme.Logo() == null);

            // text detectors
            var h = Detector.Detect("TEST PATIENT MRN: 00000001 DOB 01/02/1950 Phone (555) 010-0001 Date of service 03/04/2026", tok);
            Check("text detectors find MRN, DOB, PHONE and keep service date", h.Select(x => x.Label).OrderBy(x => x).SequenceEqual(new[] { "DOB", "MRN", "PHONE" }));

            // Windows OCR on a synthetic image
            try
            {
                using (var bmp = new Bitmap(1100, 330, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    using (var f = new Font("Arial", 30f))
                    {
                        g.Clear(Color.White);
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        g.DrawString("TEST PATIENT", f, Brushes.Black, 30, 20);
                        g.DrawString("MRN: 00000001", f, Brushes.Black, 30, 90);
                        g.DrawString("DOB: 01/02/1950", f, Brushes.Black, 30, 160);
                        g.DrawString("Phone: (555) 010-0001", f, Brushes.Black, 30, 230);
                    }
                    var lines = Ocr.ReadAsync(bmp).GetAwaiter().GetResult();
                    var labels = new List<string>(); int words = 0; bool nameSeen = false;
                    foreach (var line in lines)
                    {
                        string text = "";
                        foreach (var w in line) { if (text.Length > 0) text += " "; text += w.Text; words++; }
                        if (text.ToUpperInvariant().Contains("TEST") && text.ToUpperInvariant().Contains("PATIENT")) nameSeen = true;
                        var hits = Detector.Detect(text, tok);
                        labels.AddRange(hits.Select(x => x.Label));
                        // word boxes present
                        foreach (var w in line) if (w.Rect.Width <= 0 || w.Rect.Height <= 0) Check("ocr word box non-empty", false);
                    }
                    Console.WriteLine("OCR: " + lines.Count + " lines, " + words + " words; labels found: " + (labels.Count == 0 ? "none" : string.Join(",", labels)));
                    Check("OCR read the synthetic name text", nameSeen);
                    Check("OCR+detectors found MRN", labels.Contains("MRN"));
                    Check("OCR+detectors found DOB", labels.Contains("DOB"));
                    Check("OCR+detectors found PHONE", labels.Contains("PHONE"));
                }
            }
            catch (Exception e) { Check("Windows OCR available (" + e.GetType().Name + ": " + e.Message + ")", false); }

            // file scrub in a temp folder with synthetic files
            string dir = Path.Combine(Path.GetTempPath(), "phiscrub_selftest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string txt = Path.Combine(dir, "synthetic.txt");
                File.WriteAllText(txt, "TEST PATIENT A MRN: 00000001 DOB: 01/02/1950 seen 03/04/2026\r\n");
                ScrubStats st;
                string o = FileScrubber.ScrubFile(txt, tok, new[] { "TEST PATIENT A" }, new SessionMap(), out st);
                string res = File.ReadAllText(o);
                Check("txt scrub output named _scrubbed", Path.GetFileName(o) == "synthetic_scrubbed.txt");
                Check("txt scrub removed values", !res.Contains("00000001") && !res.Contains("1950") && !res.Contains("TEST PATIENT A") && res.Contains("03/04/2026"));
                Check("original unchanged", File.ReadAllText(txt).Contains("00000001"));
                string o2 = FileScrubber.ScrubFile(txt, tok, new[] { "TEST PATIENT A" }, new SessionMap(), out st);
                Check("second scrub gets a new name, no overwrite", Path.GetFileName(o2) == "synthetic_scrubbed_2.txt");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }

            // clipboard round trip on an STA thread, restoring whatever was on the clipboard before
            try
            {
                var th = new System.Threading.Thread(() =>
                {
                    IDataObject saved = null;
                    try { saved = Clipboard.GetDataObject(); } catch { }
                    try
                    {
                        Clipboard.SetText("synthetic clipboard test");
                        Check("clipboard set/get text", Clipboard.GetText() == "synthetic clipboard test");
                        using (var bmp = new Bitmap(40, 20))
                        {
                            Clipboard.SetImage(bmp);
                            Check("clipboard set/get image", Clipboard.ContainsImage());
                        }
                        var d = new DataObject();
                        d.SetText("synthetic restored");
                        d.SetData("CanIncludeInClipboardHistory", false, new MemoryStream(BitConverter.GetBytes(0)));
                        Clipboard.SetDataObject(d, true);
                        Check("clipboard data object with history-exclusion format", Clipboard.GetText() == "synthetic restored" && Clipboard.GetDataObject().GetDataPresent("CanIncludeInClipboardHistory"));
                    }
                    finally
                    {
                        try { if (saved != null) Clipboard.SetDataObject(saved, true); else Clipboard.Clear(); } catch { }
                    }
                });
                th.SetApartmentState(System.Threading.ApartmentState.STA);
                th.Start(); th.Join();
            }
            catch (Exception e) { Check("clipboard (" + e.GetType().Name + ")", false); }

            tok.Dispose();
            Console.WriteLine("SELFTEST " + (fails == 0 ? "OK" : "FAILED") + ", failures: " + fails);
            return fails == 0 ? 0 : 1;
        }
    }
}
