using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PhiScrubber.Core
{
    // Token formula copied from Tokenize-PHI (PhiTok.cs / Tokenize-PHI.ps1):
    //   tok_ + first 16 hex of HMAC-SHA256(key, ns + normalized); normalized = all whitespace removed, upper-case.
    public sealed class Tokenizer : IDisposable
    {
        HMACSHA256 _h;
        static readonly Regex WS = new Regex(@"\s");
        public Tokenizer(byte[] key) { _h = new HMACSHA256(key); }
        public static string DefaultKeyPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".phi", "phi_hmac.key");
        // Returns null if missing or not exactly 32 raw bytes (same check as Tokenize-PHI.exe). Never logs contents.
        public static Tokenizer TryLoad(string path, out string problem)
        {
            problem = null;
            try
            {
                if (!File.Exists(path)) { problem = "The PHI key file was not found at " + path + ". Nothing can be tokenized without it."; return null; }
                byte[] k = File.ReadAllBytes(path);
                if (k.Length != 32) { Array.Clear(k, 0, k.Length); problem = "The PHI key file is not the expected size (32 bytes). Nothing was tokenized."; return null; }
                var t = new Tokenizer(k); Array.Clear(k, 0, k.Length); return t;
            }
            catch (Exception) { problem = "The PHI key file could not be read. Nothing was tokenized."; return null; }
        }
        public static string Norm(string s) { return WS.Replace(s ?? "", "").ToUpperInvariant(); }
        public string Tok(string ns, string value)
        {
            string normVal = Norm(value);
            if (normVal.Length == 0) return "";
            byte[] b = _h.ComputeHash(Encoding.UTF8.GetBytes(ns + normVal));
            var sb = new StringBuilder("tok_");
            for (int i = 0; i < 8; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }
        public void Dispose() { if (_h != null) { _h.Dispose(); _h = null; } }
    }

    public enum Kind { MRN, OncoPid, Member, Rx, Acct, Name, DOB, Date, Phone, Fax, SSN, Email, Address, Zip, Manual }

    public sealed class Hit
    {
        public int Start, Length;     // in the source text
        public Kind Kind;
        public string Label;          // MRN, DOB, ...
        public bool Tokenized;
        public string Token;          // tok_... when tokenized
        public string Original;       // original value of a tokenized hit (in memory only, for the Restore tab)
        public string ValueKey;       // internal grouping key (never shown/written)
        public bool Suppressed;       // user said "not PHI"
        internal int _pri;
        public int End => Start + Length;
        public string Replacement => Tokenized ? "[" + Label + " " + Token + "]" : "[" + Label + " removed]";
        public string ShortLabel => Tokenized ? Label + " " + Token : Label + " removed";
    }

    public static class Detector
    {
        const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        // value patterns
        const string IDV = @"[A-Z0-9](?:[A-Z0-9\-]*[A-Z0-9])?";
        const string DATE = @"(?:\d{1,2}[/\-\.]\d{1,2}[/\-\.]\d{2,4}|\d{4}-\d{1,2}-\d{1,2}|(?:Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|June?|July?|Aug(?:ust)?|Sep(?:t(?:ember)?)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)\.?\s+\d{1,2}(?:st|nd|rd|th)?,?\s+\d{2,4}|\d{1,2}\s+(?:Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|June?|July?|Aug(?:ust)?|Sep(?:t(?:ember)?)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)\.?,?\s+\d{2,4})";
        const string PHONE = @"(?<!\d)(?:\+?1[\s\.\-]?)?(?:\(\d{3}\)\s?|\d{3}[\s\.\-])\d{3}[\s\.\-]\d{4}(?!\d)";
        const string SEP = @"\s*(?:#|no\.?|number|id)?\s*[:#=\-]?\s*";

        sealed class Rule { public Regex Rx; public Kind Kind; public string Label; public string Ns; public bool Token; public int Group; public int Pri; }

        static Rule R(string pat, Kind k, string label, string ns, bool tok, int pri, int group = 1) =>
            new Rule { Rx = new Regex(pat, O), Kind = k, Label = label, Ns = ns, Token = tok, Pri = pri, Group = group };

        // Priority: lower number wins overlaps.
        static readonly List<Rule> Rules = new List<Rule> {
            // SSN
            R(@"\b(?:SSN|Social\s+Sec(?:urity)?(?:\s+(?:Number|No\.?|#))?)\s*[:#=\-]?\s*((?:\d{3}-\d{2}-\d{4})|\d{9})(?!\d)", Kind.SSN, "SSN", null, false, 1),
            R(@"(?<!\d)\d{3}-\d{2}-\d{4}(?!\d)", Kind.SSN, "SSN", null, false, 2, 0),
            // Email
            R(@"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}", Kind.Email, "EMAIL", null, false, 2, 0),
            // Fax / phone
            R(@"\bFax\s*(?:#|no\.?|number)?\s*[:#=\-]?\s*(" + PHONE + @"|\d{10})(?!\d)", Kind.Fax, "FAX", null, false, 1),
            R(@"\b(?:Phone|Tel(?:ephone)?|Mobile|Cell|Home|Work|Ph)\.?\s*(?:#|no\.?|number)?\s*[:#=\-]?\s*(" + PHONE + @"|\d{10})(?!\d)", Kind.Phone, "PHONE", null, false, 1),
            R(PHONE, Kind.Phone, "PHONE", null, false, 3, 0),
            // DOB only (labelled). other dates are NOT removed.
            R(@"\b(?:DOB|D\.\s?O\.\s?B\.?|Birth\s*date|Date\s+of\s+Birth|Born(?:\s+on)?|Birthday)(?![A-Za-z0-9])\s*(?:\((?:DOB|date\s+of\s+birth)\))?\s*[:#=\-]?\s*(" + DATE + ")", Kind.DOB, "DOB", null, false, 1),
            // OncoEMR patient id (PID + token), checked before MRN labels
            R(@"\b(?:Onco(?:EMR)?\s*(?:Patient\s*)?ID|PID)\s*[:#=\-]?\s*(" + IDV + ")", Kind.OncoPid, "ONCOPID", "ONCOPID|", true, 1),
            // MRN
            R(@"\b(?:MRN|MR\s*#|Medical\s+Record\s*(?:Number|No\.?|#)?|Med(?:ical)?\s*Rec(?:ord)?\s*(?:#|No\.?)?|Patient\s*(?:Number|No\.?|#|ID)|Pt\s*(?:#|ID|No\.?)|Chart\s*(?:#|No\.?|Number))\s*[:#=\-]?\s*(" + IDV + ")", Kind.MRN, "MRN", "", true, 1),
            // Member / subscriber / policy / insurance id
            R(@"\b(?:Member|Subscriber|Policy|Insurance|Ins|Medicaid|Medicare|MBI)\s*(?:ID|#|No\.?|Number)?\s*[:#=\-]?\s*(" + IDV + ")", Kind.Member, "MEMBER", "MEMBER|", true, 1),
            // Rx number
            R(@"\b(?:Rx|Prescription|Script)\s*(?:#|No\.?|Number)\s*[:#=\-]?\s*(" + IDV + @")|\bRx\s*#\s*(" + IDV + ")", Kind.Rx, "RX", "RX|", true, 1),
            // Account
            R(@"\b(?:Account|Acct|Acc)\.?\s*(?:#|No\.?|Number|ID)?\s*[:#=\-]?\s*(" + IDV + ")", Kind.Acct, "ACCT", "", true, 1),
            // Street address
            R(@"\b\d{1,6}\s+(?:[NSEW]\.?\s+)?(?:[A-Z0-9'\.\-]+\s+){1,4}(?:Street|St|Avenue|Ave|Road|Rd|Boulevard|Blvd|Drive|Dr|Lane|Ln|Court|Ct|Way|Place|Pl|Parkway|Pkwy|Circle|Cir|Terrace|Ter|Highway|Hwy|Trail|Trl|Loop|Square|Sq)\b\.?(?:\s*,?\s*(?:Apt|Apartment|Unit|Suite|Ste|#)\.?\s*[A-Z0-9\-]+)?", Kind.Address, "ADDRESS", null, false, 5, 0),
            // ZIP: labeled, or after a 2-letter state
            R(@"\b(?:ZIP(?:\s*Code)?|Postal\s*Code)\s*[:#=\-]?\s*(\d{5}(?:-\d{4})?)(?!\d)", Kind.Zip, "ZIP", null, false, 1),
            R(@"(?<=\b(?:AL|AK|AZ|AR|CA|CO|CT|DE|FL|GA|HI|ID|IL|IN|IA|KS|KY|LA|La|MS|MO|MT|NE|NV|NH|NJ|NM|NY|NC|ND|OH|OK|OR|PA|RI|SC|SD|TN|TX|UT|VT|VA|WA|WV|WI|WY|DC),?\s)(\d{5}(?:-\d{4})?)(?!\d)", Kind.Zip, "ZIP", null, false, 5),
        };

        static bool HasDigit(string s) { foreach (char c in s) if (char.IsDigit(c)) return true; return false; }

        public static List<Hit> Detect(string text, Tokenizer tok)
        {
            var hits = new List<Hit>();
            if (string.IsNullOrEmpty(text)) return hits;
            foreach (var r in Rules)
            {
                foreach (Match m in r.Rx.Matches(text))
                {
                    Group g = null;
                    if (r.Group == 0) g = m;
                    else for (int i = 1; i < m.Groups.Count; i++) if (m.Groups[i].Success && m.Groups[i].Length > 0) { g = m.Groups[i]; break; }
                    if (g == null) continue;
                    string v = g.Value;
                    // labeled IDs must contain a digit (avoids "Member: Yes", "Account balance"...)
                    if (r.Token && !HasDigit(v)) continue;
                    if (r.Token && v.Length < 3) continue;
                    hits.Add(new Hit { Start = g.Index, Length = g.Length, Kind = r.Kind, Label = r.Label, Tokenized = r.Token,
                        Token = r.Token ? tok.Tok(r.Ns, v) : null, Original = r.Token ? v : null, ValueKey = r.Label + "|" + Tokenizer.Norm(v), _pri = r.Pri });
                }
            }
            // resolve overlaps: priority, then longer
            hits.Sort((a, b) => a._pri != b._pri ? a._pri - b._pri : b.Length - a.Length);
            var kept = new List<Hit>();
            foreach (var h in hits)
            {
                bool overlap = kept.Any(k => h.Start < k.End && k.Start < h.End);
                if (!overlap) kept.Add(h);
            }
            kept.Sort((a, b) => a.Start - b.Start);
            return kept;
        }

        // Add user-marked names: every identical occurrence (case-insensitive, whole word) becomes a NAME hit.
        public static void AddNames(string text, List<Hit> hits, IEnumerable<string> names, Tokenizer tok)
        {
            foreach (var raw in names)
            {
                string n = (raw ?? "").Trim();
                if (n.Length == 0) continue;
                string pat = @"(?<![\p{L}\p{N}])" + Regex.Escape(n).Replace("\\ ", @"\s+") + @"(?![\p{L}\p{N}])";
                foreach (Match m in Regex.Matches(text, pat, O))
                {
                    hits.RemoveAll(h => m.Index < h.End && h.Start < m.Index + m.Length && h.Kind != Kind.Name);
                    if (hits.Any(h => h.Kind == Kind.Name && m.Index < h.End && h.Start < m.Index + m.Length)) continue;
                    hits.Add(new Hit { Start = m.Index, Length = m.Length, Kind = Kind.Name, Label = "NAME", Tokenized = true,
                        Token = tok.Tok("NAME|", n), Original = n, ValueKey = "NAME|" + Tokenizer.Norm(n) });
                }
            }
            hits.Sort((a, b) => a.Start - b.Start);
        }

        public static string Apply(string text, List<Hit> hits)
        {
            var sb = new StringBuilder(); int pos = 0;
            foreach (var h in hits.Where(h => !h.Suppressed).OrderBy(h => h.Start))
            {
                if (h.Start < pos) continue;
                sb.Append(text, pos, h.Start - pos); sb.Append(h.Replacement); pos = h.End;
            }
            sb.Append(text, pos, text.Length - pos);
            return sb.ToString();
        }

        public static Dictionary<string, int> Counts(IEnumerable<Hit> hits)
        {
            var d = new Dictionary<string, int>();
            foreach (var h in hits.Where(h => !h.Suppressed)) d[h.Label] = d.TryGetValue(h.Label, out var c) ? c + 1 : 1;
            return d;
        }
    }
}
