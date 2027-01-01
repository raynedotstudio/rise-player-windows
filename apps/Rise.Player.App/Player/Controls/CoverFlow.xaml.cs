using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;
using Windows.Foundation;
using Windows.System;
using Windows.UI.ViewManagement;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Rise.App.Player.Controls;

/// <summary>What a page's Cover Flow shows of its items, and what happens to them.</summary>
/// <param name="Cover">The picture of an item, which fills the cover.</param>
/// <param name="Caption">What is said below about the item in the middle.</param>
/// <param name="Aspect">How wide a cover is for its height.</param>
/// <param name="Load">Finds the picture of an item that has not had one yet.</param>
/// <param name="Menu">Shows the menu of an item, at a point of an element.</param>
/// <param name="Page">Makes the page of an item, to be shown below the covers.</param>
/// <param name="AreRound">Whether the covers are circles. They have the corners of albums otherwise.</param>
internal sealed record CoverFlowItems(DataTemplate Cover, DataTemplate Caption, double Aspect, Func<object, Task> Load,
    Action<object> Open, Action<object> Play, Action<object, UIElement, Point> Menu,
    Func<object, UserControl?>? Page = null, Func<bool>? AreRound = null);

/// <summary>
/// Covers standing in a row, the one in the middle facing the user and the rest turned towards it. However large the
/// library, there are only as many as can be seen. The eye is level with the floor they stand on, so that turned covers
/// stand on one line too, and what the floor mirrors is the picture of all of them upside down.
/// </summary>
public sealed partial class CoverFlow : UserControl
{
    // The covers' measures are shares of a cover's height or width.
    private const double Turned = 62 * Math.PI / 180;
    private const double EyeDistance = 3.2;
    private const double Behind = 0.44;
    private const double FirstGap = 0.74;
    private const double NextGap = 0.25;
    private const double MirrorShare = 0.24;
    private const float MirrorStrength = 0.32f;
    private const double WidestShare = 0.6;
    private const double LeastHeight = 72;
    private const double SpaceBelowMirror = 12;
    private const double LeastCaption = 84;
    private const double BarHeight = 20;
    private const double WidestBar = 420;
    private const double GroupHeight = 32;
    private const double SpaceAbove = 12;
    private const double PlayMargin = 12;
    // How far the edge of a circle is from the corner of the square around it, as a share of that.
    private const double CircleCorner = 0.146;
    private const double FocusGap = 6;

    // How fast the covers follow, as the frequency of a spring that never swings past its end.
    private const double Pull = 15;
    private const double PullOfFinger = 45;
    private const double DragShare = 0.4;
    private const double DragLeast = 6;
    private const double ThrowSeconds = 0.18;
    private const int PageOfCovers = 10;
    private const int WheelNotch = 120;
    private static readonly TimeSpan WheelRest = TimeSpan.FromMilliseconds(140);
    private static readonly TimeSpan FlightTime = TimeSpan.FromMilliseconds(250);
    // What the pictures beside the middle are loaded in, as few sizes as will do, so that they can be used again.
    private static readonly int[] SharpWidths = [320, 480, 640, 860];

    private static readonly UISettings System = new();

    private sealed class Slot
    {
        internal required Grid Root;
        internal required ContentPresenter Picture;
        internal required Image Sharp;
        internal required Visual Visual;
        internal int Index = -1;
        internal object? Item;
        internal int Depth = int.MinValue;
    }

    private readonly CoverFlowItems how;
    private readonly Dictionary<int, Slot> shown = [];
    private readonly Stack<Slot> spare = new();
    private readonly List<int> leaving = [];
    private readonly DispatcherQueueTimer wheelRest;
    private readonly DispatcherQueueTimer rest;
    private IReadOnlyList<object> items = [];
    private IReadOnlyList<(int First, string Name)> groups = [];
    private LibraryCardSize size = LibraryCardSize.Medium;
    private double bottomInset;

    // Where the covers are, where they are going, and how fast. All in covers from the first one.
    private double at;
    private double wanted;
    private double speed;
    private bool isMoving;
    private long lastFrame;
    private int current = -1;
    private int announced = -1;

    private double coverWidth;
    private double coverHeight;
    private double floor;
    private double captionHeight = LeastCaption;
    private int aside;

    private bool isPressed;
    private bool isDragged;
    private bool isOverMiddle;
    private Point pressedAt;
    private double pressedFrom;
    private double draggedSpeed;
    private double lastDragged;
    private long lastDrag;

    // Where the covers come from while they arrive from another view of the page, and since when they do.
    private IReadOnlyDictionary<object, Rect>? comingFrom;
    private UIElement? comingOn;
    private long arriveStart;
    private Point arriveAt;
    private double arrived = 1;

    // How tall the middle cover was before it was given another size, and how far it is on its way to that.
    private double growsFrom;
    private long growStart;

    private bool isResting = true;
    private SpriteVisual? mirror;
    private CompositionVisualSurface? mirrored;
    private CompositionSurfaceBrush? mirrorPicture;

    internal CoverFlow(CoverFlowItems how)
    {
        this.how = how;
        InitializeComponent();
        Caption.ContentTemplate = how.Caption;
        wheelRest = DispatcherQueue.CreateTimer();
        wheelRest.IsRepeating = false;
        wheelRest.Interval = WheelRest;
        wheelRest.OnTick(this, static flow => flow.GoTo(Math.Round(flow.wanted)));
        rest = DispatcherQueue.CreateTimer();
        rest.IsRepeating = false;
        rest.OnTick(this, static flow => flow.Rest());

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => Place();
        KeyDown += OnKeyDown;
        PointerWheelChanged += OnWheel;
        ContextRequested += OnContextRequested;
        Surface.Tapped += OnTapped;
        Surface.PointerPressed += OnPressed;
        Surface.PointerMoved += OnMoved;
        Surface.PointerReleased += OnReleased;
        Surface.PointerCaptureLost += OnReleased;
        PointerExited += (_, _) => SetOverMiddle(false);
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Wake());
    }

    /// <summary>How much of the end of the page something else covers.</summary>
    internal double BottomInset
    {
        get => bottomInset;
        set
        {
            if (Math.Abs(bottomInset - value) < 0.5) return;
            bottomInset = value;
            Place();
        }
    }

    internal LibraryCardSize Size
    {
        get => size;
        set
        {
            if (size == value) return;
            var canGrow = Motion.IsOn && !isResting && IsLoaded && coverHeight > 0 && comingFrom is null;
            StopGrowing();
            size = value;
            if (canGrow)
            {
                (growsFrom, growStart, Grown) = (coverHeight, Stopwatch.GetTimestamp(), 0);
                CompositionTarget.Rendering += OnGrowing;
            }
            Place();
            if (!canGrow) SharpenAll();
        }
    }

    /// <summary>How far the covers are on their way to their new size, from 0 to 1.</summary>
    internal double Grown { get; private set; } = 1;

    /// <summary>Raised before each step of that.</summary>
    internal event Action? Growing;

    /// <summary>The item in the middle, or the one on its way there.</summary>
    internal object? Current => Chosen is var index && index >= 0 ? items[index] : null;

    /// <summary>Raised when another item has come to the middle, which may only be passing.</summary>
    internal event Action? MiddleChanged;

    /// <summary>Raised when the covers have been let go of, as nobody sees them.</summary>
    internal event Action? Rested;

    internal bool IsMoving => isMoving || isDragged;

    internal bool IsAsleep => isResting;

    private bool IsRound => how.AreRound?.Invoke() == true;

    private CornerRadius Corners => IsRound ? new CornerRadius(coverWidth / 2) : Look.Current.PageCoverCorners;

    private int Chosen => items.Count == 0 ? -1 : Math.Clamp((int)Math.Round(wanted), 0, items.Count - 1);

    /// <summary>Shows other items, starting with the one at <paramref name="first"/>.</summary>
    internal void Show(IReadOnlyList<object> newItems, IReadOnlyList<(int First, string Name)> newGroups, int first)
    {
        StopArriving();
        StopGrowing();
        Clear();
        (items, groups) = (newItems, newGroups);
        wanted = at = Math.Clamp(first, 0, Math.Max(0, items.Count - 1));
        speed = 0;
        (current, announced) = (-1, -1);
        Bar.Maximum = Math.Max(0, items.Count - 1);
        Bar.Value = wanted;
        Bar.Visibility = (items.Count > 1).ToVisibility();
        GroupLine.Visibility = (groups.Count > 0).ToVisibility();
        Place();
    }

    /// <summary>Has the covers come from where they were in another view, given as places on an element around this.</summary>
    internal void ArriveFrom(IReadOnlyDictionary<object, Rect> places, UIElement on)
    {
        StopArriving();
        (comingFrom, comingOn, arriveStart, arrived) = (places, on, 0, 0);
        CompositionTarget.Rendering += OnArriving;
        FadeRest();
        Draw();
    }

    /// <summary>Where the covers are on an element around this.</summary>
    internal Dictionary<object, Rect> PlacesOn(UIElement on)
    {
        var places = new Dictionary<object, Rect>(ReferenceEqualityComparer.Instance);
        if (isResting || !IsLoaded) return places;
        var start = TransformToVisual(on).TransformPoint(default);
        foreach (var slot in shown.Values)
        {
            if (slot.Item is null || slot.Visual.Opacity <= 0) continue;
            var place = PlaceOf(slot.Index - at);
            var ((left, leftScale), (right, rightScale)) = (place.Edge(-coverWidth / 2), place.Edge(coverWidth / 2));
            var height = coverHeight * (leftScale + rightScale) / 2;
            places[slot.Item] = new Rect(start.X + left, start.Y + floor - height, Math.Max(1, right - left), height);
        }
        return places;
    }

    private void OnArriving(object? sender, object e)
    {
        if (isResting || coverWidth <= 0 || !IsLoaded) return;
        // It begins with the first frame that has the covers.
        if (arriveStart == 0)
        {
            arriveStart = Stopwatch.GetTimestamp();
            arriveAt = TransformToVisual(comingOn).TransformPoint(default);
        }
        arrived = CoverMoves.Ease(Stopwatch.GetElapsedTime(arriveStart) / CoverMoves.Time);
        if (arrived >= 1) StopArriving();
        FadeRest();
        Draw();
    }

    private void StopArriving()
    {
        if (comingFrom is null) return;
        CompositionTarget.Rendering -= OnArriving;
        (comingFrom, comingOn, arrived) = (null, null, 1);
        FadeRest();
    }

    private void OnGrowing(object? sender, object e)
    {
        Grown = isResting || !IsLoaded ? 1 : CoverMoves.Ease(Stopwatch.GetElapsedTime(growStart) / CoverMoves.Time);
        var isDone = Grown >= 1;
        if (isDone) StopGrowing();
        Growing?.Invoke();
        Place();
        if (isDone) SharpenAll();
    }

    private void StopGrowing()
    {
        CompositionTarget.Rendering -= OnGrowing;
        Grown = 1;
    }

    // What is not a cover comes in while they arrive.
    private void FadeRest()
    {
        Caption.Opacity = Bar.Opacity = GroupLine.Opacity = arrived;
        if (mirror is not null) mirror.Opacity = (float)arrived;
    }

    /// <summary>Has the item with this number in the middle at once.</summary>
    internal void JumpTo(int index)
    {
        if (items.Count == 0) return;
        wanted = at = Math.Clamp(index, 0, items.Count - 1);
        speed = 0;
        Bar.Value = wanted;
        Wake();
        Draw();
    }

    /// <summary>What the middle cover is shown with, for an animation that takes it to another page or back.</summary>
    internal UIElement? MiddleCover => Middle.Visibility == Visibility.Visible && MiddlePicture.Source is not null ? Middle : null;

    /// <summary>Leaves the middle empty while its cover is on its way back there from another page.</summary>
    internal async void AwaitMiddle()
    {
        if (!shown.TryGetValue(current, out var slot)) return;
        slot.Visual.Opacity = 0;
        await Task.Delay(FlightTime);
        Draw();
    }

    /// <summary>Shows the pictures again of items that have had others.</summary>
    internal void RefreshPictures()
    {
        foreach (var slot in shown.Values) Sharpen(slot);
        ShowMiddle();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RestingList.CoveredChanged -= OnCoveredChanged;
        RestingList.CoveredChanged += OnCoveredChanged;
        // Up to the edges of the window, past the margins of the page.
        DependencyObject? around = this;
        while (around is not null and not Grid { Name: "HubContentHost" }) around = VisualTreeHelper.GetParent(around);
        var side = around is Grid host ? host.Padding.Left : 0;
        Margin = new Thickness(-side, 0, -side, 0);
        Wake();
        Place();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) return;
        RestingList.CoveredChanged -= OnCoveredChanged;
        StopMoving();
        RestSoon();
    }

    private void OnCoveredChanged()
    {
        if (RestingList.IsCovered(this)) RestSoon();
        else Wake();
    }

    // The covers take memory, and a page is kept when it is left.
    private void RestSoon()
    {
        if (!PerformancePlan.Current.RestsLists) return;
        rest.Interval = PerformancePlan.Current.ListRestDelay;
        rest.Start();
    }

    private void Rest()
    {
        if (IsLoaded && Visibility == Visibility.Visible && !RestingList.IsCovered(this)) return;
        isResting = true;
        StopArriving();
        StopMoving();
        Clear();
        Stage.Children.Clear();
        spare.Clear();
        Rested?.Invoke();
        MemoryTrimmer.TrimSoon();
    }

    private void Wake()
    {
        if (Visibility == Visibility.Collapsed)
        {
            // The page has another view now.
            if (!isResting) Rest();
            return;
        }
        if (!IsLoaded || RestingList.IsCovered(this)) return;
        rest.Stop();
        if (!isResting) return;
        isResting = false;
        Draw();
        MiddleChanged?.Invoke();
    }

    // Lets go of every cover.
    private void Clear()
    {
        leaving.AddRange(shown.Keys);
        foreach (var index in leaving) LetGo(index);
        leaving.Clear();
        (Middle.Visibility, MiddlePicture.Source) = (Visibility.Collapsed, null);
        SetOverMiddle(false);
    }

    private void Place()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var room = ActualHeight - bottomInset;
        var above = groups.Count > 0 ? GroupHeight : SpaceAbove;
        var rows = above + SpaceBelowMirror + captionHeight + BarHeight;
        var most = size switch { LibraryCardSize.Small => 260, LibraryCardSize.Medium => 380, _ => 560 };
        // A wide picture is as large as a square one when it covers about as much of the page.
        coverHeight = Math.Min(most / Math.Sqrt(how.Aspect), Math.Min((room - rows) / (1 + MirrorShare), ActualWidth * WidestShare / how.Aspect));
        coverHeight = Math.Round(Math.Max(LeastHeight, coverHeight));
        // Whole pixels would have it shake on its way.
        if (Grown < 1) coverHeight = growsFrom + (coverHeight - growsFrom) * Grown;
        coverWidth = Whole(coverHeight * how.Aspect);
        var top = Whole(Math.Max(0, (room - rows - coverHeight * (1 + MirrorShare)) * 0.4) + above);
        floor = top + coverHeight;
        aside = (int)Math.Ceiling(Math.Max(0, ActualWidth / 2 + coverWidth * NextGap - coverWidth * FirstGap) / (coverWidth * NextGap)) + 1;

        Stage.Clip = new RectangleGeometry { Rect = new Rect(0, 0, ActualWidth, ActualHeight) };
        foreach (var slot in shown.Values) Fit(slot);
        foreach (var slot in spare) Fit(slot);

        var left = Whole((ActualWidth - coverWidth) / 2);
        Middle.Margin = new Thickness(left, top, 0, 0);
        (Middle.Width, Middle.Height, Middle.CornerRadius) = (coverWidth, coverHeight, Corners);
        var playMargin = IsRound ? Math.Round(coverWidth * CircleCorner) : PlayMargin;
        PlayButton.Margin = new Thickness(left + coverWidth - PlayButton.Width - playMargin, floor - PlayButton.Height - playMargin, 0, 0);
        FocusVisualMargin = new Thickness(left - FocusGap, top - FocusGap, ActualWidth - left - coverWidth - FocusGap, ActualHeight - floor - FocusGap);
        GroupLine.Margin = new Thickness(24, top - GroupHeight, 24, 0);
        var below = floor + Math.Round(coverHeight * MirrorShare) + SpaceBelowMirror;
        Caption.Margin = new Thickness(24, below, 24, 0);
        Caption.MaxWidth = Math.Max(0, Math.Min(ActualWidth - 48, 640));
        Bar.Margin = new Thickness(24, below + captionHeight, 24, 0);
        Bar.Width = Math.Max(0, Math.Min(ActualWidth - 48, WidestBar));
        PlaceMirror();
        if (!isResting) Draw();
    }

    private double Whole(double length) => Grown < 1 ? length : Math.Round(length);

    private void Fit(Slot slot) =>
        (slot.Root.Width, slot.Root.Height, slot.Root.CornerRadius) = (coverWidth, coverHeight, Corners);

    private void PlaceMirror()
    {
        if (!System.AdvancedEffectsEnabled) return;
        var length = (float)Math.Round(coverHeight * MirrorShare);
        var area = new Vector2((float)ActualWidth, length);
        if (mirror is null)
        {
            var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
            mirrored = compositor.CreateVisualSurface();
            mirrored.SourceVisual = ElementCompositionPreview.GetElementVisual(Stage);
            mirrorPicture = compositor.CreateSurfaceBrush(mirrored);
            mirrorPicture.Stretch = CompositionStretch.Fill;
            var fade = compositor.CreateLinearGradientBrush();
            (fade.StartPoint, fade.EndPoint) = (Vector2.Zero, Vector2.UnitY);
            fade.ColorStops.Add(compositor.CreateColorGradientStop(0, ColorHelper.FromArgb((byte)(255 * MirrorStrength), 0, 0, 0)));
            fade.ColorStops.Add(compositor.CreateColorGradientStop(0.5f, ColorHelper.FromArgb((byte)(255 * MirrorStrength * 0.32f), 0, 0, 0)));
            fade.ColorStops.Add(compositor.CreateColorGradientStop(1, Colors.Transparent));
            var masked = compositor.CreateMaskBrush();
            (masked.Source, masked.Mask) = (mirrorPicture, fade);
            mirror = compositor.CreateSpriteVisual();
            mirror.Brush = masked;
            ElementCompositionPreview.SetElementChildVisual(Mirror, mirror);
        }
        mirrored!.SourceOffset = new Vector2(0, (float)floor - length);
        mirrored.SourceSize = area;
        mirrorPicture!.CenterPoint = area / 2;
        mirrorPicture.Scale = new Vector2(1, -1);
        mirror.Size = area;
        mirror.Offset = new Vector3(0, (float)floor + 1, 0);
    }

    // Goes there, which can be between two covers while a finger is on them.
    private void GoTo(double place, bool isBar = false)
    {
        if (items.Count == 0) return;
        wanted = Math.Clamp(place, 0, items.Count - 1);
        if (!isBar) Bar.Value = wanted;
        // Passing hundreds of covers would show none of them.
        var far = aside + 2;
        if (Math.Abs(wanted - at) > far) at = wanted - Math.Sign(wanted - at) * far;
        if (!Motion.IsOn)
        {
            (at, speed) = (wanted, 0);
            Draw();
            return;
        }
        if (isResting) (at, speed) = (wanted, 0);
        if (isMoving || isResting) return;
        isMoving = true;
        lastFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnFrame;
    }

    private void Step(int covers) => GoTo(Math.Round(wanted) + covers);

    private void StopMoving()
    {
        if (!isMoving) return;
        isMoving = false;
        CompositionTarget.Rendering -= OnFrame;
        if (isPressed) return;
        (at, speed) = (wanted = Math.Round(wanted), 0);
    }

    private void OnFrame(object? sender, object e)
    {
        // After a frame that took long, it goes on from where it was rather than leaping ahead.
        var seconds = Math.Min(Stopwatch.GetElapsedTime(lastFrame).TotalSeconds, 0.05);
        lastFrame = Stopwatch.GetTimestamp();
        var pull = isDragged ? PullOfFinger : Pull;
        var (off, left) = (at - wanted, Math.Exp(-pull * seconds));
        var turn = (speed + pull * off) * seconds;
        at = wanted + (off + turn) * left;
        speed = (speed - pull * turn) * left;
        if (Math.Abs(at - wanted) < 0.001 && Math.Abs(speed) < 0.02)
        {
            (at, speed) = (wanted, 0);
            if (isDragged) lastFrame = Stopwatch.GetTimestamp();
            else
            {
                isMoving = false;
                CompositionTarget.Rendering -= OnFrame;
            }
        }
        Draw();
    }

    private bool IsStill => !isMoving && !isDragged && comingFrom is null && Grown >= 1 && at == Math.Round(at);

    private void Draw()
    {
        if (isResting || coverWidth <= 0 || items.Count == 0) return;
        var nearest = Math.Clamp((int)Math.Round(at), 0, items.Count - 1);
        var (first, last) = (Math.Max(0, nearest - aside), Math.Min(items.Count - 1, nearest + aside));
        foreach (var index in shown.Keys)
            if (index < first || index > last) leaving.Add(index);
        foreach (var index in leaving) LetGo(index);
        leaving.Clear();
        for (var index = first; index <= last; index++)
        {
            if (!shown.TryGetValue(index, out var slot)) slot = Take(index);
            Turn(slot, index - at);
            var depth = -Math.Abs(index - nearest);
            if (slot.Depth != depth) Canvas.SetZIndex(slot.Root, slot.Depth = depth);
        }
        if (nearest != current)
        {
            current = nearest;
            ShowCaption();
            foreach (var slot in shown.Values) Sharpen(slot);
            MiddleChanged?.Invoke();
        }
        ShowMiddle();
    }

    // Puts a cover on its place on the floor, so many covers from the middle.
    private void Turn(Slot slot, double off)
    {
        var place = PlaceOf(off);
        var matrix = place.Matrix(coverWidth, coverHeight, floor);
        var isNew = false;
        if (comingFrom is not null)
        {
            isNew = !comingFrom.TryGetValue(slot.Item!, out var before);
            if (!isNew)
            {
                var from = Matrix4x4.CreateScale((float)(before.Width / coverWidth), (float)(before.Height / coverHeight), 1) *
                    Matrix4x4.CreateTranslation((float)(before.X - arriveAt.X), (float)(before.Y - arriveAt.Y), 0);
                matrix = Matrix4x4.Lerp(from, matrix, (float)arrived);
            }
        }
        slot.Visual.TransformMatrix = matrix;
        // The outermost come and go here, rather than all at once.
        var edge = Math.Min(place.Middle, ActualWidth - place.Middle) / (coverWidth * NextGap * 2);
        var opacity = Math.Clamp(edge + 0.5, 0, 1);
        // One that was seen before stays so, and goes where it can hardly be seen.
        if (comingFrom is not null) opacity = isNew ? opacity * arrived : 1 + (opacity - 1) * arrived;
        slot.Visual.Opacity = (float)opacity;
    }

    private readonly record struct CoverPlace(double Middle, double Sine, double Cosine, double Depth, double Eye)
    {
        internal Matrix4x4 Matrix(double width, double height, double floor)
        {
            // How far the left edge is from the eye. Going right along the cover adds its sine.
            var from = Eye - Depth + width / 2 * Sine;
            return new Matrix4x4(
                (float)((Eye * Cosine - Middle * Sine) / Eye), (float)(-floor * Sine / Eye), 0, (float)(-Sine / Eye),
                0, 1, 0, 0,
                0, 0, 1, 0,
                (float)((Middle * from - width / 2 * Cosine * Eye) / Eye), (float)((floor * from - height * Eye) / Eye), 0, (float)(from / Eye));
        }

        // Where on the screen a cover's edge is, and how tall it is there.
        internal (double X, double Scale) Edge(double along)
        {
            var scale = Eye / (Eye - Depth - along * Sine);
            return (Middle + along * Cosine * scale, scale);
        }
    }

    private CoverPlace PlaceOf(double off)
    {
        var near = Math.Min(Math.Abs(off), 1);
        var side = Math.Sign(off);
        var middle = ActualWidth / 2 + side * coverWidth * (near * FirstGap + Math.Max(0, Math.Abs(off) - 1) * NextGap);
        if (off == 0) middle = Whole((ActualWidth - coverWidth) / 2) + coverWidth / 2;
        // The outer edge of a cover is the one nearer to the user.
        var angle = side * near * Turned;
        return new CoverPlace(middle, Math.Sin(angle), Math.Cos(angle), -near * coverWidth * Behind, coverWidth * EyeDistance);
    }

    private Slot Take(int index)
    {
        if (!spare.TryPop(out var slot)) slot = Make();
        (slot.Index, slot.Item) = (index, items[index]);
        slot.Picture.Content = slot.Item;
        slot.Root.Visibility = Visibility.Visible;
        shown[index] = slot;
        Sharpen(slot);
        LoadPicture(slot, slot.Item);
        return slot;
    }

    private Slot Make()
    {
        var picture = new ContentPresenter { ContentTemplate = how.Cover, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var sharp = new Image { Stretch = Stretch.UniformToFill };
        var root = new Grid { Children = { picture, sharp } };
        var slot = new Slot { Root = root, Picture = picture, Sharp = sharp, Visual = ElementCompositionPreview.GetElementVisual(root) };
        Fit(slot);
        Stage.Children.Add(root);
        return slot;
    }

    private void LetGo(int index)
    {
        var slot = shown[index];
        shown.Remove(index);
        if (slot.Item is LibraryHubEntry entry) CardCovers.LetGo(entry.Card);
        slot.Sharp.Source = null;
        slot.Root.Visibility = Visibility.Collapsed;
        (slot.Index, slot.Item) = (-1, null);
        spare.Push(slot);
    }

    // As in the lists, a cover that is only passed is not loaded.
    private async void LoadPicture(Slot slot, object item)
    {
        try
        {
            if (item is LibraryHubEntry { Card: { } card })
            {
                if (card.Cover is not null) return;
                var known = card.Picture;
                if (known is null || !LibraryHubController.HasBitmap(known.Value.Uri, known.Value.Width))
                {
                    await LibraryHubController.WaitForCoverAsync();
                    if (!ReferenceEquals(slot.Item, item) || card.Cover is not null) return;
                }
                if (card.Picture is { } picture) LibraryHubController.ApplyCover(card, picture.Uri, picture.Width);
                else await how.Load(item);
            }
            if (!ReferenceEquals(slot.Item, item)) return;
            Sharpen(slot);
            if (slot.Index == current) ShowMiddle();
        }
        catch (OperationCanceledException)
        {
            // The page has other items now, or is gone.
        }
        catch (Exception error)
        {
            AppLog.Append("hub.log", error.ToString());
        }
    }

    private static Uri? PictureOf(object? item) => item switch
    {
        LibraryHubEntry { Card.Cover: not null } entry => entry.Card.Picture?.Uri,
        PlaylistCard { Streamed.ArtworkUrl: { } address } => Uri.TryCreate(address, UriKind.Absolute, out var picture) ? picture : null,
        _ => null,
    };

    private int SharpWidth => Array.Find(SharpWidths, width => width >= coverWidth) is > 0 and var enough ? enough : SharpWidths[^1];

    // The covers on their small pictures would be soft in the middle, where they are larger than on a card.
    private void Sharpen(Slot slot)
    {
        var isNear = Math.Abs(slot.Index - current) <= 1;
        slot.Sharp.Source = isNear && PictureOf(slot.Item) is { } picture ? LibraryHubController.ToBitmap(picture, SharpWidth) : null;
    }

    private void SharpenAll()
    {
        foreach (var slot in shown.Values) Sharpen(slot);
        ShowMiddle();
    }

    private void ShowMiddle()
    {
        var isStill = IsStill && shown.ContainsKey(current);
        Middle.Visibility = isStill.ToVisibility();
        MiddlePicture.Source = isStill ? shown[current].Sharp.Source : null;
        ShowPlay();
        if (isStill && announced != current)
        {
            announced = current;
            if (FocusState != FocusState.Unfocused && FrameworkElementAutomationPeer.FromElement(this) is { } peer)
                peer.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, Description, nameof(CoverFlow));
        }
    }

    private void ShowCaption()
    {
        Caption.Content = items[current];
        if (groups.Count > 0)
        {
            var name = "";
            foreach (var group in groups)
            {
                if (group.First > current) break;
                name = group.Name;
            }
            GroupLine.Text = name;
        }
        Caption.Measure(new Size(Math.Max(0, Caption.MaxWidth), double.PositiveInfinity));
        // It has as much room as the tallest needed, so that the covers stay where they are.
        if (Caption.DesiredSize.Height - Caption.Margin.Top - Caption.Margin.Bottom is var height && height > captionHeight + 1)
        {
            captionHeight = Math.Ceiling(height);
            DispatcherQueue.TryEnqueue(Place);
        }
    }

    private void SetOverMiddle(bool isOver)
    {
        if (isOverMiddle == isOver) return;
        isOverMiddle = isOver;
        ShowPlay();
    }

    private void ShowPlay()
    {
        var show = isOverMiddle && Middle.Visibility == Visibility.Visible;
        if (PlayButton.IsHitTestVisible == show) return;
        PlayButton.IsHitTestVisible = show;
        if (show) HoverAnimation.FadeIn(PlayButton);
        else HoverAnimation.FadeOut(PlayButton);
    }

    // The cover that is drawn there, the frontmost first.
    private int CoverAt(Point point)
    {
        if (current < 0) return -1;
        for (var away = 0; away <= aside; away++)
        {
            if (IsAt(current + away)) return current + away;
            if (IsAt(current - away)) return current - away;
        }
        return -1;

        bool IsAt(int index)
        {
            if (!shown.ContainsKey(index)) return false;
            var place = PlaceOf(index - at);
            var (left, right) = (place.Edge(-coverWidth / 2), place.Edge(coverWidth / 2));
            if (point.X < left.X || point.X > right.X || point.Y > floor) return false;
            var along = (point.X - left.X) / Math.Max(1, right.X - left.X);
            var tall = coverHeight * (left.Scale + (right.Scale - left.Scale) * along);
            if (!IsRound) return point.Y >= floor - tall;
            var (across, up) = (along * 2 - 1, (floor - point.Y) / tall * 2 - 1);
            return across * across + up * up <= 1;
        }
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (isDragged || CoverAt(e.GetPosition(Surface)) is var index && index < 0) return;
        e.Handled = true;
        if (index == Chosen) how.Open(items[index]);
        else GoTo(index);
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (Current is { } item) how.Play(item);
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(Surface);
        if (!point.Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType != PointerDeviceType.Touch) return;
        isPressed = Surface.CapturePointer(e.Pointer);
        isDragged = false;
        (pressedAt, pressedFrom, draggedSpeed) = (point.Position, at, 0);
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface).Position;
        if (!isPressed)
        {
            SetOverMiddle(e.Pointer.PointerDeviceType != PointerDeviceType.Touch && CoverAt(point) is var index && index >= 0 && index == current);
            return;
        }
        var now = Stopwatch.GetTimestamp();
        if (!isDragged)
        {
            if (Math.Abs(point.X - pressedAt.X) < DragLeast) return;
            // From here on, so that the covers do not leap to the finger.
            (isDragged, pressedAt, pressedFrom, lastDragged, lastDrag) = (true, point, at, at, now);
        }
        var place = pressedFrom - (point.X - pressedAt.X) / (coverWidth * DragShare);
        var seconds = Stopwatch.GetElapsedTime(lastDrag, now).TotalSeconds;
        if (seconds > 0.004)
        {
            draggedSpeed = draggedSpeed * 0.4 + (place - lastDragged) / seconds * 0.6;
            (lastDragged, lastDrag) = (place, now);
        }
        GoTo(place);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!isPressed) return;
        isPressed = false;
        Surface.ReleasePointerCapture(e.Pointer);
        if (!isDragged) return;
        // One that was held still before it was let go of is not thrown.
        var thrown = Stopwatch.GetElapsedTime(lastDrag).TotalSeconds < 0.08 ? draggedSpeed * ThrowSeconds : 0;
        GoTo(Math.Round(wanted + thrown));
        // The tap that may still come from this is none.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            isDragged = false;
            if (!isMoving) Draw();
        });
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var wheel = e.GetCurrentPoint(this).Properties;
        if (wheel.MouseWheelDelta == 0 || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) return;
        e.Handled = true;
        var covers = (double)wheel.MouseWheelDelta / WheelNotch;
        GoTo(wanted + (wheel.IsHorizontalMouseWheel ? covers : -covers));
        // A touchpad sends parts of a notch, and may stop between two covers.
        wheelRest.Start();
    }

    private void OnBarScroll(object sender, ScrollEventArgs e)
    {
        GoTo(e.NewValue, isBar: true);
        if (e.ScrollEventType != ScrollEventType.ThumbTrack) GoTo(Math.Round(wanted));
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Behind the player the keys are for that, and with another key held down they are for something else.
        if (items.Count == 0 || RestingList.IsCovered(this) || IsHeld(VirtualKey.Menu) || IsHeld(VirtualKey.Control)) return;
        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.Up: Step(-1); break;
            case VirtualKey.Right or VirtualKey.Down: Step(1); break;
            case VirtualKey.PageUp: Step(-PageOfCovers); break;
            case VirtualKey.PageDown: Step(PageOfCovers); break;
            case VirtualKey.Home: GoTo(0); break;
            case VirtualKey.End: GoTo(items.Count - 1); break;
            case VirtualKey.Enter when Current is { } item: how.Open(item); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Does what a key does here, for one that was pressed elsewhere on the page.</summary>
    internal void TakeKey(KeyRoutedEventArgs e) => OnKeyDown(this, e);

    private static bool IsHeld(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var index = Chosen;
        if (e.TryGetPosition(this, out var point)) index = CoverAt(point);
        else point = new Point(ActualWidth / 2, floor - coverHeight / 2);
        if (index < 0) return;
        e.Handled = true;
        how.Menu(items[index], this, point);
    }

    private string Description => Chosen is var index && index >= 0 ? Strings.Format("CoverFlow_Place", items[index], index + 1, items.Count) : "";

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    // A screen reader hears of one cover at a time, as the keyboard only ever reaches the one in the middle.
    private sealed partial class Peer(CoverFlow owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

        protected override string GetClassNameCore() => nameof(CoverFlow);

        protected override string GetNameCore() => owner.Description;

        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

        public void Invoke()
        {
            if (owner.Current is { } item) owner.how.Open(item);
        }
    }
}
