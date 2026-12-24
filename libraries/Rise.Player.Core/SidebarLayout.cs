using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

// Default sidebar sections and items, plus reconciling and persisting a stored layout.
// Item and section identifiers are the same tags used by ContentHubWindow.xaml.
public static class SidebarLayout
{
    public const string SectionGeneral = "general";
    public const string SectionMusic = "music";
    public const string SectionVideos = "videos";

    public static List<SidebarSection> Default() => Normalise(null);

    // Reconciles a stored layout with the known items: drops unknown entries, and adds missing ones where they belong.
    public static List<SidebarSection> Normalise(List<SidebarSection>? stored)
    {
        // A damaged setting can hold nulls anywhere; what is left of it still counts.
        var sections = (stored ?? []).Where(section => section?.Id is not null).Select(section => new SidebarSection
        {
            Id = section.Id,
            Visible = section.Visible,
            ShowHeader = section.ShowHeader,
            Items = (section.Items ?? []).Where(item => item?.Id is not null).ToList(),
        }).ToList();
        return Ask("settings.normaliseSidebar", With("stored", sections, Json.ListSidebarSection), Json.ListSidebarSection)!;
    }

    public static string Serialise(List<SidebarSection> sections) =>
        JsonSerializer.Serialize(sections, CoreJsonContext.Default.ListSidebarSection);

    public static List<SidebarSection>? Deserialise(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize(json, CoreJsonContext.Default.ListSidebarSection); }
        catch (JsonException) { return null; }
    }
}
