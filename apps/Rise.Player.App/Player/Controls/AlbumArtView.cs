using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Storage.Streams;

namespace Rise.App.Player;

public sealed partial class AlbumArtView : UserControl
{
    private readonly Image image = new() { Stretch = Stretch.Uniform, MaxWidth = 640, MaxHeight = 640 };
    private readonly MediaPlayerElement video = new() { AreTransportControlsEnabled = false, Stretch = Stretch.Uniform, MaxWidth = 640, MaxHeight = 640, Visibility = Visibility.Collapsed };
    private bool animatedArtPlaying = true;
    private readonly StackPanel placeholder = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    // Same fallback glyph as the library album cards.
    private const string AlbumArtGlyph = "\uE8D6";
    private int request;
    private byte[]? lastArtworkData;

    public static readonly DependencyProperty ArtworkProperty = DependencyProperty.Register(
        nameof(Artwork), typeof(byte[]), typeof(AlbumArtView), new PropertyMetadata(null, OnArtworkChanged));

    public byte[]? Artwork
    {
        get => (byte[]?)GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(
        nameof(Compact), typeof(bool), typeof(AlbumArtView), new PropertyMetadata(false, (sender, args) =>
        {
            var view = (AlbumArtView)sender;
            var compact = (bool)args.NewValue;
            view.placeholder.Children[0].SetValue(FontIcon.FontSizeProperty, compact ? 32d : 96d);
        }));

    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    public AlbumArtView()
    {
        AutomationProperties.SetName(image, Strings.Get("Ui_Album_Art_Name.Text"));
        placeholder.Children.Add(new FontIcon { Glyph = AlbumArtGlyph, FontSize = 96, Opacity = 0.6 });
        var grid = new Grid();
        grid.Children.Add(image);
        grid.Children.Add(video);
        grid.Children.Add(placeholder);
        Content = grid;
        Unloaded += (_, _) => StopAnimatedArt();
    }

    // Plays Apple Music animated art over the still cover. The still stays underneath until the first frame is ready.
    public void StartAnimatedArt(Uri source)
    {
        StopAnimatedArt();
        var mediaPlayer = new Windows.Media.Playback.MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = true,
            AutoPlay = false,
        };
        mediaPlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (mediaPlayer != video.MediaPlayer) return;
            image.Visibility = Visibility.Collapsed;
            video.Visibility = Visibility.Visible;
        });
        mediaPlayer.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (mediaPlayer == video.MediaPlayer) StopAnimatedArt();
        });

        video.SetMediaPlayer(mediaPlayer);
        mediaPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(source);
        if (animatedArtPlaying) mediaPlayer.Play();
    }

    public void SetAnimatedArtPlaying(bool playing)
    {
        animatedArtPlaying = playing;
        var player = video.MediaPlayer;
        if (player is null) return;
        if (playing) player.Play();
        else player.Pause();
    }

    // Stops and releases any animated video so it does not keep decoding in the background.
    public void StopAnimatedArt()
    {
        var player = video.MediaPlayer;
        video.Visibility = Visibility.Collapsed;
        image.Visibility = Visibility.Visible;
        if (player is null) return;
        player.Pause();
        video.SetMediaPlayer(null);
        player.Dispose();
    }

    private static void OnArtworkChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((AlbumArtView)sender).LoadArtwork((byte[]?)args.NewValue);

    private async void LoadArtwork(byte[]? data)
    {
        if (data != null && lastArtworkData != null &&
            (ReferenceEquals(data, lastArtworkData) || (data.Length == lastArtworkData.Length && data.AsSpan().SequenceEqual(lastArtworkData))))
        {
            return;
        }
        lastArtworkData = data;
        var version = ++request;
        image.Source = null;
        placeholder.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(placeholder, null);
        if (data == null || data.Length == 0) return;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(data);
                await writer.StoreAsync();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = 640 };
            await bitmap.SetSourceAsync(stream);
            if (version != request) return;
            image.Source = bitmap;
            placeholder.Visibility = Visibility.Collapsed;
            HoverAnimation.FadeIn(image);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (version != request) return;
            ToolTipService.SetToolTip(placeholder, Strings.Get("Ui_Album_Art_Failed.Text"));
        }
    }
}
