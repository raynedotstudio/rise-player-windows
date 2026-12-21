namespace Rise.Library;

/// <summary>
/// A song with no file that joins the library's pages and search as if it were indexed, such as one saved
/// in a streaming service's library. <paramref name="Path"/> is what the player opens; times are Unix epoch milliseconds.
/// </summary>
public sealed record RemoteLibrarySong(
    string Path,
    string Title,
    string Album,
    string Artist,
    string Genre,
    uint Year,
    uint TrackNumber,
    long DurationMs,
    long AddedMs);
