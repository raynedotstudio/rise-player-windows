using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Devices.Geolocation;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace Rise.App.Player.Services;

/// <summary>Where the listener is, as far as concerts need to know: roughly the city when Windows may say, and the country either way.</summary>
internal static partial class ConcertPlace
{
    // Four letters name an area some 40 km wide: enough for concerts, and no more than Apple's own site sends.
    private const int Letters = 4;
    private const string Alphabet = "0123456789bcdefghjkmnpqrstuvwxyz";

    private static string? near;
    private static AppCapability? permission;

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

    private static AppCapability Permission()
    {
        if (permission is not null) return permission;
        permission = AppCapability.Create("location");
        permission.AccessChanged += (_, _) => Changed?.Invoke();
        return permission;
    }

    /// <summary>The geohash of the chosen city, else of where the computer is; null when that is not known.</summary>
    /// <param name="ask">Whether Windows may ask the listener for permission. Needs the UI thread.</param>
    public static async Task<string?> NearAsync(bool ask)
    {
        if (City is { } city) return GeohashOf(city.Latitude, city.Longitude);
        try
        {
            // Checked each time, so taking the permission back works at once.
            var access = Permission().CheckAccess();
            if (access != AppCapabilityAccessStatus.Allowed)
            {
                if (!ask) return near = null;
                var answer = await Geolocator.RequestAccessAsync();
                if (answer != GeolocationAccessStatus.Allowed)
                {
                    AppLog.Append("streaming.log", $"Windows does not say where concerts are near: {access}, then {answer}.");
                    return near = null;
                }
            }
            if (near is not null) return near;
            var position = await new Geolocator { DesiredAccuracyInMeters = 5000 }.GetGeopositionAsync(TimeSpan.FromDays(1), TimeSpan.FromSeconds(8));
            var point = position.Coordinate.Point.Position;
            return near = GeohashOf(point.Latitude, point.Longitude);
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

    private static readonly Lazy<string?> countryHere = new(() =>
    {
        var zone = TimeZoneInfo.Local.Id;
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone, out var name)) zone = name;
        return CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(culture => new RegionInfo(culture.Name).TwoLetterISORegionName)
            .Where(country => country.Length == 2 && country.All(char.IsAsciiLetter))
            .Distinct()
            .FirstOrDefault(country => ZonesOf(country).Contains(zone))?.ToLowerInvariant();
    });

    /// <summary>The concerts in a country before the others, each in the order they were in.</summary>
    public static IEnumerable<UpcomingConcert> CountryFirst(IEnumerable<UpcomingConcert> concerts, string country)
    {
        var zones = ZonesOf(country);
        return concerts.OrderBy(concert => concert.TimeZone is { } zone && zones.Contains(zone) ? 0 : 1);
    }

    private static string GeohashOf(double latitude, double longitude)
    {
        double south = -90, north = 90, west = -180, east = 180;
        var hash = new char[Letters];
        var isEastWest = true;
        for (var letter = 0; letter < Letters; letter++)
        {
            var value = 0;
            for (var bit = 0; bit < 5; bit++, isEastWest = !isEastWest)
            {
                var middle = isEastWest ? (west + east) / 2 : (south + north) / 2;
                var isAbove = (isEastWest ? longitude : latitude) >= middle;
                value = value << 1 | (isAbove ? 1 : 0);
                if (isEastWest) { if (isAbove) west = middle; else east = middle; }
                else if (isAbove) south = middle;
                else north = middle;
            }
            hash[letter] = Alphabet[value];
        }
        return new string(hash);
    }

    // A concert says its time zone and not its country. Windows' ICU knows which zones a country has.
    private static HashSet<string> ZonesOf(string country)
    {
        var zones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var error = 0;
        var list = OpenZones(0, country.ToUpperInvariant(), 0, ref error);
        if (list == 0) return zones;
        while (error <= 0 && NextZone(list, out _, ref error) is var name && name != 0)
            if (Marshal.PtrToStringUTF8(name) is { } zone) zones.Add(zone);
        CloseZones(list);
        return zones;
    }

    [LibraryImport("icu.dll", EntryPoint = "ucal_openTimeZoneIDEnumeration", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint OpenZones(int type, string region, nint offset, ref int error);

    [LibraryImport("icu.dll", EntryPoint = "uenum_next")]
    private static partial nint NextZone(nint list, out int length, ref int error);

    [LibraryImport("icu.dll", EntryPoint = "uenum_close")]
    private static partial void CloseZones(nint list);
}
