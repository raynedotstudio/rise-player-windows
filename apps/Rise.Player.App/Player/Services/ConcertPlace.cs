using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>Where the listener is, as far as concerts need to know: roughly the city when Windows may say, and the country either way.</summary>
internal static class ConcertPlace
{
    private static string? near;
    private static bool isWatching;

    /// <summary>A city was chosen, or Windows began or stopped saying where the computer is. Raised on any thread.</summary>
    public static event Action? Changed;

    /// <summary>The city the listener chose; null for wherever the computer is.</summary>
    public static ConcertCity? City
    {
        get => ConcertCity.Of(PlayerSettingsStore.Instance.ConcertCity);
        set
        {
            PlayerSettingsStore.Instance.ConcertCity = value?.Key ?? "";
            Changed?.Invoke();
        }
    }

    static ConcertPlace() => StreamingSessionStore.SessionChanged += (_, _) => accountCountry = null;

    private static PlaceAccess CheckAccess()
    {
        if (!isWatching)
        {
            RiseDesktop.WatchPlaceAccess();
            isWatching = true;
            RiseDesktop.PlaceAccessChanged += () => Changed?.Invoke();
        }
        return RiseDesktop.PlaceAccess;
    }

    /// <summary>The geohash of the chosen city, else of where the computer is; null when that is not known.</summary>
    /// <param name="ask">Whether Windows may ask the listener for permission. Needs the UI thread.</param>
    public static async Task<string?> NearAsync(bool ask)
    {
        if (City is { } city) return RiseDesktop.AreaOf(city.Latitude, city.Longitude);
        try
        {
            // Checked each time, so taking the permission back works at once.
            if (CheckAccess() != PlaceAccess.Allowed)
            {
                if (!ask) return near = null;
                if (await RiseDesktop.AskPlaceAccessAsync() != PlaceAccess.Allowed)
                {
                    AppLog.Append("streaming.log", "Windows does not say where concerts are near.");
                    return near = null;
                }
            }
            return near ??= await Task.Run(RiseDesktop.Here);
        }
        catch (Exception ex)
        {
            // Location is off, or there is no way to tell. The country stands in.
            AppLog.Append("streaming.log", $"Could not find where concerts are near: {ex.Message}");
            return null;
        }
    }

    private static string? accountCountry;

    /// <summary>The country the clock of the computer is set to; null when it does not say.</summary>
    public static string? CountryHere => countryHere.Value;

    /// <summary>The country of the chosen city, else the one the computer's clock is set to, else that of the Apple Music account, of the Spotify one, or of Windows.</summary>
    public static async Task<string> CountryAsync()
    {
        if (City is { } city) return city.Country;
        // An account, and the region in Windows' settings, can be of a country the listener does not live in.
        if (countryHere.Value is { } here) return here;
        return accountCountry ??= await StreamingShell.Client.ConcertCountryAsync(RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant());
    }

    private static readonly Lazy<string?> countryHere = new(RiseDesktop.CountryOfClock);

    /// <summary>The concerts in a country before the others, each in the order they were in.</summary>
    public static IEnumerable<UpcomingConcert> CountryFirst(IEnumerable<UpcomingConcert> concerts, string country)
    {
        var all = concerts.ToList();
        // A concert says its time zone and not its country.
        return RiseDesktop.CountryFirst(all.Select(concert => concert.TimeZone).ToArray(), country).Select(at => all[at]);
    }
}
