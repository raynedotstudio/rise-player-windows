using System;
using System.Collections.Generic;
using Rise.App.Player.Services;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What the menus may offer for an item. Decided once, by where it is from, so no menu checks for
/// streams itself. The values are those of the core's <c>RiseMediaAction</c>.</summary>
[Flags]
internal enum MediaActions
{
    None = 0,
    Play = 1 << 0,
    /// <summary>Play next and Add to queue.</summary>
    Queue = 1 << 1,
    /// <summary>A disc is not always in its drive, so playlists hold files and what is online.</summary>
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

    All = ~0,
}

/// <summary>What a queue path is and allows, going by its look alone. The core decides.</summary>
internal static class MediaSource
{
    internal static MediaActions ActionsFor(string? source) =>
        string.IsNullOrWhiteSpace(source) ? MediaActions.None : (MediaActions)RiseMedia.SourceOf(source).Actions;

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

    internal static bool IsStream(string source) => RiseMedia.SourceOf(source).IsStream;

    internal static bool IsYouTube(string source) => RiseMedia.SourceOf(source).IsYouTube;

    internal static bool IsYouTubeMusic(string source) => RiseMedia.SourceOf(source).IsYouTubeMusic;

    /// <summary>A song played in full by Apple Music (<c>applemusic://song/{id}</c>) rather than by mpv.</summary>
    internal static bool IsAppleMusic(string source) => AppleMusicTrackUri.IsAppleMusicTrack(source);

    /// <summary>A track played in full by Spotify's own web player (<c>spotify:track:{id}</c>) rather than by mpv.</summary>
    internal static bool IsSpotify(string source) => SpotifyTrackUri.IsSpotifyTrack(source);

    /// <summary>An item a streaming service's own player plays, never mpv.</summary>
    internal static bool PlaysInService(string source) => IsAppleMusic(source) || IsSpotify(source);

    /// <summary>Anything played from the internet: network streams and Apple Music and Spotify songs.</summary>
    internal static bool IsOnline(string source) =>
        RiseMedia.SourceOf(source) is { IsStream: true } or { IsAppleMusic: true } or { IsSpotify: true };

    /// <summary>
    /// A web page anyone can open for an online item: its Apple Music or Spotify page, or its YouTube link. Null for local
    /// files and for other streams, whose addresses can carry private tokens.
    /// </summary>
    internal static string? PublicLinkFor(string? source) =>
        source is null ? null : Ask("media.publicLink", With("path", source), Json.String);

    internal static bool IsDisc(string source) => RiseMedia.SourceOf(source).IsDisc;

    internal static string ValidateStream(string source)
    {
        var (address, problem) = Ask("media.validateStream", With("address", source), Json.StreamAddressDto)!;
        return address ?? throw new ArgumentException(Describe(problem == "hasCredentials" ? OpenRefusal.HasCredentials : OpenRefusal.NotAnAddress));
    }

    internal static string Describe(OpenRefusal refusal) => refusal switch
    {
        OpenRefusal.NothingGiven => Strings.Get("Vm_No_Media_Supplied.Text"),
        OpenRefusal.StreamingIsOff => Strings.Get("Vm_Streaming_Disabled.Text"),
        OpenRefusal.NeedsYtDlp => Strings.Get("Vm_YtDlp_Missing.Text"),
        OpenRefusal.HasCredentials => "URLs with embedded credentials are not supported. Use a direct media URL without a username or password.",
        OpenRefusal.NotAnAddress => "Enter an absolute HTTP, HTTPS, RTSP, RTMP, or RTMPS media URL.",
        _ => Strings.Get("Vm_Unsupported_Source.Text"),
    };

    internal static bool IsSupported(string source) => RiseMedia.SourceOf(source).IsSupported;

    internal static string DisplayName(string source) => Ask("media.displayName", With("path", source), Json.String)!;
}
