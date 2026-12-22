using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>The playlists in the signed-in listener's Apple Music library, for the Playlists page while the libraries are fused.</summary>
internal static class AppleMusicPlaylists
{
    private const int PageSize = 100;
    private const int MaxPlaylists = 1000;

    /// <summary>True while the library has Apple Music's songs, and so its playlists, in it.</summary>
    internal static bool AreWanted =>
        StreamingLibraryStore.IsWanted() && StreamingSessionStore.SignedInProvider == StreamingProvider.AppleMusic;

    /// <summary>Every playlist, in the order Apple gives them; null when Apple Music gave no answer.</summary>
    internal static async Task<IReadOnlyList<StreamingHomeItem>?> LoadAsync(CancellationToken cancellationToken)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        if (!AppleMusicApi.IsUsable(session)) return null;
        var storefront = AppleMusicApi.StorefrontOf(session);
        var playlists = new List<StreamingHomeItem>();
        try
        {
            for (var offset = 0; offset < MaxPlaylists; offset += PageSize)
            {
                var json = await AppleMusicApi.GetAsync(session, $"me/library/playlists?limit={PageSize}&offset={offset}", cancellationToken).ConfigureAwait(false);
                // Asking past the last playlist fails, so a later page that does is the end of the list.
                if (json is null) return offset == 0 ? null : playlists;
                var page = AppleMusicHomeParser.ParseAmpResources(json, StreamingItemKind.Playlist, storefront);
                playlists.AddRange(page);
                if (page.Count < PageSize) break;
            }
            return playlists;
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLog.Append("streaming.log", $"Could not read the Apple Music playlists: {ex.Message}");
            return null;
        }
    }
}
