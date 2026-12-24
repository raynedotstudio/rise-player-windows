using System;
using System.Collections.Generic;

namespace Rise.App.Player.Services;

// Persists the content hub sidebar layout and pane width. The hub window reads and writes through this, not PlayerSettingsStore.
internal static class HubSidebarStore
{
    public static event Action? LayoutChanged
    {
        add => PlayerSettingsStore.Instance.SidebarLayoutChanged += value;
        remove => PlayerSettingsStore.Instance.SidebarLayoutChanged -= value;
    }

    public static List<SidebarSection> LoadLayout() => PlayerSettingsStore.Instance.SidebarLayout;

    public static void SaveLayout(List<SidebarSection> sections) => PlayerSettingsStore.Instance.SidebarLayout = sections;

    public static double LoadPaneWidth(double defaultWidth) => PlayerSettingsStore.Instance.ContentHubSidebarWidth ?? defaultWidth;

    public static void SavePaneWidth(double width) => PlayerSettingsStore.Instance.ContentHubSidebarWidth = width;
}
