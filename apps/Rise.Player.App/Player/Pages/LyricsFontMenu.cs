using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using JPSoftworks.DesktopToolkit.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Right-click menu on the lyrics button. Each choice is sent straight to the lyrics extension, which applies it to the panel.
internal static class LyricsFontMenu
{
    private const double DefaultSize = 24;

    private static readonly double[] Sizes = { 16, 20, 24, 28, 32, 40 };
    private static readonly string[] Alignments = { "Left", "Center", "Right" };

    internal static MenuFlyout Create()
    {
        var flyout = new SearchableMenuFlyout();
        var fontMenu = new MenuFlyoutSubItem { Text = Strings.Get("Lyrics_Font_Family.Text") };
        var sizeMenu = new MenuFlyoutSubItem { Text = Strings.Get("Lyrics_Font_Size.Text") };
        var weightMenu = new MenuFlyoutSubItem { Text = Strings.Get("Lyrics_Font_Weight.Text") };
        var alignMenu = new MenuFlyoutSubItem { Text = Strings.Get("Settings_LyricsAlignment.Header") };
        var wordSyncItem = new ToggleMenuFlyoutItem { Text = Strings.Get("Settings_LyricsWordSync.Header") };

        var sizeItems = new List<ToggleMenuFlyoutItem>();
        var alignmentItems = new List<ToggleMenuFlyoutItem>();

        foreach (var size in Sizes)
        {
            var item = new ToggleMenuFlyoutItem { Text = size.ToString("0"), Tag = size };
            item.Click += (sender, _) => GuardSave(sender, new JsonObject { ["fontSize"] = size });
            sizeItems.Add(item);
            sizeMenu.Items.Add(item);
        }

        foreach (var alignment in Alignments)
        {
            var item = new ToggleMenuFlyoutItem { Text = alignment, Tag = alignment };
            item.Click += (sender, _) => GuardSave(sender, new JsonObject { ["textAlignment"] = alignment });
            alignmentItems.Add(item);
            alignMenu.Items.Add(item);
        }

        wordSyncItem.Click += (sender, _) => GuardSave(sender, new JsonObject { ["wordSync"] = wordSyncItem.IsChecked });

        flyout.Opening += async (_, _) =>
        {
            var values = await ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Get);
            var family = ReadString(values, "fontFamily", "");
            var size = ReadNumber(values, "fontSize", DefaultSize);
            var weight = ReadString(values, "fontWeight", "Bold");
            var alignment = ReadString(values, "textAlignment", "Left");

            foreach (var item in sizeItems) item.IsChecked = (double)item.Tag == size;
            foreach (var item in alignmentItems) item.IsChecked = (string)item.Tag == alignment;
            wordSyncItem.IsChecked = ReadBool(values, "wordSync", true);

            var fontInfo = await ExtensionRegistry.InvokeFirst(
                LyricsSettingsRequests.Fonts,
                JsonSerializer.SerializeToElement(new FamilyPayload(family), AppJsonContext.Default.FamilyPayload));
            PopulateFontsMenu(fontMenu, fontInfo, family);
            PopulateWeightsMenu(weightMenu, fontInfo, weight);
            flyout.Refresh();
        };

        flyout.Items.Add(fontMenu);
        flyout.Items.Add(sizeMenu);
        flyout.Items.Add(weightMenu);
        flyout.Items.Add(alignMenu);
        flyout.Items.Add(wordSyncItem);

        flyout.Items.Add(new MenuFlyoutSeparator());
        var reset = new MenuFlyoutItem { Text = Strings.Get("Lyrics_Font_Reset.Text") };
        reset.Click += (_, _) => _ = ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Reset);
        flyout.Items.Add(reset);

        return flyout;
    }

    private static void PopulateFontsMenu(MenuFlyoutSubItem menu, JsonElement? fontInfo, string currentFamily)
    {
        menu.Items.Clear();

        var defaultItem = new ToggleMenuFlyoutItem
        {
            Text = "Default",
            IsChecked = string.IsNullOrEmpty(currentFamily),
        };
        defaultItem.Click += (sender, _) => GuardSave(sender, new JsonObject { ["fontFamily"] = "" });
        menu.Items.Add(defaultItem);

        if (fontInfo is not { } info || !info.TryGetProperty("families", out var families) || families.ValueKind != JsonValueKind.Array)
            return;

        foreach (var entry in families.EnumerateArray())
        {
            var family = entry.GetString();
            if (string.IsNullOrWhiteSpace(family)) continue;

            var item = new ToggleMenuFlyoutItem
            {
                Text = family,
                FontFamily = new FontFamily(family),
                IsChecked = string.Equals(family, currentFamily, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (sender, _) => GuardSave(sender, new JsonObject { ["fontFamily"] = family });
            menu.Items.Add(item);
        }
    }

    private static void PopulateWeightsMenu(MenuFlyoutSubItem menu, JsonElement? fontInfo, string currentWeight)
    {
        menu.Items.Clear();
        if (fontInfo is not { } info || !info.TryGetProperty("weights", out var weights) || weights.ValueKind != JsonValueKind.Array)
            return;

        foreach (var entry in weights.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("name", out var nameEl)) continue;
            var name = nameEl.GetString();
            if (string.IsNullOrWhiteSpace(name)) continue;

            var item = new ToggleMenuFlyoutItem
            {
                Text = name,
                IsChecked = string.Equals(name, currentWeight, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (sender, _) => GuardSave(sender, new JsonObject { ["fontWeight"] = name });
            menu.Items.Add(item);
        }
    }

    private static void GuardSave(object sender, JsonObject patch) =>
        _ = ErrorDialog.Guard(((FrameworkElement)sender).XamlRoot, () => SavePatch(patch));

    private static Task SavePatch(JsonObject patch) =>
        ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Set, JsonSerializer.SerializeToElement(patch, AppJsonContext.Default.JsonObject));

    private static string ReadString(JsonElement? values, string name, string fallback) =>
        values is { } v && v.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? fallback : fallback;

    private static double ReadNumber(JsonElement? values, string name, double fallback) =>
        values is { } v && v.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : fallback;

    private static bool ReadBool(JsonElement? values, string name, bool fallback) =>
        values is { } v && v.TryGetProperty(name, out var p) ? (p.ValueKind == JsonValueKind.True || (p.ValueKind != JsonValueKind.False && fallback)) : fallback;
}
