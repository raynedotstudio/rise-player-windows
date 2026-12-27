using System.Collections.Generic;

namespace Rise.Amm;

/// <summary>The songs of an album and what they have alike (<c>native/rise-core/src/media/details/album.rs</c>).</summary>
/// <param name="Details">What differs is empty here, except for the artwork, which is then the first there is.</param>
/// <param name="Mixed">The names of the members that differ.</param>
public sealed record AlbumTags(TagDetails Details, IReadOnlyList<string> Mixed, IReadOnlyList<AlbumSong> Songs);

public sealed record AlbumSong(string Path, bool IsKnown, string Title, uint Track, uint Disc, long DurationMs, int Kbps);

/// <summary>What to change in the songs of an album. Null stays as it is.</summary>
public sealed record AlbumUpdate(IReadOnlyList<string> Paths, AlbumEdit Edit, IReadOnlyList<AlbumSongEdit> Songs);

public sealed record AlbumEdit(
    string? Album, string? AlbumArtist, string? Artist, string? Genres, string? Year, string? TrackCount, string? Disc, string? DiscCount,
    string? Composers, string? Conductor, string? Grouping, string? Publisher, string? EncodedBy, string? Copyright, string? Comment,
    double? Rating, byte[]? Artwork);

public sealed record AlbumSongEdit(string Path, string? Title, string? Track);

public sealed record AlbumFailure(string Path, string Error);
