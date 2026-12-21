using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// Marks a library item whose songs come from a streaming service, with the service's logo and name. Hidden for
/// items on this device. <see cref="Compact"/> shows the logo alone, for song rows.
/// </summary>
public sealed partial class SourcePill : UserControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(LibraryItemSource), typeof(SourcePill), new PropertyMetadata(LibraryItemSource.Local, OnChanged));

    public static readonly DependencyProperty PartlyLocalProperty = DependencyProperty.Register(
        nameof(PartlyLocal), typeof(bool), typeof(SourcePill), new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(
        nameof(Compact), typeof(bool), typeof(SourcePill), new PropertyMetadata(false, OnChanged));

    public SourcePill()
    {
        InitializeComponent();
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

    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((SourcePill)d).Update();

    private void Update()
    {
        var source = Source;
        Visibility = source == LibraryItemSource.Local ? Visibility.Collapsed : Visibility.Visible;
        if (source == LibraryItemSource.Local) return;

        var logo = source switch
        {
            LibraryItemSource.AppleMusic => StreamingLogos.AppleMusic,
            LibraryItemSource.Spotify => StreamingLogos.Spotify,
            _ => null,
        };
        var name = source switch
        {
            LibraryItemSource.AppleMusic => StreamingProviderNames.Of(StreamingProvider.AppleMusic),
            LibraryItemSource.Spotify => StreamingProviderNames.Of(StreamingProvider.Spotify),
            _ => Strings.Get("SourcePill_Online.Text"),
        };

        LogoImage.Source = logo is null ? null : ServiceIcons.LogoSource(logo);
        LogoImage.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        OnlineIcon.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
        LabelText.Text = name;
        LabelText.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        Chip.Padding = Compact ? new Thickness(4, 0, 4, 0) : new Thickness(5, 0, 8, 0);

        var description = PartlyLocal
            ? Strings.Format("SourcePill_PartlyLocal.Text", name)
            : Strings.Format("SourcePill_Streaming.Text", name);
        ToolTipService.SetToolTip(this, description);
        AutomationProperties.SetName(this, description);
    }
}
