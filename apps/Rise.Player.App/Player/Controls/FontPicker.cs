using System;
using System.Collections.Generic;
using System.Linq;
using JPSoftworks.DesktopToolkit.Controls;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player.Controls;

/// <summary>A font that can be chosen. The one with no family is the default.</summary>
public sealed record FontChoice(string Family, string Name)
{
    // The default is shown in the app's own font.
    public FontFamily Font { get; } = Family.Length > 0 ? new FontFamily(Family) : FontFamily.XamlAutoFontFamily;

    // What the list is filtered by, and what the closed box shows.
    public override string ToString() => Name;
}

/// <summary>Fills a dropdown that can be typed into with fonts, of which there are too many to scroll through.</summary>
internal static class FontPicker
{
    internal static void Fill(SearchableDropDown picker, string defaultName, IEnumerable<string> families, string chosen)
    {
        var choices = families.Select(family => new FontChoice(family, family)).Prepend(new FontChoice("", defaultName)).ToList();
        picker.ItemsSource = choices;
        picker.SelectedItem = Find(choices, chosen) ?? choices[0];
    }

    internal static string? ChosenFamily(SearchableDropDown picker) => (picker.SelectedItem as FontChoice)?.Family;

    private static FontChoice? Find(IEnumerable<FontChoice> choices, string family) =>
        choices.FirstOrDefault(choice => string.Equals(choice.Family, family, StringComparison.OrdinalIgnoreCase));
}
