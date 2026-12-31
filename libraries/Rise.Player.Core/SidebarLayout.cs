using System;
using System.Collections.Generic;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A page of the sidebar, or a group of them. The identifiers of pages are the tags of the hub's menu.</summary>
public sealed class SidebarEntry
{
    public string Id { get; set; } = string.Empty;
    public bool Visible { get; set; } = true;
    public SidebarGroup? Group { get; set; }
}

public sealed class SidebarGroup
{
    public bool ShowHeader { get; set; } = true;
    // Whether it can be folded away under its title, and whether it is open.
    public bool Collapsible { get; set; }
    public bool Expanded { get; set; } = true;
    // What the user called a group they added; the others have none.
    public string? Name { get; set; }
    public List<SidebarEntry> Items { get; set; } = new();
}

public static class SidebarLayout
{
    /// <summary>What stands in no group is in this one.</summary>
    public const string Root = "";
    public const string Devices = "group:devices";
    public const string Library = "group:library";
    public const string Music = "group:music";
    public const string Videos = "group:videos";

    public static List<SidebarEntry> Default() => Read(string.Empty);

    // Reads what the settings keep: every known page and group once, in the user's order.
    public static List<SidebarEntry> Read(string text) =>
        Ask("settings.readSidebar", With("text", text), Json.ListSidebarEntry)!;

    // The layout as the settings keep it.
    public static string Format(List<SidebarEntry> layout) =>
        Ask("settings.formatSidebar", With("layout", layout, Json.ListSidebarEntry), Json.String)!;

    /// <summary>Every entry with the group it is in, each group ahead of what it holds.</summary>
    public static IEnumerable<(SidebarEntry Entry, string Group)> All(List<SidebarEntry> layout, string group = Root) =>
        layout.SelectMany(entry => new[] { (entry, group) }.Concat(entry.Group is { } own ? All(own.Items, entry.Id) : []));

    public static SidebarEntry? Find(List<SidebarEntry> layout, string id) => All(layout).FirstOrDefault(own => own.Entry.Id == id).Entry;

    /// <summary>The group an entry is in.</summary>
    public static string GroupOf(List<SidebarEntry> layout, string id) => All(layout).First(own => own.Entry.Id == id).Group;

    /// <summary>What a group holds.</summary>
    public static List<SidebarEntry> ItemsOf(List<SidebarEntry> layout, string group) =>
        group.Length == 0 ? layout : Find(layout, group)?.Group?.Items ?? [];
}
