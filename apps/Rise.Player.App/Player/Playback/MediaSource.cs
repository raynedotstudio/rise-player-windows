using System;
using System.Collections.Generic;

namespace Rise.App.Player;

/// <summary>Where an item's media comes from. What can be done with it follows from this (<see cref="MediaSource.ActionsFor(string?)"/>).</summary>
internal enum MediaOrigin
{
    /// <summary>A file on this PC.</summary>
    LocalFile,
    /// <summary>A CD, DVD or Blu-ray track.</summary>
    Disc,
    /// <summary>Played from the internet: a stream, an Apple Music song, or a music service link.</summary>
    Online
}

/// <summary>What the menus may offer for an item. Decided once, by origin, so no menu checks for streams itself.</summary>
[Flags]
internal enum MediaActions
{
    None = 0,
    Play = 1 << 0,
    /// <summary>Play next and Add to queue.</summary>
    Queue = 1 << 1,
    /// <summary>Saved playlists list file paths only, so they hold local files.</summary>
    AddToPlaylist = 1 << 2,
    ShareInfo = 1 << 3,
    ShareLink = 1 << 4,
    ShareFile = 1 << 5,
    /// <summary>Artist and album details pages and info.</summary>
    Details = 1 << 6,
    ShowInExplorer = 1 << 7,
    Properties = 1 << 8,
    /// <summary>Open with and Convert.</summary>
    FileTools = 1 << 9,
    HideFromLibrary = 1 << 10,
    Delete = 1 << 11,

    Disc = Play | Queue,
    Online = Play | Queue | ShareInfo | ShareLink | Details,
    LocalFile = Online | AddToPlaylist | ShareFile | ShowInExplorer | Properties | FileTools | HideFromLibrary | Delete,
    All = ~0,
}

internal static class MediaSource
{
    internal static MediaOrigin OriginOf(string source) =>
        IsOnline(source) ? MediaOrigin.Online
        : IsDisc(source) ? MediaOrigin.Disc
        : MediaOrigin.LocalFile;

    internal static MediaActions ActionsFor(string? source) => string.IsNullOrWhiteSpace(source)
        ? MediaActions.None
        : OriginOf(source) switch
        {
            MediaOrigin.Online => MediaActions.Online,
            MediaOrigin.Disc => MediaActions.Disc,
            _ => MediaActions.LocalFile
        };

    internal static bool Allows(string? source, MediaActions action) => (ActionsFor(source) & action) == action;

    /// <summary>
    /// True when Show album or Show artist has somewhere to go for an item: its media allows
    /// <see cref="MediaActions.Details"/>, and it either names the album or artist (<paramref name="name"/>) or is an
    /// Apple Music or Spotify item, whose service knows both by id. A file, stream or radio station that names neither
    /// has no page to open.
    /// </summary>
    internal static bool HasDetailsPage(string? source, string? name) =>
        Allows(source, MediaActions.Details) && (!string.IsNullOrWhiteSpace(name) || StreamingItemRef.TryParse(source, out _));

    /// <summary>What every item allows: an action is offered only when all of them support it.</summary>
    internal static MediaActions ActionsFor(IReadOnlyList<string> sources)
    {
        if (sources.Count == 0) return MediaActions.None;
        var actions = ActionsFor(sources[0]);
        for (var i = 1; i < sources.Count && actions != MediaActions.None; i++) actions &= ActionsFor(sources[i]);
        return actions;
    }

    internal static bool IsStream(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" or "rtsp" or "rtmp" or "rtmps" && !string.IsNullOrEmpty(uri.Host);

    internal static bool IsYouTube(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase));

    internal static bool IsYouTubeMusic(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && uri.Host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>A song played in full by Apple Music (<c>applemusic://song/{id}</c>) rather than by mpv.</summary>
    internal static bool IsAppleMusic(string source) => AppleMusicTrackUri.IsAppleMusicTrack(source);

    /// <summary>A track played in full by Spotify's own web player (<c>spotify:track:{id}</c>) rather than by mpv.</summary>
    internal static bool IsSpotify(string source) => SpotifyTrackUri.IsSpotifyTrack(source);

    /// <summary>An item a streaming service's own player plays, never mpv.</summary>
    internal static bool PlaysInService(string source) => IsAppleMusic(source) || IsSpotify(source);

    /// <summary>Anything played from the internet: network streams and Apple Music and Spotify songs.</summary>
    internal static bool IsOnline(string source) => IsStream(source) || PlaysInService(source);

    /// <summary>
    /// A web page anyone can open for an online item: its Apple Music or Spotify page, or its YouTube link. Null for local
    /// files and for other streams, whose addresses can carry private tokens.
    /// </summary>
    internal static string? PublicLinkFor(string? source)
    {
        if (AppleMusicTrackUri.TryGetSongId(source, out var songId)) return AppleMusicLink.SongUrl(songId, AppleMusicLink.DefaultStorefront);
        if (SpotifyTrackUri.TryGetTrackId(source, out var trackId)) return SpotifyTrackUri.WebUrl(trackId);
        if (source is null) return null;
        if (AppleMusicLinkParser.IsAppleMusicUrl(source) || SpotifyLinkParser.IsSpotifyUrl(source)) return source;
        return IsYouTube(source) || IsYouTubeMusic(source) ? source : null;
    }

    internal static bool IsDisc(string source) =>
        source.StartsWith("cdda://", StringComparison.OrdinalIgnoreCase) ||
        source.StartsWith("dvd://", StringComparison.OrdinalIgnoreCase) ||
        source.StartsWith("bd://", StringComparison.OrdinalIgnoreCase) ||
        source.StartsWith("dvdnav://", StringComparison.OrdinalIgnoreCase);

    internal static string ValidateStream(string source)
    {
        var address = source.Trim();
        if (!IsStream(address))
            throw new ArgumentException("Enter an absolute HTTP, HTTPS, RTSP, RTMP, or RTMPS media URL.");
        var uri = new Uri(address);
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("URLs with embedded credentials are not supported. Use a direct media URL without a username or password.");
        return uri.AbsoluteUri;
    }

    internal static bool IsSupported(string source) => IsOnline(source) || IsDisc(source) || MediaFormats.IsSupported(source);
    internal static bool IsMidi(string source) => !IsOnline(source) && !IsDisc(source) && MediaFormats.IsMidi(source);
    internal static string DisplayName(string source)
    {
        if (IsAppleMusic(source)) return "Apple Music";
        if (IsSpotify(source)) return "Spotify";
        if (IsDisc(source))
        {
            var (_, device) = DiscHelper.ParseDiscUri(source);
            var label = source.StartsWith("cdda://", StringComparison.OrdinalIgnoreCase) ? "Audio CD"
                : source.StartsWith("bd://", StringComparison.OrdinalIgnoreCase) ? "Blu-ray" : "DVD Video";
            return string.IsNullOrEmpty(device) ? label : $"{label} ({device})";
        }
        return IsStream(source) ? new Uri(source).GetLeftPart(UriPartial.Path) : System.IO.Path.GetFileName(source);
    }
}
