namespace Rise.App.Player.Extensions;

// Generic player events and the sidebar slot that extensions subscribe to or attach to.
// The player publishes these to every loaded extension and names no extension.
internal static class PlayerEvents
{
    internal const string CurrentMedia = "player.currentMedia";
    internal const string Position = "player.position";
    internal const string SidebarVisibility = "player.sidebarVisibility";
    internal const string CloseSidebar = "player.closeSidebar";
    // Whether the sidebar has a column of its own ({ pinned }), and the request to change that.
    internal const string SidebarPinned = "player.sidebarPinned";
    internal const string ToggleSidebarPin = "player.toggleSidebarPin";
    internal const string Seek = "player.seek";
    internal const string ShowVisualisation = "player.showVisualisation";
    internal const string ReopenAsAlbumArt = "player.reopenAsAlbumArt";
    internal const string SidebarSlotName = "player.sidebarPanel";
    // Slot on the homepage that an extension fills with its own button.
    internal const string HomeActionSlotName = "player.homeAction";
    // Host services an extension can call to run the player's own commands.
    internal const string OpenMediaService = "player.openMedia";
    internal const string AddMediaFoldersService = "player.addMediaFolders";
    internal const string OpenSettingsService = "player.openSettings";
    // Request an extension handles to declare that it provides the sidebar.
    internal const string SidebarCapability = "player.sidebar";
    // Current window background ("Tabbed", "Mica" or "Acrylic"), requested by extensions that open their own windows.
    internal const string WindowBackdropRequest = "host.windowBackdrop";
    internal const string WindowBackgroundChanged = "player.windowBackground";
    // An extension's hub page asks for colours from its artwork ({ path }), as an album page takes them from its cover.
    // The window is tinted and the page colour returned as "#RRGGBB"; null when the image has no usable colour.
    internal const string ArtworkPageColourService = "host.artworkPageColour";
}
