using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>
/// The queue path of a Spotify track played in full by Spotify's own web player: Spotify's own track URI,
/// <c>spotify:track:{id}</c>.
/// </summary>
public static class SpotifyTrackUri
{
    private const string Prefix = "spotify:track:";
    private const int IdLength = 22;

    public static string Create(string trackId) =>
        IsTrackId(trackId) ? Prefix + trackId : throw new ArgumentException("Not a Spotify track id.", nameof(trackId));

    public static bool IsSpotifyTrack(string? path) => TryGetTrackId(path, out _);

    public static bool TryGetTrackId(string? path, [NotNullWhen(true)] out string? trackId)
    {
        trackId = null;
        if (path is null || !path.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var candidate = path[Prefix.Length..];
        if (!IsTrackId(candidate)) return false;
        trackId = candidate;
        return true;
    }

    /// <summary>True for a Spotify track id: 22 letters and digits.</summary>
    public static bool IsTrackId([NotNullWhen(true)] string? id) =>
        id is { Length: IdLength } && id.All(char.IsAsciiLetterOrDigit);

    /// <summary>The track's page on open.spotify.com, which anyone can open.</summary>
    public static string WebUrl(string trackId) => $"https://open.spotify.com/track/{trackId}";

    /// <summary>The track id in a Spotify URI such as <c>spotify:track:{id}</c>; null for any other URI.</summary>
    public static string? IdFromUri(string? uri) => TryGetTrackId(uri, out var id) ? id : null;
}

public enum SpotifyBridgeMessageKind
{
    /// <summary>Spotify's web player is signed in and registered as a playback device, so songs can start.</summary>
    Ready,
    /// <summary>Full songs cannot play here; <see cref="SpotifyBridgeMessage.Message"/> says why.</summary>
    Unavailable,
    /// <summary>The page has a fresh access token, which the app's other Spotify requests can use.</summary>
    Token,
    /// <summary>A playback position, duration or play/pause change.</summary>
    State,
    /// <summary>A requested track is playing; carries its metadata.</summary>
    Loaded,
    /// <summary>A requested track could not be started.</summary>
    LoadFailed,
    /// <summary>The track finished.</summary>
    Ended,
    /// <summary>Playback failed after the track started.</summary>
    Error
}

/// <summary>A message posted by the Spotify web player bridge (see SpotifyBridge.js). Pure parsing, no I/O.</summary>
public sealed record SpotifyBridgeMessage(SpotifyBridgeMessageKind Kind)
{
    public bool IsPlaying { get; init; }
    public long PositionMs { get; init; }
    public long DurationMs { get; init; }
    public string RequestId { get; init; } = "";
    public string Message { get; init; } = "";

    /// <summary>For <see cref="SpotifyBridgeMessageKind.Unavailable"/>: the account has no Spotify Premium.</summary>
    public bool PremiumRequired { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string ArtworkUrl { get; init; } = "";

    /// <summary>How long the track took to start, from the request; logged to diagnose slow starts.</summary>
    public long StartMs { get; init; }

    public string AccessToken { get; init; } = "";
    public string ClientToken { get; init; } = "";

    /// <summary>When <see cref="AccessToken"/> expires, in Unix milliseconds; 0 when the page did not say.</summary>
    public long ExpiresAtMs { get; init; }

    public static bool TryParse(string? json, [NotNullWhen(true)] out SpotifyBridgeMessage? message)
    {
        message = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || KindOf(root.ReadString("type")) is not { } kind) return false;
            message = new SpotifyBridgeMessage(kind)
            {
                IsPlaying = root.TryGetProperty("playing", out var playing) && playing.ValueKind == JsonValueKind.True,
                PremiumRequired = root.TryGetProperty("premiumRequired", out var premium) && premium.ValueKind == JsonValueKind.True,
                PositionMs = ReadMilliseconds(root, "positionMs"),
                DurationMs = ReadMilliseconds(root, "durationMs"),
                StartMs = ReadMilliseconds(root, "startMs"),
                ExpiresAtMs = ReadMilliseconds(root, "expiresAtMs"),
                RequestId = root.ReadString("requestId"),
                Message = root.ReadString("message"),
                Title = root.ReadString("title"),
                Artist = root.ReadString("artist"),
                Album = root.ReadString("album"),
                ArtworkUrl = root.ReadString("artworkUrl"),
                AccessToken = root.ReadString("accessToken"),
                ClientToken = root.ReadString("clientToken"),
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static SpotifyBridgeMessageKind? KindOf(string type) => type switch
    {
        "ready" => SpotifyBridgeMessageKind.Ready,
        "unavailable" => SpotifyBridgeMessageKind.Unavailable,
        "token" => SpotifyBridgeMessageKind.Token,
        "state" => SpotifyBridgeMessageKind.State,
        "loaded" => SpotifyBridgeMessageKind.Loaded,
        "loadFailed" => SpotifyBridgeMessageKind.LoadFailed,
        "ended" => SpotifyBridgeMessageKind.Ended,
        "error" => SpotifyBridgeMessageKind.Error,
        _ => null
    };

    private static long ReadMilliseconds(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var ms)
            ? (long)Math.Max(0, Math.Round(ms))
            : 0;
}

/// <summary>Reads a Spotify playlist's own details from the web player's <c>fetchPlaylist</c> response. No I/O.</summary>
public static class SpotifyCollectionParser
{
    public static StreamingPlaylistDetails? ParsePlaylistDetails(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var playlist = document.RootElement.ReadObject("data")?.ReadObject("playlistV2");
            if (playlist is not { } p) return null;
            var name = p.ReadString("name");
            if (string.IsNullOrWhiteSpace(name)) return null;
            var curator = p.ReadObject("ownerV2")?.ReadObject("data")?.ReadString("name") ?? "";
            var description = System.Net.WebUtility.HtmlDecode(StripTags(p.ReadString("description")));
            var artwork = BestSource(p.ReadObject("images")?.ReadArray("items").FirstOrDefault());
            return new StreamingPlaylistDetails(name, curator, description, artwork);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Spotify's descriptions can carry links to other playlists as HTML; only their text is shown.
    private static string StripTags(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", "");

    private static string? BestSource(JsonElement? image)
    {
        if (image is not { ValueKind: JsonValueKind.Object } container) return null;
        return container.ReadArray("sources")
            .Select(source => (Url: source.ReadString("url"), Width: source.ReadInt("width")))
            .Where(source => source.Url.Length > 0)
            .OrderByDescending(source => source.Width)
            .Select(source => source.Url)
            .FirstOrDefault();
    }
}

/// <summary>The Spotify plan an account is on, as far as Rise Media Player needs to know.</summary>
public enum SpotifyPlan
{
    /// <summary>Spotify did not say (a failed or refused request).</summary>
    Unknown,
    /// <summary>Spotify Free, or any other plan without on-demand playback through Spotify's player API.</summary>
    Free,
    /// <summary>Spotify Premium, which Rise needs to play Spotify songs.</summary>
    Premium
}

/// <summary>Reads an account's plan from Spotify's <c>/v1/me</c> response. No I/O.</summary>
public static class SpotifyAccountParser
{
    /// <summary>
    /// The plan named by a Spotify product string, as Spotify's own clients see it (<c>premium</c>, <c>PREMIUM</c>,
    /// <c>free</c>, <c>open</c>). Unknown when empty.
    /// </summary>
    public static SpotifyPlan PlanFromProduct(string? product)
    {
        if (string.IsNullOrWhiteSpace(product)) return SpotifyPlan.Unknown;
        return product.Contains("premium", StringComparison.OrdinalIgnoreCase) ? SpotifyPlan.Premium : SpotifyPlan.Free;
    }

    /// <summary>Reads the plan from the product state Spotify's own clients load (<c>melody/v1/product_state</c>).</summary>
    public static SpotifyPlan ParseProductState(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return SpotifyPlan.Unknown;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return SpotifyPlan.Unknown;
            foreach (var name in new[] { "product", "type", "catalogue" })
                if (PlanFromProduct(root.ReadString(name)) is var plan and not SpotifyPlan.Unknown) return plan;
            return SpotifyPlan.Unknown;
        }
        catch (JsonException)
        {
            return SpotifyPlan.Unknown;
        }
    }

    public static SpotifyPlan ParsePlan(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return SpotifyPlan.Unknown;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return SpotifyPlan.Unknown;
            return PlanFromProduct(document.RootElement.ReadString("product"));
        }
        catch (JsonException)
        {
            return SpotifyPlan.Unknown;
        }
    }
}
