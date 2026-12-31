using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PhiScrubber.Core
{
    // In-memory only: token -> original value. Never written to disk, clipboard, logs or network.
    public sealed class SessionMap
    {
        readonly Dictionary<string, string> _m = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _labels = new Dictionary<string, string>(StringComparer.Ordinal);
        public int Count => _m.Count;
        public void Add(string token, string label, string original)
        {
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(original)) return;
            _m[token] = original; _labels[token] = label ?? "";
        }
        public bool TryGet(string token, out string original) => _m.TryGetValue(token, out original);
        public void Clear() { _m.Clear(); _labels.Clear(); }
        // Remember every tokenized hit (identifiers and marked names) from a scan.
        public void Remember(IEnumerable<Hit> hits)
        {
            foreach (var h in hits) if (h.Tokenized && h.Token != null && h.Original != null) Add(h.Token, h.Label, h.Original);
        }
    }

    public static class Lookup
    {
        // Display name -> namespace, same namespaces the detectors use.
        public static readonly (string Name, string Ns, string Label)[] Types = {
            ("MRN / account", "", "MRN"),
            ("Member ID", "MEMBER|", "MEMBER"),
            ("Rx #", "RX|", "RX"),
            ("OncoEMR PID", "ONCOPID|", "ONCOPID"),
            ("Name", "NAME|", "NAME"),
        };
    }

    public sealed class RestoreResult
    {
        public string Text;
        public List<(int start, int len)> Restored = new List<(int, int)>();   // spans in Text
        public List<string> Unknown = new List<string>();                     // tokens (tok_... only, no PHI) not in the map
        public int RestoredCount;
    }

    public static class Restorer
    {
        // [MRN tok_...], [NAME tok_...], or bare tok_...
        static readonly Regex TokRx = new Regex(@"(?:\[(?:MRN|ACCT|MEMBER|RX|ONCOPID|NAME)\s+)?(tok_[0-9a-fA-F]{16})\]?", RegexOptions.CultureInvariant);

        public static RestoreResult Restore(string text, SessionMap map)
        {
            var res = new RestoreResult();
            text = text ?? "";
            var sb = new System.Text.StringBuilder(); int pos = 0;
            foreach (Match m in TokRx.Matches(text))
            {
                string t = m.Groups[1].Value.ToLowerInvariant();
                if (!map.TryGet(t, out var orig))
                {
                    if (!res.Unknown.Contains(t)) res.Unknown.Add(t);
                    continue;
                }
                sb.Append(text, pos, m.Index - pos);
                res.Restored.Add((sb.Length, orig.Length));
                sb.Append(orig);
                pos = m.Index + m.Length;
                res.RestoredCount++;
            }
            sb.Append(text, pos, text.Length - pos);
            res.Text = sb.ToString();
            return res;
        }
    }
}
