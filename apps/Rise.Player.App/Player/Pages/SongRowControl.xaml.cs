using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Song row ported from Screenbox's MediaListViewItem. Detail columns appear at the
// breakpoints used by Screenbox's AdaptiveLayoutBreakpointsBehavior (390, 580, 740).
public sealed partial class SongRowControl : UserControl
{
    private const string MusicPlaceholderGlyph = "\uE8D6";
    private const string VideoPlaceholderGlyph = "\uE714";
    private static readonly double[] Breakpoints = [390, 580, 740];

    private LibraryHubEntry? entry;
    private int level = -1;

    // Shared by every list that shows song rows. The hub window subscribes once and opens the artist or album.
    public static event EventHandler<LibraryHubEntry>? ArtistRequested;
    public static event EventHandler<LibraryHubEntry>? AlbumRequested;

    public SongRowControl()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        PointerPressed += OnRowPointerPressed;
        PointerReleased += OnRowPointerReleased;
        PointerCanceled += OnRowPointerReleased;
        PointerExited += OnRowPointerReleased;
        PointerEntered += OnRowPointerEntered;
        PointerExited += OnRowPointerExited;
    }

    // Album art is only shown in the songs hub list. Other lists keep the row compact.
    public static readonly DependencyProperty ShowArtProperty = DependencyProperty.Register(
        nameof(ShowArt), typeof(bool), typeof(SongRowControl), new PropertyMetadata(false, OnShowArtChanged));

    public bool ShowArt
    {
        get => (bool)GetValue(ShowArtProperty);
        set => SetValue(ShowArtProperty, value);
    }

    // Pages that already show the album (for example, the album page) hide this column.
    public static readonly DependencyProperty ShowAlbumProperty = DependencyProperty.Register(
        nameof(ShowAlbum), typeof(bool), typeof(SongRowControl), new PropertyMetadata(true, OnShowAlbumChanged));

    public bool ShowAlbum
    {
        get => (bool)GetValue(ShowAlbumProperty);
        set => SetValue(ShowAlbumProperty, value);
    }

    private static void OnShowAlbumChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SongRowControl row && row.level >= 0) row.ApplyLevel(row.level);
    }

    private static void OnShowArtChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SongRowControl row) return;
        bool show = (bool)e.NewValue;
        row.ArtSlot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        row.IndicatorColumn.Width = show ? new GridLength(32) : new GridLength(0);
        Grid.SetColumn(row.RowPlayButton, show ? 0 : 1);
        if (row.entry is not null) _ = row.LoadArtAsync(row.entry);
    }

    public LibraryHubEntry? Entry
    {
        get => entry;
        set
        {
            entry = value;
            UpdateText();
        }
    }

    // Text colour for the row. Defaults to the theme colour; artist pages pass their Apple-derived colour.
    public static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        nameof(TextBrush), typeof(Brush), typeof(SongRowControl), new PropertyMetadata(null, OnTextBrushChanged));

    public Brush? TextBrush
    {
        get => (Brush?)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    private static void OnTextBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SongRowControl row || e.NewValue is not Brush brush) return;
        row.TitleText.Foreground = brush;
        row.TrackNumberText.Foreground = brush;
        row.RowPlayButton.Foreground = brush;
        row.DurationText.Foreground = brush;
        row.GenreText.Foreground = brush;
        row.ArtistText.Foreground = brush;
        row.AlbumText.Foreground = brush;
    }

    private void UpdateText()
    {
        if (entry is null) return;
        TrackNumberText.Text = entry.TrackNumberText;
        TitleText.Text = entry.Title;
        SourceLogo.Source = entry.Source;
        SourceLogo.PartlyLocal = entry.PartlyLocal;
        SourceLogo.InLibrary = entry.InLibrary;
        ArtistText.Text = entry.Artist;
        AlbumText.Text = entry.Album;
        GenreText.Text = entry.Genre;
        DurationText.Text = entry.LengthText;
        ArtPlaceholderIcon.Glyph = entry.IsVideo ? VideoPlaceholderGlyph : MusicPlaceholderGlyph;
        _ = LoadArtAsync(entry);
    }

    // The cover is 28 pixels wide. Songs of one album share its picture.
    private const int ArtDecodeSize = 32;

    private async System.Threading.Tasks.Task LoadArtAsync(LibraryHubEntry source)
    {
        ArtImage.Source = null;
        ArtPlaceholderIcon.Visibility = Visibility.Visible;
        if (!ShowArt) return;
        var uri = Uri.TryCreate(source.ArtworkUrl, UriKind.Absolute, out var remoteArt)
            ? remoteArt
            : source.Paths.Count == 0
                ? null
                : await AlbumCardArtwork.LoadForPathAsync(source.Paths[0], PlayerSettingsStore.Instance.LoadCacheAlbumArt());
        if (uri is null || !ReferenceEquals(entry, source)) return;
        var picture = LibraryHubController.ToBitmap(uri, ArtDecodeSize);
        ArtImage.Source = picture;
        ArtPlaceholderIcon.Visibility = Visibility.Collapsed;
        if (picture.PixelWidth > 0) return;
        picture.ImageFailed += (_, _) =>
        {
            if (ReferenceEquals(ArtImage.Source, picture)) ArtPlaceholderIcon.Visibility = Visibility.Visible;
        };
    }

    // Screenbox nudges the row on press through RootGridTranslateTransform.
    private void OnRowPointerPressed(object sender, PointerRoutedEventArgs e) => RootGridTranslateTransform.Y = 1;

    private void OnRowPointerReleased(object sender, PointerRoutedEventArgs e) => RootGridTranslateTransform.Y = 0;

    // Hovering animates in the play button (zoom + fade), replacing either the art or the track number.
    private void OnRowPointerEntered(object sender, PointerRoutedEventArgs e) => ShowPlayButton(true);

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e) => ShowPlayButton(false);

    private void ShowPlayButton(bool show)
    {
        if (ShowArt)
        {
            ArtImage.Opacity = show ? 0 : 1;
            ArtPlaceholderIcon.Opacity = show ? 0 : 0.6;
        }
        else
        {
            TrackNumberText.Opacity = show ? 0 : 0.7;
        }
        AnimatePlayButton(show);
    }

    // The page that built the list decides what playing a song means, through the entry's command.
    private void OnPlayClick(object sender, RoutedEventArgs e) => entry?.PlayCommand?.Execute(null);

    private void AnimatePlayButton(bool show)
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(140));
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase
        {
            EasingMode = show
                ? Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
                : Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn
        };
        var targetScale = show ? 1.0 : 0.5;
        var targetOpacity = show ? 1.0 : 0.0;

        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        AddAnimation(sb, RowPlayButton, "Opacity", targetOpacity, duration, ease);
        AddAnimation(sb, RowPlayScale, "ScaleX", targetScale, duration, ease);
        AddAnimation(sb, RowPlayScale, "ScaleY", targetScale, duration, ease);
        sb.Begin();
    }

    private static void AddAnimation(
        Microsoft.UI.Xaml.Media.Animation.Storyboard sb,
        DependencyObject target,
        string property,
        double to,
        Duration duration,
        Microsoft.UI.Xaml.Media.Animation.EasingFunctionBase ease)
    {
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = to,
            Duration = duration,
            EasingFunction = ease,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, target);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    private void OnArtistClick(object sender, RoutedEventArgs e)
    {
        if (entry is not null) ArtistRequested?.Invoke(this, entry);
    }

    private void OnAlbumClick(object sender, RoutedEventArgs e)
    {
        if (entry is not null) AlbumRequested?.Invoke(this, entry);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        int target = 0;
        foreach (double breakpoint in Breakpoints)
        {
            if (e.NewSize.Width >= breakpoint) target++;
        }
        if (target == level) return;
        level = target;
        ApplyLevel(target);
    }

    private void ApplyLevel(int target)
    {
        bool showAlbum = ShowAlbum && target >= 2;
        ArtistColumn.Width = target >= 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        AlbumColumn.Width = showAlbum ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        GenreColumn.Width = target >= 3 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ArtistButton.Visibility = target >= 1 ? Visibility.Visible : Visibility.Collapsed;
        AlbumButton.Visibility = showAlbum ? Visibility.Visible : Visibility.Collapsed;
        GenreText.Visibility = target >= 3 ? Visibility.Visible : Visibility.Collapsed;
    }
}