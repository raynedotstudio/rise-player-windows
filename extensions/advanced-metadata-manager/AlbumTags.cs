using System.Collections.Generic;

namespace Rise.Amm;

/// <summary>The songs of an album and what they have alike (<c>rise-player-core/rise-core/src/media/details/album.rs</c>).</summary>
/// <param name="Details">What differs is empty here, except for the artwork, which is then the first there is.</param>
/// <param name="Mixed">The names of the members that differ.</param>
/// <param name="Values">Every value of those that differ, by the name of the member.</param>
public sealed record AlbumTags(
    TagDetails Details, IReadOnlyList<string> Mixed, IReadOnlyDictionary<string, AlbumValue[]> Values, IReadOnlyList<AlbumSong> Songs, AlbumFacts Files);

/// <summary>What the files of an album are like together. The dates are the first and the last of any, in Unix milliseconds.</summary>
/// <param name="Folder">Null when no folder holds them all.</param>
/// <param name="Bytes">Null when none of them is there.</param>
public sealed record AlbumFacts(string? Folder, IReadOnlyList<string> Kinds, int Found, long? Bytes, long? CreatedMs, long? ModifiedMs);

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
    IReadOnlyList<string> Paths, TagEdit Edit, IReadOnlyList<AlbumSongEdit> Songs, IReadOnlyDictionary<string, ValueChange> Values);

public sealed record AlbumSongEdit(string Path, string? Title, string? Track, string? Disc);

/// <summary>A song as the user has it now, and as it was.</summary>
public sealed record TypedSong(string Path, bool IsKnown, string Title, string Track, string Disc, AlbumSongEdit Before);

/// <summary>A song in the list, before it is put in another order.</summary>
public sealed record NumberedSong(uint Disc, uint Track, bool IsKnown);

/// <summary>A line of the list in its new order: the heading of a disc, or a song by its place before.</summary>
public sealed record SongLine(uint? Disc = null, int? Song = null);

/// <summary>Where a song is now. It keeps its number when <paramref name="Track"/> is null.</summary>
public sealed record SongPlace(int Song, uint Disc, uint? Track);

public sealed record AlbumFailure(string Path, string Error);
