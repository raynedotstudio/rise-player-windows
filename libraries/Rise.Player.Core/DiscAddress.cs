using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What a disc's address says, such as <c>cdda://?device=E:&amp;track=3</c>. <paramref name="Address"/> is it without the rest, as mpv takes it.</summary>
public sealed record DiscAddress(string Address, string? Device, int? Track)
{
    /// <summary>
    /// What to open for something the system started the app with: an address, a file, or a disc by its drive, its folder
    /// or one of its tracks. Null for anything that cannot be played.
    /// </summary>
    public static string? OpenedWith(string argument) => Ask("cd.openedWith", With("argument", argument), Json.String);

    public static DiscAddress Read(string address) => Ask("disc.read", With("address", address), Json.DiscAddress)!;

    /// <summary>The address of a disc, or of one track on it.</summary>
    public static string Of(string scheme, string device, int? track = null) =>
        Ask("disc.address", With("scheme", scheme).Add("device", device).Add("track", track, Json.NullableInt32), Json.String)!;

    /// <summary>The address that plays the video disc whose files are in a folder. Null when there is none.</summary>
    public static string? InFolder(string folder) => Ask("cd.inFolder", With("path", folder), Json.String);

    /// <summary>A drive as this system names it (<c>E:</c>), however it was written; null when it is none.</summary>
    public static string? DriveName(string name) => Ask("disc.driveName", With("name", name), Json.String);
}
