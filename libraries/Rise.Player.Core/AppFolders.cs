using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Where the app keeps its files on this computer, as each system wants it.</summary>
/// <param name="Local">Where all of this user's programs keep theirs.</param>
/// <param name="Data">For what can be made or fetched again, such as pictures.</param>
/// <param name="State">For what the user would miss: the settings and playlists, and the logs with them.</param>
/// <param name="Cache">For what the system may clear at any time.</param>
/// <param name="Shared">For what other apps of the same maker read too.</param>
/// <param name="Passing">For what only lasts for a while.</param>
public sealed record AppFolders(string Local, string Data, string State, string Cache, string Shared, string Passing)
{
    private static readonly Lazy<AppFolders> Found = new(() => Ask("folders.app", new(), Json.AppFolders)!);

    public static AppFolders Here => Found.Value;
}

/// <summary>Where pictures are kept so they need not be fetched or drawn again.</summary>
/// <param name="Small">Small copies of covers from anywhere, for the places that show them small.</param>
/// <param name="Passing">Where they go while the user wants none kept. It is emptied at the next start.</param>
public sealed record PictureFolders(string Albums, string Artists, string Small, string Videos, string Passing)
{
    private static readonly Lazy<PictureFolders> Found = new(() => Ask("pictures.folders", new(), Json.PictureFolders)!);

    public static PictureFolders Here => Found.Value;

    /// <summary>The folder to put a picture in, by whether the user wants such pictures kept.</summary>
    /// <example><c>PictureFolders.Here.For(PictureFolders.Here.Albums, settings.CacheAlbumArt)</c></example>
    public string For(string folder, bool isKept) => isKept ? folder : Passing;

    public static void Clear(PictureKind kind) => Do("pictures.clear", new Rise.Library.Native.RiseArguments().Add("kind", kind, Json.PictureKind));

    /// <summary>Deletes what an earlier start left that was not to be kept.</summary>
    public static void ForgetPassing() => Do("pictures.forgetPassing", new());

    /// <summary>Deletes the pictures used longest ago when there are too many.</summary>
    public static void Trim() => Do("pictures.trim", new());

    /// <summary>The file of an artist's logo that stands out on a light or dark page: itself, or a copy in black or white.</summary>
    public static string LogoFor(string logo, bool onLight) => Ask("pictures.logoFor", With("logo", logo).Add("onLight", onLight), Json.String)!;

    private static void Do(string method, Rise.Library.Native.RiseArguments arguments) => Ask(method, arguments, Json.JsonElement);
}

public enum PictureKind { Albums, Artists, Videos }
