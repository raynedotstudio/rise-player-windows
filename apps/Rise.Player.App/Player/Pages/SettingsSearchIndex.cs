using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player;

/// <summary>A setting found by the search.</summary>
/// <param name="Element">Its card on the page; null for the row that says nothing was found.</param>
/// <param name="Expanders">The expanders it is inside, outermost first.</param>
/// <param name="Glyph">Its icon, or that of what it is in.</param>
/// <param name="Group">The group whose dialog it is in; null for one that is on the page itself.</param>
internal sealed record SettingsSearchResult(string Title, string Path, SettingsPage Page, FrameworkElement? Element, IReadOnlyList<SettingsExpander> Expanders, string Glyph, FontFamily Font, SettingsGroup? Group = null)
{
    public Visibility PathVisibility => (Path.Length > 0).ToVisibility();

    // What a screen reader reads out for the row.
    public override string ToString() => Path.Length > 0 ? $"{Title}, {Path}" : Title;
}

/// <summary>
/// Lists every setting on the settings pages by reading the pages themselves, so a new setting can be searched for
/// without being added anywhere.
/// </summary>
internal sealed class SettingsSearchIndex
{
    private readonly List<SettingsSearchResult> settings = new();
    private readonly List<SettingsSearchEntry> entries = new();
    private readonly Style? headingStyle = Application.Current.Resources["SettingsSectionHeaderStyle"] as Style;
    private string heading = "";
    private string pageGlyph = "";
    private SettingsGroup? pageGroup;
    private readonly FontFamily symbols = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"];

    internal void AddPage(SettingsPage page, string name, string glyph, UserControl content, SettingsGroup? group = null)
    {
        heading = "";
        pageGlyph = glyph;
        pageGroup = group;
        Visit(content.Content, page, name, []);
    }

    internal IReadOnlyList<SettingsSearchResult> Find(string query) =>
        SettingsSearch.Find(query, entries).Select(index => settings[index]).ToArray();

    private void Visit(object? node, SettingsPage page, string pageName, SettingsExpander[] expanders)
    {
        // A setting that does not apply here, such as one for an extension that is not installed, is not offered.
        if (node is UIElement { Visibility: Visibility.Collapsed }) return;
        switch (node)
        {
            case TextBlock text when text.Style == headingStyle && headingStyle is not null:
                heading = text.Text;
                break;
            case SettingsExpander expander:
                Add(expander, expander.Header, expander.Description, expander.Content, page, pageName, expanders);
                foreach (var item in expander.Items) Visit(item, page, pageName, [.. expanders, expander]);
                break;
            case SettingsCard card:
                Add(card, card.Header, card.Description, card.Content, page, pageName, expanders);
                break;
            // The links of the About page; what they open is their tag.
            case ButtonBase { Tag: string, Content: string title } link:
                Add(link, title, null, null, page, pageName, expanders);
                break;
            case Panel panel:
                foreach (var child in panel.Children) Visit(child, page, pageName, expanders);
                break;
            case Border border:
                Visit(border.Child, page, pageName, expanders);
                break;
            case ItemsControl { ItemsPanelRoot: { } rows }:
                // Rows made from a list, such as the streaming services, are only there once they have been shown.
                foreach (var row in rows.Children)
                    Visit(row is ContentPresenter && VisualTreeHelper.GetChildrenCount(row) > 0 ? VisualTreeHelper.GetChild(row, 0) : row, page, pageName, expanders);
                break;
            case UserControl control:
                Visit(control.Content, page, pageName, expanders);
                break;
        }
    }

    private void Add(FrameworkElement element, object? header, object? description, object? content, SettingsPage page, string pageName, SettingsExpander[] expanders)
    {
        if (TextOf(header) is not { Length: > 0 } title) return;
        var path = new List<string> { pageName };
        if (heading.Length > 0 && heading != pageName) path.Add(heading);
        path.AddRange(expanders.Select(expander => TextOf(expander.Header)).Where(text => text.Length > 0 && text != heading));
        // A setting without an icon of its own takes that of the group it is folded in, or of its page.
        var (glyph, font) = expanders.Reverse().Prepend(element).Select(IconOf).FirstOrDefault(icon => icon is { Glyph.Length: > 0 }) is { } icon
            ? (icon.Glyph, icon.FontFamily)
            : (pageGlyph, symbols);
        settings.Add(new SettingsSearchResult(title, string.Join(" › ", path), page, element, expanders, glyph, font, pageGroup));
        entries.Add(new SettingsSearchEntry(title, $"{TextOf(description)} {string.Join(' ', Choices(content))}", string.Join(' ', path)));
    }

    private static FontIcon? IconOf(FrameworkElement element) => element switch
    {
        SettingsExpander expander => expander.HeaderIcon as FontIcon,
        SettingsCard card => card.HeaderIcon as FontIcon,
        _ => null
    };

    private static string TextOf(object? value) => value switch
    {
        string text => text,
        TextBlock block => block.Text,
        _ => ""
    };

    // What the setting can be set to, so "mica" finds the window's background.
    private static IEnumerable<string> Choices(object? content) => content switch
    {
        ComboBox combo => combo.Items.Select(item => item is ComboBoxItem choice ? TextOf(choice.Content) : TextOf(item)),
        Panel panel => panel.Children.SelectMany(Choices),
        ToggleSwitch => Array.Empty<string>(),
        ContentControl control => new[] { TextOf(control.Content) },
        _ => Array.Empty<string>()
    };
}
