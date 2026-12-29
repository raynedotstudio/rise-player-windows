using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>How a pasted link was recognised.</summary>
public enum StreamingLinkService { AppleMusic, Spotify }

/// <summary>
/// A recognised streaming link. For Apple Music, <see cref="Id"/> is the iTunes lookup id (null
/// when the link has none); for Spotify, <see cref="SpotifyKind"/> is track, album, artist, playlist, show or episode.
/// </summary>
public sealed record StreamingLink(StreamingLinkService Service, string? Id, string? SpotifyKind);

/// <summary>Streaming links and YouTube matching. Networking stays in the caller.</summary>
public static class RiseStreaming
{
    /// <summary>Recognises an Apple Music or Spotify link, or returns null.</summary>
    public static StreamingLink? ParseLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        Check(RiseNative.rise_streaming_parse_link(url, out var json));
        var link = TakeJson(json, RiseJsonContext.Default.StreamingLinkDto);
        return link switch
        {
            null => null,
            { Service: "appleMusic" } => new StreamingLink(StreamingLinkService.AppleMusic, link.LookupId, null),
            { Service: "spotify" } => new StreamingLink(StreamingLinkService.Spotify, link.Id, link.Kind),
            _ => null,
        };
    }
}

/// <summary>Repeat-mode rules. Modes are 0 = off, 1 = all, 2 = one.</summary>
public static class RiseRepeat
{
    public static byte Next(byte current, bool queueHasMultiple)
    {
        Check(RiseNative.rise_repeat_mode_next(current, queueHasMultiple, out var next));
        return next;
    }
}
