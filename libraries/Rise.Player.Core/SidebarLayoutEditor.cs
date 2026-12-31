using System.Collections.Generic;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

public enum SidebarEdit { Top, Up, Down, Bottom, Hide }

/// <summary>What can be done to the sidebar. Each gives the new layout, which the caller saves, or null when it cannot be done.</summary>
public static class SidebarLayoutEditor
{
    public static List<SidebarEntry>? Apply(List<SidebarEntry> layout, string id, SidebarEdit edit) =>
        Ask("settings.editSidebar", Of(layout).Add("id", id).Add("edit", edit, Json.SidebarEdit), Json.ListSidebarEntry);

    // Puts a page or a group in a group, or in none, ahead of another entry there or at the end. Groups only go so deep.
    public static List<SidebarEntry>? Place(List<SidebarEntry> layout, string id, string group, string? before) =>
        Ask("settings.placeInSidebar", Of(layout).Add("id", id).Add("group", group).Add("before", before), Json.ListSidebarEntry);

    // Adds an empty group at the end.
    public static List<SidebarEntry>? AddGroup(List<SidebarEntry> layout, string name) =>
        Ask("settings.addSidebarGroup", Of(layout).Add("name", name), Json.ListSidebarEntry);

    // Only a group the user added can be renamed or removed.
    public static List<SidebarEntry>? RenameGroup(List<SidebarEntry> layout, string id, string name) =>
        Ask("settings.renameSidebarGroup", Of(layout).Add("id", id).Add("name", name), Json.ListSidebarEntry);

    // Its pages go back to where they are by default.
    public static List<SidebarEntry>? RemoveGroup(List<SidebarEntry> layout, string id) =>
        Ask("settings.removeSidebarGroup", Of(layout).Add("id", id), Json.ListSidebarEntry);

    private static Rise.Library.Native.RiseArguments Of(List<SidebarEntry> layout) => With("stored", layout, Json.ListSidebarEntry);
}
