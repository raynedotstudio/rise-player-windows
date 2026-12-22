using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// A search filter shown in the token bar. LabelKey is the localised resource key for its name.
// Glyph matches the app sidebar icon for the same section; the All filter has none.
internal sealed record SearchFilterToken(SearchCategory Category, string LabelKey, string? Glyph = null, bool UsesMediaPlayerIcons = false)
{
    public string Label => Strings.Get(LabelKey);

    public Visibility IconVisibility => Glyph is null ? Visibility.Collapsed : Visibility.Visible;

    // Uses the app's registered MediaPlayerIcons font, as the sidebar does. Other icons use the default icon font.
    public FontFamily IconFontFamily => UsesMediaPlayerIcons
        ? (FontFamily)Application.Current.Resources["MediaPlayerIcons"]
        : new FontFamily("Segoe Fluent Icons");
}
