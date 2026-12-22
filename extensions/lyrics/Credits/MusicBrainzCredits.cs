using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Lyrics.Online;

namespace Rise.Lyrics;

/// <summary>
/// Looks up who made a song on MusicBrainz (https://musicbrainz.org), the open music database: its performers and
/// producers are on the recording, and its writers on the work it is a performance of.
/// </summary>
internal static partial class MusicBrainzCredits
{
    private const string Api = "https://musicbrainz.org/ws/2/recording";
    private const int MaxCandidates = 3;
    private const int MaxTries = 3;
    // MusicBrainz asks for no more than one request a second.
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(1_100);

    private static readonly SemaphoreSlim Turn = new(1, 1);
    private static readonly ConcurrentDictionary<string, SongCredits> Known = new(StringComparer.OrdinalIgnoreCase);
    private static long lastRequest;

    /// <summary>What to look up. The length is zero when it is not known.</summary>
    internal sealed record Query(string Title, string Artist, string Album, int DurationSeconds);

    /// <summary>A song's credits, empty when MusicBrainz has none or cannot be reached.</summary>
    internal static async Task<SongCredits> FetchAsync(Query query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query.Title) || string.IsNullOrWhiteSpace(query.Artist)) return SongCredits.None;
        var key = $"{query.Title}\n{query.Artist}";
        if (Known.TryGetValue(key, out var known)) return known;
        try
        {
            var search = OnlineLyricsClient.BuildUrl(Api, ("query", SearchText(query)), ("fmt", "json"), ("limit", "20"));
            if (await GetAsync(search, cancellationToken) is not { } found) return SongCredits.None;

            // The same song is there many times, once for each edition, and often only one of them has credits.
            var best = SongCredits.None;
            foreach (var id in PickRecordings(found, query).Take(MaxCandidates))
            {
                if (await GetAsync($"{Api}/{id}?fmt=json&inc=artist-credits+artist-rels+work-rels+work-level-rels", cancellationToken) is not { } recording) continue;
                var credits = ReadRecording(recording);
                if (best.IsEmpty || (!best.Has(CreditSection.Writers) && credits.Has(CreditSection.Writers))) best = credits;
                if (best.Has(CreditSection.Writers)) break;
            }
            if (!best.IsEmpty) Known[key] = best;
            return best;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Credits are an extra. Without them the panel shows the lyrics as before.
            Debug.WriteLine($"Song credits lookup failed: {ex.Message}");
            return SongCredits.None;
        }
    }

    // One request at a time, spaced out. The server answers 503 when it is busy, which passes.
    private static async Task<string?> GetAsync(string url, CancellationToken cancellationToken)
    {
        await Turn.WaitAsync(cancellationToken);
        try
        {
            for (var attempt = 1; attempt <= MaxTries; attempt++)
            {
                var wait = Pace * attempt - Stopwatch.GetElapsedTime(lastRequest);
                if (lastRequest != 0 && wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken);
                if (!NetworkStatus.HasInternetAccess()) return null;
                lastRequest = Stopwatch.GetTimestamp();
                using var response = await OnlineLyricsClient.Http.GetAsync(url, cancellationToken);
                if (response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.StatusCode is not (HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)) return null;
            }
            return null;
        }
        finally
        {
            Turn.Release();
        }
    }

    internal static string SearchText(Query query) =>
        $"recording:\"{Escape(PlainTitle(query.Title))}\" AND artist:\"{Escape(LeadArtist(query.Artist))}\"";

    /// <summary>The recordings a search found that are this song, likeliest first.</summary>
    internal static IReadOnlyList<string> PickRecordings(string searchJson, Query query)
    {
        using var document = JsonDocument.Parse(searchJson);
        if (!document.RootElement.TryGetProperty("recordings", out var recordings) || recordings.ValueKind != JsonValueKind.Array) return [];
        var title = Comparable(PlainTitle(query.Title));
        var isVersion = VersionWords().IsMatch(query.Title);
        var picks = new List<(string Id, double Score)>();
        foreach (var recording in recordings.EnumerateArray())
        {
            var name = Text(recording, "title");
            if (Text(recording, "id") is not { Length: > 0 } id || Comparable(PlainTitle(name)) != title) continue;
            var score = recording.TryGetProperty("score", out var rank) && rank.TryGetDouble(out var value) ? value / 5 : 0;
            // A live take or a remix has its own credits, so it only counts when that is what is playing.
            if (VersionWords().IsMatch($"{name} {Text(recording, "disambiguation")}") != isVersion) score -= 60;
            if (query.DurationSeconds > 0 && recording.TryGetProperty("length", out var length) && length.TryGetDouble(out var ms))
            {
                var apart = Math.Abs((ms / 1000) - query.DurationSeconds);
                score += apart <= 4 ? 30 : apart <= 12 ? 5 : -30;
            }
            if (recording.TryGetProperty("releases", out var releases) && releases.ValueKind == JsonValueKind.Array)
            {
                // The edition on the most releases is the one people work on.
                score += Math.Min(20, releases.GetArrayLength() * 2);
                if (query.Album.Length > 0 && releases.EnumerateArray().Any(release => Comparable(PlainTitle(Text(release, "title"))) == Comparable(PlainTitle(query.Album)))) score += 15;
            }
            picks.Add((id, score));
        }
        return picks.OrderByDescending(pick => pick.Score).Select(pick => pick.Id).ToArray();
    }

    /// <summary>Everyone a recording and the work it performs credit.</summary>
    internal static SongCredits ReadRecording(string recordingJson)
    {
        using var document = JsonDocument.Parse(recordingJson);
        var recording = document.RootElement;
        var entries = new List<CreditEntry>();
        if (recording.TryGetProperty("artist-credit", out var artists) && artists.ValueKind == JsonValueKind.Array)
            foreach (var artist in artists.EnumerateArray())
                if (Text(artist, "name") is { Length: > 0 } name) entries.Add(new(CreditSection.Performers, name, "Performer"));

        foreach (var relation in Relations(recording))
        {
            AddPerson(entries, relation);
            if (relation.TryGetProperty("work", out var work))
                foreach (var part in Relations(work)) AddPerson(entries, part);
        }
        return new SongCredits(entries, fromMusicBrainz: true);
    }

    private static void AddPerson(List<CreditEntry> entries, JsonElement relation)
    {
        if (!relation.TryGetProperty("artist", out var artist)) return;
        // The name as printed on the record, when that is not the one they are known by.
        var name = Text(relation, "target-credit") is { Length: > 0 } printed ? printed : Text(artist, "name");
        if (name.Length == 0) return;
        var attributes = relation.TryGetProperty("attributes", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(item => item.GetString() ?? "").Where(item => item.Length > 0).ToArray()
            : [];

        void Add(CreditSection section, string role) => entries.Add(new(section, name, role));
        switch (Text(relation, "type"))
        {
            case "writer": Add(CreditSection.Writers, "Songwriter"); break;
            case "composer": Add(CreditSection.Writers, "Composer"); break;
            case "lyricist": Add(CreditSection.Writers, "Lyricist"); break;
            case "arranger" or "instrument arranger" or "vocal arranger" or "orchestrator": Add(CreditSection.Writers, "Arranger"); break;
            case "vocal": Add(CreditSection.Performers, attributes.Any(a => a.Contains("background", StringComparison.OrdinalIgnoreCase)) ? "BackgroundVocals" : "Vocals"); break;
            case "instrument":
                // Attributes name the instruments, among words that only describe the part.
                var instruments = attributes.Where(a => a is not ("guest" or "additional" or "solo")).ToArray();
                if (instruments.Length == 0) Add(CreditSection.Performers, "Performer");
                // "drums (drum set)": the part in brackets only tells instruments in MusicBrainz's own list apart.
                foreach (var instrument in instruments.Select(a => a.Split(" (", 2)[0]).Where(a => a.Length > 0))
                    Add(CreditSection.Performers, char.ToUpperInvariant(instrument[0]) + instrument[1..]);
                break;
            case "performer" or "performing orchestra": Add(CreditSection.Performers, "Performer"); break;
            case "conductor": Add(CreditSection.Performers, "Conductor"); break;
            case "producer": Add(CreditSection.Production, attributes.Contains("executive") ? "ExecutiveProducer" : attributes.Contains("co") ? "CoProducer" : "Producer"); break;
            case "programming": Add(CreditSection.Production, "Programmer"); break;
            case "remixer": Add(CreditSection.Production, "Remixer"); break;
            case "mix": Add(CreditSection.Production, "Mixing"); break;
            case "mastering": Add(CreditSection.Production, "Mastering"); break;
            case "recording": Add(CreditSection.Production, "Recording"); break;
            case "engineer" or "audio" or "sound" or "editor": Add(CreditSection.Production, "Engineer"); break;
        }
    }

    private static IEnumerable<JsonElement> Relations(JsonElement of) =>
        of.TryGetProperty("relations", out var relations) && relations.ValueKind == JsonValueKind.Array ? relations.EnumerateArray() : [];

    private static string Text(JsonElement of, string name) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    // Guests are named in a title by some places and as artists by others.
    private static string PlainTitle(string title)
    {
        var plain = Aside().Replace(title, "").Trim();
        return plain.Length > 0 ? plain : title.Trim();
    }

    private static string LeadArtist(string artist)
    {
        var lead = ArtistJoin().Split(artist)[0].Trim();
        return lead.Length > 0 ? lead : artist.Trim();
    }

    private static string Comparable(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]|\s+(?:feat\.?|ft\.?|featuring)\s.*$|\s+-\s+(?:remaster|single|radio|\d{4}).*$", RegexOptions.IgnoreCase)]
    private static partial Regex Aside();

    // Only what never sits inside a band's name; an artist search matches part of a longer credit anyway.
    [GeneratedRegex(@"\s*;\s*|,\s+(?!the\b)|\s+(?:feat\.?|ft\.?|featuring|x|vs\.?)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistJoin();

    [GeneratedRegex(@"\b(?:live|remix|mix|instrumental|karaoke|a ?cappella|acoustic|demo|cover|sped up|slowed)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionWords();
}
