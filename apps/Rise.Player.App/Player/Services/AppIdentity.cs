using Windows.ApplicationModel;

namespace Rise.App.Player.Services;

/// <summary>What this copy of the app is called, which says whether it is an experimental or preview version.</summary>
internal static class AppIdentity
{
    /// <summary>The name Windows shows, such as "Rise Player Preview".</summary>
    public static string Name { get; } = Package.Current.DisplayName;

    /// <summary>The number of the version, with all four of its parts.</summary>
    public static string Version { get; } = VersionOf(Package.Current.Id.Version);

    /// <summary>"Experimental" or "Preview", and nothing for a release.</summary>
    public static string Stage { get; } = RiseVersions.Stage(Version);

    private static string VersionOf(PackageVersion number) => $"{number.Major}.{number.Minor}.{number.Build}.{number.Revision}";
}
