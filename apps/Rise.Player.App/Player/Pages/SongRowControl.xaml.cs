using System;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;
using Rise.App.Player.Helpers;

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
    /// <summary>The pointer has come to rest on a song, which may be about to be played.</summary>
    internal static event Action<LibraryHubEntry>? Considered;
    // Longer than it takes to move across a row.
    private static readonly TimeSpan RestTime = TimeSpan.FromMilliseconds(200);

    public SongRowControl()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        Loaded += (_, _) =>
        {
            Look.Current.PropertyChanged -= OnLookChanged;
            Look.Current.PropertyChanged += OnLookChanged;
            ApplyLook();
            if (container is not null)
            {
                container.GotFocus -= OnRowGotFocus;
                container.GotFocus += OnRowGotFocus;
            }
            PlayingSong.Changed -= ShowPlaying;
            PlayingSong.Changed += ShowPlaying;
            ShowPlaying();
        };
        Unloaded += (_, _) =>
        {
            Look.Current.PropertyChanged -= OnLookChanged;
            if (container is not null) container.GotFocus -= OnRowGotFocus;
            PlayingSong.Changed -= ShowPlaying;
        };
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
        if (d is SongRowControl row) row.PlaceArt();
    }

    private bool HasArt => ShowArt && Look.Current.RowCovers;

    private void PlaceArt()
    {
        var show = HasArt;
        ArtSlot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        IndicatorColumn.Width = show ? new GridLength(32) : new GridLength(0);
        PlacePlayButton();
        if (entry is not null) _ = LoadArtAsync(entry);
    }

    private void OnLookChanged(object? sender, PropertyChangedEventArgs e) => ApplyLook();

    // Only what differs from last time is touched, as every row does this each time its page is shown.
    private void ApplyLook()
    {
        var look = Look.Current;
        if (ArtSlot.CornerRadius != look.RowCoverCorners) ArtSlot.CornerRadius = look.RowCoverCorners;
        if (ShowArt && (ArtSlot.Visibility == Visibility.Visible) != look.RowCovers) PlaceArt();
        if (level >= 0) ApplyLevel(level);
        FindContainer();
        if (container is null) return;
        if (look.RowHeight is { } height) container.MinHeight = height;
        else container.ClearValue(MinHeightProperty);
    }

    private ListViewItem? container;

    // A row can be shown again in another container.
    private void FindContainer()
    {
        var found = VisualTreeHelpers.FindAncestor<ListViewItem>(this);
        if (ReferenceEquals(found, container)) return;
        if (container is not null) container.GotFocus -= OnRowGotFocus;
        container = found;
    }

    public LibraryHubEntry? Entry
    {
        get => entry;
        set
        {
            // A row that is given another song may have moved away from under the pointer.
            if (isHovered && !ReferenceEquals(entry, value)) SetHovered(false);
            entry = value;
            MoveColumn.Width = value?.MoveCommand is null ? new GridLength(0) : MoveWidth;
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
        if (row.PlayingMark is not null) row.PlayingMark.Fill = brush;
        row.ColourButtons();
        row.DurationText.Foreground = brush;
        row.GenreText.Foreground = brush;
        row.YearText.Foreground = brush;
        row.ArtistLabel.Foreground = brush;
        row.AlbumLabel.Foreground = brush;
    }

    private void UpdateText()
    {
        if (entry is null) return;
        TrackNumberText.Text = entry.TrackNumberText;
        TitleText.Text = entry.Title;
        SourceLogo.Source = entry.Source;
        SourceLogo.InLibrary = entry.InLibrary;
        ArtistLabel.Text = entry.Artist;
        AlbumLabel.Text = entry.Album;
        GenreText.Text = entry.Genre;
        YearText.Text = entry.YearText;
        DurationText.Text = entry.LengthText;
        ShowPlaying();
        _ = LoadArtAsync(entry);
    }

    // The cover is 28 pixels wide. Songs of one album share its picture.
    private const int ArtDecodeSize = 32;

    private async System.Threading.Tasks.Task LoadArtAsync(LibraryHubEntry source)
    {
        ArtImage.Source = null;
        ShowPlaceholder(HasArt);
        if (!HasArt) return;
        var isOnline = Uri.TryCreate(source.ArtworkUrl, UriKind.Absolute, out var remoteArt);
        if (!isOnline || !LibraryHubController.HasBitmap(remoteArt!, ArtDecodeSize))
        {
            await LibraryHubController.WaitForCoverAsync();
            if (!ReferenceEquals(entry, source)) return;
        }
        var uri = isOnline
            ? remoteArt
            : source.Paths.Count == 0
                ? null
                : await AlbumCardArtwork.LoadForPathAsync(source.Paths[0], PlayerSettingsStore.Instance.CacheAlbumArt);
        if (uri is null || !ReferenceEquals(entry, source)) return;
        var picture = LibraryHubController.ToBitmap(uri, ArtDecodeSize);
        ArtImage.Source = picture;
        ShowPlaceholder(false);
        if (picture.PixelWidth > 0) return;
        LibraryHubController.WhenFailed(picture, this, static (row, failed) =>
        {
            if (ReferenceEquals(row.ArtImage.Source, failed)) row.ShowPlaceholder(true);
        });
    }

    // An icon keeps what it was drawn from for as long as it has a glyph, seen or not.
    private void ShowPlaceholder(bool isShown) =>
        ArtPlaceholderIcon.Glyph = !isShown ? "" : entry?.IsVideo == true ? VideoPlaceholderGlyph : MusicPlaceholderGlyph;

    // Screenbox nudges the row on press through RootGridTranslateTransform.
    private void OnRowPointerPressed(object sender, PointerRoutedEventArgs e) => RootGridTranslateTransform.Y = 1;

    private void OnRowPointerReleased(object sender, PointerRoutedEventArgs e) => RootGridTranslateTransform.Y = 0;

    private bool isHovered;

    // Hovering animates in the play button (zoom + fade), replacing either the art or the track number, and the move
    // buttons of a list that can be reordered.
    private async void OnRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SetHovered(true);
        var considered = entry;
        await System.Threading.Tasks.Task.Delay(RestTime);
        if (isHovered && considered is not null && ReferenceEquals(entry, considered)) Considered?.Invoke(considered);
    }

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e) => SetHovered(false);

    private void SetHovered(bool show)
    {
        isHovered = show;
        if (HasArt)
        {
            ArtImage.Opacity = show ? 0 : 1;
            ArtPlaceholderIcon.Opacity = show ? 0 : 0.6;
        }
        ShowNumber();
        if (!show && RowPlayButton is null) return;
        MakeButtons();
        if (show && entry?.MoveCommand is not null && MoveButtons is null)
        {
            FindName(nameof(MoveButtons));
            ColourButtons();
        }
        ShowWhatCanMove();
        AnimateButtons(show);
    }

    // The keyboard goes from the row to its buttons, so they have to be there before it does.
    private void OnRowGotFocus(object sender, RoutedEventArgs e) => MakeButtons();

    private void MakeButtons()
    {
        if (RowPlayButton is null)
        {
            FindName(nameof(RowPlayButton));
            PlacePlayButton();
            ColourButtons();
        }
        if (ArtistButton is null && ArtistSlot.Visibility == Visibility.Visible)
        {
            FindName(nameof(ArtistButton));
            TakePlace(ArtistLink!, ArtistSlot, ArtistText);
        }
        if (AlbumButton is null && AlbumSlot.Visibility == Visibility.Visible)
        {
            FindName(nameof(AlbumButton));
            TakePlace(AlbumLink!, AlbumSlot, AlbumText);
        }
    }

    // A link looks just like the plain text that was in its place.
    private void TakePlace(TextBlock link, Border slot, TextBlock text)
    {
        link.Text = text.Text;
        if (TextBrush is { } brush) link.Foreground = brush;
        slot.Visibility = Visibility.Collapsed;
        text.Text = "";
    }

    private TextBlock ArtistLabel => ArtistLink ?? ArtistText;

    private TextBlock AlbumLabel => AlbumLink ?? AlbumText;

    private bool isPlayingSong;

    // The song that plays has moving bars where its number would be, and its title stands out.
    private void ShowPlaying()
    {
        var isIt = entry is not null && PlayingSong.Is(entry);
        if (isIt && PlayingMark is null)
        {
            FindName(nameof(PlayingMark));
            if (TextBrush is { } brush) PlayingMark!.Fill = brush;
        }
        if (PlayingMark is not null)
        {
            PlayingMark.Visibility = isIt.ToVisibility();
            PlayingMark.IsRunning = isIt && PlayingSong.IsPlaying;
        }
        if (isIt == isPlayingSong) return;
        isPlayingSong = isIt;
        TitleText.FontWeight = isIt ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        AutomationProperties.SetItemStatus(this, isIt ? Strings.Get("MediaRow_Playing") : "");
        ShowNumber();
    }

    // Without artwork the play button takes the place of the number or the bars while the row is hovered.
    private void ShowNumber()
    {
        var isCovered = isHovered && !HasArt;
        TrackNumberText.Opacity = isCovered || isPlayingSong ? 0 : 0.7;
        if (PlayingMark is not null) PlayingMark.Opacity = isCovered ? 0 : 1;
    }

    private void PlacePlayButton()
    {
        if (RowPlayButton is not null) Grid.SetColumn(RowPlayButton, HasArt ? 0 : 1);
    }

    private void ColourButtons()
    {
        if (TextBrush is not { } brush) return;
        if (RowPlayButton is not null) RowPlayButton.Foreground = brush;
        if (MoveButtons is null) return;
        MoveUpButton.Foreground = brush;
        MoveDownButton.Foreground = brush;
    }

    // The first song cannot go up, nor the last one down.
    private void ShowWhatCanMove()
    {
        if (MoveButtons is null) return;
        MoveButtons.IsHitTestVisible = isHovered;
        MoveUpButton.IsEnabled = entry?.MoveCommand?.CanExecute(-1) == true;
        MoveDownButton.IsEnabled = entry?.MoveCommand?.CanExecute(1) == true;
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e) => Move(-1);

    private void OnMoveDownClick(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int places)
    {
        entry?.MoveCommand?.Execute(places);
        ShowWhatCanMove();
    }

    // The page that built the list decides what playing a song means, through the entry's command.
    private void OnPlayClick(object sender, RoutedEventArgs e) => entry?.PlayCommand?.Execute(null);

    private void AnimateButtons(bool show)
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
        Button[] buttons = MoveButtons is null ? [RowPlayButton!] : [RowPlayButton!, MoveUpButton, MoveDownButton];
        foreach (var button in buttons)
        {
            AddAnimation(sb, button, "Opacity", targetOpacity, duration, ease);
            AddAnimation(sb, button.RenderTransform, "ScaleX", targetScale, duration, ease);
            AddAnimation(sb, button.RenderTransform, "ScaleY", targetScale, duration, ease);
        }
        sb.Play();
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
        var look = Look.Current;
        Show(ArtistColumn, (FrameworkElement?)ArtistButton ?? ArtistSlot, look.RowArtist && target >= 1, Shared);
        Show(AlbumColumn, (FrameworkElement?)AlbumButton ?? AlbumSlot, look.RowAlbum && ShowAlbum && target >= 2, Shared);
        Show(GenreColumn, GenreText, look.RowGenre && target >= 3, Shared);
        Show(YearColumn, YearText, look.RowYear && target >= 2, YearWidth);
        Show(LengthColumn, DurationText, look.RowLength, GridLength.Auto);
        LengthColumn.MinWidth = look.RowLength ? LeastLengthWidth : 0;
    }

    private const double LeastLengthWidth = 54;
    private static readonly GridLength MoveWidth = new(76);
    private static readonly GridLength Shared = new(1, GridUnitType.Star);
    private static readonly GridLength YearWidth = new(56);

    private static void Show(ColumnDefinition column, FrameworkElement content, bool isShown, GridLength width)
    {
        column.Width = isShown ? width : new GridLength(0);
        content.Visibility = isShown.ToVisibility();
    }
}