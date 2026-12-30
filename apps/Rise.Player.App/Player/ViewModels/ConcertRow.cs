using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

/// <summary>One of an artist's coming concerts, with its day as a calendar shows it.</summary>
public sealed class ConcertRow
{
    private ConcertRow(UpcomingConcert concert, IContentHubHost host)
    {
        Concert = concert;
        TicketsCommand = new RelayCommand(() => host.Run(() => OpenTicketsAsync(host)));
        if (AtVenue(concert.StartsAt, concert.TimeZone) is not { } start) return;
        Month = start.ToString("MMM", CultureInfo.CurrentCulture).TrimEnd('.').ToUpper(CultureInfo.CurrentCulture);
        Day = start.Day.ToString(CultureInfo.CurrentCulture);
    }

    public UpcomingConcert Concert { get; }

    public string City => Concert.City;

    public string Details => Concert.Details;

    public string Month { get; } = "";

    public string Day { get; } = "";

    public ICommand TicketsCommand { get; }

    // Only the concert's own page says where its tickets are sold.
    private async Task OpenTicketsAsync(IContentHubHost host)
    {
        var details = await StreamingShell.Client.ConcertAsync(Concert.Url);
        if (details is null) host.ShowStatusNotice(Strings.Get("Concert_Failure.Message"));
        else if (details.Tickets.Select(shop => WebPage(shop.Url)).FirstOrDefault(page => page is not null) is { } page) await Windows.System.Launcher.LaunchUriAsync(page);
        else host.ShowStatusNotice(Strings.Get("Concert_NoTickets"));
    }

    /// <summary>A link a concert's page gives, when it is one to a web page. Nothing else is opened.</summary>
    internal static Uri? WebPage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps ? page : null;

    // What a screen reader reads out for the card.
    public override string ToString() => $"{City}, {Details}";

    internal static IReadOnlyList<ConcertRow> Of(IEnumerable<UpcomingConcert> concerts, IContentHubHost host) => concerts.Select(concert => new ConcertRow(concert, host)).ToArray();

    /// <summary>A concert near the listener, written as Apple's page for an artist writes one.</summary>
    internal static UpcomingConcert Upcoming(LocalConcert concert) =>
        new(concert.Id, concert.Url, concert.City, string.Join(" · ", new[] { concert.Venue, TimeOf(concert) }.Where(part => part.Length > 0)), concert.StartsAt, concert.TimeZone);

    /// <summary>The card of a concert near the listener: when it is above where it is.</summary>
    internal static StreamingHomeItem CardOf(LocalConcert concert) => new(
        concert.Id, concert.Artist, string.Join("\n", new[] { TimeOf(concert), concert.Venue }.Where(part => part.Length > 0)),
        concert.ArtworkUrl, concert.Url, null, TimeSpan.Zero, 0, 0, StreamingItemKind.Concert, StreamingProvider.AppleMusic);

    private static string TimeOf(LocalConcert concert) =>
        AtVenue(concert.StartsAt, concert.TimeZone) is { } start ? start.ToString("ddd d MMM", CultureInfo.CurrentCulture) + " · " + start.ToString("t", CultureInfo.CurrentCulture) : "";

    // The day at the venue, which can be another one here.
    private static DateTimeOffset? AtVenue(string? startsAt, string? timeZone) =>
        MomentOf(startsAt) is { } start && timeZone is { } name && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone)
            ? TimeZoneInfo.ConvertTime(start, zone) : MomentOf(startsAt);

    /// <summary>A moment as Apple writes it, such as <c>2027-05-21T18:00:00Z</c>.</summary>
    internal static DateTimeOffset? MomentOf(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment) ? moment : null;

    /// <summary>The item whose page a concert's is. The page itself brings the picture.</summary>
    internal StreamingHomeItem ToItem(string artist) => new(
        Concert.Id, artist, $"{City}\n{Details}", null, Concert.Url, null, TimeSpan.Zero, 0, 0, StreamingItemKind.Concert, StreamingProvider.AppleMusic);
}
