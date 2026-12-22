using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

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

    public static readonly string[] DefaultSectionOrder = { SectionGeneral, SectionMusic, SectionVideos };

    private static readonly Dictionary<string, string[]> DefaultItems = new()
    {
        [SectionGeneral] = new[] { "home", "playlists", "devices", "network", "cd", "search" },
        [SectionMusic] = new[] { "explore", "songs", "albums", "artists" },
        [SectionVideos] = new[] { "videos" },
    };

    // Items that start hidden; the user can turn them back on in the sidebar settings.
    private static readonly HashSet<string> DefaultHiddenItems = new() { "network" };

    public static List<SidebarSection> Default()
    {
        var sections = new List<SidebarSection>();
        foreach (var id in DefaultSectionOrder)
        {
            sections.Add(new SidebarSection
            {
                Id = id,
                Items = DefaultItems[id].Select(i => new SidebarItem { Id = i, Visible = !DefaultHiddenItems.Contains(i) }).ToList(),
            });
        }
        return sections;
    }

    // Reconciles a stored layout with the known items: drops unknown entries, and adds missing ones where they belong.
    public static List<SidebarSection> Normalise(List<SidebarSection>? stored)
    {
        var result = Default();
        if (stored is null) return result;

        var ordered = new List<SidebarSection>();
        foreach (var s in stored)
        {
            var match = result.FirstOrDefault(r => r.Id == s.Id);
            if (match is null || ordered.Any(o => o.Id == s.Id)) continue;
            match.Visible = s.Visible;
            match.ShowHeader = s.ShowHeader;
            var known = DefaultItems[match.Id];
            var items = new List<SidebarItem>();
            foreach (var it in s.Items ?? new List<SidebarItem>())
            {
                if (!known.Contains(it.Id) || items.Any(x => x.Id == it.Id)) continue;
                items.Add(new SidebarItem { Id = it.Id, Visible = it.Visible });
            }
            // An item newer than the stored layout goes after the item it follows by default, or first when it leads.
            for (var i = 0; i < known.Length; i++)
            {
                if (items.Any(x => x.Id == known[i])) continue;
                var before = i == 0 ? -1 : items.FindIndex(x => x.Id == known[i - 1]);
                items.Insert(before + 1, new SidebarItem { Id = known[i], Visible = !DefaultHiddenItems.Contains(known[i]) });
            }
            match.Items = items;
            ordered.Add(match);
        }
        foreach (var r in result)
            if (!ordered.Any(o => o.Id == r.Id)) ordered.Add(r);
        return ordered;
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
