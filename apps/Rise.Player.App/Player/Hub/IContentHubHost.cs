using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using Rise.App.Player;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player.Hub;

/// <summary>
/// The only playback surface the content hub relies on. Keeps hub pages decoupled from the player view model.
/// </summary>
public interface IContentHubHost : INotifyPropertyChanged
{
    LibraryIndexer LibraryIndexer { get; }

    /// <summary>
    /// Raised on the UI thread with the path of a file whose details were edited in the app, whether or not it is in the
    /// library. The library already has the new details.
    /// </summary>
    event Action<string>? MediaFileEdited;

    // The browsable library (sections and search), or null when the index cannot be read.
    Rise.Library.Native.RiseHubCatalog? HubCatalog { get; }
    string Error { get; set; }

    IReadOnlyList<RecentlyPlayedItem> RecentlyPlayed { get; }
    bool HasRecentlyPlayed { get; }
    bool HasAudioCd { get; }
    bool HasDvd { get; }
    // Whether the video disc is a Blu-ray.
    bool HasBluRay { get; }
    bool IsInsertedVideoDiscOpen { get; }
    bool CanOpenSource { get; }

    ICommand OpenFilesCommand { get; }
    ICommand OpenFolderCommand { get; }
    ICommand RequestStreamCommand { get; }
    ICommand OpenAudioCdCommand { get; }
    ICommand OpenDvdCommand { get; }
    ICommand AddFolderCommand { get; }
    Task AddLibraryFoldersAsync(IEnumerable<string> paths);

    Task EnsureLibraryIndexAsync();
    bool CanOpenProperties { get; }
    IntPtr OwnerWindowHandle { get; set; }
    Task OpenPropertiesAsync(string path);
    bool CanOpenAlbumProperties { get; }
    Task OpenAlbumPropertiesAsync(IReadOnlyList<string> paths);
    Task ShareFilesAsync(IReadOnlyList<string> paths, string title);
    Task ShareTextAsync(string text, string title);


    void RevealInExplorer(string path);
    void OpenWithDialog(string path);
    void OpenConvert(string path);
    void HideFiles(IEnumerable<string> paths);
    void UnhideFiles(IEnumerable<string> paths);
    Task<IReadOnlyList<string>> MoveFilesToBinAsync(IEnumerable<string> paths);
    Task DeletePermanentlyAsync(IEnumerable<string> paths);
    Task OpenAsync(IEnumerable<string> paths, bool scanFolder = true);
    Task<string?> PickFolderPathAsync();
    Task RipAudioCdAsync(AudioCdDisc disc, string destinationFolder, Action<CdRipProgress> onProgress);
    Task OpenShuffledAsync(IEnumerable<string> paths);
    Task OpenRecentAsync(RecentlyPlayedItem item);
    Task SetQueuePathsAsync(IReadOnlyList<string> paths, int startIndex);
    Task OpenRemoteTracksAsync(IReadOnlyList<MusicTrack> tracks, int startIndex);
    void EnqueuePaths(IReadOnlyList<string> paths, bool playNext);
    void RefreshRecentlyPlayed();
    void ClearRecentlyPlayed();
    void RemoveRecentlyPlayed(RecentlyPlayedItem item);
    IReadOnlyList<SavedPlaylist> SavedPlaylists { get; }
    event Action? SavedPlaylistsChanged;
    Task<string?> PickPlaylistToImportAsync();
    Task<string?> PickPlaylistSaveLocationAsync(string suggestedName);
    Task<string?> PickPlaylistCoverAsync();
    Task<SavedPlaylist?> SetPlaylistCoverAsync(SavedPlaylist playlist, string? sourcePath);
    Task<SavedPlaylist?> SetPlaylistDescriptionAsync(SavedPlaylist playlist, string? description);
    Task<SavedPlaylist?> ImportPlaylistAsync(string playlistPath);
    Task<IReadOnlyList<string>> LoadPlaylistEntriesAsync(SavedPlaylist playlist);
    Task<IReadOnlyList<PlaylistSummary>> LoadPlaylistSummariesAsync();
    Task<SavedPlaylist?> CreatePlaylistAsync(NewPlaylist playlist, IReadOnlyList<PlaylistSong> songs);
    Task<bool> AddToPlaylistAsync(SavedPlaylist playlist, IReadOnlyList<PlaylistSong> songs);
    void RemoveSavedPlaylist(SavedPlaylist playlist);
    void RenameSavedPlaylist(SavedPlaylist playlist, string name);
    Task ExportPlaylistAsync(SavedPlaylist playlist, string destinationPath);
    Task MovePlaylistEntryAsync(SavedPlaylist playlist, int index, int offset);
    Task RemovePlaylistEntryAsync(SavedPlaylist playlist, int index);
    Task RefreshDiscAvailabilityAsync();
    Task EjectDiscAsync(bool isVideo);
    void ShowStatusNotice(string message, string? glyph = null);
    void Run(Func<Task> action);
}

// Implemented by library hub pages that can become empty, so the host can hide the hub title when empty.
public interface IHubEmptyAware
{
    bool IsLibraryEmpty { get; }
    event EventHandler? EmptyStateChanged;
}

/// <summary>A page that does not always scroll in the same place.</summary>
internal interface IHubScrolls
{
    event EventHandler? ScrollerChanged;
    /// <summary>Whether it shows Cover Flow, which does not scroll and can use all the height there is.</summary>
    bool IsCoverFlow => false;
}

/// <summary>A sidebar page that is made again when it is next opened, rather than kept.</summary>
internal interface IHubPage
{
    /// <summary>Lets go of what outlives the page, so that it can be freed. It is not shown again.</summary>
    void Close();
}
