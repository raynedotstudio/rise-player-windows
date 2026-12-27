using Rise.Library.Native;
using System;
using System.Globalization;
using System.Linq;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class PlayerViewModel
{
    /// <summary>The speeds the menu offers, which the slower and faster shortcuts step through.</summary>
    internal static readonly double[] SpeedSteps = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2];

    // How far one press looks to the side, in degrees. Holding the key keeps going.
    private const double LookStep = 10;

    private static int VolumeStep => PlayerSettingsStore.Instance.Number(SettingKey.PlayerVolumeStep);

    /// <summary>Does what a shortcut is for. False when that cannot be done now.</summary>
    /// <param name="id">An action's id, from the shared core.</param>
    internal bool RunShortcut(string id)
    {
        switch (id)
        {
            case "playPause" when HasMedia: TogglePauseCommand.Execute(null); return true;
            case "previous" when HasMedia: PreviousCommand.Execute(null); return true;
            case "next" when HasMedia: NextCommand.Execute(null); return true;
            case "skipBack" when HasMedia: SeekBackCommand.Execute(null); return true;
            case "skipForward" when HasMedia: SeekForwardCommand.Execute(null); return true;
            case "previousChapter" when HasChapters: SeekToChapter(-1); return true;
            case "nextChapter" when HasChapters: SeekToChapter(1); return true;
            case "shuffle" when CanShuffle: ToggleShuffleCommand.Execute(null); return true;
            case "repeat" when CanRepeat: ToggleRepeatCommand.Execute(null); return true;
            case "slower" when CanUseAdvanced: StepSpeed(-1); return true;
            case "faster" when CanUseAdvanced: StepSpeed(1); return true;
            case "volumeUp" when HasMedia: Volume = Math.Clamp(Volume + VolumeStep, 0, 100); return true;
            case "volumeDown" when HasMedia: Volume = Math.Clamp(Volume - VolumeStep, 0, 100); return true;
            case "mute" when HasMedia: ToggleMuteCommand.Execute(null); return true;
            case "equaliser" when IsEqualiserInstalled && HasMedia: OpenEqualiserCommand.Execute(null); return true;
            case "snapshot" when Properties?.IsVideo == true: SaveSnapshotAsCommand.Execute(null); return true;
            case "zoom" when CanSetVideoFit: ToggleVideoFitCommand.Execute(null); return true;
            case "rotate" when Properties?.IsVideo == true:
                RunAdvancedActionCommand.Execute(AdvancedPlaybackActions.All.First(action => action.Label == "Action_Rotate_Clockwise"));
                return true;
            case "lookLeft" when IsSphericalVideo: TurnView(-LookStep, 0); return true;
            case "lookRight" when IsSphericalVideo: TurnView(LookStep, 0); return true;
            case "lookUp" when IsSphericalVideo: TurnView(0, LookStep); return true;
            case "lookDown" when IsSphericalVideo: TurnView(0, -LookStep); return true;
            case "lookCloser" when IsSphericalVideo: WidenView(-LookStep); return true;
            case "lookWider" when IsSphericalVideo: WidenView(LookStep); return true;
            case "resetView" when IsSphericalVideo: ResetView(); return true;
            // Also while something is loading, unlike the button.
            case "fullScreen" when HasMedia: FullScreenRequested?.Invoke(this, EventArgs.Empty); return true;
            case "compactOverlay" when HasMedia: ToggleCompactOverlayCommand.Execute(null); return true;
            case "queue" when HasMedia: ToggleQueueCommand.Execute(null); return true;
            case "lyrics" when CanShowSidebar: ToggleSidebarCommand.Execute(null); return true;
            case "openFiles" when CanOpenSource: OpenFilesCommand.Execute(null); return true;
            case "openFolder" when CanOpenSource: OpenFolderCommand.Execute(null); return true;
            default: return false;
        }
    }

    private void StepSpeed(int direction)
    {
        var next = direction > 0
            ? SpeedSteps.FirstOrDefault(speed => speed > PlaybackSpeed + 0.01)
            : SpeedSteps.LastOrDefault(speed => speed < PlaybackSpeed - 0.01);
        if (next > 0) SelectSpeedCommand.Execute(next.ToString("0.##", CultureInfo.InvariantCulture));
    }
}
