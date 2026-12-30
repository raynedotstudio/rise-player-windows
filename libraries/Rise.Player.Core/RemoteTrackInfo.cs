namespace Rise.App.Player;

/// <summary>
/// Display metadata for a remote track that has no file tags, such as an Apple Music track played from YouTube.
/// </summary>
public sealed record RemoteTrackInfo(string Title, string Artist, string Album, string? ArtworkUrl)
{
    /// <summary>True when the path plays only a service's short preview clip of a music video, not the whole video.</summary>
    public bool IsVideoPreview { get; init; }

    /// <summary>How long the track is; zero when its service did not say.</summary>
    public TimeSpan Duration { get; init; }
}

/// <summary>What to show of an item before the player has it. <see cref="Duration"/> is zero when it is not known.</summary>
/// <param name="Cover">What <see cref="StreamingClient.CoverOf"/> finds the picture inside its file by.</param>
/// <param name="NeedsReading">There is more to show once its file has been read.</param>
/// <param name="IsStream">Only told of an item that opens, as is <paramref name="IsVideo"/>.</param>
public sealed record SongDetails(
    string Title, string Artist, string Album, TimeSpan Duration, string? ArtworkUrl, string? Cover,
    bool NeedsReading = false, bool IsStream = false, bool IsVideo = false);
