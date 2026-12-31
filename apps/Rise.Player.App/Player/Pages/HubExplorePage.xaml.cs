using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

/// <summary>What a streaming service signed in to suggests, in the tabs its own app has.</summary>
public sealed partial class HubExplorePage : UserControl, IHubEmptyAware, IHubScrolls
{
    // Set while the view model's tab is shown on the selector, so showing it does not choose it again.
    private bool showingTab;

    // The tabs opened lately keep their pages, so going back to one only shows it again. The most recent is last.
    private const int KeptViews = 3;
    private readonly List<StreamingProviderHomeView> feedViews = new();
    private readonly IContentHubHost host;

    public event EventHandler<LibraryHubEntry>? AlbumOpened;
    public event EventHandler<StreamingHomeItem>? PlaylistOpened;
    public event EventHandler<StreamingHomeItem>? ConcertOpened;
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    /// <summary>Whether there is no service to explore, which hides the hub's title like an empty library does.</summary>
    public bool IsLibraryEmpty => ViewModel.IsSignedOut;
    public event EventHandler? EmptyStateChanged;
    public event EventHandler? ScrollerChanged;

    public ExploreViewModel ViewModel { get; }

    internal HubExplorePage(IContentHubHost host)
    {
        this.host = host;
        ViewModel = new ExploreViewModel(host, new StreamingAuthService(() => XamlRoot), new UiDispatcher(DispatcherQueue));
        ViewModel.AlbumOpened += (_, album) => AlbumOpened?.Invoke(this, album);
        ViewModel.PlaylistOpened += (_, playlist) => PlaylistOpened?.Invoke(this, playlist);
        ViewModel.ConcertOpened += (_, concert) => ConcertOpened?.Invoke(this, concert);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (feedViews.Count == 0) ShowFeed();
            host.Run(ViewModel.ShowAsync);
        };
        // Off screen, only the open tab's page is worth its memory.
        Unloaded += (_, _) => { if (!IsLoaded) KeepViews(1); };
    }

    /// <summary>Lets go of what the page shows, until it is next opened. What the service said is kept.</summary>
    internal void Rest() => KeepViews(0);

    private void OnServiceMenuOpening(object? sender, object e)
    {
        ServiceMenu.Items.Clear();
        Add(Strings.Get("Explore_Together"), SidebarIcons.Create("explore", 16, isColourful: false), null);
        foreach (var service in ViewModel.Services)
            Add(StreamingProviderNames.Of(service), ServiceIcons.FromLogo(StreamingLogos.For(service)), service);

        void Add(string text, IconElement icon, StreamingProvider? service)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = text,
                Icon = icon,
                GroupName = "ExploreService",
                IsChecked = service == ViewModel.Service,
            };
            item.Click += (_, _) => ViewModel.Show(service);
            ServiceMenu.Items.Add(item);
        }
    }

    private void ShowFeed()
    {
        foreach (var other in feedViews)
            if (other.ViewModel != ViewModel.Feed) FeedHost.Children.Remove(other);
        if (ViewModel.Feed is not { } feed)
        {
            KeepViews(0);
            return;
        }

        var view = feedViews.Find(kept => kept.ViewModel == feed);
        if (view is null)
        {
            view = new StreamingProviderHomeView { Host = host, ViewModel = feed };
            view.ShowAlbumRequested += (_, item) => ShowAlbumRequested?.Invoke(this, item);
            view.ShowArtistRequested += (_, item) => ShowArtistRequested?.Invoke(this, item);
            FeedHost.Children.Add(view);
        }
        else
        {
            feedViews.Remove(view);
            if (!FeedHost.Children.Contains(view)) FeedHost.Children.Add(view);
            view.ScrollToTop();
            view.ShowMore();
        }
        feedViews.Add(view);
        KeepViews(KeptViews);
        if (!IsLoaded) return;
        // What follows the scrolling, and the room for the media bar, go to the scroller of this tab. It has none before it
        // is laid out.
        FeedHost.UpdateLayout();
        HubScrollInset.Again(this);
        ScrollerChanged?.Invoke(this, EventArgs.Empty);
    }

    private void KeepViews(int count)
    {
        while (feedViews.Count > count)
        {
            var oldest = feedViews[0];
            feedViews.RemoveAt(0);
            FeedHost.Children.Remove(oldest);
            oldest.ViewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExploreViewModel.IsSignedOut)) EmptyStateChanged?.Invoke(this, EventArgs.Empty);
        if (e.PropertyName == nameof(ExploreViewModel.Feed)) ShowFeed();
        if (e.PropertyName != nameof(ExploreViewModel.SelectedTab)) return;
        ShowSelectedTab();
        // The selector has not made its items yet when its tabs have only just been replaced.
        DispatcherQueue.TryEnqueue(ShowSelectedTab);
    }

    private void ShowSelectedTab()
    {
        if (ReferenceEquals(TabTokenView.SelectedItem, ViewModel.SelectedTab)) return;
        showingTab = true;
        try { TabTokenView.SelectedItem = ViewModel.SelectedTab; }
        finally { showingTab = false; }
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!showingTab && TabTokenView.SelectedItem is ExploreTabItem tab) ViewModel.SelectedTab = tab;
    }
}
