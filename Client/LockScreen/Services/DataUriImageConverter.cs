using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace GamingCafe.LockScreen.Services;

/// <summary>Decodes a "data:image/...;base64," picture from the server for display; anything else shows nothing.</summary>
public sealed class DataUriImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string uri || !uri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        var separator = uri.IndexOf(',');
        if (separator < 0 || uri.Length > 2_000_000) return null;
        try
        {
            using var stream = new MemoryStream(System.Convert.FromBase64String(uri[(separator + 1)..]), writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException or IOException) { return null; }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
