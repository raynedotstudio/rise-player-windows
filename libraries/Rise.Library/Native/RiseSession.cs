namespace Rise.Library.Native;

/// <summary>How a freshly opened file returns to where it was left.</summary>
public enum ResumeStartKind
{
    FromStart = 0,
    /// <summary>Seek as soon as the file reports itself seekable.</summary>
    Seek = 1,
    /// <summary>Offer the position to the user.</summary>
    Offer = 2,
}

/// <summary>How a file starts, with the position to seek to or offer (0 for <see cref="ResumeStartKind.FromStart"/>).</summary>
public readonly record struct ResumeStart(ResumeStartKind Kind, long PositionMs);

/// <summary>One entry in the recently played list.</summary>
/// <param name="Elsewhere">The same song in the other places it was played from. Only read, never set.</param>
public sealed record RecentItem(string Path, string Title, string Artist, string Album, bool IsVideo, string? ArtworkUrl = null, string[]? Elsewhere = null);
