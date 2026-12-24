using System;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;

namespace Rise.App.Player.Services;

/// <summary>
/// Whether the PC has working internet access, so online lookups can be skipped when it has none.
/// Reading the answer never waits: Windows is asked on a background thread, at first use and whenever the network
/// changes. Asking on the UI thread lets window messages run in the middle of the call, and one that reached XAML
/// while it was laying out a page (the artist cards ask as they appear) closed the app.
/// The lyrics extension compiles this file too.
/// </summary>
internal static class NetworkStatus
{
    // Online until Windows says otherwise: a lookup made too early only fails the way any lookup can.
    private static volatile bool online = true;
    // Changes can come together. They are asked about one at a time, so that the last answer kept is the newest.
    private static readonly object asking = new();
    private static Action<bool>? followers;

    static NetworkStatus() => _ = Task.Run(Watch);

    internal static bool HasInternetAccess() => online;

    /// <summary>Tells <paramref name="follower"/> the answer now, and on a background thread each time Windows was asked again.</summary>
    internal static void Follow(Action<bool> follower)
    {
        lock (asking)
        {
            followers += follower;
            follower(online);
        }
    }

    private static void Watch()
    {
        try
        {
            NetworkInformation.NetworkStatusChanged += _ => Refresh();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        Refresh();
    }

    private static void Refresh()
    {
        lock (asking)
        {
            online = Ask();
            followers?.Invoke(online);
        }
    }

    private static bool Ask()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        }
        catch (Exception ex)
        {
            // Windows can fail this while the network changes. The lookups then find out for themselves.
            System.Diagnostics.Debug.WriteLine(ex);
            return true;
        }
    }
}
