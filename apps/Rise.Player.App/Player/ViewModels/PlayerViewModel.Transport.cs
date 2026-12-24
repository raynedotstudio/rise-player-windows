using System;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class PlayerViewModel
{
    private void RaiseTransportLayoutChanged() => TransportLayoutChanged?.Invoke(this, EventArgs.Empty);

    // The now-playing bar layout. "Default" is the built-in layout; "Custom" is the user's own, saved after every change.
    internal TransportLayoutPreset TransportPreset { get; private set; } = PlayerSettingsStore.Instance.LoadTransportPreset();
    internal TransportLayoutModel TransportLayout { get; private set; } = LoadTransportLayout(PlayerSettingsStore.Instance.LoadTransportPreset());
    internal bool TimeOnSeekBar { get; private set; } = PlayerSettingsStore.Instance.LoadTimeOnSeekBar();
    internal Visibility SeekTimeVisibility => (TimeOnSeekBar && !IsCompactLayout).ToVisibility();
    internal event EventHandler? TransportLayoutChanged;

    // Set by the player page from its responsive layout metrics. In compact mode the seek bar times move into the transport bar.
    private bool isCompactLayout;
    internal bool IsCompactLayout
    {
        get => isCompactLayout;
        private set
        {
            if (!SetProperty(ref isCompactLayout, value)) return;
            OnPropertyChanged(nameof(SeekTimeVisibility));
            RaiseTransportLayoutChanged();
        }
    }

    internal void SetCompactLayout(bool compact) => IsCompactLayout = compact;

    private static TransportLayoutModel LoadTransportLayout(TransportLayoutPreset preset) =>
        preset == TransportLayoutPreset.Custom
            ? TransportLayoutModel.Parse(PlayerSettingsStore.Instance.LoadTransportLayout())
            : TransportLayoutModel.Default();

    // Controls that have a place in the layout but are shown somewhere else for now.
    internal TransportControl TransportShownElsewhere =>
        (TimeOnSeekBar ? TransportControl.Time : TransportControl.None) |
        (ShuffleRepeatInQueue ? TransportControl.Shuffle | TransportControl.Repeat : TransportControl.None);

    // The preset and the saved custom layout from before the last move.
    private (TransportLayoutPreset Preset, string Saved)? transportBeforeMove;

    // Moving any control makes the layout Custom, so the change is kept without a separate save step. The index counts
    // only the controls shown on the bar. False when the control is already there.
    internal bool MoveTransportItem(TransportControl control, TransportSection section, int shownIndex)
    {
        var before = TransportLayout.Serialize();
        TransportLayout.Move(control, section, TransportLayout.IndexAmongShown(control, section, shownIndex, TransportShownElsewhere));
        var after = TransportLayout.Serialize();
        if (after == before) return false;
        transportBeforeMove = (TransportPreset, PlayerSettingsStore.Instance.LoadTransportLayout() ?? "");
        TransportPreset = TransportLayoutPreset.Custom;
        PlayerSettingsStore.Instance.SaveTransportPreset(TransportPreset);
        PlayerSettingsStore.Instance.SaveTransportLayout(after);
        RaiseTransportLayoutChanged();
        return true;
    }

    // Also brings back a custom layout that a move from the default one replaced.
    internal void UndoTransportMove()
    {
        if (transportBeforeMove is not { } before) return;
        transportBeforeMove = null;
        PlayerSettingsStore.Instance.SaveTransportLayout(before.Saved);
        PlayerSettingsStore.Instance.SaveTransportPreset(before.Preset);
        TransportPreset = before.Preset;
        TransportLayout = LoadTransportLayout(before.Preset);
        RaiseTransportLayoutChanged();
    }

    internal void SelectTransportPreset(TransportLayoutPreset preset)
    {
        if (preset == TransportPreset) return;
        transportBeforeMove = null;
        TransportPreset = preset;
        TransportLayout = LoadTransportLayout(preset);
        PlayerSettingsStore.Instance.SaveTransportPreset(preset);
        RaiseTransportLayoutChanged();
    }

    internal void SetTimeOnSeekBar(bool enabled)
    {
        if (enabled == TimeOnSeekBar) return;
        TimeOnSeekBar = enabled;
        OnPropertyChanged(nameof(SeekTimeVisibility));
        PlayerSettingsStore.Instance.SaveTimeOnSeekBar(enabled);
        RaiseTransportLayoutChanged();
    }

    public bool ShuffleRepeatInQueue { get; private set; } = PlayerSettingsStore.Instance.LoadShuffleRepeatInQueue();

    internal void SetShuffleRepeatInQueue(bool enabled)
    {
        if (enabled == ShuffleRepeatInQueue) return;
        ShuffleRepeatInQueue = enabled;
        OnPropertyChanged(nameof(ShuffleRepeatInQueue));
        PlayerSettingsStore.Instance.SaveShuffleRepeatInQueue(enabled);
        RaiseTransportLayoutChanged();
    }

}
