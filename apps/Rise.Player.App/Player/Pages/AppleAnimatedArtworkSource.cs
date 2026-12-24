using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Finds an album's Apple Music motion art, when animated and internet artwork are turned on. Each album is looked up
/// once per session, including albums that have none, so replaying or skipping back costs nothing.
/// </summary>
internal sealed class AppleAnimatedArtworkSource : IAnimatedArtworkSource
{
    internal static AppleAnimatedArtworkSource Instance { get; } = new();

    private readonly ConcurrentDictionary<string, Task<Uri?>> lookups = new(StringComparer.OrdinalIgnoreCase);

    private AppleAnimatedArtworkSource()
    {
    }

    public Task<Uri?> FindAsync(string album, string artist, CancellationToken cancellationToken)
    {
        IPlayerSettings settings = PlayerSettingsStore.Instance;
        if (!settings.AnimatedArt || !settings.InternetArtistArt) return Task.FromResult<Uri?>(null);

        var key = $"{artist.Trim()}\n{album.Trim()}";
        var lookup = lookups.GetOrAdd(key, _ => LookUpAsync(album, artist, settings));
        // A failed lookup is forgotten so a later play can try again.
        _ = lookup.ContinueWith(task => lookups.TryRemove(new(key, task)), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return lookup.WaitAsync(cancellationToken);
    }

    private static async Task<Uri?> LookUpAsync(string album, string artist, IPlayerSettings settings)
    {
        var media = await ArtistCardArtwork.LoadAlbumHeroMediaAsync(album, artist, settings, shownSize: AlbumArtView.LargestShownPixels()).ConfigureAwait(false);
        return media?.Video;
    }
}
