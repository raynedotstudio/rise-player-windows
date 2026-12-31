using System.Collections.Generic;

namespace Rise.Amm;

/// <summary>The subtitles inside a video (<c>rise-player-core/rise-core/src/media/details/subtitles</c>).</summary>
public sealed record EmbeddedSubtitles(bool CanEdit, IReadOnlyList<SubtitleTrack> Tracks);

public sealed record SubtitleTrack(ulong Id, string Language, string Title, string Format, bool IsForced, bool IsForDeaf);

/// <summary>What is in a file of subtitles. The language is as its name says it, or blank.</summary>
public sealed record SubtitleFile(int Count, string Language, bool IsForced);

public sealed record NewSubtitles(string Path, string Language, string Title, bool IsForced);

public sealed record SubtitleEdit(IReadOnlyList<ulong> Remove, IReadOnlyList<NewSubtitles> Add);
