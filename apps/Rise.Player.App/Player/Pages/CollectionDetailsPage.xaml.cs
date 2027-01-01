using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

/// <summary>
/// The page for a collection of songs: an album (library, streaming or audio CD) or a playlist (saved, or a streaming
/// service's). Both get the same parallax hero (cover, title, actions over a tinted, faded background) and song list.
/// What differs lives in the Album and Playlist parts of this class:
/// <list type="bullet">
/// <item>An album links to its artist, offers Info, ripping (CDs) and more albums by the artist; its songs share its cover.</item>
/// <item>A playlist shows its description, a grid of its items' covers behind the hero, and each item's own cover.</item>
/// </list>
/// </summary>
public sealed partial class CollectionDetailsPage : UserControl, Rise.App.Player.Controls.IHasStickyHeader
{
    private const double ParallaxFactor = 0.8;
    private const double HeroHeight = 240;

    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private readonly bool isPlaylist;
    // Loads the collection's songs and artwork; a saved playlist reloads on every visit so edits made elsewhere show.
    private Func<CancellationToken, Task> loadContent = _ => Task.CompletedTask;
    private bool reloadOnEveryVisit;
    private bool loadedOnce;
    // Set when a load has run to its end. One that leaving the page cancelled has not, and starts again on the way back.
    private bool loadFinished;
    private LibraryHubEntry[] tracks = [];
    // A streaming collection's songs, index for index with tracks; empty for files.
    private IReadOnlyList<MusicTrack> remoteTracks = [];
    // What Play queues before the songs are known: the collection's files, or its streaming link.
    private IReadOnlyList<string> playPaths = [];
    private Windows.UI.Color? sourceColor;
    private CancellationTokenSource? loadCts;
    private readonly PageMotionArt motion;
    private bool isUnderCovers;

    private CollectionDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, string title, bool isPlaylist)
    {
        // Made before the page's XAML is, which binds to it.
        MusicVideos = new MusicVideosViewModel(viewModel);
        InitializeComponent();
        motion = new PageMotionArt(Hero);
        SectionReveal.Attach(BelowSongs);
        this.viewModel = viewModel;
        this.settings = settings;
        this.isPlaylist = isPlaylist;

        TitleText.Text = title;
        TracksHeading.Text = Strings.Get(isPlaylist ? "PlaylistDetails_Items.Text" : "Hub_Tracks.Text");
        ItemList.ItemTemplate = (DataTemplate)Resources[isPlaylist ? "PlaylistSongRowTemplate" : "AlbumSongRowTemplate"];
        ArtistButton.Visibility = isPlaylist ? Visibility.Collapsed : Visibility.Visible;

        StickyBar.Attach(Hero, TitleView, TitleText, CommandBar, AlbumArtFrame, logo: null, ArtistButton, DescriptionText, StatsText, RipStatusPanel);

        ApplyDefaultTextColor();
        ShowHeaderArt();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Hero.SizeChanged += (_, e) =>
        {
            HeroMedia.Height = Math.Max(HeroHeight, e.NewSize.Height) * 2.5;
            LayoutHeroCollage();
        };
        FollowLibrary();
        PlayButton.Click += OnPlayClick;
        ShuffleButton.Click += OnShuffleClick;
        ItemList.ItemClick += OnSongClick;
        AlbumArtImage.ImageOpened += async (_, _) =>
        {
            var sampled = AlbumArtImage.Source is BitmapImage { UriSource: { } uri }
                ? await ArtistArtColor.VibrantAccentAsync(uri)
                : await ArtistArtColor.SampleVibrantAccentAsync(AlbumArtImage);
            if (sampled is { } color && IsLoaded)
                SetPageBackground(color);
        };
    }

    /// <summary>The album shown, for the cover animation back to the page it was opened from; null for a playlist.</summary>
    internal LibraryHubEntry? Album { get; private set; }

    Rise.App.Player.Controls.StickyHeader Rise.App.Player.Controls.IHasStickyHeader.Sticky => StickyBar;

    internal UIElement AlbumArtElement => AlbumArtFrame;

    /// <summary>The album's Music videos section; it stays empty, and so hidden, for a playlist.</summary>
    internal MusicVideosViewModel MusicVideos { get; }

    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    /// <summary>Raised with the name of a featured artist to open.</summary>
    public event EventHandler<string>? ArtistOpened;

    // Raised by the artist link and the menus' Show album and Show artist items, with the item whose album or artist
    // is wanted: a song row, or the album shown.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;
    public event EventHandler<Windows.UI.Color>? TintRequested;
    public event EventHandler<ElementTheme>? AppThemeRequested;
    public event EventHandler? RipSettingsRequested;

    internal void PlayContentSlideIn(double offset)
    {
        foreach (var element in new FrameworkElement?[] { HeroInfoPanel, TracksSection, ItemList.ItemsPanelRoot, MusicVideosSection, MoreAlbumsSection, FeaturedArtistsSection })
        {
            if (element is null) continue;
            var motion = new SettleAnimation();
            motion.Start(new[] { motion.ShiftX(element, offset), new(element, nameof(UIElement.Opacity), 0, 1) }, animate: true);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!loadedOnce)
        {
            LibraryHubController.TrackPageTheme(this, settings, OnPageThemeChanged, OnAdaptiveSettingChanged, ApplyPageLook);
            ApplyDefaultTextColor();
            if (!isUnderCovers) LibraryHubController.StartAlbumArt(AlbumArtFrame);
        }
        else if (!reloadOnEveryVisit && !LoadWasCutShort)
        {
            return;
        }
        loadedOnce = true;
        Reload();
    }

    // Leaving the page cancels its load, and what had not arrived by then (music videos, more albums) would never
    // show on the way back. A load still running on the page is left to finish.
    private bool LoadWasCutShort => !loadFinished && loadCts is { IsCancellationRequested: true };

    // Starts loading the collection again, cancelling a load still in progress.
    private void Reload()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        loadFinished = false;
        viewModel.Run(async () =>
        {
            await loadContent(token);
            if (!token.IsCancellationRequested) loadFinished = true;
        });
    }

    // The library's items the songs were last read from.
    private IReadOnlyList<IndexedMediaItem>? shownItems;
    private bool isOutOfDate;

    // Shows edits to the songs while the page is open, and catches up with those made while it was not.
    private void FollowLibrary()
    {
        shownItems = viewModel.LibraryIndexer.Items;
        Loaded += (_, _) =>
        {
            viewModel.LibraryIndexer.IndexChanged -= OnIndexChanged;
            viewModel.MediaFileEdited -= OnMediaFileEdited;
            viewModel.LibraryIndexer.IndexChanged += OnIndexChanged;
            viewModel.MediaFileEdited += OnMediaFileEdited;
            OnIndexChanged(this, EventArgs.Empty);
        };
        Unloaded += (_, _) =>
        {
            viewModel.LibraryIndexer.IndexChanged -= OnIndexChanged;
            viewModel.MediaFileEdited -= OnMediaFileEdited;
        };
    }

    private void OnIndexChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(viewModel.LibraryIndexer.Items, shownItems)) ShowChangesSoon();
    }

    // A playlist can hold songs from outside the library.
    private void OnMediaFileEdited(string path)
    {
        if (tracks.Any(track => track.Paths.Contains(path, StringComparer.OrdinalIgnoreCase))) ShowChangesSoon();
    }

    private void ShowChangesSoon()
    {
        isOutOfDate = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!isOutOfDate || !IsLoaded) return;
            isOutOfDate = false;
            shownItems = viewModel.LibraryIndexer.Items;
            if (savedPlaylist is not null) viewModel.Run(ShowPlaylistChangesAsync);
            else if (Album is not null && !isDisc && !isRemoteAlbum) viewModel.Run(ShowAlbumChangesAsync);
        });
    }

    private void ShowTracks(LibraryHubEntry[] entries)
    {
        tracks = entries;
        // The play button on each row starts the song the same way a click on the row does.
        Action<LibraryHubEntry> play = PlaySong;
        foreach (var track in tracks) track.PlaysWith(play);
        if (savedPlaylist is null) ItemList.ItemsSource = tracks;
        else ShowMovableTracks();
        ShowPlaylistEmpty(isPlaylist && tracks.Length == 0);
        StatsText.Text = Stats();
    }

    private string Stats()
    {
        var runtime = LibraryHubRules.RuntimeLabel(TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks)));
        if (isPlaylist)
        {
            var count = tracks.Length.ToString(System.Globalization.CultureInfo.CurrentCulture);
            var items = Strings.Format(tracks.Length == 1 ? "PlaylistDetails_ItemCount_One.Text" : "PlaylistDetails_ItemCount_Many.Text", count);
            return $"{items} \u2022 {runtime}";
        }
        var songs = tracks.Length == 1 ? "1 song" : $"{tracks.Length} songs";
        var year = Album is { Year: > 0 } album ? $"{album.Year} \u2022 " : string.Empty;
        return $"{year}{songs} \u2022 {runtime}";
    }

    // Streaming songs play from the service, in this page's order; files are queued as files.
    private void OnPlayClick(SplitButton sender, SplitButtonClickEventArgs args)
    {
        if (remoteTracks.Count > 0) viewModel.Run(() => viewModel.OpenRemoteTracksAsync(remoteTracks, 0));
        else if (playPaths.Count > 0) viewModel.Run(() => viewModel.OpenAsync(playPaths, scanFolder: false));
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (remoteTracks.Count > 0)
            viewModel.Run(() => viewModel.OpenRemoteTracksAsync(QueueEdits.Shuffled(remoteTracks), 0));
        else if (playPaths.Count > 0)
            viewModel.Run(() => viewModel.OpenShuffledAsync(playPaths));
    }

    // Songs without a page of their own get no path, and so no menu; clicking still plays them.
    private static string[] SongPaths(string? page) => page is null ? [] : [page];

    private void OnSongClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry song && SongClicks.Plays(song)) PlaySong(song);
    }

    // Plays the song within the collection, so the songs after it follow.
    private void PlaySong(LibraryHubEntry song)
    {
        var index = Math.Max(0, Array.IndexOf(tracks, song));
        if (remoteTracks.Count == tracks.Length && index < remoteTracks.Count)
        {
            viewModel.Run(() => viewModel.OpenRemoteTracksAsync(remoteTracks, index));
            return;
        }
        var paths = tracks.Select(t => t.Paths[0]).ToArray();
        viewModel.Run(() => viewModel.SetQueuePathsAsync(paths, index));
    }

    private void ShowCoverImage(Uri cover)
    {
        var bitmap = LibraryHubController.ToBitmap(cover);
        AlbumArtImage.Source = bitmap;
        AlbumArtImage.Visibility = Visibility.Visible;
        AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
    }

    // The cover that is or will be behind the title.
    private Uri? heroCover;

    private void ShowHeroImage(Uri cover) => viewModel.Run(() => ShowHeroImageAsync(cover));

    // A video is sharp enough for its size, but a cover is not, so it is blurred.
    private async Task ShowHeroImageAsync(Uri cover)
    {
        heroCover = cover;
        ImageSource picture;
        try
        {
            picture = await BlurredPicture.LoadAsync(cover);
        }
        catch (Exception ex)
        {
            AppLog.Append("render.log", $"A cover could not be blurred: {ex.Message}");
            picture = LibraryHubController.ToBitmap(cover);
        }
        if (heroCover != cover) return;
        HeroImage.Source = picture;
        // Motion art stays on top of a new cover.
        HeroImage.Visibility = (HeroVideo.Visibility != Visibility.Visible).ToVisibility();
        StopHeroCollageAnimation();
        HeroCollage.Visibility = Visibility.Collapsed;
        FadeInElement(HeroMedia);
    }

    // Without an Apple colour, text follows the app theme so it stays readable in light and dark mode.
    private void ApplyDefaultTextColor()
    {
        if (sourceColor is not null) return;
        TextBrush.Color = LibraryHubController.PrimaryTextColor(ActualTheme);
    }

    // The source colour is Apple's background, or the cover's dominant colour when Apple has none.
    private void SetPageBackground(Windows.UI.Color source)
    {
        sourceColor = source;
        ApplyPageColours();
    }

    // Light theme gets a light tint with black text; dark theme gets a deep shade with white text.
    private void ApplyPageColours()
    {
        if (sourceColor is not { } source) return;
        if (!IsTinted)
        {
            FadeInBackground(Microsoft.UI.Colors.Transparent);
            HeroFadeBottom.Color = Microsoft.UI.Colors.Transparent;
            SetVideoFadeColour(Microsoft.UI.Colors.Transparent);
            TextBrush.Color = LibraryHubController.PrimaryTextColor(ActualTheme);
            TintRequested?.Invoke(this, source);
            return;
        }
        var (background, text) = ArtistArtColor.ForTheme(source, ActualTheme == ElementTheme.Light);
        // Adaptive theme shows Apple's own colour across the page and window, so the generated variant is not used.
        var pageColour = settings.AdaptiveAppTheme ? source : background;
        FadeInBackground(pageColour);
        HeroFadeBottom.Color = pageColour;
        SetVideoFadeColour(pageColour);
        TextBrush.Color = text;
        TintRequested?.Invoke(this, pageColour);
        AppThemeRequested?.Invoke(this, ArtistArtColor.IsLight(source) ? ElementTheme.Light : ElementTheme.Dark);
    }

    internal void RestoreWindowThemeAndTint()
    {
        if (sourceColor is not null) ApplyPageColours();
        else ApplyDefaultTextColor();
    }

    private void OnAdaptiveSettingChanged(bool enabled) => ApplyPageColours();

    /// <summary>Whether the page takes its colour from its artwork.</summary>
    internal bool IsTinted => !isUnderCovers && (isPlaylist ? Look.Current.PlaylistTint : Look.Current.AlbumTint);

    // The artwork at the top fades into the page's colour, so a page without one only has the still picture there.
    private bool HasHeaderVideo => IsTinted && Look.Current.HeaderArt;

    private void ShowHeaderArt() => HeroMedia.Visibility = (Look.Current.HeaderArt && !isUnderCovers).ToVisibility();

    /// <summary>
    /// Has the page start with its buttons and without a colour of its own. For below Cover Flow, whose cover and caption
    /// already show what it is of. Called before the page is shown.
    /// </summary>
    internal void ShowUnderCovers()
    {
        isUnderCovers = true;
        StickyBar.Visibility = AlbumArtFrame.Visibility = TitleView.Visibility = ArtistButton.Visibility = Visibility.Collapsed;
        Hero.MinHeight = 0;
        HeroContent.ColumnSpacing = 0;
        HeroContent.Margin = new Thickness(56, 20, 56, 0);
        TracksSection.Margin = new Thickness(56, 8, 56, 12);
        ShowHeaderArt();
    }

    private void ApplyPageLook()
    {
        ShowHeaderArt();
        RestoreWindowThemeAndTint();
    }

    private void OnPageThemeChanged(FrameworkElement sender, object args)
    {
        if (sourceColor is null) ApplyDefaultTextColor();
        else ApplyPageColours();
    }

    // Fades the page colour in from transparent, and fades the hero into it so the title stays readable over the artwork.
    private void FadeInBackground(Windows.UI.Color color)
    {
        var animation = new ColorAnimation
        {
            From = PageTint.Color,
            To = color,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, PageTint);
        Storyboard.SetTargetProperty(animation, "Color");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Play();
    }

    // The fade uses the page colour at increasing alpha, so it blends into the grid background.
    private void SetVideoFadeColour(Windows.UI.Color color)
    {
        var alphas = new byte[] { 0, 0x60, 0xC0, 0xFF };
        var stops = HeroVideoFadeBrush.GradientStops;
        for (int i = 0; i < stops.Count && i < alphas.Length; i++)
            stops[i].Color = Windows.UI.Color.FromArgb(Math.Min(alphas[i], color.A), color.R, color.G, color.B);
    }

    // Fades a media surface in once its first frame or cover is ready.
    private static void FadeInElement(FrameworkElement target)
    {
        var animation = new DoubleAnimation
        {
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Play();
    }

    // Plays motion art on the cover. The still picture stays underneath until the first frame is ready.
    private void StartCoverVideo(Uri video, UIElement still)
    {
        if (isUnderCovers) return;
        motion.Play(video, AlbumArtVideo, isShown =>
        {
            AlbumArtVideo.Visibility = isShown.ToVisibility();
            still.Visibility = (!isShown).ToVisibility();
        });
    }

    // Plays motion art behind the hero, from the same decoder as the cover when it is the same video.
    private void StartHeroVideo(Uri video) => motion.Play(video, HeroVideo, isShown =>
    {
        HeroVideo.Visibility = isShown.ToVisibility();
        HeroVideoFade.Visibility = isShown.ToVisibility();
        HeroImage.Visibility = (!isShown).ToVisibility();
        if (isShown) FadeInElement(HeroMedia);
    });

    private void OnUnloaded(object sender, RoutedEventArgs e) => loadCts?.Cancel();

    private ScrollViewer? pageScroll;

    // The list makes its scroller when it is first shown.
    private void OnItemListLoaded(object sender, RoutedEventArgs e)
    {
        if (pageScroll is not null || VisualTreeHelpers.FindDescendant<ScrollViewer>(ItemList) is not { } scroll) return;
        pageScroll = scroll;
        scroll.ViewChanged += OnPageScrollChanged;
        if (!isUnderCovers) StickyBar.Follow(scroll);
    }

    // Pauses the header video while the hero is off screen, so decoding does not compete with scrolling.
    private void OnPageScrollChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        var offset = pageScroll?.VerticalOffset ?? 0;
        HeroImageOffset.Y = -offset * (1 - ParallaxFactor);
        motion.SetInView(offset < Hero.ActualHeight);
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var contentWidth = Math.Max(0, e.NewSize.Width - 112);
        var art = ResponsiveLayout.DetailArtworkSize(contentWidth);
        if (Math.Abs(AlbumArtFrame.Width - art) > 0.5)
        {
            AlbumArtFrame.Width = art;
            AlbumArtFrame.Height = art;
        }
        HeroMedia.Height = Math.Max(HeroHeight, Hero.ActualHeight) * 2.5;
        HeroMedia.Width = e.NewSize.Width;
        LayoutHeroCollage();
    }

    private static MenuFlyoutItem MenuItem(string text, string? glyph, Action onClick) => MenuIcons.Item(text, glyph, onClick);
}
