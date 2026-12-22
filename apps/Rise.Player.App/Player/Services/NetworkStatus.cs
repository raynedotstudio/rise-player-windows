using System;
using Windows.Networking.Connectivity;

namespace Rise.App.Player.Services;

// Checks whether the machine has working internet access, so online lookups can be skipped when offline.
internal static class NetworkStatus
{
    internal static bool HasInternetAccess()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            return profile?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        }
        catch (Exception ex)
        {
            // Windows can fail this while the network changes. Treated as offline: the next lookup asks again.
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
    }
}
