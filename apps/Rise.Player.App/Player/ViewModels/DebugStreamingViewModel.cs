using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Hub;

namespace Rise.App.Player.ViewModels;

public sealed partial class DebugStreamingViewModel : ObservableObject
{
    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    internal DebugStreamingViewModel(IContentHubHost host, IStreamingAuthService authService)
    {
        void PlayItem(StreamingHomeItem item)
        {
            var target = !string.IsNullOrWhiteSpace(item.ExternalUrl)
                ? item.ExternalUrl
                : item.PreviewUrl;
            if (string.IsNullOrWhiteSpace(target)) return;
            host.Run(() => host.OpenAsync(new[] { target }, scanFolder: false));
        }

        void OpenAlbum(LibraryHubEntry album) => AlbumOpened?.Invoke(this, album);

        AppleMusic = new StreamingProviderHomeViewModel(new AppleMusicHomeProvider(), authService, PlayItem, OpenAlbum);
        Spotify = new StreamingProviderHomeViewModel(new SpotifyHomeProvider(), authService, PlayItem, OpenAlbum);
    }

    public StreamingProviderHomeViewModel AppleMusic { get; }
    public StreamingProviderHomeViewModel Spotify { get; }

    [ObservableProperty]
    public partial StreamingProvider SelectedProvider { get; set; } = StreamingProvider.AppleMusic;

    public StreamingProviderHomeViewModel ActiveProviderViewModel =>
        SelectedProvider == StreamingProvider.AppleMusic ? AppleMusic : Spotify;

    public Task EnsureActiveLoadedAsync() => ActiveProviderViewModel.EnsureLoadedAsync();

    partial void OnSelectedProviderChanged(StreamingProvider value)
    {
        _ = ActiveProviderViewModel.EnsureLoadedAsync();
    }
}
