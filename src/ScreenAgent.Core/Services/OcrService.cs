using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ScreenAgent.Core.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace ScreenAgent.Core.Services;

public sealed class OcrResultData
{
    public string Text { get; set; } = string.Empty;
    public List<OcrLineResult> Lines { get; set; } = new();
    public string Engine { get; set; } = "Windows.Media.Ocr";
}

/// <summary>Offline OCR using the built-in Windows.Media.Ocr engine. Images are downscaled before recognition to save CPU.</summary>
public sealed class OcrService
{
    private readonly object _gate = new();
    private string? _lastWarning;

    public string? LastWarning { get { lock (_gate) return _lastWarning; } }

    public async Task<OcrResultData> RecognizeAsync(Bitmap source, RectD screenBounds, string? language = null, int maxWidth = 1600, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ocrEngine = CreateEngine(language);
        if (ocrEngine is null)
        {
            lock (_gate) _lastWarning = "No Windows OCR language pack is installed. OCR is skipped; UI Automation text is still used.";
            return new OcrResultData { Text = string.Empty };
        }

        var scale = Math.Min(1.0, maxWidth / (double)Math.Max(1, source.Width));
        var targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));

        using var resized = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(source, 0, 0, targetWidth, targetHeight);
        }

        byte[] png;
        using (var ms = new MemoryStream())
        {
            resized.Save(ms, ImageFormat.Png);
            png = ms.ToArray();
        }

        ct.ThrowIfCancellationRequested();
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using (var output = stream.GetOutputStreamAt(0))
            using (var writer = new DataWriter(output))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            ct.ThrowIfCancellationRequested();
            var result = await ocrEngine.RecognizeAsync(softwareBitmap);

            var lines = new List<OcrLineResult>();
            var sx = screenBounds.Width / targetWidth;
            var sy = screenBounds.Height / targetHeight;
            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0) continue;
                var minX = double.MaxValue;
                var minY = double.MaxValue;
                var maxX = double.MinValue;
                var maxY = double.MinValue;
                foreach (var word in line.Words)
                {
                    var r = word.BoundingRect;
                    minX = Math.Min(minX, r.X);
                    minY = Math.Min(minY, r.Y);
                    maxX = Math.Max(maxX, r.X + r.Width);
                    maxY = Math.Max(maxY, r.Y + r.Height);
                }

                lines.Add(new OcrLineResult
                {
                    Text = line.Text,
                    Bounds = new RectD(
                        screenBounds.X + minX * sx,
                        screenBounds.Y + minY * sy,
                        (maxX - minX) * sx,
                        (maxY - minY) * sy)
                });
            }

            return new OcrResultData
            {
                Text = string.Join(Environment.NewLine, lines.Select(l => l.Text)),
                Lines = lines
            };
        }
        finally
        {
            stream.Dispose();
        }
    }

    private OcrEngine? CreateEngine(string? language)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(language) && !language.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                var engine = OcrEngine.TryCreateFromLanguage(new Language(language));
                if (engine is not null) return engine;
                lock (_gate) _lastWarning = $"OCR language '{language}' is unavailable; trying the user profile language.";
            }

            return OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch (Exception ex)
        {
            lock (_gate) _lastWarning = "OCR engine unavailable: " + ex.Message;
            return null;
        }
    }
}
