using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// Shared HTTP client for every streaming and metadata request. One connection pool keeps
/// stream resolution, artwork and metadata fast and avoids per-feature clients.
/// </summary>
internal static class StreamingHttp
{
    private static readonly HttpClient Client = CreateClient();

    internal static HttpClient Shared => Client;

    /// <summary>
    /// What a desktop browser sends. Some public pages (Apple Music's artist pages, Spotify's web player) are served
    /// whole only to one.
    /// </summary>
    internal const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    // Reads at most maxChars of a text response, so a mislabelled stream cannot exhaust memory. userAgent replaces
    // the app's own for this one request.
    internal static async Task<string> GetStringAsync(Uri uri, int maxChars, CancellationToken cancellationToken = default, string? userAgent = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (userAgent is not null) request.Headers.UserAgent.ParseAdd(userAgent);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[Math.Min(maxChars, 65536)];
        var builder = new StringBuilder();
        var total = 0;
        while (total < maxChars)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxChars - total)), cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            builder.Append(buffer, 0, read);
            total += read;
        }
        return builder.ToString();
    }

    internal static async Task<byte[]?> GetBytesAsync(string url, int maxBytes, CancellationToken cancellationToken = default)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        var length = response.Content.Headers.ContentLength;
        if (length > maxBytes) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream(length is > 0 ? (int)length : 4096);
        var buffer = new byte[16384];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            total += read;
            if (total > maxBytes) return null;
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            MaxConnectionsPerServer = 16
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) RiseMediaPlayer/1.0");
        return client;
    }
}
