using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// Marks an item with the logo of every place it can be played from, at the bottom left of the item's artwork (song rows
/// show them beside the title instead). Hidden for an item that is only on this device.
/// </summary>
public sealed partial class SourcePill : UserControl
{
    // How far the Apple Music logo's corners are rounded, as a share of its width, so the hairline follows its outline.
    private const double AppleMusicCornerShare = 0.225;
    private const double GlyphShare = 0.55;
    private const double GapShare = 0.15;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(LibraryItemSource), typeof(SourcePill), new PropertyMetadata(LibraryItemSource.Local, OnChanged));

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
        var isShown = (source & ~LibraryItemSource.Local) != LibraryItemSource.None;
        Visibility = isShown.ToVisibility();
        if (!isShown) return;
        if (Root is null) FindName(nameof(Root));
        Root.Spacing = IconSize * GapShare;

        ShowDisc(DeviceMark, nameof(DeviceMark), source.HasFlag(LibraryItemSource.Local));
        if (Shows(AppleMusicMark, nameof(AppleMusicMark), source.HasFlag(LibraryItemSource.AppleMusic)))
            ShowLogo(AppleMusicMark, AppleMusicLogo, StreamingProvider.AppleMusic);
        if (Shows(SpotifyMark, nameof(SpotifyMark), source.HasFlag(LibraryItemSource.Spotify)))
            ShowLogo(SpotifyMark, SpotifyLogo, StreamingProvider.Spotify);
        ShowDisc(OnlineMark, nameof(OnlineMark), source.HasFlag(LibraryItemSource.Online));

        var description = Describe(source);
        ToolTipService.SetToolTip(this, description);
        AutomationProperties.SetName(this, description);
    }

    // Makes a mark the first time it is wanted.
    private bool Shows(FrameworkElement? mark, string name, bool isWanted)
    {
        if (isWanted) mark ??= (FrameworkElement)FindName(name);
        if (mark is not null) mark.Visibility = isWanted.ToVisibility();
        return isWanted;
    }

    private void ShowDisc(Border? disc, string name, bool isWanted)
    {
        if (!Shows(disc, name, isWanted)) return;
        disc ??= (Border)FindName(name);
        var size = IconSize;
        disc.Width = disc.Height = size;
        disc.CornerRadius = new CornerRadius(size / 2);
        ((FontIcon)disc.Child).FontSize = size * GlyphShare;
    }

    private void ShowLogo(Grid mark, Image logo, StreamingProvider service)
    {
        var size = IconSize;
        mark.Width = mark.Height = size;
        logo.Source ??= ServiceIcons.LogoSource(StreamingLogos.For(service));
        // Spotify's logo is a disc and Apple Music's a rounded square.
        ((Border)mark.Children[1]).CornerRadius = new CornerRadius(size * (service == StreamingProvider.AppleMusic ? AppleMusicCornerShare : 0.5));
    }

    private string Describe(LibraryItemSource source)
    {
        if (source == LibraryItemSource.Online) return Strings.Get("SourcePill_Online.Text");
        var names = LibraryGroups.SourceKey(source);
        return source.HasFlag(LibraryItemSource.Local) || !IsOne(source) ? names
            : Strings.Format(InLibrary ? "SourcePill_Streaming.Text" : "SourcePill_PlaysFrom.Text", names);
    }

    private static bool IsOne(LibraryItemSource source) => System.Numerics.BitOperations.IsPow2((int)source);

    /// <summary>On a round photo there is only room for one logo on the rim. Several go along its lower edge.</summary>
    internal static int SpanOf(LibraryItemSource source) => IsOne(source) ? 1 : 2;
}
