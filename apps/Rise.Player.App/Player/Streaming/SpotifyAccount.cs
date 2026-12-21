using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>Asks Spotify which plan a signed-in account is on.</summary>
internal static class SpotifyAccount
{
    // What Spotify's own clients load to decide what an account may do; not subject to the public API's limits.
    private static readonly Uri ProductStateEndpoint = new("https://spclient.wg.spotify.com/melody/v1/product_state");
    // Spotify's public API, which limits the web player's token tightly; asked only when the first says nothing.
    private static readonly Uri MeEndpoint = new("https://api.spotify.com/v1/me");

    /// <summary>The account's plan, or <see cref="SpotifyPlan.Unknown"/> when Spotify could not be asked or refused.</summary>
    internal static async Task<SpotifyPlan> GetPlanAsync(StreamingSession session, CancellationToken cancellationToken = default)
    {
        var plan = SpotifyAccountParser.ParseProductState(await GetAsync(ProductStateEndpoint, session, cancellationToken).ConfigureAwait(false));
        return plan != SpotifyPlan.Unknown
            ? plan
            : SpotifyAccountParser.ParsePlan(await GetAsync(MeEndpoint, session, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<string?> GetAsync(Uri endpoint, StreamingSession session, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            foreach (KeyValuePair<string, string> header in SpotifyHomeProvider.CreateWebPlayerHeaders(session))
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            using var response = await StreamingHttp.Shared.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            AppLog.Append("streaming.log", $"Spotify plan check answered {(int)response.StatusCode} ({endpoint.Host}{endpoint.AbsolutePath}).");
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            AppLog.Append("streaming.log", $"Spotify plan check failed ({endpoint.Host}{endpoint.AbsolutePath}): {ex.Message}");
            return null;
        }
    }
}
