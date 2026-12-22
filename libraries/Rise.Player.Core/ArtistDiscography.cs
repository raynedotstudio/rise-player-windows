using System;
using System.Collections.Generic;
using System.Linq;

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
    private readonly HashSet<int> placed = [];

    /// <summary>
    /// One section's albums, newest first: the service's releases, with the library's own album in place of each it
    /// has. An album saved only in part from the service keeps the service's release, which has all of its songs.
    /// </summary>
    public IReadOnlyList<DiscographyAlbum> Place(IReadOnlyList<StreamingHomeItem> releases)
    {
        var distinct = releases.DistinctBy(release => (release.Title.Trim().ToUpperInvariant(), release.Year)).ToArray();
        var albums = new List<DiscographyAlbum>(distinct.Length);
        foreach (var release in distinct)
        {
            var sharesTitle = distinct.Count(other => SameTitle(other.Title, release.Title)) > 1;
            var match = FindOwned(release, sharesTitle);
            if (match is { } index) placed.Add(index);
            albums.Add(match is { } own && !IsPartOf(owned[own], release)
                ? new DiscographyAlbum(own, null, release.Year)
                : new DiscographyAlbum(null, release, release.Year));
        }
        return NewestFirst(albums);
    }

    /// <summary>As <see cref="Place"/>, for the last section: the library's albums that no section listed are added.</summary>
    public IReadOnlyList<DiscographyAlbum> PlaceWithRest(IReadOnlyList<StreamingHomeItem> releases)
    {
        var albums = Place(releases).ToList();
        for (var index = 0; index < owned.Count; index++)
        {
            if (placed.Add(index)) albums.Add(new DiscographyAlbum(index, null, owned[index].Year));
        }
        return NewestFirst(albums);
    }

    /// <summary>
    /// Every song, grouped by album, newest album first. The library's own song stands in for the service's when both
    /// have it on the same album; the library's songs the service does not list follow in the same album or their own.
    /// </summary>
    public static IReadOnlyList<DiscographySongGroup> MergeSongs(IReadOnlyList<OwnedSong> owned, IReadOnlyList<StreamingAlbumSongs> albums)
    {
        // The first of several copies is used; the others follow as songs the service does not list.
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var byTitle = new Dictionary<(string Album, string Title), int>();
        for (var index = 0; index < owned.Count; index++)
        {
            byPath.TryAdd(owned[index].Path, index);
            byTitle.TryAdd((Key(owned[index].Album), Key(owned[index].Title)), index);
        }

        var used = new HashSet<int>();
        var groups = new List<(string Album, uint Year, List<DiscographySong> Songs)>();
        foreach (var (album, songs) in albums)
        {
            if (songs.Count == 0) continue;
            var rows = new List<DiscographySong>(songs.Count);
            for (var position = 0; position < songs.Count; position++)
            {
                var song = songs[position];
                var found = song.QueuePath is { } path && byPath.TryGetValue(path, out var samePath) && !used.Contains(samePath) ? samePath
                    : byTitle.TryGetValue((Key(album.Title), Key(song.Title)), out var sameTitle) && !used.Contains(sameTitle) ? sameTitle
                    : (int?)null;
                if (found is { } own) used.Add(own);
                rows.Add(new DiscographySong(found, found is null ? song : null, position + 1));
            }
            groups.Add((album.Title, album.Year, rows));
        }

        foreach (var rest in Enumerable.Range(0, owned.Count).Where(index => !used.Contains(index)).GroupBy(index => Key(owned[index].Album)))
        {
            var rows = rest.Select(index => new DiscographySong(index, null, TrackNumber: 0));
            var group = groups.FindIndex(candidate => Key(candidate.Album) == rest.Key);
            if (group >= 0) groups[group].Songs.AddRange(rows);
            else groups.Add((owned[rest.First()].Album, rest.Max(index => owned[index].Year), rows.ToList()));
        }

        return groups
            .OrderByDescending(group => group.Year)
            .Select(group => new DiscographySongGroup(group.Album, group.Year, group.Songs))
            .ToArray();
    }

    // Some artists have several albums of one title, told apart by their years. Otherwise the title is enough: a
    // file's year is often that of a reissue.
    private int? FindOwned(StreamingHomeItem release, bool sharesTitle)
    {
        for (var index = 0; index < owned.Count; index++)
        {
            if (placed.Contains(index) || !SameTitle(owned[index].Title, release.Title)) continue;
            if (!sharesTitle || owned[index].Year == 0 || owned[index].Year == release.Year) return index;
        }
        return null;
    }

    private static bool IsPartOf(OwnedAlbum album, StreamingHomeItem release) =>
        !album.OnDevice && release.TrackCount > album.SongCount;

    // An album with no year goes last.
    private static IReadOnlyList<DiscographyAlbum> NewestFirst(IEnumerable<DiscographyAlbum> albums) =>
        albums.OrderByDescending(album => album.Year).ToArray();

    private static bool SameTitle(string first, string second) =>
        string.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase);

    // Case, spacing and punctuation differ between a file's tags and a service's titles.
    private static string Key(string text) => SmartQueuePicker.Normalize(text);
}
