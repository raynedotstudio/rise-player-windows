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
    private readonly ExploreTab tab;
    private readonly Action<StreamingHomeItem> onPlayItem;
    private readonly Action<LibraryHubEntry> onOpenAlbum;
    private readonly Action<StreamingHomeItem> onOpenPlaylist;
    private CancellationTokenSource? loadCts;
    private DateTime loadedAt;

    internal StreamingProviderHomeViewModel(
        IStreamingHomeProvider provider,
        ExploreTab tab,
        Action<StreamingHomeItem> onPlayItem,
        Action<LibraryHubEntry> onOpenAlbum,
        Action<StreamingHomeItem> onOpenPlaylist)
    {
        this.provider = provider;
        this.tab = tab;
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
        loadedAt = default;
        IsLoading = false;
        StatusNotice = null;
        ErrorMessage = null;
        Sections.Clear();
    }

    // Services change their shelves through the day; coming back sooner than this shows what is already here.
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(30);

    public Task EnsureLoadedAsync() =>
        IsLoading || DateTime.UtcNow - loadedAt < FreshFor ? Task.CompletedTask : RefreshAsync();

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
            var feed = await Task.Run(() => provider.LoadAsync(tab, StreamingSessionStore.Load(Provider), cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;

            // Build section view models off the UI thread so switching or refreshing stays smooth.
            var builtSections = await Task.Run(() => BuildSections(feed.Sections), cts.Token);
            if (cts.IsCancellationRequested) return;

            // A page that came back empty is tried again on the next visit.
            loadedAt = builtSections.Count > 0 ? DateTime.UtcNow : default;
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
