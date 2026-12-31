using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace PhiScrubber
{
    public class OcrWord { public string Text; public Rectangle Rect; }

    // Local Windows built-in OCR (Windows.Media.Ocr). No network, no files written.
    public static class Ocr
    {
        public static async Task<List<List<OcrWord>>> ReadAsync(Bitmap img)
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
            if (engine == null) throw new Exception("OCR unavailable");
            // upscale small images so OCR reads small text better
            double scale = img.Width < 1600 && img.Width * 2 <= OcrEngine.MaxImageDimension && img.Height * 2 <= OcrEngine.MaxImageDimension ? 2.0 : 1.0;
            if (img.Width > OcrEngine.MaxImageDimension || img.Height > OcrEngine.MaxImageDimension)
                scale = Math.Min((double)OcrEngine.MaxImageDimension / img.Width, (double)OcrEngine.MaxImageDimension / img.Height);
            byte[] png;
            using (var big = new Bitmap((int)(img.Width * scale), (int)(img.Height * scale), PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(img, 0, 0, big.Width, big.Height); }
                using (var ms = new MemoryStream()) { big.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
            }
            var ras = new InMemoryRandomAccessStream();
            var writer = new DataWriter(ras.GetOutputStreamAt(0));
            writer.WriteBytes(png);
            await writer.StoreAsync();
            var decoder = await BitmapDecoder.CreateAsync(ras);
            using (var sb = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied))
            {
                var res = await engine.RecognizeAsync(sb);
                var lines = new List<List<OcrWord>>();
                foreach (var line in res.Lines)
                {
                    var lw = new List<OcrWord>();
                    foreach (var w in line.Words)
                    {
                        var r = w.BoundingRect;
                        lw.Add(new OcrWord { Text = w.Text, Rect = new Rectangle((int)(r.X / scale), (int)(r.Y / scale), (int)Math.Ceiling(r.Width / scale), (int)Math.Ceiling(r.Height / scale)) });
                    }
                    lines.Add(lw);
                }
                writer.DetachStream(); writer.Dispose(); ras.Dispose();
                return lines;
            }
        }
    }
}
