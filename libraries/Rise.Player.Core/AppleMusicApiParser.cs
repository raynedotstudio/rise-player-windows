using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>One page of songs from the Apple Music API, and the relative path of the next page when there is one.</summary>
public sealed record AppleMusicTrackPage(IReadOnlyList<MusicTrack> Tracks, string? Next)
{
    public static AppleMusicTrackPage Empty { get; } = new(Array.Empty<MusicTrack>(), null);
}

/// <summary>
/// Pure parsing for Apple Music API (<c>/v1/catalog</c> and <c>/v1/me/library</c>) song lists. No I/O.
/// </summary>
public static partial class AppleMusicApiParser
{
    private const int ArtworkSize = 600;

    /// <summary>
    /// Reads the songs in a resource list. Music videos and entries without a name are skipped.
    /// A song with play parameters gets an <see cref="MusicTrack.AppleMusicId"/> (its catalog id when it has one),
    /// so Apple Music can play it; one without (unavailable in the storefront) can still be matched elsewhere.
    /// </summary>
    public static AppleMusicTrackPage ParseTracks(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var tracks = new List<MusicTrack>();
            foreach (var resource in root.ReadArray("data"))
            {
                if (TryParseSong(resource) is { } track)
                    tracks.Add(track);
            }
            var next = root.ReadString("next");
            return new AppleMusicTrackPage(tracks, string.IsNullOrWhiteSpace(next) ? null : next);
        }
        catch (JsonException)
        {
            return AppleMusicTrackPage.Empty;
        }
    }

    /// <summary>
    /// Reads a playlist resource (catalog or library). The description is the playlist's own text, or Apple's
    /// editorial notes for a curated playlist, as plain text. Null when the response has no named playlist.
    /// </summary>
    public static StreamingPlaylistDetails? ParsePlaylist(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var resource = document.RootElement.ReadArray("data").FirstOrDefault();
            if (resource.ReadObject("attributes") is not { } attributes) return null;
            var name = attributes.ReadString("name");
            if (string.IsNullOrWhiteSpace(name)) return null;

            var description = FirstText(
                attributes.ReadObject("description")?.ReadString("standard"),
                attributes.ReadObject("description")?.ReadString("short"),
                attributes.ReadObject("editorialNotes")?.ReadString("standard"),
                attributes.ReadObject("editorialNotes")?.ReadString("short"));
            return new StreamingPlaylistDetails(
                name,
                attributes.ReadString("curatorName"),
                PlainText(description),
                AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a radio station resource as the single endless item that plays it. Null when the response has no
    /// named station.
    /// </summary>
    public static MusicTrack? ParseStation(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var resource = document.RootElement.ReadArray("data").FirstOrDefault();
            var id = resource.ReadString("id");
            if (!AppleMusicTrackUri.IsStationId(id) || resource.ReadObject("attributes") is not { } attributes) return null;
            var name = attributes.ReadString("name");
            if (string.IsNullOrWhiteSpace(name)) return null;
            return new MusicTrack(
                name,
                "Apple Music Radio",
                "",
                AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize),
                null,
                TimeSpan.Zero)
            {
                AppleMusicId = id
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string FirstText(params string?[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value)) return value;
        return "";
    }

    // Editorial notes carry light HTML (<b>, <i>, <br />); the page shows them as text.
    private static string PlainText(string html)
    {
        var text = HtmlTag().Replace(LineBreakTag().Replace(html, "\n"), "");
        return WebUtility.HtmlDecode(text).Trim();
    }

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();

    private static MusicTrack? TryParseSong(JsonElement resource)
    {
        var type = resource.ReadString("type");
        if (type is not ("songs" or "library-songs")) return null;
        if (resource.ReadObject("attributes") is not { } attributes) return null;

        var title = attributes.ReadString("name");
        if (string.IsNullOrWhiteSpace(title)) return null;

        var previewUrl = attributes.ReadArray("previews").FirstOrDefault().ReadString("url");
        return new MusicTrack(
            title,
            attributes.ReadString("artistName"),
            attributes.ReadString("albumName"),
            AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize),
            string.IsNullOrWhiteSpace(previewUrl) ? null : previewUrl,
            TimeSpan.FromMilliseconds(Math.Max(0, attributes.ReadInt("durationInMillis"))))
        {
            AppleMusicId = PlayableId(resource.ReadString("id"), attributes.ReadObject("playParams"))
        };
    }

    // Catalog ids play for every subscriber; a library id is used only for the user's own uploads.
    private static string? PlayableId(string resourceId, JsonElement? playParams)
    {
        if (playParams is not { } p) return null;
        var catalogId = p.ReadString("catalogId");
        if (AppleMusicLink.IsNumeric(catalogId)) return catalogId;
        var id = p.ReadString("id");
        if (string.IsNullOrWhiteSpace(id)) id = resourceId;
        return AppleMusicTrackUri.IsSongId(id) ? id : null;
    }
}
