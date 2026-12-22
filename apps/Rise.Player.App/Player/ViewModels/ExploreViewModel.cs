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
public sealed record ExploreTabItem(ExploreTab Tab, string Label, string Glyph)
{
    // What a screen reader reads out for the tab.
    public override string ToString() => Label;
}

/// <summary>
/// The Explore page: the tabs of the streaming service signed in to, and what the chosen one shows. A tab is read when
/// it is first opened, or once the open one has been, and kept for a while after.
/// </summary>
public sealed partial class ExploreViewModel : ObservableObject
{
    private readonly IUiDispatcher dispatcher;
    private readonly Action<StreamingHomeItem> playItem;
    private readonly Dictionary<ExploreTab, StreamingProviderHomeViewModel> feeds = new();
    private StreamingProvider? service;
    private bool started;
    private bool serviceKnown;
    private bool readingAhead;

    public event EventHandler<LibraryHubEntry>? AlbumOpened;
    public event EventHandler<StreamingHomeItem>? PlaylistOpened;

    internal ExploreViewModel(IContentHubHost host, IStreamingAuthService authService, IUiDispatcher dispatcher)
    {
        Accounts = new StreamingServicesSettingsViewModel(authService, dispatcher);
        this.dispatcher = dispatcher;
        playItem = item => StreamingCardFactory.Play(host, item);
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

    /// <summary>The logo of the service whose tabs these are.</summary>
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
            StreamingSessionStore.SessionChanged += OnSessionChanged;
            StreamingLibraryStore.Changed += (_, _) => dispatcher.Enqueue(ShowTabs);
            await UseServiceAsync();
        }
        else if (Feed is { } feed) await feed.EnsureLoadedAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => Feed?.RefreshAsync() ?? Task.CompletedTask;

    private async Task UseServiceAsync()
    {
        // The session is read from disk.
        var signedIn = await Task.Run(() => StreamingSessionStore.SignedInProvider);
        if (serviceKnown && signedIn == service) return;
        serviceKnown = true;
        service = signedIn;
        IsSignedOut = signedIn is null;
        ContentVisibility = (signedIn is not null).ToVisibility();
        Logo = StreamingLogos.For(signedIn ?? StreamingProvider.AppleMusic);
        foreach (var feed in feeds.Values) feed.Reset();
        feeds.Clear();
        SelectedTab = null;
        Tabs.Clear();
        ShowTabs();
    }

    // Adds and takes away only the tabs that differ, so fusing the libraries leaves the open tab open.
    private void ShowTabs()
    {
        var wanted = ExploreTabs.For(service, PlayerSettingsStore.Instance.FusedLibrary);
        for (var i = Tabs.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Tabs[i].Tab)) Tabs.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
            if (i >= Tabs.Count || Tabs[i].Tab != wanted[i])
                Tabs.Insert(i, new ExploreTabItem(wanted[i], Strings.Get($"Explore_Tab_{wanted[i]}.Text"), GlyphOf(wanted[i])));
        if (SelectedTab is null || !Tabs.Contains(SelectedTab)) SelectedTab = Tabs.FirstOrDefault();
    }

    partial void OnSelectedTabChanged(ExploreTabItem? value)
    {
        if (value is null)
        {
            Feed = null;
            return;
        }
        var feed = FeedOf(value.Tab);
        Feed = feed;
        _ = LoadAsync(feed);
    }

    private StreamingProviderHomeViewModel FeedOf(ExploreTab tab)
    {
        if (!feeds.TryGetValue(tab, out var feed))
        {
            IStreamingHomeProvider provider = service == StreamingProvider.Spotify ? new SpotifyHomeProvider() : new AppleMusicHomeProvider();
            feeds[tab] = feed = new StreamingProviderHomeViewModel(provider, tab, playItem,
                album => AlbumOpened?.Invoke(this, album),
                playlist => PlaylistOpened?.Invoke(this, playlist));
        }
        return feed;
    }

    // Reads the open tab, then the others one at a time, so that they are there when they are opened. Only what they
    // list is read; their pictures and cards wait until they are shown.
    private async Task LoadAsync(StreamingProviderHomeViewModel open)
    {
        await open.EnsureLoadedAsync();
        if (readingAhead) return;
        readingAhead = true;
        try
        {
            foreach (var tab in Tabs.Select(item => item.Tab).ToArray())
            {
                // Another service, or nobody, is signed in now.
                if (!feeds.ContainsValue(open) || Tabs.All(item => item.Tab != tab)) return;
                await FeedOf(tab).EnsureLoadedAsync();
            }
        }
        finally { readingAhead = false; }
    }

    private void OnSessionChanged(object? sender, StreamingProvider provider) => dispatcher.Enqueue(() => _ = UseServiceAsync());

    private static string GlyphOf(ExploreTab tab) => tab switch
    {
        ExploreTab.ListenNow => "\uE734",
        ExploreTab.New => "\uF0E2",
        ExploreTab.Radio => "\uEC05",
        ExploreTab.Charts => "\uE9D2",
        ExploreTab.Library => "\uE8F1",
        ExploreTab.LikedSongs => "\uEB51",
        _ => "\uE80F"
    };
}
