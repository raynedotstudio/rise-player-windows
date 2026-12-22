using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.Lyrics.Online;

// Shared HTTP client and URL helpers for online lyrics providers.
internal static class OnlineLyricsClient
{
    private const string UserAgent = "RiseMediaPlayer/1.0 (https://github.com/raynedotstudio/Rise-Media-Player)";

    internal static HttpClient Http { get; } = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    internal static string BuildUrl(string baseUrl, params (string Key, string? Value)[] parameters)
    {
        var query = new List<string>(parameters.Length);
        foreach (var (key, value) in parameters)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            query.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
        }
        return query.Count == 0 ? baseUrl : $"{baseUrl}?{string.Join("&", query)}";
    }

    internal static async Task<string?> TryGetStringAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!NetworkStatus.HasInternetAccess()) return null;

        using var response = await Http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
