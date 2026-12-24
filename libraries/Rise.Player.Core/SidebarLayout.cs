using System.Collections.Generic;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

public sealed class SidebarItem
{
    public string Id { get; set; } = string.Empty;
    public bool Visible { get; set; } = true;
}

public sealed class SidebarSection
{
    public string Id { get; set; } = string.Empty;
    public bool Visible { get; set; } = true;
    public bool ShowHeader { get; set; } = true;
    public List<SidebarItem> Items { get; set; } = new();
}

// The sections and items of the content hub's sidebar. Their identifiers are the same tags used by ContentHubWindow.xaml.
public static class SidebarLayout
{
    public const string SectionGeneral = "general";
    public const string SectionMusic = "music";
    public const string SectionVideos = "videos";

    public static List<SidebarSection> Default() => Read(string.Empty);

    // Reads what the settings keep: every known section and item once, in the user's order. A damaged part is passed over.
    public static List<SidebarSection> Read(string text) =>
        Ask("settings.readSidebar", With("text", text), Json.ListSidebarSection)!;

    // The layout as the settings keep it.
    public static string Format(List<SidebarSection> sections) =>
        Ask("settings.formatSidebar", With("layout", sections, Json.ListSidebarSection), Json.String)!;
}
