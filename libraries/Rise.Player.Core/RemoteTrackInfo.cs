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

    /// <summary>
    /// These details with whatever they leave out taken from <paramref name="known"/>: a live broadcast, say, may name
    /// no song or artist, and then shows as its station.
    /// </summary>
    public RemoteTrackInfo FilledFrom(RemoteTrackInfo known) => this with
    {
        Title = string.IsNullOrWhiteSpace(Title) ? known.Title : Title,
        Artist = string.IsNullOrWhiteSpace(Artist) ? known.Artist : Artist,
        Album = string.IsNullOrWhiteSpace(Album) ? known.Album : Album,
        ArtworkUrl = string.IsNullOrWhiteSpace(ArtworkUrl) ? known.ArtworkUrl : ArtworkUrl,
    };
}
