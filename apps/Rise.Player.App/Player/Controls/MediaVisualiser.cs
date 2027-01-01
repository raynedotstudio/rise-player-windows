using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;
using Windows.Foundation;
using Windows.UI;

namespace Rise.App.Player.Controls;

/// <summary>
/// The visualisers that are not drawn: photos of the artists, which drift slowly and fade into each other, or the looping
/// video Spotify has for the song. Artists without photos get the song's blurred cover.
/// </summary>
public sealed partial class MediaVisualiser : Grid
{
    private static readonly TimeSpan PhotoStays = TimeSpan.FromSeconds(11);
    private static readonly TimeSpan PhotoFades = TimeSpan.FromMilliseconds(1600);
    private const double SmallestPhoto = 1.04;
    private const double LargestPhoto = 1.16;
    // How far a photo drifts, as a part of its size. What it is enlarged by has to cover that.
    private const double Drift = 0.018;
    // Canvas videos are made for a phone held upright.
    private const double CanvasShape = 9.0 / 16;
    // In a window not much wider than the video, it takes all of it.
    private const double NearlyUpright = 0.8;
    private const int CoverWidth = 480;
    private const double Unseen = 0.01;

    private readonly OnScreenWatcher onScreen;
    private readonly PageMotionArt motion;
    private readonly DispatcherQueueTimer next;
    private readonly Border cover = new();
    private readonly Border around = new() { Opacity = 0 };
    private readonly Border blur = new()
    {
        Background = new AcrylicBrush { TintColor = Colors.Black, TintOpacity = 0.35, TintLuminosityOpacity = 0.4, FallbackColor = Color.FromArgb(204, 0, 0, 0) },
    };
    private readonly Border canvas = new() { Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border[] photos = [Photo(), Photo()];
    private readonly Storyboard?[] drifts = new Storyboard?[2];

    private PlayerViewModel? viewModel;
    private object? shownFor;
    private byte[]? shownCover;
    private int request;
    private Uri[] pictures = [];
    private int at;
    private int front;
    private bool drifted;

    public MediaVisualiser()
    {
        Background = new SolidColorBrush(Colors.Black);
        // They are larger than the page while they drift.
        SizeChanged += (_, _) => Arrange();
        Children.Add(cover);
        Children.Add(around);
        Children.Add(blur);
        foreach (var photo in photos) Children.Add(photo);
        Children.Add(canvas);
        motion = new PageMotionArt(this);
        next = DispatcherQueue.CreateTimer();
        next.Interval = PhotoStays;
        next.OnTick(this, static view => view.ShowNextPhoto());
        onScreen = new OnScreenWatcher(this, Update);
    }

    /// <summary>What plays. It is only listened to while this is on screen.</summary>
    public PlayerViewModel? ViewModel
    {
        get => viewModel;
        set
        {
            if (viewModel is not null) viewModel.PropertyChanged -= OnPlayerChanged;
            viewModel = value;
            if (viewModel is not null) viewModel.PropertyChanged += OnPlayerChanged;
        }
    }

    private static Border Photo() => new() { Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new CompositeTransform() };

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (onScreen.IsOnScreen && e.PropertyName is nameof(PlayerViewModel.Properties) or nameof(PlayerViewModel.Visualisation) or nameof(PlayerViewModel.SongCanvas)) Update();
    }

    private void Update()
    {
        if (!onScreen.IsOnScreen || viewModel is not { ShowsMedia: true })
        {
            next.Stop();
            foreach (var drift in drifts) drift?.Pause();
            return;
        }
        foreach (var drift in drifts) drift?.Resume();
        if (pictures.Length > 0 && !next.IsRunning) next.Start();
        _ = LoadAsync(viewModel);
    }

    private async Task LoadAsync(PlayerViewModel player)
    {
        if (player.Properties is not { } song) return;
        if (!ReferenceEquals(shownCover, song.AlbumArt))
        {
            shownCover = song.AlbumArt;
            _ = ShowCoverAsync(song.AlbumArt);
        }
        if (player.Visualisation == AudioVisualisation.SpotifyCanvas)
        {
            // Without one this is on its way out, and keeps what it has until then.
            if (player.SongCanvas is not { } video || video.Equals(shownFor)) return;
            shownFor = video;
            request++;
            ShowPhotos([]);
            PlayCanvas(video);
            return;
        }
        // Without the library, a credit is left as it is.
        var artists = string.IsNullOrWhiteSpace(song.Artist) ? [] : player.HubCatalog?.ArtistsOf(song.Title, song.Artist) ?? [song.Artist];
        // The photos go on from one song to the next by the same artists.
        var names = string.Join('\n', artists);
        if (names.Equals(shownFor)) return;
        shownFor = names;
        var asked = ++request;
        try
        {
            var found = await ArtistPictures.AllAsync(artists);
            if (asked != request) return;
            StopCanvas();
            ShowPhotos(found);
        }
        catch (Exception ex)
        {
            AppLog.Append("visualiser.log", $"There are no pictures for '{song.Title}': {ex.Message}");
            if (asked != request) return;
            // Those of the last song would be wrong. It is asked for again when this is next shown.
            shownFor = null;
            StopCanvas();
            ShowPhotos([]);
        }
    }

    private async Task ShowCoverAsync(byte[]? art)
    {
        try
        {
            var picture = await ArtistPictures.CoverAsync(art, CoverWidth);
            if (!ReferenceEquals(art, shownCover)) return;
            cover.Background = picture is null ? null : new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill };
        }
        catch (Exception ex)
        {
            AppLog.Append("visualiser.log", $"The cover could not be shown: {ex.Message}");
        }
    }

    private void PlayCanvas(Uri video)
    {
        motion.Play(video, around, show => FadeTo(around, show));
        motion.Play(video, canvas, show => FadeTo(canvas, show));
    }

    private void StopCanvas()
    {
        motion.Stop(canvas);
        motion.Stop(around);
    }

    private static void FadeTo(UIElement element, bool show) => HoverAnimation.FadeTo(element, show ? 1 : 0, 500);

    private void ShowPhotos(Uri[] found)
    {
        pictures = found;
        next.Stop();
        if (found.Length == 0)
        {
            foreach (var photo in photos)
                if (photo.Opacity > 0) Fade(photo, 0);
            return;
        }
        // Not always the same one first.
        at = Random.Shared.Next(found.Length);
        ShowNextPhoto();
    }

    // Loads the next one behind what is shown, and fades to it once it is there.
    private void ShowNextPhoto()
    {
        if (pictures.Length == 0 || !onScreen.IsOnScreen) return;
        var (asked, all) = (request, pictures);
        at = (at + 1) % all.Length;
        var shown = all[at];
        var picture = new BitmapImage(shown);
        var brush = new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill };
        var back = 1 - front;
        var place = photos[back];
        brush.ImageOpened += (_, _) =>
        {
            if (asked != request || place.Background != brush) return;
            Drifting(back);
            // The newer one is on top, so that nothing shines through the two of them.
            Canvas.SetZIndex(place, 1);
            Canvas.SetZIndex(photos[1 - back], 0);
            Canvas.SetZIndex(canvas, 2);
            Fade(place, 1, () => photos[1 - back].Opacity = 0);
            front = back;
            next.Start();
        };
        brush.ImageFailed += (_, _) =>
        {
            if (asked != request || place.Background != brush) return;
            pictures = Array.FindAll(pictures, other => other != shown);
            ShowNextPhoto();
        };
        // It is only loaded for an element that is shown, even if nobody can see it.
        place.Opacity = Unseen;
        place.Background = brush;
    }

    private void Fade(Border photo, double to, Action? then = null)
    {
        var from = photo.Opacity;
        photo.Opacity = to;
        if (!Motion.IsOn)
        {
            then?.Invoke();
            return;
        }
        var fade = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = PhotoFades,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(fade, photo);
        Storyboard.SetTargetProperty(fade, nameof(Opacity));
        var board = new Storyboard { Children = { fade } };
        board.Completed += (_, _) => then?.Invoke();
        board.Play();
    }

    // In and out by turns, each another way.
    private void Drifting(int slot)
    {
        drifts[slot]?.Stop();
        drifts[slot] = null;
        if (!Motion.IsOn) return;
        drifted = !drifted;
        var (from, to) = drifted ? (SmallestPhoto, LargestPhoto) : (LargestPhoto, SmallestPhoto);
        var angle = Random.Shared.NextDouble() * Math.Tau;
        var (x, y) = (Math.Cos(angle) * ActualWidth * Drift, Math.Sin(angle) * ActualHeight * Drift);
        var board = new Storyboard();
        void Move(string property, double start, double end)
        {
            // It is still moving while the next one fades in over it.
            var move = new DoubleAnimation { From = start, To = end, Duration = PhotoStays + PhotoFades + PhotoFades };
            Storyboard.SetTarget(move, photos[slot].RenderTransform);
            Storyboard.SetTargetProperty(move, property);
            board.Children.Add(move);
        }
        Move(nameof(CompositeTransform.ScaleX), from, to);
        Move(nameof(CompositeTransform.ScaleY), from, to);
        Move(nameof(CompositeTransform.TranslateX), 0, x);
        Move(nameof(CompositeTransform.TranslateY), 0, y);
        drifts[slot] = board;
        board.Play();
    }

    private void Arrange()
    {
        Clip = new RectangleGeometry { Rect = new Rect(0, 0, ActualWidth, ActualHeight) };
        canvas.Height = ActualHeight;
        canvas.Width = ActualWidth <= ActualHeight * NearlyUpright ? ActualWidth : ActualHeight * CanvasShape;
    }
}
