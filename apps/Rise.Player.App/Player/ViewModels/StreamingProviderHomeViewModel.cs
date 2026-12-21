using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;

namespace Rise.App.Player.ViewModels;

public sealed partial class StreamingProviderHomeViewModel : ObservableObject
{
    private readonly IStreamingHomeProvider provider;
    private readonly IStreamingAuthService authService;
    private readonly Action<StreamingHomeItem> onPlayItem;
    private readonly Action<LibraryHubEntry> onOpenAlbum;
    private readonly Action<StreamingHomeItem> onOpenPlaylist;
    private CancellationTokenSource? loadCts;
    private bool hasLoadedOnce;

    internal StreamingProviderHomeViewModel(
        IStreamingHomeProvider provider,
        IStreamingAuthService authService,
        Action<StreamingHomeItem> onPlayItem,
        Action<LibraryHubEntry> onOpenAlbum,
        Action<StreamingHomeItem> onOpenPlaylist)
    {
        this.provider = provider;
        this.authService = authService;
        this.onPlayItem = onPlayItem;
        this.onOpenAlbum = onOpenAlbum;
        this.onOpenPlaylist = onOpenPlaylist;
    }

    public StreamingProvider Provider => provider.Provider;
    public string ProviderTitle => Provider == StreamingProvider.AppleMusic ? "Apple Music" : "Spotify";

    public ObservableCollection<StreamingSectionViewModel> Sections { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeVisibility))]
    public partial string? StatusNotice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    public partial string? ErrorMessage { get; set; }

    public Visibility LoadingVisibility => IsLoading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoticeVisibility => string.IsNullOrWhiteSpace(StatusNotice) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ErrorVisibility => string.IsNullOrWhiteSpace(ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;

    public void Reset()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
        hasLoadedOnce = false;
        IsLoading = false;
        StatusNotice = null;
        ErrorMessage = null;
        Sections.Clear();
    }

    public Task EnsureLoadedAsync() => hasLoadedOnce ? Task.CompletedTask : RefreshAsync();

    [RelayCommand]
    public async Task RefreshAsync()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        loadCts = cts;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var session = authService.GetSession(Provider);
            var feed = await provider.LoadHomeAsync(session, cts.Token);
            if (cts.IsCancellationRequested) return;

            // Build section view models off the UI thread so switching or refreshing stays smooth.
            var builtSections = await Task.Run(() => BuildSections(feed.Sections), cts.Token);
            if (cts.IsCancellationRequested) return;

            hasLoadedOnce = true;
            ApplyFeed(feed, builtSections);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load {ProviderTitle}: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(loadCts, cts))
                IsLoading = false;
        }
    }

    private IReadOnlyList<StreamingSectionViewModel> BuildSections(IReadOnlyList<StreamingHomeSection> sourceSections)
    {
        var result = new List<StreamingSectionViewModel>(sourceSections.Count);
        foreach (var section in sourceSections)
            result.Add(new StreamingSectionViewModel(section, onPlayItem, onOpenAlbum, onOpenPlaylist));
        return result;
    }

    private void ApplyFeed(StreamingHomeFeed feed, IReadOnlyList<StreamingSectionViewModel> builtSections)
    {
        StatusNotice = feed.Notice;

        Sections.Clear();
        foreach (var section in builtSections)
            Sections.Add(section);
    }
}
