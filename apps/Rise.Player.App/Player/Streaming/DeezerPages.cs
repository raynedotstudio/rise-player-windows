using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>Looks up Deezer pages to share.</summary>
internal static class DeezerPages
{
    private const int MaxAnswerBytes = 1024 * 1024;
    // The share window waits for this, and a link to Deezer's search will do instead.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>The page of a song, album or artist, or null when Deezer does not have it or cannot be reached.</summary>
    internal static async Task<string?> FindUrlAsync(DeezerItemKind kind, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        using var timeout = new CancellationTokenSource(Patience);
        try
        {
            var json = await StreamingHttp.GetStringAsync(new Uri(DeezerLinks.ApiUrl(kind, title, artist)), MaxAnswerBytes, timeout.Token);
            if (string.IsNullOrEmpty(json)) return null;
            using var results = JsonDocument.Parse(json);
            return DeezerLinks.Find(results.RootElement, kind, title, artist);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            AppLog.Append("streaming.log", $"Deezer could not be searched: {ex.Message}");
            return null;
        }
    }
}
