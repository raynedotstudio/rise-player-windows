using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>How subtitles look. Colours are #RRGGBB.</summary>
public sealed record SubtitleStyle(
    int FontSize,
    string TextColour,
    bool Outline,
    string OutlineColour,
    int OutlineSize,
    int ShadowDepth,
    bool Background,
    string BackgroundColour,
    int BackgroundOpacity,
    int BottomMargin,
    int Padding = 12,
    int CornerRadius = 6,
    int BlurRadius = 6,
    string FontFamily = "")
{
    public static SubtitleStyle Default { get; } = new(55, "#FFFFFF", false, "#000000", 3, 2, true, "#000000", 75, 22);

    /// <summary>The app draws the subtitles itself, so mpv's own drawing is switched off.</summary>
    public static string MpvVisibility => "no";

    /// <summary>The mpv properties to set for this look, as name and value.</summary>
    public string[][] ToMpvProperties() => Ask("settings.subtitleProperties", With("style", this, Json.SubtitleStyle), Json.StringArrayArray)!;
}
