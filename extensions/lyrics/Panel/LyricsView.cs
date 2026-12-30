using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Rise.Lyrics;

/// <summary>What the panel needs from the player and from the extension around it.</summary>
internal interface ILyricsPanelHost
{
    /// <summary>Where the lyrics are in the song now, with the user's timing offset counted in.</summary>
    (double PositionMs, int Line, bool IsPlaying) Now { get; }

    bool IsPlaying => Now.IsPlaying;

    /// <summary>Sets the rows that <see cref="Now"/> names one of. It is -1 before the first, and for lyrics without times.</summary>
    void ShowLines(IReadOnlyList<LyricRow> rows);

    /// <summary>The beat of the music: to listen for it or not, and how strong it is so many milliseconds after it was last asked.</summary>
    (Action<bool> Listen, Func<double, double> Next) Beat { get; }

    LyricsSettings Settings { get; }

    /// <summary>Plays from a lyric time, undoing the timing offset so that line is the one that shows.</summary>
    void SeekTo(long lyricMs);

    /// <summary>Changes one of the settings, by its name in JSON.</summary>
    void ChangeSetting(string name, JsonNode value);

    void SearchAgain();

    /// <summary>Opens the player's page for someone a song credits.</summary>
    void ShowPerson(string name);

    /// <summary>Opens the player's settings at the lyrics options, which has more than the Customise menu.</summary>
    void ShowSettings();

    /// <summary>Gives the sidebar a column of its own beside the content, or lays it over the content again.</summary>
    void TogglePin();

    void Close();
}

/// <summary>
/// The synced lyrics panel, built in code so the extension needs no XAML compilation. The current line sits at the
/// top, with the ones to come below it, fainter the further off they are. Everything that moves is drawn by Windows' compositor: the panel only
/// wakes when a word or line starts, and paused, hidden or closed, nothing runs.
/// </summary>
internal sealed partial class LyricsView
{
    // How far down the current line sits. The player already keeps the panel clear of the window's own buttons.
    private const double TopRoom = 8;
    private static readonly TimeSpan ScrollTime = TimeSpan.FromMilliseconds(620);
    // The panel looks again at least this often, and never sooner than the screen could show.
    private const double LongestWaitMs = 1000;
    private const double ShortestWaitMs = 8;
    private const int TrailingRows = 9;
    // How far past the edges of the panel rows are kept ready.
    private const double RowsReadyWithin = 240;
    private static readonly TimeSpan BrowsingLasts = TimeSpan.FromSeconds(4);

    private readonly ILyricsPanelHost host;
    // How strong the beat of the music was when it was last drawn, 0 to 1.
    private double beat;
    private readonly UISettings system = new();
    private readonly DispatcherQueueTimer browsingTimer;
    private readonly DispatcherQueueTimer wake;

    private LyricsState state = LyricsState.Empty;
    private readonly List<LyricSlot> rows = [];
    private LyricStyle? style;
    private int current = -1;
    private bool isOpen;
    private bool isBrowsing;
    private bool isDrawing;
    private XamlRoot? watchedRoot;
    private long lastDraw;

    // The scroll the panel is making itself. Null while it rests.
    private int? scrollId;

    internal LyricsView(ILyricsPanelHost host)
    {
        this.host = host;
        browsingTimer = Root.DispatcherQueue.CreateTimer();
        browsingTimer.Interval = BrowsingLasts;
        browsingTimer.IsRepeating = false;
        browsingTimer.Tick += (_, _) => SetBrowsing(false);

        wake = Root.DispatcherQueue.CreateTimer();
        wake.IsRepeating = false;
        wake.Tick += (_, _) => Draw();

        BuildLayout();
        // A mouse wheel goes straight to the compositor, and shows here as the state of the scroll.
        scroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => Browse()), handledEventsToo: true);
        scroll.StateChanged += (_, _) =>
        {
            if (scroll.State is ScrollingInteractionState.Interaction or ScrollingInteractionState.Inertia) Browse();
        };
        scroll.ScrollAnimationStarting += OnScrollStarting;
        scroll.ScrollCompleted += (_, e) =>
        {
            if (e.CorrelationId != scrollId) return;
            scrollId = null;
            FillRows();
        };
        scroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) Browse();
        }), handledEventsToo: true);
        scroll.ViewChanged += (_, _) =>
        {
            PointJumpButton();
            FillRows();
        };
        scroll.SizeChanged += (_, _) => FitToHeight();
        stack.SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Width != e.NewSize.Width) MeasureRows();
            KeepCurrentInPlace();
            FillRows();
        };

        Root.Loaded += (_, _) =>
        {
            WatchVisibility(Root.XamlRoot);
            // WinUI stops raising it once the panel has moved between the player and the hub, until it is attached again.
            Root.ActualThemeChanged -= OnThemeChanged;
            Root.ActualThemeChanged += OnThemeChanged;
            // The theme is only known here.
            if (isOpen) Rebuild(isEntrance: false);
        };
        Root.Unloaded += (_, _) =>
        {
            // Moved between the player and the hub, the panel can leave its old place after it has loaded in the new one.
            if (Root.IsLoaded) return;
            WatchVisibility(null);
            UpdateDrawing();
            // They are made again once the panel is back. Until then nothing of theirs should be left with the compositor.
            foreach (var row in rows) row.Empty();
        };
    }

    private void OnThemeChanged(FrameworkElement sender, object args) => Rebuild(isEntrance: false);

    /// <summary>A plain Grid, not a class of the extension's own, so WinUI can find its XAML metadata.</summary>
    internal Grid Root { get; } = new() { Background = new SolidColorBrush(Colors.Transparent) };

    internal void Show(LyricsState newState)
    {
        state = newState;
        if (isOpen) Rebuild(isEntrance: true);
    }

    /// <summary>Adds the song's credits under the lyrics already showing, without moving them.</summary>
    internal void AddPeople(LyricsState newState)
    {
        state = newState;
        if (isOpen && style is { } look) FillCredits(look);
    }

    internal void ApplySettings()
    {
        if (isOpen) Rebuild(isEntrance: false);
    }

    internal void SetOpen(bool open)
    {
        isOpen = open;
        if (open) Rebuild(isEntrance: true);
        else UpdateDrawing();
    }

    /// <summary>The player reported where it is, or that it started or stopped.</summary>
    internal void OnPlaybackChanged()
    {
        if (!isOpen) return;
        Draw();
        UpdateDrawing();
    }

    private bool IsTimed => rows.Count > 0 && rows[0].Row.IsTimed;

    private bool CanAnimate => system.AnimationsEnabled;

    private void Rebuild(bool isEntrance)
    {
        style = CreateStyle(host.Settings);
        ApplyColours(style);
        foreach (var row in rows) row.Empty();
        rows.Clear();
        stack.Children.Clear();
        stack.Spacing = host.Settings.LineSpacing;
        current = -1;
        SetBrowsing(false);
        ShowState();

        foreach (var row in state.Rows)
        {
            var look = style;
            var slot = new LyricSlot(row, () => CreateRow(row, look));
            rows.Add(slot);
            stack.Children.Add(slot.Element);
        }
        host.ShowLines(state.Rows);
        MeasureRows();
        stack.Children.Add(credits);
        FillCredits(style);
        FitToHeight();
        Draw();
        if (isEntrance) Enter();
        UpdateDrawing();
    }

    private LyricRowView CreateRow(LyricRow row, LyricStyle look)
    {
        LyricRowView view = row.Kind == LyricRowKind.Interlude ? new LyricInterludeView(row, look)
            : row.Words.Count > 0 && look.WordSync ? new LyricWordsView(row, look)
            : new LyricLineView(row, look);
        if (view.Element is Button button)
        {
            button.Click += (_, _) => PlayFrom(row);
            button.GotFocus += (_, _) =>
            {
                if (button.FocusState == FocusState.Keyboard) Browse();
            };
        }
        return view;
    }

    // Gives the rows that are not made the height they will have.
    private void MeasureRows()
    {
        if (style is not { } look || rows.Count == 0) return;
        var width = stack.ActualWidth;
        if (width <= 0) return;
        var ruler = LyricLineView.CreateBlock(rows[0].Row, look);
        foreach (var row in rows) row.Measure(ruler, look, width);
    }

    // Makes the rows that can be seen, or soon will be, and lets go of the others.
    private void FillRows()
    {
        if (rows.Count == 0) return;
        var height = scroll.ActualHeight;
        if (!isOpen || height <= 0 || rows.Exists(static row => double.IsNaN(row.Height))) return;
        var (from, to) = (scroll.VerticalOffset, scroll.VerticalOffset);
        // On its way to the current line, everything up to there comes past.
        if (IsTimed && !isBrowsing && current >= 0)
        {
            var target = 0.0;
            for (var i = 0; i < current; i++) target += rows[i].Height + stack.Spacing;
            (from, to) = (Math.Min(from, target), Math.Max(to, target));
        }
        from -= RowsReadyWithin;
        to += height + RowsReadyWithin;
        var top = stack.Padding.Top;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var bottom = top + row.Height;
            // The current line is followed whether it is on screen or not, with the one before still fading.
            var isNear = current >= 0 && i >= current - 1 && i <= current + 2;
            if (isNear || (bottom >= from && top <= to)) row.Fill();
            else if (row.View is { HasFocus: false }) row.Empty();
            top = bottom + stack.Spacing;
        }
    }

    private LyricStyle CreateStyle(LyricsSettings settings)
    {
        var text = Brush("TextFillColorPrimaryBrush") ?? new SolidColorBrush(Colors.White);
        var textColour = (text as SolidColorBrush)?.Color ?? Colors.White;
        var waiting = new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(textColour.A * 0.4), textColour.R, textColour.G, textColour.B));
        return new LyricStyle(
            FontNamed(settings.FontFamily),
            settings.FontSize,
            new Windows.UI.Text.FontWeight(settings.Weight),
            settings.TextAlignment switch
            {
                "Center" => HorizontalAlignment.Center,
                "Right" => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Left,
            },
            settings.WordSync,
            settings.FadeInactiveLines,
            CanAnimate,
            text,
            waiting,
            new SolidColorBrush(AccentColour()));
    }

    private static FontFamily? FontNamed(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try
        {
            return new FontFamily(name);
        }
        catch (Exception ex)
        {
            // WinUI turns down a malformed name with several kinds of exception. The default font stands in.
            Debug.WriteLine($"Lyrics font '{name}' rejected: {ex.Message}");
            return null;
        }
    }

    private Brush? Brush(string key) => LyricsThemeBrushes.Find(Root, key);

    private Windows.UI.Color AccentColour() => (Brush("AccentTextFillColorPrimaryBrush") as SolidColorBrush)?.Color ?? Colors.DodgerBlue;

    // Drawing runs only while there is something to see moving.
    private void UpdateDrawing()
    {
        var isVisible = isOpen && Root.IsLoaded && watchedRoot is { IsHostVisible: true };
        // Only the dots of an interlude move with the beat.
        var hasDots = current >= 0 && current < rows.Count && rows[current].Row.Kind == LyricRowKind.Interlude;
        var shouldDraw = isVisible && IsTimed && (host.IsPlaying || (hasDots && beat > 0.01));
        host.Beat.Listen(isVisible && hasDots && host.IsPlaying && CanAnimate);
        if (shouldDraw == isDrawing) return;
        isDrawing = shouldDraw;
        if (shouldDraw) Draw();
        else wake.Stop();
    }

    private void WatchVisibility(XamlRoot? xamlRoot)
    {
        if (watchedRoot is not null) watchedRoot.Changed -= OnXamlRootChanged;
        watchedRoot = xamlRoot;
        if (watchedRoot is not null) watchedRoot.Changed += OnXamlRootChanged;
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateDrawing();

    // Draws the song's present moment, and sets the panel to wake when the next word or line starts.
    private void Draw()
    {
        if (!IsTimed) return;
        var now = Stopwatch.GetTimestamp();
        // A step after a stall moves things on as far as a slow one would, not all at once.
        var elapsedMs = Math.Min(100, Stopwatch.GetElapsedTime(lastDraw, now).TotalMilliseconds);
        lastDraw = now;
        var (position, active, isPlaying) = host.Now;
        beat = host.Beat.Next(elapsedMs);
        if (active != current)
        {
            MoveTo(active);
            // New colours made the rows afresh, and drew them.
            if (active != current) return;
            UpdateDrawing();
        }
        var next = current >= 0 ? rows[current].Fill().Update(position, beat, isPlaying) : double.PositiveInfinity;
        if (current + 1 < rows.Count) next = Math.Min(next, rows[current + 1].Row.StartMs);
        if (!isDrawing) return;
        if (!isPlaying) UpdateDrawing();
        if (!isDrawing) return;
        wake.Stop();
        wake.Interval = TimeSpan.FromMilliseconds(Math.Clamp(next - position, ShortestWaitMs, LongestWaitMs));
        wake.Start();
    }

    private void MoveTo(int active)
    {
        // The player's accent follows the album art, which can arrive after the lyrics do.
        if (style is not null && style.Sung.Color != AccentColour())
        {
            Rebuild(isEntrance: false);
            return;
        }
        var isNextLine = current >= 0 && active == current + 1;
        if (current >= 0) rows[current].View?.Leave();
        current = active;
        // A line that was just sung keeps its colour as it fades out past the top.
        if (!isNextLine || isBrowsing || !host.Settings.FadeInactiveLines) RestRows();
        PlaceRows();
        FillRows();
        if (isBrowsing) return;
        StartScroll();
        if (!isNextLine) return;
        for (var i = 1; i <= TrailingRows && current + i < rows.Count; i++) rows[current + i].View?.Trail(i);
    }

    private void RestRows()
    {
        for (var i = 0; i < rows.Count; i++)
            if (i != current) rows[i].View?.Rest();
    }

    private void PlaceRows()
    {
        for (var i = 0; i < rows.Count; i++) rows[i].Place(current < 0 ? null : i - current, isBrowsing);
    }

    private void Enter()
    {
        var first = Math.Max(0, current - 2);
        for (var i = first; i < rows.Count && i < first + 12; i++) rows[i].Fill().Enter(i - first);
    }

    private void PlayFrom(LyricRow row)
    {
        host.SeekTo(row.StartMs);
        SetBrowsing(false);
        OnPlaybackChanged();
    }

    // Room above and below, so the first and last lines can reach the current line's place too.
    private void FitToHeight()
    {
        var height = scroll.ActualHeight;
        stack.Padding = IsTimed ? new Thickness(0, TopRoom, 0, height * 0.8) : new Thickness(0, 44, 0, 24);
        KeepCurrentInPlace();
    }

    private double ScrollTarget() =>
        current < 0 || current >= rows.Count ? 0 : Math.Max(0, rows[current].Element.ActualOffset.Y - TopRoom);

    // A change of size moves the lines, and the current one goes straight back to its place.
    private void KeepCurrentInPlace()
    {
        if (!IsTimed || isBrowsing) return;
        ScrollToCurrent(isAnimated: scrollId is not null);
    }

    private void StartScroll() => ScrollToCurrent(isAnimated: CanAnimate && Root.IsLoaded);

    private void ScrollToCurrent(bool isAnimated)
    {
        var target = ScrollTarget();
        if (scrollId is null && Math.Abs(scroll.VerticalOffset - target) < 0.5) return;
        var id = scroll.ScrollTo(0, target, new ScrollingScrollOptions(
            isAnimated ? ScrollingAnimationMode.Enabled : ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
        scrollId = isAnimated ? id : null;
    }

    // Sets off at once and settles gently, without passing the line.
    private static void OnScrollStarting(ScrollView sender, ScrollingScrollAnimationStartingEventArgs args)
    {
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var glide = compositor.CreateVector3KeyFrameAnimation();
        glide.InsertKeyFrame(1, new Vector3(args.EndPosition, 0), compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.5f), new Vector2(0.2f, 1)));
        glide.Duration = ScrollTime;
        args.Animation = glide;
    }

    // Reading ahead or back: the panel stops following the song until it is left alone or asked to go back.
    private void Browse()
    {
        if (!IsTimed) return;
        SetBrowsing(true);
        browsingTimer.Stop();
        browsingTimer.Start();
    }

    private void SetBrowsing(bool browsing)
    {
        browsingTimer.Stop();
        if (isBrowsing == browsing) return;
        isBrowsing = browsing;
        if (browsing) RestRows();
        PlaceRows();
        ShowJumpButton(browsing && current >= 0);
        if (browsing) scrollId = null;
        else StartScroll();
        FillRows();
    }

    private static void Copy(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private string AllText() => string.Join(Environment.NewLine, state.Rows.Where(row => row.Kind == LyricRowKind.Line).Select(row => row.Text));
}
