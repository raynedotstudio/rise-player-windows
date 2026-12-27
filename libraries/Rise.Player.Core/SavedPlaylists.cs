using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A reference to a playlist file, with the user's own cover and description for it.</summary>
public sealed record SavedPlaylist(string Name, string FilePath, string? CoverPath = null, string? Description = null);

/// <summary>A song to put in a playlist. The details matter only for one without a file.</summary>
public sealed record PlaylistSong(string Path, string Title = "", string Artist = "", string Album = "", string? ArtworkUrl = null, long DurationMs = 0);

/// <summary>What a new playlist is made of. The picture at <paramref name="CoverPath"/> is copied.</summary>
public sealed record NewPlaylist(string Name, string? Description = null, string? CoverPath = null);

/// <param name="CoverProblem">Why the cover could not be copied; the playlist is there without it.</param>
public sealed record CreatedPlaylist(SavedPlaylist Playlist, string? CoverProblem);

/// <summary>A playlist's length. The running time is that of the tracks in the library.</summary>
/// <param name="Problem">Why the file could not be read.</param>
public sealed record PlaylistSummary(SavedPlaylist Playlist, int TrackCount, long DurationMs, string? Problem)
{
    public string Name => Playlist.Name;
    public TimeSpan Duration => TimeSpan.FromMilliseconds(DurationMs);
}

/// <summary>
/// The user's playlists: the list of them, which the settings hold, and their files. A playlist is known by its file.
/// These read and write files, so call them away from the UI thread where that may be slow. Each can throw
/// <see cref="RiseCoreException"/>, whose message can be shown.
/// </summary>
/// <param name="folder">Where playlists made in the app are kept, and the covers.</param>
public sealed class SavedPlaylists(RiseSettings settings, string folder)
{
    /// <summary>The kinds of file a playlist can be.</summary>
    public static readonly string[] Extensions = [".m3u", ".m3u8", ".pls", ".xspf"];

    /// <summary>Raised, on the thread that did it, after the list has changed.</summary>
    public event Action? Changed;

    public SavedPlaylist[] All() => settings.Playlists(folder, "all", null, Json.SavedPlaylistArray)!;

    public PlaylistSummary[] Summaries(RiseLibraryIndex? library) =>
        settings.Playlists(folder, "summaries", null, Json.PlaylistSummaryArray, library)!;

    /// <summary>The tracks, as paths and addresses that can be opened.</summary>
    public string[] Entries(SavedPlaylist playlist) => settings.Playlists(folder, "entries", Of(playlist), Json.StringArray)!;

    /// <summary>Makes a playlist with a new file.</summary>
    public CreatedPlaylist Create(NewPlaylist playlist, PlaylistSong[] songs) => Told(settings.Playlists(folder, "create",
        With("new", playlist, Json.NewPlaylist).Add("songs", songs, Json.PlaylistSongArray), Json.CreatedPlaylist)!);

    /// <summary>Adds a playlist file, which stays where it is; null when it has no tracks.</summary>
    public SavedPlaylist? Import(string path) =>
        settings.Playlists(folder, "import", With("path", path), Json.SavedPlaylist) is { } added ? Told(added) : null;

    /// <summary>Changes the name in the list only: the file keeps its own.</summary>
    public void Rename(SavedPlaylist playlist, string name) => Told(Do("rename", Of(playlist).Add("name", name)));

    /// <summary>Takes the playlist out of the list. Its file stays.</summary>
    public void Remove(SavedPlaylist playlist) => Told(Do("remove", Of(playlist)));

    /// <summary>Copies a picture as the playlist's cover. With null it has none of its own.</summary>
    public SavedPlaylist SetCover(SavedPlaylist playlist, string? picture) =>
        Told(settings.Playlists(folder, "setCover", Of(playlist).Add("picture", picture), Json.SavedPlaylist)!);

    /// <summary>Also changes it in the file, when that is of a kind that has one. Blank is none.</summary>
    public SavedPlaylist SetDescription(SavedPlaylist playlist, string? description) =>
        Told(settings.Playlists(folder, "setDescription", Of(playlist).Add("description", description), Json.SavedPlaylist)!);

    /// <summary>Adds tracks at the end, but for those it has.</summary>
    public void Append(SavedPlaylist playlist, PlaylistSong[] songs) => Do("append", Of(playlist).Add("songs", songs, Json.PlaylistSongArray));

    /// <summary>Swaps a track with the one <paramref name="offset"/> places on, if there is one.</summary>
    public void MoveEntry(SavedPlaylist playlist, int index, int offset) => Do("moveEntry", Of(playlist).Add("index", index).Add("offset", offset));

    public void RemoveEntry(SavedPlaylist playlist, int index) => Do("removeEntry", Of(playlist).Add("index", index));

    /// <summary>Writes a copy to a new file, whose extension says of what kind.</summary>
    public void Export(SavedPlaylist playlist, string path) => Do("export", Of(playlist).Add("path", path));

    /// <summary>Writes any tracks to a new playlist file.</summary>
    public void Write(string path, string[] entries) => Do("write", With("path", path).Add("entries", entries, Json.StringArray));

    /// <summary>The favourites, which are made when they are not there, with <paramref name="name"/> for a name.</summary>
    public SavedPlaylist Favourites(string name)
    {
        var before = All().Length;
        var playlist = settings.Playlists(folder, "favourites", With("name", name), Json.SavedPlaylist)!;
        if (All().Length != before) Changed?.Invoke();
        return playlist;
    }

    public bool IsFavourites(SavedPlaylist playlist) =>
        string.Equals(playlist.FilePath, Path.Combine(folder, "Favourites.m3u8"), StringComparison.OrdinalIgnoreCase);

    /// <summary>The paths of the favourites, with those whose files are out of reach for now.</summary>
    public string[] FavouritePaths() => settings.Playlists(folder, "favouritePaths", null, Json.StringArray)!;

    /// <summary>What the streamed songs in the playlists are called.</summary>
    public PlaylistSong[] SongDetails() => settings.Playlists(folder, "songDetails", null, Json.PlaylistSongArray)!;

    /// <summary>Gives how many were not there yet.</summary>
    public int AddFavourites(PlaylistSong[] songs) =>
        settings.Playlists(folder, "addFavourites", With("songs", songs, Json.PlaylistSongArray), Json.Int32);

    /// <summary>
    /// Makes the favourites have the songs a streaming service has as liked, besides the user's own. One the user takes
    /// out stays out, and one the service no longer has goes. Gives whether anything changed.
    /// </summary>
    public bool FollowFavourites(PlaylistSong[] songs) =>
        settings.Playlists(folder, "followFavourites", With("songs", songs, Json.PlaylistSongArray), Json.Boolean);

    public void RemoveFavourites(string[] paths) => Do("removeFavourites", With("paths", paths, Json.StringArray));

    private string? Do(string method, RiseArguments arguments) => settings.Playlists(folder, method, arguments, Json.String);

    private T Told<T>(T answer)
    {
        Changed?.Invoke();
        return answer;
    }

    private static RiseArguments Of(SavedPlaylist playlist) => With("playlist", playlist, Json.SavedPlaylist);
}
