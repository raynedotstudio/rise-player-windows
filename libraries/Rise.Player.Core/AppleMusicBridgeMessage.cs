using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Rise.App.Player;

public enum AppleMusicBridgeMessageKind
{
    /// <summary>The web player is ready; <see cref="AppleMusicBridgeMessage.IsAuthorized"/> says whether a subscriber is signed in.</summary>
    Ready,
    /// <summary>Apple's web app renewed the sign-in; carries its tokens.</summary>
    Session,
    /// <summary>A playback position, duration or play/pause change.</summary>
    State,
    /// <summary>A requested song is queued and starting; carries its metadata.</summary>
    Loaded,
    NowPlaying,
    /// <summary>A requested song could not be queued.</summary>
    LoadFailed,
    /// <summary>The song finished.</summary>
    Ended,
    /// <summary>Playback failed after the song started.</summary>
    Error,
    /// <summary>The warm-up finished; <see cref="AppleMusicBridgeMessage.StartMs"/> is how long it took and
    /// <see cref="AppleMusicBridgeMessage.Message"/> what it did.</summary>
    WarmedUp
}

/// <summary>
/// A message posted by the Apple Music web player bridge (see AppleMusicBridge.js). Pure parsing, no I/O.
/// </summary>
public sealed record AppleMusicBridgeMessage(AppleMusicBridgeMessageKind Kind)
{
    public bool IsAuthorized { get; init; }
    public bool IsPlaying { get; init; }
    public long PositionMs { get; init; }
    public long DurationMs { get; init; }
    public string RequestId { get; init; } = "";
    public string Message { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string ArtworkUrl { get; init; } = "";

    /// <summary>The song's full length as listed in the catalog, which a preview clip is much shorter than.</summary>
    public long CatalogDurationMs { get; init; }

    /// <summary>How long Apple's player took to queue the song, then to start it; used to diagnose slow starts.</summary>
    public long QueueMs { get; init; }
    public long StartMs { get; init; }

    /// <summary>For a slow start only: when playback reached each stage, and the slowest requests.</summary>
    public string Diagnostics { get; init; } = "";

    /// <summary>The renewed sign-in of a <see cref="AppleMusicBridgeMessageKind.Session"/> message. Never logged.</summary>
    public string DeveloperToken { get; init; } = "";
    public string UserToken { get; init; } = "";
    public string Storefront { get; init; } = "";

    public static bool TryParse(string? json, [NotNullWhen(true)] out AppleMusicBridgeMessage? message)
    {
        message = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (KindOf(root.ReadString("type")) is not { } kind) return false;
            message = new AppleMusicBridgeMessage(kind)
            {
                IsAuthorized = ReadBool(root, "authorized"),
                IsPlaying = ReadBool(root, "playing"),
                PositionMs = ReadMilliseconds(root, "positionMs"),
                DurationMs = ReadMilliseconds(root, "durationMs"),
                CatalogDurationMs = ReadMilliseconds(root, "catalogDurationMs"),
                QueueMs = ReadMilliseconds(root, "queueMs"),
                StartMs = ReadMilliseconds(root, "startMs"),
                RequestId = root.ReadString("requestId"),
                Message = root.ReadString("message"),
                Title = root.ReadString("title"),
                ArtworkUrl = root.ReadString("artworkUrl"),
                DeveloperToken = root.ReadString("developerToken"),
                UserToken = root.ReadString("userToken"),
                Storefront = root.ReadString("storefront"),
                Diagnostics = root.ReadString("diagnostics"),
                Artist = root.ReadString("artist"),
                Album = root.ReadString("album")
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static AppleMusicBridgeMessageKind? KindOf(string type) => type switch
    {
        "ready" => AppleMusicBridgeMessageKind.Ready,
        "session" => AppleMusicBridgeMessageKind.Session,
        "state" => AppleMusicBridgeMessageKind.State,
        "loaded" => AppleMusicBridgeMessageKind.Loaded,
        "nowPlaying" => AppleMusicBridgeMessageKind.NowPlaying,
        "loadFailed" => AppleMusicBridgeMessageKind.LoadFailed,
        "ended" => AppleMusicBridgeMessageKind.Ended,
        "error" => AppleMusicBridgeMessageKind.Error,
        "warmedUp" => AppleMusicBridgeMessageKind.WarmedUp,
        _ => null
    };

    private static bool ReadBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long ReadMilliseconds(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var ms)
            ? (long)Math.Max(0, Math.Round(ms))
            : 0;
}

public static class AppleMusicPlaybackRules
{
    // Apple's preview clips run about 30 seconds; a little slack covers rounding in the reported duration.
    private const long PreviewClipMs = 35_000;

    /// <summary>
    /// True when Apple Music is playing a preview clip in place of a full-length song, which happens when the
    /// account has no active subscription or the browser cannot play protected audio.
    /// </summary>
    public static bool IsPreviewOnly(long catalogDurationMs, long playbackDurationMs) =>
        playbackDurationMs > 0 && playbackDurationMs <= PreviewClipMs && catalogDurationMs > PreviewClipMs + 10_000;

    // Apple's player can report its playhead rounded down to the second, so a report up to this far behind the
    // locally advanced clock is rounding, not a real jump back.
    private const long CoarseReportToleranceMs = 1_500;

    /// <summary>
    /// Combines a position reported by Apple's player with the locally advanced clock. While playback runs, a report a
    /// little behind the clock is coarse rounding and is ignored, so the position (and synced lyrics) never steps
    /// backwards; anything else (a seek, a pause, a stall) takes the reported position.
    /// </summary>
    public static long ReconcilePosition(long clockMs, long reportedMs, bool clockRunning, bool isPlaying) =>
        clockRunning && isPlaying && reportedMs <= clockMs && clockMs - reportedMs < CoarseReportToleranceMs
            ? clockMs
            : reportedMs;
}
