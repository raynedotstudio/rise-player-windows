using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>A city to see the concerts of, named as it is where it is.</summary>
/// <param name="Country">As <c>gb</c>.</param>
internal sealed record ConcertCity(string Country, string Name, double Latitude, double Longitude)
{
    /// <summary>What the setting keeps.</summary>
    public string Key => $"{Country}:{Name}";

    public static ConcertCity? Of(string key) => key.Length == 0 ? null : All.FirstOrDefault(city => city.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<ConcertCity> All { get; } =
        RiseDesktop.Cities().Select(city => new ConcertCity(city.Country, city.Name, city.Latitude, city.Longitude)).ToList();
}
