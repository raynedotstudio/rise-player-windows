using System.Collections.Generic;

namespace Rise.Amm;

/// <summary>The songs of an album and what they have alike (<c>native/rise-core/src/media/details/album.rs</c>).</summary>
/// <param name="Details">What differs is empty here, except for the artwork, which is then the first there is.</param>
/// <param name="Mixed">The names of the members that differ.</param>
/// <param name="Values">Every value of those that differ, by the name of the member.</param>
public sealed record AlbumTags(
    TagDetails Details, IReadOnlyList<string> Mixed, IReadOnlyDictionary<string, AlbumValue[]> Values, IReadOnlyList<AlbumSong> Songs);

/// <summary>A value, and how many songs have it.</summary>
public sealed record AlbumValue(string Text, int Count);

/// <summary>What to do with the separate values of a member that differs.</summary>
/// <param name="Replace">Only in the songs that have them.</param>
/// <param name="Add">To every song.</param>
public sealed record ValueChange(IReadOnlyList<ValueReplace> Replace, IReadOnlyList<string> Add);

/// <param name="To">Blank to take it away.</param>
public sealed record ValueReplace(string From, string To);

public sealed record AlbumSong(string Path, bool IsKnown, string Title, uint Track, uint Disc, long DurationMs, int Kbps);

/// <summary>What to change in the songs of an album. Null stays as it is.</summary>
public sealed record AlbumUpdate(
    IReadOnlyList<string> Paths, AlbumEdit Edit, IReadOnlyList<AlbumSongEdit> Songs, IReadOnlyDictionary<string, ValueChange> Values);

public sealed record AlbumEdit(
    string? Album, string? AlbumArtist, string? Artist, string? Genres, string? Year, string? TrackCount, string? Disc, string? DiscCount,
    string? Composers, string? Conductor, string? Grouping, string? Publisher, string? EncodedBy, string? Copyright, string? Comment,
    double? Rating, byte[]? Artwork);

public sealed record AlbumSongEdit(string Path, string? Title, string? Track, string? Disc);

public sealed record AlbumFailure(string Path, string Error);
