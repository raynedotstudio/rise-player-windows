using System.Text.Json;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>The page of the hub that opens first.</summary>
public static class HubStart
{
    /// <summary>The page to go to from home, by the settings for it. Null to stay.</summary>
    public static string? Page(string chosen, string last) =>
        Ask("settings.startPage", With("chosen", chosen).Add("last", last), Json.String);

    /// <summary>Whether the hub can start with this page, so whether to remember it as the last one.</summary>
    public static bool IsPage(string tag) => Ask("settings.isPage", With("tag", tag), Json.Boolean);
}

/// <summary>A device in the sidebar. <paramref name="IconPath"/> is shown instead of the glyph when that file exists.</summary>
public sealed record SidebarDevice(string Id, string Name, string Glyph, string? IconPath)
{
    /// <summary>Reads what the devices extension lists.</summary>
    public static SidebarDevice[] Read(JsonElement list) =>
        Ask("devices.sidebar", With("list", list, Json.JsonElement), Json.SidebarDeviceArray)!;
}
