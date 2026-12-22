using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// The one place that decides where a music video plays from. Routes are tried in order and the first to answer wins:
/// the official upload on YouTube, which mpv plays as video through yt-dlp, then the service's own short preview clip.
/// A new route, such as the service's own player, is added here ahead of the others; callers only ever get a path to
/// play, so they do not change.
/// </summary>
internal static class MusicVideoResolver
{
    /// <summary>
    /// A path that plays <paramref name="video"/> (a <see cref="MusicTrack"/> with <see cref="MusicTrack.IsVideo"/>
    /// set); null when it cannot be played. A result equal to the video's <see cref="MusicTrack.PreviewUrl"/> is the
    /// preview clip, not the whole video.
    /// </summary>
    internal static async Task<string?> ResolveAsync(MusicTrack video, CancellationToken cancellationToken)
    {
        if (await YtDlp.ResolveMusicVideoAsync(video, cancellationToken).ConfigureAwait(false) is { } watchUrl)
            return watchUrl;
        return string.IsNullOrWhiteSpace(video.PreviewUrl) ? null : video.PreviewUrl;
    }
}
