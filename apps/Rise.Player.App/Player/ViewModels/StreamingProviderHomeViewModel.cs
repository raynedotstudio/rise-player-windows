using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Rise.App.Player.ViewModels;

public sealed partial class StreamingProviderHomeViewModel : ObservableObject
{
    private readonly IStreamingHomeProvider provider;
    private readonly IStreamingAuthService authService;
    private readonly Action<StreamingHomeItem> onPlayItem;
    private readonly Action<LibraryHubEntry> onOpenAlbum;
    private CancellationTokenSource? loadCts;
    private bool hasLoadedOnce;

    internal StreamingProviderHomeViewModel(
        IStreamingHomeProvider provider,
        IStreamingAuthService authService,
        Action<StreamingHomeItem> onPlayItem,
        Action<LibraryHubEntry> onOpenAlbum)
    {
        this.provider = provider;
        this.authService = authService;
        this.onPlayItem = onPlayItem;
        this.onOpenAlbum = onOpenAlbum;
    }

    public StreamingProvider Provider => provider.Provider;
    public string ProviderTitle => Provider == StreamingProvider.AppleMusic ? "Apple Music" : "Spotify";
    public string SignInButtonLabel => $"Sign in to {ProviderTitle}";

    public ObservableCollection<StreamingSectionViewModel> Sections { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SignedInVisibility))]
    [NotifyPropertyChangedFor(nameof(SignedOutVisibility))]
    public partial bool IsSignedIn { get; set; }

    [ObservableProperty]
    public partial bool IsPersonalized { get; set; }

    [ObservableProperty]
    public partial string AccountDisplayName { get; set; } = "Not signed in";

    [ObservableProperty]
    public partial string AccountSubtitle { get; set; } = "Showing public catalog";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvatarImage))]
    public partial string? AccountAvatarUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeVisibility))]
    public partial string? StatusNotice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    public partial string? ErrorMessage { get; set; }

    public BitmapImage? AvatarImage => Uri.TryCreate(AccountAvatarUrl, UriKind.Absolute, out var uri)
        ? new BitmapImage(uri) { DecodePixelWidth = 96 }
        : null;

    public Visibility LoadingVisibility => IsLoading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SignedInVisibility => IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SignedOutVisibility => IsSignedIn ? Visibility.Collapsed : Visibility.Visible;
    public Visibility NoticeVisibility => string.IsNullOrWhiteSpace(StatusNotice) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ErrorVisibility => string.IsNullOrWhiteSpace(ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;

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

    [RelayCommand]
    private async Task SignInAsync()
    {
        ErrorMessage = null;
        try
        {
            var session = await authService.SignInAsync(Provider);
            if (session is not null)
                await RefreshAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Sign-in failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        await authService.SignOutAsync(Provider);
        await RefreshAsync();
    }

    private IReadOnlyList<StreamingSectionViewModel> BuildSections(IReadOnlyList<StreamingHomeSection> sourceSections)
    {
        var result = new List<StreamingSectionViewModel>(sourceSections.Count);
        foreach (var section in sourceSections)
            result.Add(new StreamingSectionViewModel(section, onPlayItem, onOpenAlbum));
        return result;
    }

    private void ApplyFeed(StreamingHomeFeed feed, IReadOnlyList<StreamingSectionViewModel> builtSections)
    {
        IsSignedIn = feed.Account.IsSignedIn;
        IsPersonalized = feed.IsPersonalized;
        AccountDisplayName = feed.Account.DisplayName;
        AccountSubtitle = feed.Account.Subtitle ?? string.Empty;
        AccountAvatarUrl = feed.Account.AvatarUrl;
        StatusNotice = feed.Notice;

        Sections.Clear();
        foreach (var section in builtSections)
            Sections.Add(section);
    }
}
