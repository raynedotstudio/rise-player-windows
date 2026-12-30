using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Windows.Storage;
using Windows.System;

namespace Rise.App.Player;

/// <summary>A concert: when and where it is, its tickets, and the artist's other dates.</summary>
public sealed partial class HubConcertPage : UserControl
{
    private readonly IContentHubHost host;
    private readonly IPlayerSettings settings;
    private readonly StreamingHomeItem item;
    private ConcertDetails? concert;
    private bool isReading;

    /// <summary>Another of the artist's concerts was chosen.</summary>
    public event EventHandler<StreamingHomeItem>? ConcertOpened;
    public event EventHandler<StreamingArtistRef>? ArtistOpened;

    /// <param name="item">What the card said, shown until the rest has been read.</param>
    internal HubConcertPage(IContentHubHost host, IPlayerSettings settings, StreamingHomeItem item)
    {
        this.host = host;
        this.settings = settings;
        this.item = item;
        InitializeComponent();
        SetUpHero();
        ArtistText.Text = item.Title;
        SummaryText.Text = item.Subtitle;
        ShareButton.Visibility = (item.ExternalUrl is { Length: > 0 }).ToVisibility();
        // It is loaded again when Back returns to it.
        Loaded += (_, _) => { if (concert is null) host.Run(ReadAsync); };
    }

    private async Task ReadAsync()
    {
        if (isReading) return;
        isReading = true;
        Failure.IsOpen = false;
        ShowLoading(true);
        try
        {
            concert = item.ExternalUrl is { } url ? await StreamingShell.Client.ConcertAsync(url, CancellationToken.None) : null;
        }
        finally
        {
            isReading = false;
            ShowLoading(false);
            Failure.IsOpen = concert is null;
        }
        if (concert is null) return;
        Show(concert);
        host.Run(LoadHeroAsync);
        host.Run(LoadLogoAsync);
    }

    private void ShowLoading(bool isLoading)
    {
        Loading.IsActive = isLoading;
        Loading.Visibility = isLoading.ToVisibility();
    }

    private void Show(ConcertDetails details)
    {
        ArtistText.Text = details.Artist;
        if (details.Venue.Length > 0) SummaryText.Text = Joined(" · ", details.Venue, details.City);

        var shops = details.Tickets.Where(shop => ConcertRow.WebPage(shop.Url) is not null).ToArray();
        TicketsButton.Visibility = (shops.Length > 0).ToVisibility();
        TicketsButton.Flyout = shops.Length > 1 ? ShopsMenu(shops) : null;
        ArtistButton.Visibility = (details.ArtistId is not null).ToVisibility();
        StationButton.Visibility = (details.StationUrl is not null).ToVisibility();

        DateCard.Header = details.Date;
        DateCard.Description = details.Time;
        DateCard.IsClickEnabled = ConcertRow.MomentOf(details.StartsAt) is not null;
        DateCard.Visibility = (details.Date.Length > 0).ToVisibility();
        VenueCard.Header = details.Venue;
        VenueCard.Description = details.Address.Length > 0 ? details.Address : details.City;
        VenueCard.IsClickEnabled = ConcertRow.WebPage(details.MapUrl) is not null;
        VenueCard.Visibility = (details.Venue.Length > 0).ToVisibility();

        host.Run(() => ShowUpcomingAsync(details.Upcoming));
        UpcomingSection.Visibility = (details.Upcoming.Count > 0).ToVisibility();
        CreditText.Text = details.Credit;
    }

    private async Task ShowUpcomingAsync(IReadOnlyList<UpcomingConcert> upcoming) =>
        UpcomingList.ItemsSource = ConcertRow.Of(ConcertPlace.CountryFirst(upcoming, await ConcertPlace.CountryAsync()), host);

    private MenuFlyout ShopsMenu(TicketShop[] shops)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        foreach (var shop in shops)
        {
            var choice = new MenuFlyoutItem { Text = shop.Name.Length > 0 ? shop.Name : new Uri(shop.Url).Host };
            choice.Click += (_, _) => Open(shop.Url);
            menu.Items.Add(choice);
        }
        return menu;
    }

    private static string Joined(string separator, params string[] parts) => string.Join(separator, parts.Where(part => part.Length > 0));

    private void Open(string? address)
    {
        if (ConcertRow.WebPage(address) is { } page) host.Run(async () => await Launcher.LaunchUriAsync(page));
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => host.Run(ReadAsync);

    // With several shops the button opens their menu instead.
    private void OnTicketsClick(object sender, RoutedEventArgs e)
    {
        if (TicketsButton.Flyout is null) Open(concert?.Tickets.Select(shop => shop.Url).FirstOrDefault(url => ConcertRow.WebPage(url) is not null));
    }

    private void OnVenueClick(object sender, RoutedEventArgs e) => Open(concert?.MapUrl);

    private void OnArtistClick(object sender, RoutedEventArgs e)
    {
        if (concert is { ArtistId: { } id }) ArtistOpened?.Invoke(this, new StreamingArtistRef(item.Provider, id, concert.Artist));
    }

    private void OnStationClick(object sender, RoutedEventArgs e)
    {
        if (concert?.StationUrl is { } station) host.Run(() => host.OpenAsync(new[] { station }, scanFolder: false));
    }

    private void OnShareClick(object sender, RoutedEventArgs e)
    {
        if (item.ExternalUrl is { } link) host.Run(() => host.ShareTextAsync(link, ArtistText.Text));
    }

    private void OnUpcomingClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ConcertRow other)
            ConcertOpened?.Invoke(this, other.ToItem(ArtistText.Text) with { ArtworkUrl = item.ArtworkUrl ?? concert?.ArtworkUrl });
    }

    // Any calendar app opens an event from a file, and asks before it adds it.
    private void OnDateClick(object sender, RoutedEventArgs e) => host.Run(async () =>
    {
        if (concert is not { } details || ConcertRow.MomentOf(details.StartsAt) is not { } start) return;
        var path = Path.Combine(Path.GetTempPath(), "Rise Player concert.ics");
        await File.WriteAllTextAsync(path, CalendarEvent(details, start), new UTF8Encoding(false));
        await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path));
    });

    private string CalendarEvent(ConcertDetails details, DateTimeOffset start)
    {
        static string At(DateTimeOffset time) => time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        static string Text(string text) => text.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r", "").Replace("\n", "\\n");
        return string.Join("\r\n",
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Rise Player//Concerts//EN", "BEGIN:VEVENT",
            $"UID:{item.Id}", $"DTSTAMP:{At(DateTimeOffset.UtcNow)}", $"DTSTART:{At(start)}", $"DTEND:{At(ConcertRow.MomentOf(details.EndsAt) ?? start.AddHours(3))}",
            $"SUMMARY:{Text(details.Name.Length > 0 ? details.Name : details.Artist)}",
            $"LOCATION:{Text(Joined(", ", details.Venue, details.Address))}",
            "END:VEVENT", "END:VCALENDAR", "");
    }
}
