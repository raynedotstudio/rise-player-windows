using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.IO;

namespace Rise.Amm;

public sealed class ArtworkBitmapConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not byte[] bytes || bytes.Length == 0) return null;
        var image = new BitmapImage();
        // Wraps the bytes that are already in memory, so nothing is copied or waited for on the UI thread.
        // The image may read the stream after this returns. It holds no native resources, so it is left to the garbage collector.
        image.SetSource(new MemoryStream(bytes, writable: false).AsRandomAccessStream());
        return image;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
