using Microsoft.UI.Xaml;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// A settings page shown from the token bar. Page indexes match SettingsView.ShowPage.
internal sealed record SettingsSegment(int Page, string Glyph, string LabelKey)
{
    public string Label => Strings.Get(LabelKey);
    public Visibility IconVisibility => string.IsNullOrEmpty(Glyph) ? Visibility.Collapsed : Visibility.Visible;
}
