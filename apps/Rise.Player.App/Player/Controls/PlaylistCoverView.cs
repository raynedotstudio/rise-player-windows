using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Playlists;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// Cover artwork for a playlist. Uses the user's chosen image when present, otherwise builds a
/// collage from up to nine track covers laid out as a square grid.
/// </summary>
public sealed partial class PlaylistCoverView : UserControl
{
    private readonly Grid root = new();
    private CancellationTokenSource? loadCts;
    private int loadVersion;

    public static readonly DependencyProperty PlaylistProperty = DependencyProperty.Register(
        nameof(Playlist), typeof(SavedPlaylist), typeof(PlaylistCoverView), new PropertyMetadata(null, OnPlaylistChanged));

    public static readonly DependencyProperty PlaceholderSizeProperty = DependencyProperty.Register(
        nameof(PlaceholderSize), typeof(double), typeof(PlaylistCoverView), new PropertyMetadata(56d, OnPlaceholderSizeChanged));

    public PlaylistCoverView()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Content = root;
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => CancelLoad();
    }

    public SavedPlaylist? Playlist
    {
        get => (SavedPlaylist?)GetValue(PlaylistProperty);
        set => SetValue(PlaylistProperty, value);
    }

    public double PlaceholderSize
    {
        get => (double)GetValue(PlaceholderSizeProperty);
        set => SetValue(PlaceholderSizeProperty, value);
    }

    public void Refresh()
    {
        CancelLoad();
        var version = ++loadVersion;
        _ = LoadCoverAsync(Playlist, version);
    }

    private static void OnPlaylistChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((PlaylistCoverView)sender).Refresh();

    private static void OnPlaceholderSizeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var view = (PlaylistCoverView)sender;
        if (view.Playlist is null) view.ShowPlaceholder();
    }

    private void CancelLoad()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
    }

    private async Task LoadCoverAsync(SavedPlaylist? playlist, int version)
    {
        if (playlist is null)
        {
            DispatcherQueue.TryEnqueue(ShowPlaceholder);
            return;
        }
        var cts = loadCts = new CancellationTokenSource();
        var token = cts.Token;
        try
        {
            var covers = await Task.Run(() => FindCoversAsync(playlist, token), token);
            if (token.IsCancellationRequested || version != loadVersion) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested || version != loadVersion) return;
                Render(covers);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (version == loadVersion) DispatcherQueue.TryEnqueue(ShowPlaceholder);
        }
    }

    private static async Task<IReadOnlyList<Uri>> FindCoversAsync(SavedPlaylist playlist, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(playlist.CoverPath) && File.Exists(playlist.CoverPath))
            return new[] { new Uri(playlist.CoverPath) };

        IReadOnlyList<string> paths;
        try
        {
            paths = PlaylistParser.Parse(playlist.FilePath);
        }
        catch (Exception)
        {
            return Array.Empty<Uri>();
        }

        var covers = new List<Uri>(9);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (covers.Count >= 9) break;
            var uri = await AlbumCardArtwork.LoadForPathAsync(path, PlayerSettingsStore.Instance.CacheAlbumArt).ConfigureAwait(false);
            if (uri is null) continue;
            var key = CoverKey(uri);
            if (key is not null && !seen.Add(key)) continue;
            covers.Add(uri);
        }
        return covers;
    }

    // Different tracks in one album share identical artwork bytes, so skip duplicates in the collage.
    private static string? CoverKey(Uri uri)
    {
        try
        {
            var path = uri.IsFile ? uri.LocalPath : uri.ToString();
            if (!File.Exists(path)) return path;
            var bytes = File.ReadAllBytes(path);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        }
        catch (Exception)
        {
            return uri.ToString();
        }
    }

    private void Render(IReadOnlyList<Uri> covers)
    {
        root.Children.Clear();
        root.RowDefinitions.Clear();
        root.ColumnDefinitions.Clear();
        if (covers.Count == 0)
        {
            ShowPlaceholder();
            return;
        }

        var columns = covers.Count <= 1 ? 1 : covers.Count <= 4 ? 2 : 3;
        var rows = (covers.Count + columns - 1) / columns;
        root.ColumnSpacing = columns > 1 ? 2 : 0;
        root.RowSpacing = rows > 1 ? 2 : 0;
        for (var c = 0; c < columns; c++)
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < rows; r++)
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < covers.Count; i++)
        {
            var image = new Image
            {
                Source = new BitmapImage(covers[i]) { DecodePixelWidth = columns > 1 ? 160 : 480 },
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(image, i % columns);
            Grid.SetRow(image, i / columns);
            root.Children.Add(image);
        }
    }

    private void ShowPlaceholder()
    {
        root.Children.Clear();
        root.RowDefinitions.Clear();
        root.ColumnDefinitions.Clear();
        root.Children.Add(new FontIcon
        {
            Glyph = Icons.Playlist,
            FontFamily = (FontFamily)Application.Current.Resources["MediaPlayerIcons"],
            FontSize = PlaceholderSize,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
    }
}
