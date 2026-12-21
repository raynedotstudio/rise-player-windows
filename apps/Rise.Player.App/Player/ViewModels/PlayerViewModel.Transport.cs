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

    // Moving any control makes the layout Custom, so the change is kept without a separate save step.
    internal void MoveTransportItem(TransportControl control, TransportSection section, int index)
    {
        TransportLayout.Move(control, section, index);
        TransportPreset = TransportLayoutPreset.Custom;
        PlayerSettingsStore.Instance.SaveTransportPreset(TransportPreset);
        PlayerSettingsStore.Instance.SaveTransportLayout(TransportLayout.Serialize());
        RaiseTransportLayoutChanged();
    }

    internal void SelectTransportPreset(TransportLayoutPreset preset)
    {
        if (preset == TransportPreset) return;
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
