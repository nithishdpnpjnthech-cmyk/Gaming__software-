using SkiaSharp;

namespace GamingCafe.Api.Services;

public sealed record ProcessedFoodImage(byte[] Image, byte[] Thumbnail, int Width, int Height);

/// <summary>
/// Turns an uploaded food photo into what the gaming PCs show. Only real JPEG, PNG or WebP files are accepted (checked by
/// content, not by name), dimensions are checked before decoding (decompression bombs), the camera orientation is applied, and
/// the picture is re-encoded as JPEG, so no metadata or appended content from the upload is ever stored or served.
/// </summary>
public static class FoodImageProcessor
{
    public const int MaxUploadBytes = 8 * 1024 * 1024;
    public const int MaxSide = 8000;
    public const long MaxPixels = 40_000_000;
    public const int ImageSide = 800;
    public const int ThumbnailSide = 320;

    public static ProcessedFoodImage Process(byte[]? upload)
    {
        if (upload is null || upload.Length == 0) throw new ArgumentException("Choose a photo to upload.");
        if (upload.Length > MaxUploadBytes) throw new ArgumentException("The photo is too large (at most 8 MB).");
        if (!HasSupportedSignature(upload)) throw new ArgumentException("Only JPEG, PNG or WebP photos are accepted.");

        using var data = SKData.CreateCopy(upload);
        using var codec = SKCodec.Create(data) ?? throw new ArgumentException("The photo could not be read.");
        var info = codec.Info;
        if (info.Width < 32 || info.Height < 32) throw new ArgumentException("The photo is too small (at least 32 x 32 pixels).");
        if (info.Width > MaxSide || info.Height > MaxSide || (long)info.Width * info.Height > MaxPixels)
            throw new ArgumentException("The photo has too many pixels (at most 8000 per side, 40 megapixels).");

        using var decoded = SKBitmap.Decode(codec) ?? throw new ArgumentException("The photo could not be read.");
        using var upright = Orient(decoded, codec.EncodedOrigin);
        using var image = Scale(upright, ImageSide);
        using var thumbnail = Scale(upright, ThumbnailSide);
        return new ProcessedFoodImage(Encode(image), Encode(thumbnail), image.Width, image.Height);
    }

    private static bool HasSupportedSignature(byte[] b) =>
        b.Length > 12 &&
        ((b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) ||
         (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) ||
         (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P'));

    /// <summary>Draws the picture scaled to fit <paramref name="maxSide"/> (never enlarged) on the dark menu background.</summary>
    private static SKBitmap Scale(SKBitmap source, int maxSide)
    {
        var factor = Math.Min(1.0, (double)maxSide / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * factor));
        var height = Math.Max(1, (int)Math.Round(source.Height * factor));
        var target = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(target);
        canvas.Clear(new SKColor(0x14, 0x19, 0x23)); // transparent PNG/WebP areas match the menu card
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
        return target;
    }

    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var width = swap ? source.Height : source.Width;
        var height = swap ? source.Width : source.Height;
        var target = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Translate(width, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Translate(width, height); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft: canvas.Translate(0, height); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(width, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(width, height); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, height); canvas.RotateDegrees(270); break;
        }
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest)); // a turn or mirror: copy pixels exactly
        return target;
    }

    private static byte[] Encode(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 82) ?? throw new InvalidOperationException("The photo could not be processed.");
        return data.ToArray();
    }
}
