using System.Collections.Generic;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

public enum SidebarEdit { Top, Up, Down, Bottom, HideItem, HideSection }

public static class SidebarLayoutEditor
{
    // The layout after an edit; null when it has no such section or item. The caller saves it.
    public static List<SidebarSection>? Apply(List<SidebarSection> layout, string sectionId, string itemId, SidebarEdit edit) =>
        Ask("settings.editSidebar",
            With("stored", layout, Json.ListSidebarSection).Add("section", sectionId).Add("item", itemId)
                .Add("edit", edit, Json.SidebarEdit),
            Json.ListSidebarSection);
}
