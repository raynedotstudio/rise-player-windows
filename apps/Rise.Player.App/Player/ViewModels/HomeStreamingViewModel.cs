using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

public enum HomeSourceKind
{
    Local,
    Spotify,
    AppleMusic
}

/// <summary>A source on the home page selector, shown with its service logo, or with a glyph when it has none.</summary>
public sealed record HomeSourceToken(HomeSourceKind Kind, string Label, string? Glyph = null, string? Logo = null);

/// <summary>
/// Manages the home page source selector (Local, Spotify, Apple Music) and the active streaming feeds.
/// </summary>
public sealed partial class HomeStreamingViewModel : ObservableObject
{
    private static readonly HomeSourceToken LocalToken = new(HomeSourceKind.Local, "Local", Glyph: "\uE8B7");
    private static readonly HomeSourceToken SpotifyToken = new(HomeSourceKind.Spotify, "Spotify", Logo: StreamingLogos.Spotify);
    private static readonly HomeSourceToken AppleMusicToken = new(HomeSourceKind.AppleMusic, "Apple Music", Logo: StreamingLogos.AppleMusic);

    private readonly IStreamingAuthService authService;
    private readonly IUiDispatcher dispatcher;
    private bool subscribed;

    public event EventHandler<LibraryHubEntry>? AlbumOpened;
    public event EventHandler<StreamingHomeItem>? PlaylistOpened;

    internal HomeStreamingViewModel(IContentHubHost host, IStreamingAuthService authService, IUiDispatcher dispatcher)
    {
        this.authService = authService;
        this.dispatcher = dispatcher;

        void PlayItem(StreamingHomeItem item)
        {
            var target = !string.IsNullOrWhiteSpace(item.ExternalUrl)
                ? item.ExternalUrl
                : item.PreviewUrl;
            if (string.IsNullOrWhiteSpace(target)) return;
            host.Run(() => host.OpenAsync(new[] { target }, scanFolder: false));
        }

        void OpenAlbum(LibraryHubEntry album) => AlbumOpened?.Invoke(this, album);
        void OpenPlaylist(StreamingHomeItem playlist) => PlaylistOpened?.Invoke(this, playlist);

        Spotify = new StreamingProviderHomeViewModel(new SpotifyHomeProvider(), authService, PlayItem, OpenAlbum, OpenPlaylist);
        AppleMusic = new StreamingProviderHomeViewModel(new AppleMusicHomeProvider(), authService, PlayItem, OpenAlbum, OpenPlaylist);

        RefreshTokens();
        Subscribe();
    }

    public StreamingProviderHomeViewModel Spotify { get; }
    public StreamingProviderHomeViewModel AppleMusic { get; }

    public ObservableCollection<HomeSourceToken> Tokens { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TokenBarVisibility))]
    public partial bool HasStreamingSources { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocalVisibility))]
    [NotifyPropertyChangedFor(nameof(SpotifyVisibility))]
    [NotifyPropertyChangedFor(nameof(AppleMusicVisibility))]
    public partial HomeSourceKind SelectedSource { get; set; } = HomeSourceKind.Local;

    public Visibility TokenBarVisibility => HasStreamingSources ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LocalVisibility => SelectedSource == HomeSourceKind.Local ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SpotifyVisibility => SelectedSource == HomeSourceKind.Spotify ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AppleMusicVisibility => SelectedSource == HomeSourceKind.AppleMusic ? Visibility.Visible : Visibility.Collapsed;

    public void Subscribe()
    {
        if (subscribed) return;
        StreamingSessionStore.SessionChanged += OnSessionChanged;
        subscribed = true;
        RefreshTokens();
    }

    public void Unsubscribe()
    {
        if (!subscribed) return;
        StreamingSessionStore.SessionChanged -= OnSessionChanged;
        subscribed = false;
    }

    public void RefreshTokens()
    {
        var spotifySignedIn = authService.GetSession(StreamingProvider.Spotify) is not null;
        var appleMusicSignedIn = authService.GetSession(StreamingProvider.AppleMusic) is not null;

        SyncToken(LocalToken, include: true, index: 0);
        var nextIndex = 1;
        SyncToken(SpotifyToken, include: spotifySignedIn, index: nextIndex);
        if (spotifySignedIn) nextIndex++;
        SyncToken(AppleMusicToken, include: appleMusicSignedIn, index: nextIndex);

        HasStreamingSources = Tokens.Count > 1;

        if (!Tokens.Any(t => t.Kind == SelectedSource))
            SelectedSource = HomeSourceKind.Local;
    }

    public HomeSourceToken? CurrentToken => Tokens.FirstOrDefault(t => t.Kind == SelectedSource);

    partial void OnSelectedSourceChanged(HomeSourceKind value)
    {
        var active = ProviderFor(value);
        if (active is not null)
            _ = active.EnsureLoadedAsync();
    }

    private void SyncToken(HomeSourceToken token, bool include, int index)
    {
        var existingIndex = Tokens.IndexOf(token);
        if (include)
        {
            if (existingIndex < 0)
                Tokens.Insert(Math.Min(index, Tokens.Count), token);
        }
        else if (existingIndex >= 0)
        {
            Tokens.RemoveAt(existingIndex);
        }
    }

    private StreamingProviderHomeViewModel? ProviderFor(HomeSourceKind kind) => kind switch
    {
        HomeSourceKind.Spotify => Spotify,
        HomeSourceKind.AppleMusic => AppleMusic,
        _ => null
    };

    private void OnSessionChanged(object? sender, StreamingProvider provider)
    {
        dispatcher.Enqueue(() =>
        {
            RefreshTokens();

            var providerVm = provider == StreamingProvider.Spotify ? Spotify : AppleMusic;
            var expectedKind = provider == StreamingProvider.Spotify ? HomeSourceKind.Spotify : HomeSourceKind.AppleMusic;

            if (authService.GetSession(provider) is null)
                providerVm.Reset();
            else if (SelectedSource == expectedKind)
                _ = providerVm.RefreshAsync();
            else
                providerVm.Reset();
        });
    }
}
