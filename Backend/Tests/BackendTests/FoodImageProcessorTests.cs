using System.Text;
using GamingCafe.Api.Services;
using SkiaSharp;
using Xunit;

namespace GamingCafe.Api.Tests;

public sealed class FoodImageProcessorTests
{
    private static byte[] Picture(int width, int height, SKEncodedImageFormat format, SKColor? left = null, SKColor? right = null)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(left ?? SKColors.Orange);
            using var paint = new SKPaint { Color = right ?? SKColors.Orange };
            canvas.DrawRect(width / 2f, 0, width / 2f, height, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void Accepted_formats_are_resized_and_reencoded_as_jpeg(SKEncodedImageFormat format)
    {
        var result = FoodImageProcessor.Process(Picture(1600, 1200, format));
        Assert.Equal((800, 600), (result.Width, result.Height));
        Assert.Equal([0xFF, 0xD8, 0xFF], result.Image.Take(3).Select(b => (int)b));
        using var thumbnail = SKBitmap.Decode(result.Thumbnail);
        Assert.Equal((320, 240), (thumbnail.Width, thumbnail.Height));
        Assert.True(result.Thumbnail.Length < 60_000, "thumbnails stay small enough to send to the gaming PCs");
    }

    [Fact]
    public void A_small_photo_is_not_enlarged()
    {
        var result = FoodImageProcessor.Process(Picture(200, 100, SKEncodedImageFormat.Png));
        Assert.Equal((200, 100), (result.Width, result.Height));
    }

    [Fact]
    public void Content_appended_to_the_upload_is_not_kept()
    {
        var payload = Encoding.ASCII.GetBytes("<script>alert(1)</script>SECRET-METADATA");
        var upload = Picture(400, 300, SKEncodedImageFormat.Jpeg).Concat(payload).ToArray();
        var result = FoodImageProcessor.Process(upload);
        Assert.DoesNotContain("SECRET-METADATA", Encoding.ASCII.GetString(result.Image));
        Assert.DoesNotContain("SECRET-METADATA", Encoding.ASCII.GetString(result.Thumbnail));
    }

    [Fact]
    public void Camera_orientation_is_applied()
    {
        // A JPEG stored 400x200 (left red, right blue) with EXIF orientation 6 (rotate 90° clockwise to display).
        var jpeg = Picture(400, 200, SKEncodedImageFormat.Jpeg, SKColors.Red, SKColors.Blue);
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08,
            0x00, 0x01, 0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, 0x00, 0x06, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        ];
        var withExif = jpeg.Take(2).Concat(exif).Concat(jpeg.Skip(2)).ToArray();
        var result = FoodImageProcessor.Process(withExif);
        Assert.Equal((200, 400), (result.Width, result.Height));
        using var upright = SKBitmap.Decode(result.Image);
        var top = upright.GetPixel(100, 40);
        var bottom = upright.GetPixel(100, 360);
        Assert.True(top.Red > 180 && top.Blue < 90, $"top should be red, was {top}");
        Assert.True(bottom.Blue > 180 && bottom.Red < 90, $"bottom should be blue, was {bottom}");
    }

    [Theory]
    [InlineData("GIF89a-not-accepted-format-here")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><script/></svg>")]
    [InlineData("MZ this is an executable renamed to photo.jpg")]
    public void Other_files_are_refused_whatever_their_name(string content)
    {
        var error = Assert.Throws<ArgumentException>(() => FoodImageProcessor.Process(Encoding.ASCII.GetBytes(content)));
        Assert.Contains("JPEG, PNG or WebP", error.Message);
    }

    [Fact]
    public void Empty_oversized_tiny_and_broken_files_are_refused()
    {
        Assert.Throws<ArgumentException>(() => FoodImageProcessor.Process([]));
        Assert.Throws<ArgumentException>(() => FoodImageProcessor.Process(new byte[FoodImageProcessor.MaxUploadBytes + 1]));
        Assert.Throws<ArgumentException>(() => FoodImageProcessor.Process(Picture(16, 16, SKEncodedImageFormat.Png)));
        Assert.Throws<ArgumentException>(() => FoodImageProcessor.Process([0xFF, 0xD8, 0xFF, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
    }
}
