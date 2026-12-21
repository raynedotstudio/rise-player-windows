using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>Where one item's picture comes from: a service's artwork URL, or a local file's album art or video thumbnail.</summary>
internal readonly record struct CoverSource(string? Path, bool IsVideo = false, string? ArtworkUrl = null)
{
    internal static CoverSource From(LibraryHubEntry entry) =>
        new(entry.Paths.Count > 0 ? entry.Paths[0] : null, entry.IsVideo, entry.ArtworkUrl);
}

/// <summary>
/// Builds the square grid of covers that stands in for a playlist's own picture, from the distinct covers of its items.
/// </summary>
internal static class CoverCollage
{
    /// <summary>Up to <paramref name="max"/> distinct covers, in item order. Items without a picture are skipped.</summary>
    internal static async Task<IReadOnlyList<Uri>> FindCoversAsync(IEnumerable<CoverSource> sources, int max, bool cacheToDisk, CancellationToken token)
    {
        var covers = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (covers.Count >= max) break;
            var uri = await LoadAsync(source, cacheToDisk).ConfigureAwait(false);
            if (uri is null || !seen.Add(CoverKey(uri))) continue;
            covers.Add(uri);
        }
        return covers;
    }

    /// <summary>
    /// Lays the covers out <paramref name="columns"/> wide over <paramref name="cellCount"/> cells. With more cells than
    /// covers, the covers repeat so the grid has no gaps.
    /// </summary>
    internal static void Fill(Grid grid, IReadOnlyList<Uri> covers, int columns, int cellCount, int decodePixelWidth)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        if (covers.Count == 0 || columns < 1 || cellCount < 1) return;

        var rows = (cellCount + columns - 1) / columns;
        grid.ColumnSpacing = columns > 1 ? 2 : 0;
        grid.RowSpacing = rows > 1 ? 2 : 0;
        for (var c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < cellCount; i++)
        {
            var image = new Image
            {
                Source = new BitmapImage(covers[i % covers.Count]) { DecodePixelWidth = decodePixelWidth },
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(image, i % columns);
            Grid.SetRow(image, i / columns);
            grid.Children.Add(image);
        }
    }

    private static Task<Uri?> LoadAsync(CoverSource source, bool cacheToDisk)
    {
        if (Uri.TryCreate(source.ArtworkUrl, UriKind.Absolute, out var remote)) return Task.FromResult<Uri?>(remote);
        if (source.Path is null) return Task.FromResult<Uri?>(null);
        return source.IsVideo
            ? VideoThumbnailArtwork.LoadAsync(source.Path, cacheToDisk)
            : AlbumCardArtwork.LoadForPathAsync(source.Path, cacheToDisk);
    }

    // Tracks from one album share identical artwork bytes under different cache names, so local covers compare by content.
    private static string CoverKey(Uri uri)
    {
        if (!uri.IsFile) return uri.AbsoluteUri;
        try
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(uri.LocalPath)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return uri.AbsoluteUri;
        }
    }
}
