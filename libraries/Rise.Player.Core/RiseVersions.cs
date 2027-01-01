using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Versions of the app, its core and its extensions, which are all numbered in the same way.</summary>
internal static class RiseVersions
{
    /// <summary>A version as people see it, such as "27.1 Preview 2" for 27.1.202. One that is numbered in another way stays as it is.</summary>
    public static string Shown(string version) => Ask("files.shownVersion", With("version", version), Json.String)!;

    public static string Shown(Version version) => Shown(version.ToString());

    /// <summary>"Experimental" or "Preview" for a version that is one, and nothing for a release.</summary>
    public static string Stage(string version) => Ask("files.versionStage", With("version", version), Json.String) switch
    {
        "experimental" => "Experimental",
        "preview" => "Preview",
        _ => "",
    };
}
