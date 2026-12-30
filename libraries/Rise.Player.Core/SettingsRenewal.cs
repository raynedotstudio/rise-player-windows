using System.Collections.Generic;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A part of the app that goes by settings which were put back.</summary>
public enum RenewedPart
{
    Theme,
    Shortcuts,
    StreamingLibrary,
    ShellMenu,
    SeekSteps,
    TransportButtons,
    Crossfade,
    SmartVolume,
    VolumeBoost,
    AudioDevice,
    SubtitleLook,
    Controls,
    RecentMedia,
    Sound,
    Visualiser,
}

public static class SettingsRenewal
{
    /// <summary>What to take up again after these settings went back to their defaults, in the order to do so.</summary>
    /// <param name="hasSound">Whether pitch and equaliser went back too, which are no settings.</param>
    public static RenewedPart[] Of(IEnumerable<string> keys, bool hasSound) =>
        Ask("settings.renewed", With("keys", keys.ToArray(), Json.StringArray).Add("hasSound", hasSound), Json.RenewedPartArray)!;
}
