using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

/// <summary>A tab on the Explore page's selector.</summary>
/// <param name="Chip">What Spotify's Home is narrowed to; empty for all of it, and for any other tab.</param>
public sealed record ExploreTabItem(ExploreTab Tab, string Label, string Glyph, string Chip = "")
{
    // What a screen reader reads out for the tab.
    public override string ToString() => Label;
}

/// <summary>
/// The Explore page: the tabs of a streaming service signed in to, or of all of them, and what the chosen one shows. A tab is read when it
/// is first opened, or once the open one has been, and kept for a while after.
/// </summary>
public sealed partial class ExploreViewModel : ObservableObject
{
    private readonly IUiDispatcher dispatcher;
    private readonly Action<StreamingHomeItem> playItem;
    private readonly Dictionary<(ExploreTab Tab, string Chip), StreamingProviderHomeViewModel> feeds = new();
    private IReadOnlyList<StreamingProvider> shown = [];
    private bool started;
    private bool serviceKnown;
    private bool readingAhead;

    public event EventHandler<LibraryHubEntry>? AlbumOpened;
    public event EventHandler<StreamingHomeItem>? PlaylistOpened;
    public event EventHandler<StreamingHomeItem>? ConcertOpened;

    internal ExploreViewModel(IContentHubHost host, IStreamingAuthService authService, IUiDispatcher dispatcher)
    {
        Accounts = new StreamingServicesSettingsViewModel(authService, dispatcher);
        this.dispatcher = dispatcher;
        // A concert has a page and nothing to play.
        playItem = item =>
        {
            if (item.Kind == StreamingItemKind.Concert) ConcertOpened?.Invoke(this, item);
            else StreamingCardFactory.Play(host, item);
        };
    }

    /// <summary>The services to sign in to, offered while there is nothing to explore without one.</summary>
    public StreamingServicesSettingsViewModel Accounts { get; }

    public StreamingProviderAccountViewModel AppleMusic => Accounts.AppleMusic;

    public StreamingProviderAccountViewModel Spotify => Accounts.Spotify;

    public ObservableCollection<ExploreTabItem> Tabs { get; } = new();

    [ObservableProperty]
    public partial ExploreTabItem? SelectedTab { get; set; }

    [ObservableProperty]
    public partial StreamingProviderHomeViewModel? Feed { get; set; }

    /// <summary>The services signed in to, to switch between.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwitcherVisibility))]
    public partial IReadOnlyList<StreamingProvider> Services { get; private set; } = [];

    public Visibility SwitcherVisibility => (Services.Count > 1).ToVisibility();

    /// <summary>Whether the services are shown as one page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TogetherVisibility), nameof(LogoVisibility))]
    public partial bool IsTogether { get; private set; }

    public Visibility TogetherVisibility => IsTogether.ToVisibility();
    public Visibility LogoVisibility => (!IsTogether).ToVisibility();

    /// <summary>The service whose tabs these are, or null when they are of all.</summary>
    public StreamingProvider? Service => shown.Count == 1 ? shown[0] : null;

    /// <summary>Its logo.</summary>
    [ObservableProperty]
    public partial string Logo { get; set; } = StreamingLogos.AppleMusic;

    [ObservableProperty]
    public partial bool IsSignedOut { get; set; }

    /// <summary>Hidden until the service is known, so the page does not flash up empty.</summary>
    [ObservableProperty]
    public partial Visibility ContentVisibility { get; set; } = Visibility.Collapsed;

    /// <summary>Called each time the page is shown.</summary>
    public async Task ShowAsync()
    {
        if (!started)
        {
            started = true;
            // Another city was chosen, or location was turned on or off in Windows' settings.
            ConcertPlace.Changed += () => dispatcher.Enqueue(() => { if (SelectedTab?.Tab == ExploreTab.Concerts) _ = Feed?.EnsureLoadedAsync(isOpen: true); });
            StreamingLibraryStore.Changed += (_, _) => dispatcher.Enqueue(ShowTabs);
            await ExploreSource.ReadAsync();
            ExploreSource.Changed += UseServices;
            UseServices();
        }
        else if (Feed is { } feed) await feed.EnsureLoadedAsync(isOpen: true);
    }

    [RelayCommand]
    private Task RefreshAsync() => Feed?.RefreshAsync() ?? Task.CompletedTask;

    /// <summary>Shows another service that is signed in to, or all of them for null.</summary>
    public void Show(StreamingProvider? provider) => ExploreSource.Show(provider);

    private void UseServices()
    {
        Services = ExploreSource.SignedIn;
        if (serviceKnown && ExploreSource.Shown.SequenceEqual(shown)) return;
        serviceKnown = true;
        shown = ExploreSource.Shown;
        IsSignedOut = shown.Count == 0;
        ContentVisibility = (shown.Count > 0).ToVisibility();
        IsTogether = shown.Count > 1;
        Logo = StreamingLogos.For(Service ?? StreamingProvider.AppleMusic);
        foreach (var feed in feeds.Values) feed.Reset();
        feeds.Clear();
        SelectedTab = null;
        Tabs.Clear();
        ShowTabs();
    }

    // Adds and takes away only the tabs that differ, so the open tab stays open.
    private void ShowTabs()
    {
        var wanted = WantedTabs();
        for (var i = Tabs.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Tabs[i])) Tabs.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
            if (i >= Tabs.Count || Tabs[i] != wanted[i]) Tabs.Insert(i, wanted[i]);
        if (SelectedTab is null || !Tabs.Contains(SelectedTab)) SelectedTab = Tabs.FirstOrDefault();
    }

    // Spotify says what its Home can be narrowed to with the page itself, which the chips wait for.
    private List<ExploreTabItem> WantedTabs()
    {
        var tabs = new List<ExploreTabItem>();
        var chips = new List<ExploreTabItem>();
        foreach (var tab in ExploreTabs.For([.. shown]))
        {
            var isAll = tab is ExploreTab.Home or ExploreTab.Together;
            tabs.Add(new ExploreTabItem(tab, Strings.Get(isAll ? "Explore_Tab_All" : $"Explore_Tab_{tab}.Text"), GlyphOf(tab)));
            if (isAll && feeds.TryGetValue((tab, ""), out var home)) chips.AddRange(home.Chips.Select(ItemOf));
        }
        return [.. tabs, .. chips];
    }

    private const string FitnessPage = "spotify:page:0JQ5DAqbMKFJ6dHNHTv6Mx";

    private static ExploreTabItem ItemOf(StreamingChip chip)
    {
        var name = chip.Name.Length > 0 ? chip.Name
            : Strings.Get(chip.Id == FitnessPage ? "Explore_Tab_Fitness" : "Explore_Tab_Wrapped");
        var glyph = chip.Id switch
        {
            "music-chip" => "\uE8D6",
            "podcasts-chip" => "\uE720",
            "audiobooks-chip" => "\uE82D",
            FitnessPage => "\uE95E",
            _ => "\uE735",
        };
        return new ExploreTabItem(ExploreTab.Home, name, glyph, chip.Id);
    }

    partial void OnSelectedTabChanged(ExploreTabItem? value)
    {
        if (value is null)
        {
            Feed = null;
            return;
        }
        var feed = FeedOf(value);
        Feed = feed;
        _ = LoadAsync(feed);
    }

    private StreamingProviderHomeViewModel FeedOf(ExploreTabItem tab)
    {
        if (!feeds.TryGetValue((tab.Tab, tab.Chip), out var feed))
        {
            feeds[(tab.Tab, tab.Chip)] = feed = new StreamingProviderHomeViewModel(tab.Tab, tab.Chip, playItem,
                album => AlbumOpened?.Invoke(this, album),
                playlist => PlaylistOpened?.Invoke(this, playlist));
        }
        return feed;
    }

    // Reads the open tab, then the others one at a time, so that they are there when they are opened. Only what they
    // list is read; their pictures and cards wait until they are shown.
    private async Task LoadAsync(StreamingProviderHomeViewModel open)
    {
        await open.EnsureLoadedAsync(isOpen: true);
        // Another service, or nobody, is signed in now.
        if (!feeds.ContainsValue(open)) return;
        if (open.Chips.Count > 0) ShowTabs();
        if (readingAhead) return;
        readingAhead = true;
        try
        {
            foreach (var tab in Tabs.ToArray())
            {
                if (!feeds.ContainsValue(open) || !Tabs.Contains(tab)) return;
                await FeedOf(tab).EnsureLoadedAsync();
            }
        }
        finally { readingAhead = false; }
    }

    private static string GlyphOf(ExploreTab tab) => tab switch
    {
        ExploreTab.ListenNow => "\uE734",
        ExploreTab.New => "\uF0E2",
        ExploreTab.Radio => "\uEC05",
        ExploreTab.Concerts => "\uE787",
        _ => "\uE80F"
    };
}
