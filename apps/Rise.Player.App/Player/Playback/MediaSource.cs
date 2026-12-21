using System;

namespace Rise.App.Player;

internal static class MediaSource
{
    internal static bool IsStream(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" or "rtsp" or "rtmp" or "rtmps" && !string.IsNullOrEmpty(uri.Host);

    internal static bool IsYouTube(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase));

    internal static bool IsYouTubeMusic(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && uri.Host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>A song played in full by Apple Music (<c>applemusic://song/{id}</c>) rather than by mpv.</summary>
    internal static bool IsAppleMusic(string source) => AppleMusicTrackUri.IsAppleMusicTrack(source);

    /// <summary>Anything played from the internet: network streams and Apple Music songs.</summary>
    internal static bool IsOnline(string source) => IsStream(source) || IsAppleMusic(source);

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
