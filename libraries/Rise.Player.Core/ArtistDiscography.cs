using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>An album in the user's library. <paramref name="OnDevice"/> is true when any of its songs is a file here.</summary>
public sealed record OwnedAlbum(string Title, uint Year, int SongCount, bool OnDevice);

/// <summary>A song in the user's library, by the path that plays it.</summary>
public sealed record OwnedSong(string Path, string Title, string Album, uint Year);

/// <summary>An album to show: one the library has (its position in the list given), or a service's release.</summary>
public sealed record DiscographyAlbum(int? Owned, StreamingHomeItem? Release, uint Year);

/// <summary>A song to show: one the library has (its position in the list given), or a service's song.</summary>
public sealed record DiscographySong(int? Owned, StreamingHomeItem? Song, int TrackNumber);

/// <summary>The songs to show for one album.</summary>
public sealed record DiscographySongGroup(string Album, uint Year, IReadOnlyList<DiscographySong> Songs);

/// <summary>
/// Joins an artist's albums and songs in the library with everything a streaming service has of theirs, so each is
/// listed once and plays from the library when the library has it. Each of the library's albums is placed in the first
/// section that lists it. Pure.
/// </summary>
public sealed class ArtistDiscography(IReadOnlyList<OwnedAlbum> owned)
{
    private HashSet<int> placed = [];

    /// <summary>
    /// One section's albums, newest first: the service's releases, with the library's own album in place of each it
    /// has. An album saved only in part from the service keeps the service's release, which has all of its songs.
    /// </summary>
    public IReadOnlyList<DiscographyAlbum> Place(IReadOnlyList<StreamingHomeItem> releases) => Place(releases, withRest: false);

    /// <summary>As <see cref="Place(IReadOnlyList{StreamingHomeItem})"/>, for the last section: the library's albums that no section listed are added.</summary>
    public IReadOnlyList<DiscographyAlbum> PlaceWithRest(IReadOnlyList<StreamingHomeItem> releases) => Place(releases, withRest: true);

    private IReadOnlyList<DiscographyAlbum> Place(IReadOnlyList<StreamingHomeItem> releases, bool withRest)
    {
        var placement = Ask("discography.place", With("owned", owned, Json.IReadOnlyListOwnedAlbum)
            .Add("releases", releases.Select(release => new ReleaseDto(release.Title, release.Year, release.TrackCount)).ToArray(), Json.ReleaseDtoArray)
            .Add("placed", placed.ToArray(), Json.Int32Array)
            .Add("withRest", withRest), Json.PlacementDto)!;
        placed = placement.Placed;
        return Array.ConvertAll(placement.Albums, album =>
            new DiscographyAlbum(album.Owned, album.Release is { } release ? releases[release] : null, album.Year));
    }

    /// <summary>
    /// Every song, grouped by album, newest album first. The library's own song stands in for the service's when both
    /// have it on the same album; the library's songs the service does not list follow in the same album or their own.
    /// </summary>
    public static IReadOnlyList<DiscographySongGroup> MergeSongs(IReadOnlyList<OwnedSong> owned, IReadOnlyList<StreamingAlbumSongs> albums)
    {
        var listed = albums.Select(album => new ListedAlbumDto(
            album.Album.Title, album.Album.Year, album.Songs.Select(song => new ListedSongDto(song.Title, song.QueuePath)).ToArray())).ToArray();
        var groups = Ask("discography.mergeSongs",
            With("owned", owned, Json.IReadOnlyListOwnedSong).Add("albums", listed, Json.ListedAlbumDtoArray), Json.SongGroupDtoArray)!;
        return Array.ConvertAll(groups, group => new DiscographySongGroup(group.Album, group.Year, Array.ConvertAll(group.Songs, song =>
            new DiscographySong(song.Owned, song.Listed is [var album, var place] ? albums[album].Songs[place] : null, song.TrackNumber))));
    }
}
