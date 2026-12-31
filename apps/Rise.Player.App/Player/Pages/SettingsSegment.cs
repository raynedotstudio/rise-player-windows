using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>The pages of the settings, which are also the tabs above them.</summary>
internal enum SettingsPage
{
    /// <summary>Every other page, one under another.</summary>
    All,
    General,
    Playback,
    Library,
    Personalise,
    Components,
    About,
}

// A settings page shown from the token bar.
internal sealed record SettingsSegment(SettingsPage Page, string Glyph, string LabelKey)
{
    public string Label => Strings.Get(LabelKey);

    // What a screen reader reads out for the tab.
    public override string ToString() => Label;
}
