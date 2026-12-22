using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Path = System.IO.Path;

namespace Rise.Amm;

internal static class UiHelpers
{
    public static T Theme<T>(string key) where T : class =>
        (T)Application.Current.Resources[key];

    public static Border Card(UIElement child) => new()
    {
        Background = Theme<Brush>("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Theme<Brush>("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(16),
        Child = child
    };

    // A line across the full width of a card, so it cancels the card's side padding.
    public static Rectangle CardDivider() => new()
    {
        Height = 1,
        Margin = new Thickness(-16, 0, -16, 0),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Fill = Theme<Brush>("DividerStrokeColorDefaultBrush")
    };

    public static Style InlineFlyoutButtonStyle() => new(typeof(Button))
    {
        Setters =
        {
            new Setter(Button.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)),
            new Setter(Button.BorderThicknessProperty, new Thickness(0)),
            new Setter(Button.PaddingProperty, new Thickness(0)),
            new Setter(Button.ForegroundProperty, Theme<Brush>("AccentTextFillColorPrimaryBrush")),
            new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left),
            new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center),
            new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left)
        }
    };

    public static Style InlineLinkButtonStyle() => new(typeof(HyperlinkButton))
    {
        Setters =
        {
            new Setter(Control.PaddingProperty, new Thickness(0)),
            new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left),
            new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center),
            new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left)
        }
    };

    // Sets the player's icon and gives the window its size, which is also its minimum. Sizes are in effective pixels.
    public static void SetUpFrame(Window window, int baseWidth, int baseHeight)
    {
        var appWindow = window.AppWindow;
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "App", "App.ico");
        if (File.Exists(iconPath))
            appWindow.SetIcon(iconPath);

        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var width = (int)Math.Round(baseWidth * scale);
        var height = (int)Math.Round(baseHeight * scale);
        appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = width;
            presenter.PreferredMinimumHeight = height;
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    // Applies the player's window background now and keeps it in step with later changes until the window closes.
    public static void ApplyWindowBackdrop(Window window, AmmHostServices host)
    {
        var queue = window.DispatcherQueue;
        var closed = false;

        void OnBackdropChanged(string material) => queue.TryEnqueue(() =>
        {
            // The window can close between the event and this call, and a closed window throws when it is changed.
            if (!closed) window.SystemBackdrop = CreateBackdrop(material);
        });

        async Task ApplyCurrentAsync()
        {
            try
            {
                var material = await host.GetWindowBackdropAsync();
                if (!closed) window.SystemBackdrop = CreateBackdrop(material);
            }
            catch (Exception ex)
            {
                // The request runs player code, so any type can arrive. The window still works without the backdrop.
                Debug.WriteLine($"Window background could not be applied: {ex}");
            }
        }

        window.Closed += (_, _) =>
        {
            closed = true;
            host.WindowBackdropChanged -= OnBackdropChanged;
        };
        host.WindowBackdropChanged += OnBackdropChanged;
        _ = ApplyCurrentAsync();
    }

    private static SystemBackdrop CreateBackdrop(string material) => material switch
    {
        "Tabbed" => new MicaBackdrop { Kind = MicaKind.BaseAlt },
        "Acrylic" => new DesktopAcrylicBackdrop(),
        _ => new MicaBackdrop { Kind = MicaKind.Base },
    };

    public static Binding Bind(object source, string path, BindingMode mode = BindingMode.OneWay) =>
        new()
        {
            Source = source,
            Path = new PropertyPath(path),
            Mode = mode,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
        };

    public static Binding BindVisibility(object source, string path) =>
        new()
        {
            Source = source,
            Path = new PropertyPath(path),
            Mode = BindingMode.OneWay,
            Converter = BoolToVisibilityConverter.Instance
        };

    private sealed class BoolToVisibilityConverter : Microsoft.UI.Xaml.Data.IValueConverter
    {
        public static readonly BoolToVisibilityConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is true ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            throw new NotSupportedException();
    }
}
