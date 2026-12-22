namespace Rise.App.Player;

/// <summary>
/// Display metadata for a remote track that has no file tags, such as an Apple Music track played from YouTube.
/// </summary>
public sealed record RemoteTrackInfo(string Title, string Artist, string Album, string? ArtworkUrl)
{
    /// <summary>True when the path plays only a service's short preview clip of a music video, not the whole video.</summary>
    public bool IsVideoPreview { get; init; }
}
