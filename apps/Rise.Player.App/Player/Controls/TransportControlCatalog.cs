using Microsoft.UI.Xaml;
using System;
using System.Windows.Input;

namespace Rise.App.Player.Controls;

internal enum TransportControlElementKind
{
    Button,
    AccentButton,
    AppBarButton,
    AppBarToggleButton
}

/// <summary>
/// Describes one transport control. The bar is built from this table and the layout model,
/// so adding or rearranging controls is a data change rather than XAML restructuring.
/// </summary>
internal sealed record TransportControlDefinition(
    TransportControl Control,
    TransportControlElementKind Kind,
    string? StaticGlyph = null,
    bool MediaIcon = false,
    string? LabelKey = null,
    Func<PlayerViewModel, string>? DynamicLabel = null,
    Func<PlayerViewModel, string>? DynamicGlyph = null,
    Func<PlayerViewModel, ICommand?>? Command = null,
    Func<PlayerViewModel, bool>? Enabled = null,
    Func<PlayerViewModel, bool>? Checked = null,
    bool HasStrikeLine = false);

internal sealed class TransportControlSlot
{
    internal required TransportControl Control { get; init; }
    internal required FrameworkElement Element { get; init; }
    internal required Action<PlayerViewModel> Update { get; init; }
    internal Microsoft.UI.Xaml.Controls.FontIcon? Icon { get; init; }
    internal SeekIcon? SeekIcon { get; init; }
    internal Microsoft.UI.Xaml.Controls.TextBlock? Text { get; init; }
    internal Microsoft.UI.Xaml.Shapes.Line? StrikeLine { get; init; }
    internal Microsoft.UI.Xaml.Controls.FontIcon? StrikeIcon { get; init; }
}

internal static class TransportControlCatalog
{
    internal const string SegoeIcons = "Segoe Fluent Icons";

    internal static readonly TransportControlDefinition[] Definitions =
    [
        new(TransportControl.Play, TransportControlElementKind.AccentButton,
            DynamicLabel: model => model.PlayPauseText, DynamicGlyph: model => model.PlayPauseGlyph,
            MediaIcon: true, Command: model => model.TogglePauseCommand, Enabled: model => model.CanControl),
        new(TransportControl.SkipBack, TransportControlElementKind.Button, "\uED3C", MediaIcon: true,
            LabelKey: "Transport_SeekBack.AutomationProperties.Name",
            Command: model => model.SeekBackCommand, Enabled: model => model.CanSeek),
        new(TransportControl.Previous, TransportControlElementKind.Button, "\uE892",
            LabelKey: "Transport_Previous.AutomationProperties.Name", Enabled: model => model.HasPrevious),
        new(TransportControl.Next, TransportControlElementKind.Button, "\uE893",
            LabelKey: "Transport_Next.AutomationProperties.Name", Enabled: model => model.HasNext),
        new(TransportControl.SkipForward, TransportControlElementKind.Button, "\uED3D", MediaIcon: true,
            LabelKey: "Transport_SeekForward.AutomationProperties.Name",
            Command: model => model.SeekForwardCommand, Enabled: model => model.CanSeek),
        new(TransportControl.Chapters, TransportControlElementKind.Button, "\uE8FD",
            LabelKey: "Menu_Chapters.Text", Enabled: model => model.HasChapters),
        new(TransportControl.Time, TransportControlElementKind.Button,
            Command: model => model.ToggleTimeDisplayCommand),
        new(TransportControl.Volume, TransportControlElementKind.AppBarButton, MediaIcon: false,
            LabelKey: "Transport_Volume.AutomationProperties.Name",
            DynamicGlyph: model => model.MuteGlyph, Enabled: model => model.CanSetVolume),
        new(TransportControl.Queue, TransportControlElementKind.AppBarToggleButton, "\uE90B",
            LabelKey: "Transport_Queue.AutomationProperties.Name",
            Enabled: model => model.HasMedia, Checked: model => model.ShowQueue),
        new(TransportControl.Settings, TransportControlElementKind.AppBarToggleButton, "\uE713",
            LabelKey: "Transport_Settings.AutomationProperties.Name"),
        new(TransportControl.Shuffle, TransportControlElementKind.AppBarToggleButton, "\uE8B1",
            LabelKey: "Transport_Shuffle.AutomationProperties.Name",
            Command: model => model.ToggleShuffleCommand, Enabled: model => model.CanShuffle,
            Checked: model => model.IsShuffling, HasStrikeLine: true),
        new(TransportControl.Repeat, TransportControlElementKind.AppBarToggleButton,
            DynamicLabel: model => model.RepeatText, DynamicGlyph: model => model.RepeatGlyph,
            Command: model => model.ToggleRepeatCommand, Enabled: model => model.CanRepeat,
            Checked: model => model.IsRepeating, HasStrikeLine: true),
        new(TransportControl.Lyrics, TransportControlElementKind.AppBarToggleButton, "\uF12E",
            LabelKey: "Transport_Lyrics.AutomationProperties.Name", Checked: model => model.ShowLyrics),
        new(TransportControl.Tracks, TransportControlElementKind.AppBarButton, "\uED1E",
            LabelKey: "Transport_Tracks.AutomationProperties.Name", Enabled: model => model.CanShowTracks),
        new(TransportControl.Speed, TransportControlElementKind.AppBarButton, "\uEC57",
            LabelKey: "Transport_Speed.AutomationProperties.Name", Enabled: model => model.CanUseAdvanced),
        new(TransportControl.Share, TransportControlElementKind.AppBarButton, "\uE72D",
            LabelKey: "Transport_Share.AutomationProperties.Name", Enabled: model => model.CanOpenFileLocation),
        new(TransportControl.Cast, TransportControlElementKind.AppBarButton, "\uEC15",
            LabelKey: "Transport_Cast.AutomationProperties.Name", Enabled: model => model.HasMedia),
        new(TransportControl.Open, TransportControlElementKind.AppBarButton, "\uE8E5",
            LabelKey: "Transport_Open.AutomationProperties.Name", Enabled: model => model.CanOpenSource),
        new(TransportControl.OpenFileLocation, TransportControlElementKind.AppBarButton, "\uEC50",
            LabelKey: "Transport_OpenFileLocation.AutomationProperties.Name",
            Command: model => model.OpenFileLocationCommand, Enabled: model => model.CanOpenFileLocation),
        new(TransportControl.Fit, TransportControlElementKind.AppBarToggleButton,
            LabelKey: "Menu_Aspect_Ratio.Text", DynamicLabel: model => model.VideoFitText,
            DynamicGlyph: model => model.VideoFitGlyph, Enabled: model => model.CanSetVideoFit,
            Checked: model => model.IsZoomedToFill),
        new(TransportControl.FullScreen, TransportControlElementKind.AppBarToggleButton,
            DynamicLabel: model => model.FullScreenText,
            DynamicGlyph: model => model.FullScreenGlyph, Command: model => model.ToggleFullScreenCommand,
            Enabled: model => model.CanFullScreen, Checked: model => model.IsFullScreen)
    ];
}
