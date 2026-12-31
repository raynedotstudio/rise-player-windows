using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

/// <summary>The cards of the library on the search page: how each kind looks, and its picture.</summary>
internal sealed class SearchCards(IContentHubHost host, IPlayerSettings settings)
{
    internal static DataTemplate TemplateFor(SearchCategory kind) => (DataTemplate)Application.Current.Resources[kind switch
    {
        SearchCategory.Videos => "SharedWideVideoCardTemplate",
        SearchCategory.Artists => "SharedArtistCardTemplate",
        _ => "SharedAlbumCardTemplate",
    }];

    internal static LibraryHubKind HubKindFor(SearchCategory kind) => kind switch
    {
        SearchCategory.Albums => LibraryHubKind.Albums,
        SearchCategory.Artists => LibraryHubKind.Artists,
        SearchCategory.Videos => LibraryHubKind.Videos,
        _ => LibraryHubKind.Songs,
    };

    // Pictures load as each card comes into view, so only those that are seen are decoded.
    internal void Prepare(LibraryHubEntry entry, SearchCategory kind)
    {
        if (kind == SearchCategory.Videos)
        {
            entry.Card.SetSize(LibraryCardSize.Small);
            entry.Card.RuntimeVisibility = Visibility.Visible;
        }
        else if (kind == SearchCategory.Artists) entry.Card.TrackCountVisibility = Visibility.Visible;
        LoadCover(entry, kind);
    }

    internal void LoadCover(LibraryHubEntry entry, SearchCategory kind) => host.Run(async () =>
    {
        if (await FindCoverAsync(entry, kind) is { } uri) LibraryHubController.ApplyCover(entry.Card, uri);
    });

    private Task<Uri?> FindCoverAsync(LibraryHubEntry entry, SearchCategory kind)
    {
        // What a service has comes with the address of its picture, and has no file to read one from.
        if (kind != SearchCategory.Artists && entry.Paths.Count > 0 && MediaSource.IsOnline(entry.Paths[0]) && Uri.TryCreate(entry.ArtworkUrl, UriKind.Absolute, out var picture))
            return Task.FromResult<Uri?>(picture);
        return kind switch
        {
            SearchCategory.Videos => VideoThumbnailArtwork.LoadAsync(entry, settings.CacheVideoThumbnails),
            SearchCategory.Artists => ArtistCardArtwork.LoadAsync(entry.Title, ApplePicture.Photo, settings),
            _ => AlbumCardArtwork.LoadAsync(entry, settings.CacheAlbumArt),
        };
    }

    internal void Play(LibraryHubEntry entry) => host.Run(() => host.OpenAsync(entry.Paths, scanFolder: false));
}
