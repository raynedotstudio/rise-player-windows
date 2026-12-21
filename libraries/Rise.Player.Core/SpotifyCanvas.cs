using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>A track's Spotify Canvas: the short looping video Spotify shows behind it.</summary>
public sealed record SpotifyCanvasVideo(string TrackUri, string Url);

/// <summary>
/// The messages of Spotify's Canvas service (<c>canvaz-cache</c>), which speaks protocol buffers: a request names
/// tracks, the response gives each track's canvas. Only the fields Rise reads are handled; others are skipped. No I/O.
/// </summary>
public static class SpotifyCanvasProtocol
{
    private const int WireVarint = 0;
    private const int WireFixed64 = 1;
    private const int WireLengthDelimited = 2;
    private const int WireFixed32 = 5;

    // Canvas types: 0 image, 1 video, 2 looping video, 3 looping video from a random point, 4 GIF.
    private const ulong FirstVideoType = 1;
    private const ulong LastVideoType = 3;

    /// <summary>A request for the canvases of these tracks (<c>spotify:track:{id}</c> URIs).</summary>
    public static byte[] EncodeRequest(IEnumerable<string> trackUris)
    {
        using var request = new MemoryStream();
        foreach (var uri in trackUris)
        {
            var entity = new MemoryStream();
            WriteString(entity, 1, uri);
            WriteBytes(request, 1, entity.ToArray());
        }
        return request.ToArray();
    }

    /// <summary>The video canvases in a response, in the order Spotify gave them. Empty when it is unreadable.</summary>
    public static IReadOnlyList<SpotifyCanvasVideo> ParseResponse(ReadOnlySpan<byte> response)
    {
        var videos = new List<SpotifyCanvasVideo>();
        var reader = new Reader(response);
        try
        {
            while (reader.TryReadTag(out var field, out var wire))
            {
                if (field == 1 && wire == WireLengthDelimited)
                {
                    if (ParseCanvas(reader.ReadBytes()) is { } video) videos.Add(video);
                }
                else reader.Skip(wire);
            }
        }
        catch (FormatException)
        {
            // A damaged response keeps whatever was read before the damage.
        }
        return videos;
    }

    private static SpotifyCanvasVideo? ParseCanvas(ReadOnlySpan<byte> canvas)
    {
        var reader = new Reader(canvas);
        string url = "", trackUri = "";
        ulong type = 0;
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 2 when wire == WireLengthDelimited: url = Encoding.UTF8.GetString(reader.ReadBytes()); break;
                case 4 when wire == WireVarint: type = reader.ReadVarint(); break;
                case 5 when wire == WireLengthDelimited: trackUri = Encoding.UTF8.GetString(reader.ReadBytes()); break;
                default: reader.Skip(wire); break;
            }
        }
        return type is >= FirstVideoType and <= LastVideoType &&
               Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps && trackUri.Length > 0
            ? new SpotifyCanvasVideo(trackUri, url)
            : null;
    }

    private static void WriteString(Stream stream, int field, string value) => WriteBytes(stream, field, Encoding.UTF8.GetBytes(value));

    private static void WriteBytes(Stream stream, int field, byte[] value)
    {
        WriteVarint(stream, (ulong)(field << 3 | WireLengthDelimited));
        WriteVarint(stream, (ulong)value.Length);
        stream.Write(value);
    }

    private static void WriteVarint(Stream stream, ulong value)
    {
        while (value >= 0x80)
        {
            stream.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }
        stream.WriteByte((byte)value);
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private int position;

        public bool TryReadTag(out int field, out int wire)
        {
            field = wire = 0;
            if (position >= data.Length) return false;
            var tag = ReadVarint();
            field = (int)(tag >> 3);
            wire = (int)(tag & 7);
            return field > 0;
        }

        public ulong ReadVarint()
        {
            ulong value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                if (position >= data.Length) throw new FormatException("Truncated varint.");
                var b = data[position++];
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return value;
            }
            throw new FormatException("Varint too long.");
        }

        public ReadOnlySpan<byte> ReadBytes()
        {
            var length = ReadVarint();
            if (length > (ulong)(data.Length - position)) throw new FormatException("Truncated field.");
            var bytes = data.Slice(position, (int)length);
            position += (int)length;
            return bytes;
        }

        public void Skip(int wire)
        {
            switch (wire)
            {
                case WireVarint: ReadVarint(); break;
                case WireFixed64: Advance(8); break;
                case WireLengthDelimited: ReadBytes(); break;
                case WireFixed32: Advance(4); break;
                default: throw new FormatException("Unknown wire type.");
            }
        }

        private void Advance(int count)
        {
            if (position + count > data.Length) throw new FormatException("Truncated field.");
            position += count;
        }
    }
}

/// <summary>Finds an album in the web player's <c>searchDesktop</c> response. No I/O.</summary>
public static class SpotifySearchParser
{
    /// <summary>The Spotify id of the album with this title by this artist, or null when the results have none.</summary>
    public static string? FindAlbumId(string json, string albumTitle, string artist)
    {
        var title = Normalize(albumTitle);
        var artistName = Normalize(artist);
        if (title.Length == 0) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var items = document.RootElement.ReadObject("data")?.ReadObject("searchV2")?.ReadObject("albumsV2")?.ReadArray("items");
            if (items is null) return null;
            foreach (var item in items)
            {
                // Newer responses wrap each album in "data"; older ones do not.
                var album = item.ReadObject("data") ?? item;
                if (Normalize(album.ReadString("name")) != title) continue;
                var artists = album.ReadObject("artists")?.ReadArray("items")
                    .Select(a => Normalize(a.ReadObject("profile")?.ReadString("name") ?? "")) ?? [];
                if (artistName.Length > 0 && !artists.Any(name => name.Length > 0 && (artistName.Contains(name) || name.Contains(artistName))))
                    continue;
                const string prefix = "spotify:album:";
                var uri = album.ReadString("uri");
                if (uri.StartsWith(prefix, StringComparison.Ordinal) && uri.Length > prefix.Length) return uri[prefix.Length..];
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Case, punctuation and spacing differ between services; letters and digits decide a match.
    private static string Normalize(string text) =>
        new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
