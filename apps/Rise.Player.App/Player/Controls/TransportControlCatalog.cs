using Rise.App.Player.Services;
using System;
using System.Collections.Generic;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;

namespace Rise.App.Player.Controls;

// The kind of button a transport control is built as.
internal enum TransportButtonKind
{
    // The play/pause button: the only control with its own size.
    Primary,
    Button,
    Toggle
}

// What a transport button shows.
internal enum TransportContentKind
{
    Glyph,
    // A glyph with a slash drawn over it while the feature is off (shuffle, repeat).
    SlashedGlyph,
    // The seek-by-seconds icon.
    Seek,
    // Elapsed or remaining time text.
    Time,
    // The quality of the video, such as 1080p.
    Quality
}

/// <summary>
/// Describes one transport control. The bar is built from this table and the layout model,
/// so adding or changing a control is one entry here rather than XAML or code changes.
/// </summary>
internal sealed record TransportControlDefinition(
    TransportControl Control,
    TransportButtonKind Kind,
    TransportContentKind Content = TransportContentKind.Glyph,
    string? Glyph = null,
    bool MediaFont = false,
    string? LabelKey = null,
    Func<PlayerViewModel, string>? DynamicLabel = null,
    Func<PlayerViewModel, string>? DynamicGlyph = null,
    Func<PlayerViewModel, ICommand?>? Command = null,
    Func<PlayerViewModel, bool>? Enabled = null,
    Func<PlayerViewModel, bool>? Checked = null,
    // While checked, the control opens something on screen (a panel or full screen). It then stays on the bar,
    // so it can always be dismissed without going through the ... menu.
    bool PinWhileChecked = false,
    // Keeps the control on the bar, wherever the user put it.
    Func<PlayerViewModel, bool>? Pinned = null);

/// <summary>Sizes for one transport mode. Every control except play shares the same button and icon size.</summary>
internal sealed record TransportMetrics(
    double ButtonSize,
    double IconSize,
    double PlaySize,
    double PlayIconSize,
    double ItemSpacing,
    double ColumnSpacing,
    double ButtonCornerRadius,
    double TimeFontSize,
    Thickness TimePadding)
{
    internal static readonly TransportMetrics Full = new(
        ButtonSize: 40, IconSize: 16, PlaySize: 56, PlayIconSize: 22, ItemSpacing: 4, ColumnSpacing: 16,
        ButtonCornerRadius: 6, TimeFontSize: 14, TimePadding: new Thickness(8, 2, 8, 2));

    internal static readonly TransportMetrics Mini = new(
        ButtonSize: 36, IconSize: 16, PlaySize: 36, PlayIconSize: 16, ItemSpacing: 2, ColumnSpacing: 4,
        ButtonCornerRadius: 6, TimeFontSize: 12, TimePadding: new Thickness(4, 0, 4, 0));

    // Play is round in every mode.
    internal double PlayCornerRadius => PlaySize / 2;
}

// A built control and the parts of it that change with state or mode.
internal sealed class TransportControlSlot
{
    internal required TransportControlDefinition Definition { get; init; }
    internal required ButtonBase Element { get; init; }
    internal FontIcon? Icon { get; init; }
    internal FrameworkElement? IconHost { get; init; }
    internal SeekIcon? SeekIcon { get; init; }
    internal TextBlock? Text { get; init; }
    internal Line? Slash { get; init; }

    // What the button was last given. Setting a tooltip or icon costs a lot more than comparing.
    internal string? ShownLabel { get; set; }
    internal string? ShownGlyph { get; set; }
    internal System.Windows.Input.ICommand? ShownCommand { get; set; }

    internal TransportControl Control => Definition.Control;

    internal bool IsHeldOnBar;

    internal bool IsPinned => IsHeldOnBar || Definition.PinWhileChecked && Element is ToggleButton { IsChecked: true };
}

internal static class TransportControlCatalog
{
    internal const string SegoeIcons = "Segoe Fluent Icons";

    internal static readonly TransportControlDefinition[] Definitions =
    [
        new(TransportControl.Play, TransportButtonKind.Primary, MediaFont: true,
            DynamicLabel: model => model.PlayPauseText, DynamicGlyph: model => model.PlayPauseGlyph,
            Command: model => model.TogglePauseCommand, Enabled: model => model.CanControl),
        new(TransportControl.SkipBack, TransportButtonKind.Button, TransportContentKind.Seek,
            LabelKey: "Transport_SeekBack.AutomationProperties.Name",
            Command: model => model.SeekBackCommand, Enabled: model => model.CanSeek),
        new(TransportControl.Previous, TransportButtonKind.Button, Glyph: "\uE892",
            LabelKey: "Transport_Previous.AutomationProperties.Name", Enabled: model => model.HasPrevious),
        new(TransportControl.Next, TransportButtonKind.Button, Glyph: "\uE893",
            LabelKey: "Transport_Next.AutomationProperties.Name", Enabled: model => model.HasNext),
        new(TransportControl.SkipForward, TransportButtonKind.Button, TransportContentKind.Seek,
            LabelKey: "Transport_SeekForward.AutomationProperties.Name",
            Command: model => model.SeekForwardCommand, Enabled: model => model.CanSeek),
        new(TransportControl.Chapters, TransportButtonKind.Button, Glyph: "\uE8FD",
            LabelKey: "Menu_Chapters.Text", Enabled: model => model.HasChapters),
        new(TransportControl.Time, TransportButtonKind.Button, TransportContentKind.Time,
            LabelKey: "Transport_Time.AutomationProperties.Name", Command: model => model.ToggleTimeDisplayCommand),
        // It has the device beside the volume for a Spotify song, and stays in sight while that is another one.
        new(TransportControl.Volume, TransportButtonKind.Button,
            DynamicLabel: model => Strings.Get(model.IsOnSpotify ? "Audio_AndDevices" : "Transport_Volume.AutomationProperties.Name"),
            DynamicGlyph: model => model.MuteGlyph,
            Enabled: model => model.CanSetVolume, Pinned: model => model.OtherDevice is not null),
        new(TransportControl.Queue, TransportButtonKind.Toggle, Glyph: "\uE90B",
            LabelKey: "Transport_Queue.AutomationProperties.Name",
            Enabled: model => model.HasMedia, Checked: model => model.ShowQueue, PinWhileChecked: true),
        new(TransportControl.Settings, TransportButtonKind.Toggle, Glyph: "\uE713",
            LabelKey: "Transport_Settings.AutomationProperties.Name", PinWhileChecked: true),
        new(TransportControl.Customise, TransportButtonKind.Button, Glyph: Icons.Customise, LabelKey: "Controls_Name_Customise"),
        new(TransportControl.Shuffle, TransportButtonKind.Toggle, TransportContentKind.SlashedGlyph, "\uE8B1",
            LabelKey: "Transport_Shuffle.AutomationProperties.Name",
            Command: model => model.ToggleShuffleCommand, Enabled: model => model.CanShuffle,
            Checked: model => model.IsShuffling),
        new(TransportControl.Repeat, TransportButtonKind.Toggle, TransportContentKind.SlashedGlyph,
            DynamicLabel: model => model.RepeatText, DynamicGlyph: model => model.RepeatGlyph,
            Command: model => model.ToggleRepeatCommand, Enabled: model => model.CanRepeat,
            Checked: model => model.IsRepeating),
        new(TransportControl.Lyrics, TransportButtonKind.Toggle, Glyph: "\uF12E",
            LabelKey: "Transport_Lyrics.AutomationProperties.Name", Checked: model => model.ShowLyrics,
            PinWhileChecked: true),
        new(TransportControl.Tracks, TransportButtonKind.Button, Glyph: "\uED1E",
            LabelKey: "Transport_Tracks.AutomationProperties.Name", Enabled: model => model.CanShowTracks),
        new(TransportControl.Quality, TransportButtonKind.Button, TransportContentKind.Quality,
            LabelKey: "Transport_Quality.AutomationProperties.Name", Enabled: model => model.CanChooseQuality),
        new(TransportControl.Speed, TransportButtonKind.Button, Glyph: "\uEC57",
            LabelKey: "Transport_Speed.AutomationProperties.Name", Enabled: model => model.CanChangeSpeed),
        new(TransportControl.Share, TransportButtonKind.Button, Glyph: "\uE72D",
            LabelKey: "Transport_Share.AutomationProperties.Name", Enabled: model => model.CanShareCurrent),
        new(TransportControl.Open, TransportButtonKind.Button, Glyph: "\uE8E5",
            LabelKey: "Transport_Open.AutomationProperties.Name", Enabled: model => model.CanOpenSource),
        new(TransportControl.OpenFileLocation, TransportButtonKind.Button, Glyph: "\uEC50",
            LabelKey: "Transport_OpenFileLocation.AutomationProperties.Name",
            Command: model => model.OpenFileLocationCommand, Enabled: model => model.CanOpenFileLocation),
        new(TransportControl.Fit, TransportButtonKind.Toggle,
            DynamicLabel: model => model.VideoFitText, DynamicGlyph: model => model.VideoFitGlyph,
            Enabled: model => model.CanSetVideoFit, Checked: model => model.IsZoomedToFill),
        new(TransportControl.CompactOverlay, TransportButtonKind.Button, Glyph: Icons.CompactOverlay,
            LabelKey: "Controls_Name_CompactOverlay", Command: model => model.ToggleCompactOverlayCommand,
            Enabled: model => model.CanFullScreen),
        new(TransportControl.FullScreen, TransportButtonKind.Toggle,
            DynamicLabel: model => model.FullScreenText, DynamicGlyph: model => model.FullScreenGlyph,
            Command: model => model.ToggleFullScreenCommand, Enabled: model => model.CanFullScreen,
            Checked: model => model.IsFullScreen, PinWhileChecked: true)
    ];

    // Controls that are checked and pinned to the bar.
    internal static TransportControl Pinned(IEnumerable<TransportControlSlot> slots)
    {
        var pinned = TransportControl.None;
        foreach (var slot in slots)
            if (slot.IsPinned) pinned |= slot.Control;
        return pinned;
    }
}
