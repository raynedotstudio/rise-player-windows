using System.Text.Json;

namespace Rise.App.Player;

/// <summary>
/// Names for shelves whose own are missing or meant for people without a subscription ("Subscribe to Play Episodes").
/// </summary>
public sealed record AppleMusicShelfTitles(string Featured, string LiveRadio, string RadioEpisodes);

/// <summary>
/// Reads the shelves of a public Apple Music page (New, Radio or Top Charts), as music.apple.com lays them out. Shelves
/// that hold nothing the app can open, such as links to other pages, are left out.
/// </summary>
public static class AppleMusicBrowseParser
{
    private const int CoverSize = 600;
    private const int VideoWidth = 640;
    private const int VideoHeight = 360;

    /// <param name="html">The page as downloaded.</param>
    /// <returns>The shelves in Apple's order; empty when the page carries no readable data.</returns>
    public static IReadOnlyList<StreamingHomeSection> Parse(ReadOnlyMemory<byte> html, AppleMusicShelfTitles titles)
    {
        if (AppleMusicPageParser.ServerData(html) is not { } data) return Array.Empty<StreamingHomeSection>();
        try
        {
            using var document = JsonDocument.Parse(data);
            var sections = new List<StreamingHomeSection>();
            foreach (var page in document.RootElement.ReadArray("data"))
            {
                foreach (var shelf in page.ReadObject("data")?.ReadArray("sections") ?? [])
                {
                    if (ReadShelf(shelf, titles) is { } section) sections.Add(section);
                }
            }
            return sections;
        }
        catch (JsonException)
        {
            return Array.Empty<StreamingHomeSection>();
        }
    }

    private static StreamingHomeSection? ReadShelf(JsonElement shelf, AppleMusicShelfTitles titles)
    {
        var kind = shelf.ReadString("itemKind");
        var title = shelf.ReadObject("header")?.ReadObject("item")?.ReadObject("titleLink")?.ReadString("title");
        if (kind == "flowcaseLockup" && string.IsNullOrWhiteSpace(title)) title = titles.Featured;
        else if (kind == "liveRadioGridLockup") title = titles.LiveRadio;
        if (string.IsNullOrWhiteSpace(title)) return null;

        // A shelf can list the same item twice under different pictures.
        var items = shelf.ReadArray("items").Select(ReadItem).OfType<StreamingHomeItem>().DistinctBy(item => item.ExternalUrl).ToArray();
        if (items.Length == 0) return null;
        if (kind == "horizontalLockup" && items.All(item => item.Kind == StreamingItemKind.Station)) title = titles.RadioEpisodes;

        var (layout, size) = kind switch
        {
            "trackLockup" => (StreamingSectionLayout.TrackList, StreamingCardSize.Small),
            "flowcaseLockup" or "liveRadioGridLockup" => (StreamingSectionLayout.HorizontalCards, StreamingCardSize.Large),
            _ => (StreamingSectionLayout.HorizontalCards, StreamingCardSize.Medium)
        };
        // A song in a shelf of covers still shows as a cover; a song list holds nothing but songs.
        if (layout == StreamingSectionLayout.TrackList && items.Any(item => item.Kind != StreamingItemKind.Track))
            layout = StreamingSectionLayout.HorizontalCards;
        return new StreamingHomeSection(title, null, layout, items, size);
    }

    private static StreamingHomeItem? ReadItem(JsonElement item)
    {
        if (item.ReadObject("contentDescriptor") is not { } content) return null;
        StreamingItemKind? kind = content.ReadString("kind") switch
        {
            "album" => StreamingItemKind.Album,
            "playlist" => StreamingItemKind.Playlist,
            "song" => StreamingItemKind.Track,
            "radioStation" => StreamingItemKind.Station,
            "musicVideo" => StreamingItemKind.MusicVideo,
            "artist" => StreamingItemKind.Artist,
            _ => null
        };
        var id = content.ReadObject("identifiers")?.ReadString("storeAdamID");
        var url = content.ReadString("url");
        var title = First(item.ReadString("title"), LinkText(item, "titleLinks"), item.ReadString("accessibilityLabel"));
        if (kind is not { } known || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(url) || title.Length == 0) return null;

        var picture = item.ReadObject("artwork")?.ReadObject("dictionary")?.ReadString("url");
        var isVideo = known == StreamingItemKind.MusicVideo;
        return new StreamingHomeItem(
            id,
            title,
            First(item.ReadString("artistName"), LinkText(item, "subtitleLinks"), item.ReadString("subtitle")),
            FillTemplate(picture, isVideo ? VideoWidth : CoverSize, isVideo ? VideoHeight : CoverSize),
            url,
            PreviewUrl: null,
            TimeSpan.FromMilliseconds(Math.Max(0, item.ReadInt("duration"))),
            TrackCount: known == StreamingItemKind.Track ? 1 : Math.Max(0, item.ReadInt("trackCount")),
            Year: 0,
            known,
            StreamingProvider.AppleMusic)
        {
            Album = known == StreamingItemKind.Track ? LinkText(item, "tertiaryLinks") : ""
        };
    }

    private static string LinkText(JsonElement item, string property) =>
        string.Join(", ", item.ReadArray(property).Select(link => link.ReadString("title")).Where(text => text.Length > 0));

    private static string First(params string[] texts) => texts.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))?.Trim() ?? "";

    // "cc" crops to the shape asked for from the middle, so a wide banner still fills a square card.
    private static string? FillTemplate(string? template, int width, int height) =>
        string.IsNullOrWhiteSpace(template) ? null : template
            .Replace("{w}", width.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{h}", height.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{c}", "cc", StringComparison.Ordinal)
            .Replace("{f}", "jpg", StringComparison.Ordinal);
}
