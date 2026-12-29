using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// The "Filter by" menu of a library page. The source is shared by every page and kept; the other filters are the page's
/// own, and last until the app closes.
/// </summary>
internal sealed class LibraryFilterMenu
{
    private static readonly int[] AddedDays = [7, 30, 90, 365];
    private static readonly int[] Ratings = [5, 4, 3, 2, 1];

    private readonly LibraryHubKind kind;
    private readonly Run label;
    private readonly Func<RiseHubCatalog?> catalog;
    private readonly Action changed;

    private bool onlyFavourites;
    private string? genre;
    private uint? decade;
    private int? addedDays;
    private int? rating;
    private LengthBand? length;

    internal LibraryFilterMenu(LibraryHubKind kind, DropDownButton button, Run label, Func<RiseHubCatalog?> catalog, Action changed)
    {
        this.kind = kind;
        this.label = label;
        this.catalog = catalog;
        this.changed = changed;
        var flyout = new MenuFlyout();
        // The library changes while the page is open, and with it what there is to filter by.
        flyout.Opening += (_, _) => Fill(flyout.Items);
        button.Flyout = flyout;
        FavouritesStore.Changed += OnFavouritesChanged;
        Sync();
    }

    /// <summary>Stops following the favourites, which would otherwise keep the page for good.</summary>
    internal void Close() => FavouritesStore.Changed -= OnFavouritesChanged;

    private void OnFavouritesChanged(object? sender, EventArgs e)
    {
        if (onlyFavourites) changed();
    }

    // Every video is on this device.
    private bool HasSource => kind != LibraryHubKind.Videos;

    private LibrarySourceFilter Source => HasSource ? LibrarySourceFilterStore.Effective : LibrarySourceFilter.All;

    internal bool IsActive => Source != LibrarySourceFilter.All || HasOwn;

    private bool HasOwn => onlyFavourites || genre is not null || decade is not null || addedDays is not null || rating is not null || length is not null;

    /// <summary>What the page is to show, or null for everything.</summary>
    internal HubScope? Scope
    {
        get
        {
            var scope = HasSource ? LibrarySourceFilterStore.Scope : null;
            if (!HasOwn) return scope;
            return (scope ?? new HubScope()) with
            {
                Filter = new HubFilter
                {
                    Among = onlyFavourites ? FavouritesStore.Paths.ToArray() : null,
                    Genre = genre,
                    Decade = decade,
                    AddedSinceMs = addedDays is { } days ? DateTimeOffset.Now.AddDays(-days).ToUnixTimeMilliseconds() : null,
                    MinRating = rating,
                    MinLengthMs = length?.From is { } from ? from * 60_000L : null,
                    MaxLengthMs = length?.To is { } to ? to * 60_000L : null,
                }
            };
        }
    }

    internal void Clear()
    {
        (onlyFavourites, genre, decade, addedDays, rating, length) = (false, null, null, null, null, null);
        // Tells every page itself.
        if (Source != LibrarySourceFilter.All) LibrarySourceFilterStore.Set(LibrarySourceFilter.All);
        changed();
    }

    /// <summary>Shows on the button what the page is filtered by.</summary>
    internal void Sync()
    {
        var parts = new List<string>();
        if (Source != LibrarySourceFilter.All) parts.Add(SourceText(Source));
        if (onlyFavourites) parts.Add(Strings.Get("Hub_Filter_Favourites"));
        if (genre is not null) parts.Add(genre);
        if (decade is { } first) parts.Add(DecadeText(first));
        if (addedDays is { } days) parts.Add(AddedText(days));
        if (rating is { } least) parts.Add(RatingText(least));
        if (length is { } band) parts.Add(band.Text);
        label.Text = parts.Count switch
        {
            0 => Strings.Get("Hub_Filter_None"),
            <= 2 => string.Join(", ", parts),
            _ => Strings.Format("Hub_Filter_Count", parts.Count),
        };
    }

    private void Fill(IList<MenuFlyoutItemBase> items)
    {
        items.Clear();
        var choices = catalog()?.FilterChoices(kind);
        if (HasSource && SourceSubMenu() is { } source) items.Add(source);

        var favourites = new ToggleMenuFlyoutItem { Text = Strings.Get("Hub_Filter_Favourites"), Icon = MenuIcons.Create(Icons.Favourite), IsChecked = onlyFavourites };
        favourites.Click += (_, _) => { onlyFavourites = favourites.IsChecked; changed(); };
        items.Add(favourites);

        // A chosen one stays in the menu when the library no longer has it, so that it can be seen and undone.
        var genres = choices?.Genres ?? [];
        if (genre is not null && !genres.Contains(genre)) genres = [.. genres, genre];
        AddChoices(items, "Hub_Sort_Genre", Icons.Genre, genres, text => text, genre, value => genre = value);

        var decades = (choices?.Decades ?? []).Select(first => (uint?)first).ToArray();
        if (decade is not null && !decades.Contains(decade)) decades = [.. decades, decade];
        AddChoices(items, "Hub_Filter_Decade", Icons.Calendar, decades, first => DecadeText(first!.Value), decade, value => decade = value);

        AddChoices(items, "Hub_Sort_DateAdded", Icons.Recent, AddedDays.Select(days => (int?)days), days => AddedText(days!.Value), addedDays, value => addedDays = value);

        if (choices?.HasRatings == true || rating is not null)
            AddChoices(items, "Hub_Toggle_Rating", Icons.Rating, Ratings.Select(least => (int?)least), least => RatingText(least!.Value), rating, value => rating = value);

        if (kind is LibraryHubKind.Songs or LibraryHubKind.Videos)
            AddChoices(items, "Hub_Sort_Length", Icons.Duration, LengthBand.For(kind), band => band.Text, length, value => length = value);

        items.Add(new MenuFlyoutSeparator());
        var clear = MenuIcons.Item(Strings.Get("Hub_Filter_Clear"), Icons.ClearFilter, Clear);
        clear.IsEnabled = IsActive;
        items.Add(clear);
    }

    // A submenu of one choice, with Any first. Left out when there is nothing to choose from.
    private void AddChoices<T>(IList<MenuFlyoutItemBase> items, string key, string glyph, IEnumerable<T> choices, Func<T, string> text, T? chosen, Action<T?> choose)
    {
        var group = $"Filter_{kind}_{key}";
        var menu = new MenuFlyoutSubItem { Text = Strings.Get(key), Icon = MenuIcons.Create(glyph) };
        Add(Strings.Get("Hub_Filter_Any"), default);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var choice in choices) Add(text(choice), choice);
        if (menu.Items.Count > 2) items.Add(menu);

        void Add(string name, T? value)
        {
            var item = new RadioMenuFlyoutItem { Text = name, GroupName = group, IsChecked = EqualityComparer<T?>.Default.Equals(value, chosen) };
            item.Click += (_, _) => { choose(value); changed(); };
            menu.Items.Add(item);
        }
    }

    /// <summary>The choice of source, or null while all there is comes from this device.</summary>
    internal static MenuFlyoutSubItem? SourceSubMenu()
    {
        var providers = StreamingLibraryStore.Providers;
        if (providers.Count == 0) return null;
        var menu = new MenuFlyoutSubItem { Text = Strings.Get("Hub_Source"), Icon = MenuIcons.Create(Icons.Source) };
        var chosen = LibrarySourceFilterStore.Effective;
        Add(LibrarySourceFilter.All, null);
        Add(LibrarySourceFilter.Local, null);
        foreach (var provider in providers) Add(LibrarySourceFilterStore.Of(provider), ServiceIcons.FromLogo(StreamingLogos.For(provider)));
        return menu;

        void Add(LibrarySourceFilter filter, IconElement? icon)
        {
            var item = new RadioMenuFlyoutItem { Text = SourceText(filter), GroupName = "Filter_Source", IsChecked = filter == chosen, Icon = icon };
            item.Click += (_, _) => LibrarySourceFilterStore.Set(filter);
            menu.Items.Add(item);
        }
    }

    internal static string SourceText(LibrarySourceFilter filter) => filter switch
    {
        LibrarySourceFilter.Local => Strings.Get("Hub_Source_Local.Text"),
        LibrarySourceFilter.AppleMusic => StreamingProviderNames.Of(StreamingProvider.AppleMusic),
        LibrarySourceFilter.Spotify => StreamingProviderNames.Of(StreamingProvider.Spotify),
        _ => Strings.Get("Hub_Source_All.Text"),
    };

    internal static string DecadeText(uint first) => Strings.Format("Hub_Decade", first);

    private static string AddedText(int days) => days == 365 ? Strings.Get("Hub_Filter_LastYear") : Strings.Format("Hub_Filter_LastDays", days);

    private static string RatingText(int least) => least == 5 ? Strings.Get("Hub_Filter_FiveStars") : Strings.Format("Hub_Filter_Stars", least);

    /// <summary>
    /// The view a page shows when its filters leave nothing. It joins <paramref name="page"/> in <paramref name="row"/>.
    /// </summary>
    internal static ContentUnavailableView AddNoMatchesView(Grid page, int row, Action clear)
    {
        var button = new Button { Content = Strings.Get("Hub_Filter_Clear") };
        button.Click += (_, _) => clear();
        var view = new ContentUnavailableView
        {
            Title = Strings.Get("Hub_NoMatches_Title"),
            Message = Strings.Get("Hub_NoMatches_Message"),
            Content = MenuIcons.Create(Icons.Filter, 72),
            ActionContent = button,
        };
        Grid.SetRow(view, row);
        page.Children.Add(view);
        return view;
    }
}

/// <summary>A range of lengths in whole minutes; the end is not in it.</summary>
internal sealed record LengthBand(int? From, int? To)
{
    private static readonly LengthBand[] Songs = [new(null, 2), new(2, 5), new(5, 10), new(10, null)];
    private static readonly LengthBand[] Videos = [new(null, 5), new(5, 20), new(20, 60), new(60, null)];

    internal static IReadOnlyList<LengthBand> For(LibraryHubKind kind) => kind == LibraryHubKind.Videos ? Videos : Songs;

    internal static LengthBand Of(LibraryHubKind kind, TimeSpan length) =>
        For(kind).First(band => band.To is not { } to || length.TotalMinutes < to);

    internal string Text => From is not { } from ? Strings.Format("Hub_Length_Under", To)
        : To is not { } to ? Strings.Format("Hub_Length_Over", from)
        : Strings.Format("Hub_Length_Between", from, to);
}
