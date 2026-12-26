using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// Marks an item that plays from a streaming service with that service's logo, placed at the bottom left of the
/// item's artwork (song rows show it beside the title instead). Hidden for items on this device.
/// </summary>
public sealed partial class SourcePill : UserControl
{
    // How far the Apple Music logo's corners are rounded, as a share of its width, so the hairline follows its outline.
    private const double AppleMusicCornerShare = 0.225;
    private const double OnlineGlyphShare = 0.55;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(LibraryItemSource), typeof(SourcePill), new PropertyMetadata(LibraryItemSource.Local, OnChanged));

    public static readonly DependencyProperty PartlyLocalProperty = DependencyProperty.Register(
        nameof(PartlyLocal), typeof(bool), typeof(SourcePill), new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty InLibraryProperty = DependencyProperty.Register(
        nameof(InLibrary), typeof(bool), typeof(SourcePill), new PropertyMetadata(true, OnChanged));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(SourcePill), new PropertyMetadata(20d, OnChanged));

    public SourcePill()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Look.Current.PropertyChanged -= OnLookChanged;
            Look.Current.PropertyChanged += OnLookChanged;
            Update();
        };
        Unloaded += (_, _) => Look.Current.PropertyChanged -= OnLookChanged;
    }

    public LibraryItemSource Source
    {
        get => (LibraryItemSource)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Some of the item's songs are on this device and the rest in the streaming service.</summary>
    public bool PartlyLocal
    {
        get => (bool)GetValue(PartlyLocalProperty);
        set => SetValue(PartlyLocalProperty, value);
    }

    /// <summary>False for an album or playlist opened from the service itself, which is not in the user's library.</summary>
    public bool InLibrary
    {
        get => (bool)GetValue(InLibraryProperty);
        set => SetValue(InLibraryProperty, value);
    }

    /// <summary>The logo's width and height: 20 on cards, 16 on horizontal cards and song rows, 24 on a page's cover.</summary>
    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((SourcePill)d).Update();

    private void OnLookChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void Update()
    {
        var source = Look.Current.ServiceLogos ? Source : LibraryItemSource.Local;
        Visibility = source == LibraryItemSource.Local ? Visibility.Collapsed : Visibility.Visible;
        if (source == LibraryItemSource.Local) return;
        if (Root is null) FindName(nameof(Root));

        StreamingProvider? service = source switch
        {
            LibraryItemSource.AppleMusic => StreamingProvider.AppleMusic,
            LibraryItemSource.Spotify => StreamingProvider.Spotify,
            _ => null,
        };
        var size = IconSize;
        var round = new CornerRadius(size / 2);
        Root.Width = size;
        Root.Height = size;

        LogoImage.Source = service is { } provider ? ServiceIcons.LogoSource(StreamingLogos.For(provider)) : null;
        LogoImage.Visibility = service is null ? Visibility.Collapsed : Visibility.Visible;
        LogoEdge.Visibility = LogoImage.Visibility;
        // Spotify's logo is a disc and Apple Music's a rounded square.
        LogoEdge.CornerRadius = service == StreamingProvider.AppleMusic ? new CornerRadius(size * AppleMusicCornerShare) : round;
        OnlineDisc.Visibility = service is null ? Visibility.Visible : Visibility.Collapsed;
        OnlineDisc.CornerRadius = round;
        OnlineIcon.FontSize = size * OnlineGlyphShare;

        var description = Describe(service);
        ToolTipService.SetToolTip(this, description);
        AutomationProperties.SetName(this, description);
    }

    private string Describe(StreamingProvider? service)
    {
        if (service is not { } provider) return Strings.Get("SourcePill_Online.Text");
        var name = StreamingProviderNames.Of(provider);
        return !InLibrary ? Strings.Format("SourcePill_PlaysFrom.Text", name)
            : PartlyLocal ? Strings.Format("SourcePill_PartlyLocal.Text", name)
            : Strings.Format("SourcePill_Streaming.Text", name);
    }
}
