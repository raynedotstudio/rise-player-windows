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
    // The client's own timeout ends once the headers arrive; this one covers the body, so a server that goes quiet
    // part way cannot hold a request open for ever.
    private static readonly TimeSpan BodyTimeout = TimeSpan.FromSeconds(30);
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
        return await ReadTextAsync(response.Content, maxChars, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads at most <paramref name="maxChars"/> of a response whose headers have arrived.</summary>
    internal static Task<string> ReadTextAsync(HttpContent content, int maxChars, CancellationToken cancellationToken = default) =>
        ReadBodyAsync(async token =>
        {
            await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[Math.Min(maxChars, 65536)];
            var text = new StringBuilder();
            while (text.Length < maxChars)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxChars - text.Length)), token).ConfigureAwait(false);
                if (read <= 0) break;
                text.Append(buffer, 0, read);
            }
            return text.ToString();
        }, cancellationToken);

    internal static async Task<byte[]?> GetBytesAsync(string url, int maxBytes, CancellationToken cancellationToken = default)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        var length = response.Content.Headers.ContentLength;
        if (length > maxBytes) return null;
        return await ReadBodyAsync(async token =>
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var memory = new MemoryStream(length is > 0 ? (int)length : 4096);
            var buffer = new byte[16384];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read <= 0) return memory.ToArray();
                if (memory.Length + read > maxBytes) return null;
                memory.Write(buffer, 0, read);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    // Runs a body read under the body timeout. It fails the way a request does, so callers have one set of errors to
    // expect: a dropped connection is an HttpRequestException and a timeout a TaskCanceledException.
    private static async Task<T> ReadBodyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(BodyTimeout);
        try
        {
            return await read(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TaskCanceledException("The server stopped sending its answer.", ex);
        }
        catch (IOException ex)
        {
            throw new HttpRequestException("The connection was lost while reading the answer.", ex);
        }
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
