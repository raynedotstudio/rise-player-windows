using System;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Finds an album's Apple Music motion art, when animated and internet artwork are turned on. The shared core remembers
/// what it found, so replaying or skipping back costs nothing.
/// </summary>
internal sealed class AppleAnimatedArtworkSource : IAnimatedArtworkSource
{
    internal static AppleAnimatedArtworkSource Instance { get; } = new();

    private AppleAnimatedArtworkSource()
    {
    }

    public async Task<Uri?> FindAsync(string album, string artist, CancellationToken cancellationToken)
    {
        IPlayerSettings settings = PlayerSettingsStore.Instance;
        if (!settings.AnimatedArt) return null;
        // What was asked is still worth knowing when the song has been skipped meanwhile.
        var media = await ArtistCardArtwork.LoadAlbumHeroMediaAsync(album, artist, settings, shownSize: AlbumArtView.LargestShownPixels(), cancellationToken: CancellationToken.None)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        return media?.Video;
    }
}
