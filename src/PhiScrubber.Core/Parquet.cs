using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Parquet.Schema;

namespace PhiScrubber.Core
{
    // Parquet input (v1.3.1). Reads a .parquet file (zstd, snappy, gzip, lz4, uncompressed) with Parquet.Net
    // (fully managed) and writes a NEW name_scrubbed.csv copy beside it, scrubbed with the same column/header
    // rules as CSV files. The original is only read. Flat tables only (no list/struct/map columns).
    public static class ParquetScrub
    {
        public static byte[] ScrubToCsv(string input, Tokenizer tok, IEnumerable<string> names, SessionMap map, ScrubStats st)
        {
            var rows = ReadRows(input, st);
            return FileScrubber.ScrubRowsToCsv(rows, tok, names, map, st);
        }

        public static List<List<string>> ReadRows(string input, ScrubStats st)
        {
            try { return ReadRowsAsync(input, st).GetAwaiter().GetResult(); }
            catch (NotSupportedException) { throw; }
            catch (InvalidDataException) { throw; }
            catch (Exception ex)
            {
                var inner = ex is AggregateException ae && ae.InnerException != null ? ae.InnerException : (ex.InnerException ?? ex);
                throw new InvalidDataException("This Parquet file could not be read (" + inner.GetType().Name + ").");
            }
        }

        static async System.Threading.Tasks.Task<List<List<string>>> ReadRowsAsync(string input, ScrubStats st)
        {
            var rows = new List<List<string>>();
            using (var fs = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = await Parquet.ParquetReader.CreateAsync(fs).ConfigureAwait(false))
            {
                var fields = reader.Schema.Fields;
                var dfs = new List<DataField>();
                foreach (var f in fields)
                {
                    var df = f as DataField;
                    if (df == null || df.MaxRepetitionLevel > 0 || f is StructField || f is ListField || f is MapField)
                        throw new NotSupportedException("This Parquet file has nested columns (lists, structs or maps), which PHI Scrubber does not read. Only flat tables are supported.");
                    dfs.Add(df);
                }
                rows.Add(dfs.Select(d => d.Name ?? "").ToList());
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var rg = reader.OpenRowGroupReader(g))
                    {
                        int n = checked((int)rg.RowCount);
                        var cols = new string[dfs.Count][];
                        for (int c = 0; c < dfs.Count; c++)
                        {
                            var dc = await rg.ReadColumnAsync(dfs[c]).ConfigureAwait(false);
                            cols[c] = ColumnToStrings(dc, dfs[c], n);
                        }
                        for (int r = 0; r < n; r++)
                        {
                            var row = new List<string>(dfs.Count);
                            for (int c = 0; c < dfs.Count; c++) row.Add(cols[c][r]);
                            rows.Add(row);
                        }
                    }
                }
            }
            st?.Notes.Add("Parquet output is a CSV copy");
            return rows;
        }

        // Expand a column (Data = non-null values only when DefinitionLevels is set) to one string per row.
        static string[] ColumnToStrings(Parquet.Data.DataColumn dc, DataField df, int n)
        {
            var outp = new string[n];
            Array data = dc.Data;
            int[] def = dc.DefinitionLevels;
            int k = 0;
            var dateOnly = df as DateTimeDataField;
            for (int r = 0; r < n; r++)
            {
                if (def != null && r < def.Length && def[r] < df.MaxDefinitionLevel) { outp[r] = ""; continue; }
                object v = k < data.Length ? data.GetValue(k) : null;
                k++;
                outp[r] = Format(v, dateOnly);
            }
            return outp;
        }

        static string Format(object v, DateTimeDataField dtf)
        {
            if (v == null) return "";
            var ci = CultureInfo.InvariantCulture;
            if (v is string s) return s;
            if (v is DateTime dt)
            {
                if (dtf != null && dtf.DateTimeFormat == DateTimeFormat.Date) return dt.ToString("yyyy-MM-dd", ci);
                return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("yyyy-MM-dd", ci) : dt.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", ci);
            }
            if (v is DateTimeOffset dto) return dto.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", ci);
            if (v is bool b) return b ? "true" : "false";
            if (v is double d) return d.ToString("R", ci);
            if (v is float f) return f.ToString("R", ci);
            if (v is decimal m) return m.ToString(ci);
            if (v is byte[] bytes) return Convert.ToBase64String(bytes);
            if (v is IFormattable fm) return fm.ToString(null, ci);
            return Convert.ToString(v, ci) ?? "";
        }
    }
}
