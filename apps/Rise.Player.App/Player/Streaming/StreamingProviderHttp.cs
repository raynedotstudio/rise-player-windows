using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal static class StreamingProviderHttp
{
    internal static Task<string?> TryGetAuthorizedJsonAsync(
        string url,
        string bearerToken,
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        return SendAuthorizedAsync(request, bearerToken, extraHeaders, cancellationToken);
    }

    internal static Task<string?> TryPostAuthorizedJsonAsync(
        string url,
        string bearerToken,
        string jsonBody,
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url))
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        return SendAuthorizedAsync(request, bearerToken, extraHeaders, cancellationToken);
    }

    private static async Task<string?> SendAuthorizedAsync(
        HttpRequestMessage request,
        string bearerToken,
        IReadOnlyDictionary<string, string>? extraHeaders,
        CancellationToken cancellationToken)
    {
        using (request)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            if (extraHeaders is not null)
            {
                foreach (var (key, value) in extraHeaders)
                    request.Headers.TryAddWithoutValidation(key, value);
            }

            try
            {
                using var response = await StreamingHttp.Shared
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                    .ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new UnauthorizedAccessException($"Provider returned {(int)response.StatusCode}.");

                if (!response.IsSuccessStatusCode)
                {
                    AppLog.Append("streaming.log", $"{request.RequestUri?.GetLeftPart(UriPartial.Path)} returned HTTP {(int)response.StatusCode}.");
                    return null;
                }

                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return null;
            }
        }
    }

    // Far more than any public JSON read here runs to.
    private const int MaxPublicJsonChars = 2 * 1024 * 1024;

    internal static Task<string?> TryGetPublicJsonAsync(string url, CancellationToken cancellationToken = default) =>
        TryGetPublicTextAsync(url, MaxPublicJsonChars, userAgent: null, cancellationToken);

    /// <summary>
    /// A public page or script as text, cut off at <paramref name="maxChars"/>; null when it cannot be read.
    /// <paramref name="userAgent"/> replaces the app's own, for a page that is served whole only to a browser.
    /// </summary>
    internal static async Task<string?> TryGetPublicTextAsync(string url, int maxChars, string? userAgent, CancellationToken cancellationToken = default)
    {
        try
        {
            return await StreamingHttp.GetStringAsync(new Uri(url), maxChars, cancellationToken, userAgent)
                .ConfigureAwait(false);
        }
        // An IOException is a connection that dropped while the response was still being read.
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }
}
