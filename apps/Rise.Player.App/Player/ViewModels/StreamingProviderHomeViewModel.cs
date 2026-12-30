using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

public sealed partial class StreamingProviderHomeViewModel : ObservableObject
{
    private readonly ExploreTab tab;
    private readonly string chip;
    private readonly Action<StreamingHomeItem> onPlayItem;
    private readonly Action<LibraryHubEntry> onOpenAlbum;
    private readonly Action<StreamingHomeItem> onOpenPlaylist;
    private CancellationTokenSource? loadCts;
    private DateTime loadedAt;

    internal StreamingProviderHomeViewModel(
        StreamingProvider provider,
        ExploreTab tab,
        string chip,
        Action<StreamingHomeItem> onPlayItem,
        Action<LibraryHubEntry> onOpenAlbum,
        Action<StreamingHomeItem> onOpenPlaylist)
    {
        Provider = provider;
        this.tab = tab;
        this.chip = chip;
        this.onPlayItem = onPlayItem;
        this.onOpenAlbum = onOpenAlbum;
        this.onOpenPlaylist = onOpenPlaylist;
    }

    public StreamingProvider Provider { get; }
    public string ProviderTitle => Provider == StreamingProvider.AppleMusic ? "Apple Music" : "Spotify";

    public ObservableCollection<StreamingSectionViewModel> Sections { get; } = new();

    /// <summary>What the page can be narrowed to, once it has been read.</summary>
    public IReadOnlyList<StreamingChip> Chips { get; private set; } = [];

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

    /// <param name="isOpen">Whether the listener is looking at the tab, and not only about to.</param>
    public async Task EnsureLoadedAsync(bool isOpen = false)
    {
        // Windows asks for the location only once the concerts are opened, which may be after they were read ahead.
        if (isOpen && tab == ExploreTab.Concerts)
        {
            var place = await ConcertPlace.NearAsync(ask: true);
            IsPlaceUnknown = place is null;
            PlaceName = ConcertPlace.City?.Name ?? Strings.Get(place is null ? "Explore_ChooseCity" : "Explore_NearMe");
            if (place != readFor) loadedAt = default;
            if (place != readFor && IsLoading) await RefreshAsync();
        }
        if (!IsLoading && DateTime.UtcNow - loadedAt >= FreshFor) await RefreshAsync();
    }

    // The place whose concerts were asked for last.
    private string? readFor;

    /// <summary>The concerts are open, and Windows does not say where the listener is.</summary>
    [ObservableProperty]
    public partial bool IsPlaceUnknown { get; set; }

    /// <summary>What the button that chooses a city says.</summary>
    [ObservableProperty]
    public partial string PlaceName { get; set; } = ConcertPlace.City?.Name ?? Strings.Get("Explore_ChooseCity");

    public Visibility PlaceVisibility => (tab == ExploreTab.Concerts).ToVisibility();

    // Says so when there was nothing for the city chosen.
    private string? placeNotice;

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
            var feed = await ReadAsync(cts.Token);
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

    // Concerts near the listener come first of all; without a place, those in the cities of their account's country.
    private async Task<StreamingHomeFeed> ReadAsync(CancellationToken ct)
    {
        var country = Country;
        placeNotice = null;
        if (tab == ExploreTab.Concerts)
        {
            readFor = await ConcertPlace.NearAsync(ask: false);
            country = await ConcertPlace.CountryAsync();
        }
        if (readFor is { } place)
        {
            var shelves = await StreamingShell.Client.NearbyConcertsAsync(place, country, ct);
            if (shelves.Count > 0)
                return new StreamingHomeFeed(Provider, shelves.Select(shelf => new StreamingHomeSection(
                    shelf.Title, null, StreamingSectionLayout.HorizontalCards, shelf.Concerts.Select(ConcertRow.CardOf).ToArray())).ToArray(), false);
        }
        var feed = await StreamingShell.Client.HomeAsync(Provider, tab, chip, country, Titles, ct);
        if (tab != ExploreTab.Concerts || ConcertPlace.City is not { } city || feed.Sections.Count == 0) return feed;
        // The country's page has a shelf for each big city. The chosen one's goes first.
        bool IsOfCity(StreamingHomeSection section) => section.Title.Contains(city.Name, StringComparison.CurrentCultureIgnoreCase);
        if (!feed.Sections.Any(IsOfCity)) placeNotice = Strings.Format("Explore_NoCityConcerts", city.Name);
        return feed with { Sections = feed.Sections.OrderBy(section => IsOfCity(section) ? 0 : 1).ToArray() };
    }

    private static string Country => RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant();

    private static StreamingHomeTitles Titles => new(
        Strings.Get("Explore_Featured.Text"), Strings.Get("Explore_LiveRadio.Text"),
        Strings.Get("Explore_RadioEpisodes.Text"), Strings.Get("Explore_YourStation.Text"));

    private string TextOf(StreamingNotice notice) => (Provider, notice) switch
    {
        (_, StreamingNotice.LibraryEmpty) => Strings.Get("Explore_LibraryEmpty.Text"),
        (_, StreamingNotice.Unavailable) => Strings.Get("Explore_Unavailable.Text"),
        (StreamingProvider.AppleMusic, StreamingNotice.SignIn) => Strings.Get("Explore_SignInApple.Text"),
        (StreamingProvider.AppleMusic, StreamingNotice.SessionExpired) => Strings.Get("Explore_ExpiredApple.Text"),
        (StreamingProvider.AppleMusic, _) => Strings.Get("Explore_NothingPersonal.Text"),
        (_, StreamingNotice.SignIn) => "Sign in with Spotify to load your personalized Home, playlists, and recently played tracks.",
        (_, StreamingNotice.SessionExpired) => "Your Spotify session expired. Sign in again to load your personalized Home.",
        _ => "Connected to Spotify, but no personalized items were returned. Showing public catalog.",
    };

    private IReadOnlyList<StreamingSectionViewModel> BuildSections(IReadOnlyList<StreamingHomeSection> sourceSections)
    {
        var result = new List<StreamingSectionViewModel>(sourceSections.Count);
        foreach (var section in sourceSections)
            result.Add(new StreamingSectionViewModel(section, onPlayItem, onOpenAlbum, onOpenPlaylist));
        return result;
    }

    private void ApplyFeed(StreamingHomeFeed feed, IReadOnlyList<StreamingSectionViewModel> builtSections)
    {
        Chips = feed.Chips;
        StatusNotice = feed.Notice is { } notice ? TextOf(notice) : placeNotice;

        Sections.Clear();
        foreach (var section in builtSections)
            Sections.Add(section);
    }
}
