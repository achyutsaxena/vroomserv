using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Vroomserv.Helper.Core;

/// <param name="Path">Relative to the AC folder.</param>
public record ThumbSource(string Hash, string Path, int Width, bool Outline);

[SupportedOSPlatform("windows")]
public static class Thumbnails
{
    public const int CarWidth = 480, PreviewWidth = 960, SkinWidth = 240, OutlineSize = 400;

    /// <summary>Changes when the file or the wanted size changes, without reading the file.</summary>
    public static ThumbSource Source(string relativePath, ContentFile file, int width, bool outline = false)
    {
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{relativePath}|{file.Size}|{file.ModifiedUtc.Ticks}|{width}");
        var hash = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(key)));
        return new ThumbSource(hash, relativePath, width, outline);
    }

    /// <summary>A small JPEG, or a PNG that keeps transparency for track outlines. Never enlarges.</summary>
    public static byte[] Create(string file, ThumbSource source)
    {
        using var stream = ContentFiles.OpenRead(file);
        using var image = Image.FromStream(stream);

        var scale = Math.Min(1.0, (double)source.Width / image.Width);
        if (source.Outline) scale = Math.Min(scale, (double)source.Width / image.Height);
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));

        using var small = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(small))
        using (var wrap = new ImageAttributes())
        {
            if (!source.Outline) graphics.Clear(Color.FromArgb(4, 19, 14));
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            wrap.SetWrapMode(WrapMode.TileFlipXY); // no faded border
            graphics.DrawImage(image, new Rectangle(0, 0, width, height), 0, 0, image.Width, image.Height,
                GraphicsUnit.Pixel, wrap);
        }

        using var result = new MemoryStream();
        if (source.Outline) small.Save(result, ImageFormat.Png);
        else
        {
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
            small.Save(result, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), parameters);
        }
        return result.ToArray();
    }
}
