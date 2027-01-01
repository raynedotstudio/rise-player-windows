using System;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Rise.App.Player.Helpers;
using Point = Windows.Foundation.Point;
using VirtualKey = Windows.System.VirtualKey;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Rise.App.Player.Controls;

/// <summary>The logo putting itself together over the first page of setup. It is played once and then taken away.</summary>
public sealed partial class WelcomeIntro : UserControl
{
    private const int LayerCount = 3;
    // The outline of the logo, in a square of 240.
    private const string Outline = "M215.9,98.4 C232.7,107.9 232.7,132.1 215.9,141.6 L48.7,236.7 C32.1,246.1 11.5,234.1 11.5,215.1 V24.9 C11.5,5.9 32.1,-6.1 48.7,3.3 Z";
    private static readonly TimeSpan RingsBegin = TimeSpan.FromSeconds(1.32);
    private static readonly TimeSpan RingGap = TimeSpan.FromSeconds(0.13);
    private static readonly TimeSpan RingLength = TimeSpan.FromSeconds(1.1);

    private readonly FrameworkElement place;
    private readonly DispatcherQueueTimer watch;
    private int openedLayers;
    private bool wasSeen;
    private bool hasBegun;
    private bool isSettling;
    private bool isOver;

    /// <param name="place">The picture of the logo on the page, whose place it ends at.</param>
    internal WelcomeIntro(FrameworkElement place)
    {
        this.place = place;
        InitializeComponent();
        watch = DispatcherQueue.CreateTimer();
        watch.Interval = TimeSpan.FromMilliseconds(100);
        watch.OnTick(this, static intro => intro.BeginWhenSeen());
        // The first slivers of colour are as tall as the triangle, without the round corners it has on the left.
        var clip = ElementCompositionPreview.GetElementVisual(Logo).Compositor.CreateRectangleClip(11.5f, 0, 240, 240,
            new(27, 27), default, default, new(27, 27));
        ElementCompositionPreview.GetElementVisual(Logo).Clip = clip;
        Loaded += (_, _) => Focus(FocusState.Programmatic);
        Unloaded += (_, _) =>
        {
            WasTakenAway = !isOver && !isSettling;
            Finish();
            Arrive.Stop();
            Settle.Stop();
        };
        PointerPressed += (_, _) => PassBy();
        SizeChanged += OnSizeChanged;
        KeyDown += OnKeyDown;
    }

    /// <summary>Raised as the logo leaves for its place, when the rest of the page can come in.</summary>
    internal event EventHandler? Settling;

    /// <summary>Raised once, when it has played or was passed by. It stays as it was until it is taken out of the page.</summary>
    internal event EventHandler? Finished;

    /// <summary>Whether the page went away before it was played, so that it is still to be seen.</summary>
    internal bool WasTakenAway { get; private set; }

    private Storyboard Arrive => (Storyboard)Resources["Arrive"];

    private Storyboard Settle => (Storyboard)Resources["Settle"];

    private void OnLayerOpened(object sender, RoutedEventArgs e)
    {
        if (++openedLayers == LayerCount && !isOver) watch.Start();
    }

    private void OnLayerFailed(object sender, ExceptionRoutedEventArgs e) => Finish();

    // The window can open behind another one, where all of this would play to nobody. Being in view for two checks
    // in a row also leaves the window time to finish opening, which would make the first frames late.
    private void BeginWhenSeen()
    {
        var isSeen = IsInView();
        if (isSeen && wasSeen)
        {
            watch.Stop();
            Begin();
        }
        wasSeen = isSeen;
    }

    private bool IsInView()
    {
        if (XamlRoot is null) return false;
        var id = XamlRoot.ContentIslandEnvironment.AppWindowId;
        var window = Win32Interop.GetWindowFromWindowId(id);
        if (GetForegroundWindow() == window) return true;
        var app = AppWindow.GetFromWindowId(id);
        var top = WindowFromPoint(new(app.Position.X + app.Size.Width / 2, app.Position.Y + app.Size.Height / 2));
        return top == window || IsChild(window, top);
    }

    private void Begin()
    {
        hasBegun = true;
        AddRing("#EF7A2A", 0);
        AddRing("#AF30CF", 1);
        AddRing("#3DBCF2", 2);
        Arrive.Begin();
    }

    private void AddRing(string colour, int order)
    {
        var scale = new ScaleTransform();
        var ring = new Path
        {
            Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), Outline),
            Stroke = (Brush)XamlBindingHelper.ConvertValue(typeof(Brush), colour),
            StrokeThickness = 3,
            Opacity = 0,
            RenderTransform = scale,
            RenderTransformOrigin = Logo.RenderTransformOrigin,
        };
        Rings.Children.Add(ring);
        Add(ring, "Opacity", 0.8, 0);
        Add(scale, "ScaleX", 1, 2.7);
        Add(scale, "ScaleY", 1, 2.7);

        void Add(DependencyObject target, string property, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                BeginTime = RingsBegin + RingGap * order,
                Duration = RingLength,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            Arrive.Children.Add(animation);
        }
    }

    private void OnArrived(object? sender, object e)
    {
        if (isOver) return;
        isSettling = true;
        var scale = place.ActualWidth / Logo.Width;
        var origin = Logo.RenderTransformOrigin;
        var end = place.TransformToVisual(this).TransformPoint(new Point(place.ActualWidth * origin.X, place.ActualHeight * origin.Y));
        var start = new Point((ActualWidth - Logo.Width) / 2 + Logo.Width * origin.X, (ActualHeight - Logo.Height) / 2 + Logo.Height * origin.Y);
        MoveX.To = end.X - start.X;
        MoveY.To = end.Y - start.Y;
        ShrinkX.To = ShrinkY.To = scale;
        Settle.Begin();
        Settling?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettled(object? sender, object e) => Finish();

    // The place it is on the way to has moved.
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (isSettling) Finish();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Space or VirtualKey.Escape)) return;
        e.Handled = true;
        // The key that opened the app may still be held down.
        if (!e.KeyStatus.WasKeyDown) PassBy();
    }

    // The press that brings the window to the front is not meant for this.
    private void PassBy()
    {
        if (hasBegun) Finish();
    }

    private void Finish()
    {
        if (isOver) return;
        isOver = true;
        watch.Stop();
        Finished?.Invoke(this, EventArgs.Empty);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(System.Drawing.Point point);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr window);
}
