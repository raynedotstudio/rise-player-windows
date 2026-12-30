using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>An item of a menu, as its card or row says it.</summary>
internal sealed record SongsEntry(IReadOnlyList<string> Paths, string Title, string Artist, string Album, string? ArtworkUrl, TimeSpan Duration, bool IsVideo);

/// <summary>Why an item has no songs: its service did not say what is behind <paramref name="Link"/>, or there is nothing to play the video from.</summary>
internal sealed record NoSongs(string Kind, StreamingProblem? Problem, string? Link);

/// <param name="Problem">Null also when there is nothing worth saying.</param>
internal sealed record FoundSongs(PlaylistSong[] Songs, NoSongs? Problem);

/// <summary>A song of a playlist, by what its album is called.</summary>
public sealed record SongOnAlbum(string Album, string Artist, bool IsVideo);

/// <summary>The top of an artist's or album's page: motion artwork to stream and/or Apple's background colour, as <c>0xRRGGBB</c>.</summary>
public sealed record PageHero(Uri? Video, int? Background);
