using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player.Services;

/// <summary>
/// Windows lays plain text out in a way that keeps 16 KB for every text on a page, and 32 KB for one that may be cut
/// off. Text with letter spacing is laid out in another way that keeps next to nothing. A thousandth of a letter is
/// enough for that and cannot be seen.
/// </summary>
internal static class LightText
{
    internal const int Spacing = 1;

    /// <summary>Makes all text styles light. Text without a style is in App.xaml. Has to come before any text is made.</summary>
    internal static void Use(ResourceDictionary resources) =>
        ((Style)resources["BaseTextBlockStyle"]).Setters.Add(new Setter(TextBlock.CharacterSpacingProperty, Spacing));
}
