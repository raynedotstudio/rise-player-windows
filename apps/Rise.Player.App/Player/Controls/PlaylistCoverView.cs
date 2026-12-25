using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// Cover artwork for a playlist. Uses the user's chosen image when present, otherwise builds a
/// collage from up to nine track covers laid out as a square grid.
/// </summary>
public sealed partial class PlaylistCoverView : UserControl
{
    private const int MaxCovers = 9;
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

    private static Task<IReadOnlyList<Uri>> FindCoversAsync(SavedPlaylist playlist, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(playlist.CoverPath) && File.Exists(playlist.CoverPath))
            return Task.FromResult<IReadOnlyList<Uri>>(new[] { new Uri(playlist.CoverPath) });

        IReadOnlyList<string> paths;
        try
        {
            paths = PlaylistStore.Instance.Entries(playlist);
        }
        catch (Exception)
        {
            return Task.FromResult<IReadOnlyList<Uri>>(Array.Empty<Uri>());
        }
        return CoverCollage.FindCoversAsync(paths.Select(SourceOf), MaxCovers,
            PlayerSettingsStore.Instance.CacheAlbumArt, token);
    }

    // A song from a service is no file; its picture is at the address the service gave.
    private static CoverSource SourceOf(string path) =>
        new(path, ArtworkUrl: MediaSource.PlaysInService(path) ? StreamingShell.Client.TrackDetails(path)?.ArtworkUrl : null);

    private void Render(IReadOnlyList<Uri> covers)
    {
        if (covers.Count == 0)
        {
            ShowPlaceholder();
            return;
        }
        var columns = covers.Count <= 1 ? 1 : covers.Count <= 4 ? 2 : 3;
        CoverCollage.Fill(root, covers, columns, covers.Count, columns > 1 ? 160 : 480);
    }

    private void ShowPlaceholder()
    {
        root.Children.Clear();
        root.RowDefinitions.Clear();
        root.ColumnDefinitions.Clear();
        var icon = MenuIcons.Create(Playlist is { } playlist && PlaylistStore.Instance.IsFavourites(playlist) ? Icons.Favourite : Icons.Playlist, PlaceholderSize);
        icon.Opacity = 0.6;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(icon);
    }
}
