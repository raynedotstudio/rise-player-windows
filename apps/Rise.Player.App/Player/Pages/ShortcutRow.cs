using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>One of the dialog's tabs: a group of actions, with how many there are.</summary>
public sealed class ShortcutsTabItem(string group, string label, int count)
{
    public string Group { get; } = group;

    public string Label { get; } = label;

    public int Count { get; } = count;

    // What a screen reader reads out for the tab.
    public override string ToString() => $"{Label}, {Count}";
}

/// <summary>A key on a row, to be chosen to change it. The one without a key adds one.</summary>
public sealed class ShortcutKeyItem(ShortcutRow row, string? keys, string text, string name)
{
    public ShortcutRow Row { get; } = row;

    public string? Keys { get; } = keys;

    public string Text { get; } = text;

    public string Name { get; } = name;

    /// <summary>The key and its modifiers, each drawn as a keycap. Empty while the button shows words.</summary>
    public IReadOnlyList<string> Caps { get; init; } = [];

    public bool IsWords => Caps.Count == 0;

    // Keycaps have an outline of their own, so the button around them has none.
    public Style Style => (Style)Application.Current.Resources[Keys is null ? "AccentButtonStyle" : IsWords ? "DefaultButtonStyle" : "SubtleButtonStyle"];

    public Thickness Padding => IsWords ? new(8, 3, 8, 3) : new(4, 3, 4, 3);

    /// <summary>The icon goes while it says that it waits for a key.</summary>
    public bool HasIcon { get; init; }
}

/// <summary>Something a key can do, as the dialog shows it: its icon, its name and its keys.</summary>
public sealed partial class ShortcutRow : ObservableObject
{
    private ShortcutRow(string id, string group, string glyph, FontFamily font, string label, string note)
    {
        Id = id;
        Group = group;
        Glyph = glyph;
        Font = font;
        Label = label;
        Note = note;
    }

    public string Id { get; }

    public string Group { get; }

    public string Glyph { get; }

    public FontFamily Font { get; }

    public string Label { get; }

    public string Note { get; }

    public bool HasNote => Note.Length > 0;

    [ObservableProperty] public partial IReadOnlyList<ShortcutKeyItem> Keys { get; private set; } = [];

    internal Shortcut Shortcut { get; private set; } = null!;

    // What a screen reader reads out for the row.
    public override string ToString() => string.Join(", ", Shortcut.Keys.Select(ShortcutKeys.TextOf).Prepend(Label));

    /// <summary>Shows the keys the action has now.</summary>
    /// <param name="waitsFor">The key that is being changed, or empty while one is being added.</param>
    internal void Show(Shortcut shortcut, string? waitsFor = null)
    {
        Shortcut = shortcut;
        var waiting = Strings.Get("Shortcuts_Waiting");
        ShortcutKeyItem Item(string keys)
        {
            var text = ShortcutKeys.TextOf(keys);
            var isWaiting = keys == waitsFor;
            return new(this, keys, isWaiting ? waiting : text, Strings.Format("Shortcuts_Change", text))
            {
                Caps = isWaiting ? [] : ShortcutKeys.CapsOf(keys),
            };
        }
        var adds = Strings.Get("Shortcuts_Add");
        var isAdding = waitsFor == "";
        Keys = [.. shortcut.Keys.Select(Item), new(this, null, isAdding ? waiting : Strings.Get("Shortcuts_AddButton"), adds) { HasIcon = !isAdding }];
    }

    internal static string LabelOf(string id) => Strings.Get($"Shortcuts_Name_{id}");

    internal static ShortcutRow For(Shortcut shortcut)
    {
        var (glyph, isMedia) = shortcut.Id switch
        {
            "playPause" => (Icons.Play, true),
            "previous" => ("\uE892", false),
            "next" => ("\uE893", false),
            "skipBack" => (Icons.SeekBack, true),
            "skipForward" => (Icons.SeekForward, true),
            "previousChapter" or "nextChapter" => ("\uE8FD", false),
            "shuffle" => (Icons.Shuffle, false),
            "repeat" => ("\uE8EE", false),
            "slower" or "faster" => (Icons.Speed, false),
            "volumeUp" => ("\uE995", false),
            "volumeDown" => ("\uE993", false),
            "mute" => ("\uE74F", false),
            "equaliser" => ("\uE9E9", false),
            "snapshot" => ("\uE722", false),
            "zoom" => ("\uE799", false),
            "rotate" => ("\uE7AD", false),
            "lookLeft" => ("\uE76B", false),
            "lookRight" => ("\uE76C", false),
            "lookUp" => ("\uE70E", false),
            "lookDown" => ("\uE70D", false),
            "lookCloser" => ("\uE8A3", false),
            "lookWider" => ("\uE71F", false),
            "resetView" => ("\uE72C", false),
            "fullScreen" => ("\uE740", false),
            "compactOverlay" => (Icons.CompactOverlay, false),
            "queue" => ("\uE90B", false),
            "lyrics" => (Icons.Lyrics, false),
            "cast" => (Icons.Cast, false),
            "openFiles" => (Icons.OpenFiles, false),
            "openFolder" => (Icons.OpenFolder, false),
            _ => (Icons.Settings, false),
        };
        var note = shortcut.Id switch
        {
            "previousChapter" or "nextChapter" => Strings.Get("Controls_WhenChapters"),
            "lyrics" => Strings.Get("Controls_WhenMusic"),
            "lookLeft" or "lookRight" or "lookUp" or "lookDown" or "lookCloser" or "lookWider" or "resetView" => Strings.Get("Shortcuts_When360"),
            _ => "",
        };
        var font = isMedia ? (FontFamily)Application.Current.Resources["MediaPlayerIcons"] : new FontFamily("Segoe Fluent Icons");
        var row = new ShortcutRow(shortcut.Id, shortcut.Group, glyph, font, LabelOf(shortcut.Id), note);
        row.Show(shortcut);
        return row;
    }
}
