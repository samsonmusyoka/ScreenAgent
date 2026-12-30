using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>Low-overhead GDI BitBlt screen capture for the whole virtual desktop (multi-monitor aware).</summary>
public sealed class CaptureService
{
    public Rectangle GetVirtualScreenBounds()
    {
        var x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var width = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var height = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        if (width <= 0 || height <= 0)
        {
            width = Math.Max(1, NativeMethods.GetSystemMetrics(0));
            height = Math.Max(1, NativeMethods.GetSystemMetrics(1));
            x = 0;
            y = 0;
        }

        return new Rectangle(x, y, width, height);
    }

    public Bitmap CaptureBitmap(Rectangle? absoluteRegion = null)
    {
        var rect = absoluteRegion ?? GetVirtualScreenBounds();
        if (rect.Width <= 0 || rect.Height <= 0) throw new ArgumentException("Capture region is empty.");
        var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(rect.X, rect.Y, 0, 0, new Size(rect.Width, rect.Height), CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public Bitmap Resize(Bitmap source, int maxWidth)
    {
        var scale = Math.Min(1.0, maxWidth / (double)Math.Max(1, source.Width));
        if (scale >= 0.999) return (Bitmap)source.Clone();
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var resized = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(resized);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.InterpolationMode = InterpolationMode.Bilinear;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(source, 0, 0, width, height);
        return resized;
    }

    public byte[] EncodeJpeg(Bitmap source, int maxWidth = 1280, long quality = 70)
    {
        using var resized = Resize(source, maxWidth);
        using var ms = new MemoryStream();
        var encoder = GetEncoder(ImageFormat.Jpeg) ?? throw new InvalidOperationException("JPEG encoder unavailable.");
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Math.Clamp(quality, 10, 100));
        resized.Save(ms, encoder, parameters);
        return ms.ToArray();
    }

    public BitmapSource ToThumbnail(Bitmap source, int maxWidth = 720)
    {
        var jpeg = EncodeJpeg(source, maxWidth, 65);
        using var ms = new MemoryStream(jpeg);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public BitmapSource ToBitmapSource(Bitmap source)
    {
        using var ms = new MemoryStream();
        source.Save(ms, ImageFormat.Bmp);
        ms.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static ImageCodecInfo? GetEncoder(ImageFormat format)
    {
        foreach (var codec in ImageCodecInfo.GetImageEncoders())
            if (codec.FormatID == format.Guid) return codec;
        return null;
    }
}
