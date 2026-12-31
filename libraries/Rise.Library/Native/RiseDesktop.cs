using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

public enum DesktopKey { Play, Pause, Toggle, Stop, Next, Previous }

public enum DesktopPlayState { Stopped, Paused, Playing }

public enum PlaceAccess { Allowed, NotAllowed }

public enum CastProblemKind { Gone, Refused }

public sealed record DesktopSong(string Title, string Artist, string Album);

public sealed record CastDevice(string Id, string Name);

public sealed record CastDevicesSeen(CastDevice[] Devices, bool IsLooking);

public sealed record CastProblem([property: JsonPropertyName("problem")] CastProblemKind Kind, string? Detail);

/// <summary>A city to see the concerts of, named as it is where it is.</summary>
/// <param name="Country">As <c>gb</c>.</param>
public sealed record DesktopCity(string Country, string Name, double Latitude, double Longitude);

/// <param name="IdleMs">For how long the mouse and keyboard have been left alone; null when that is not known.</param>
public sealed record DesktopUse(long? IdleMs, bool IsInFront);

/// <summary>An event for a calendar app. Moments are Unix milliseconds.</summary>
public sealed record CalendarOccasion(string Id, string Name, string Place, long StartsAt, long? EndsAt);

/// <summary>What is in the file manager's menu of a media file.</summary>
/// <param name="Program">The program that does it.</param>
/// <param name="Icon">An icon file.</param>
/// <param name="IsInstalled">The extension that does all of this is there, and turned on.</param>
public sealed record FileMenuPlan(string Program, string Icon, bool IsInstalled, bool IsShown, bool ShowsProperties, bool ShowsConvert);

public sealed record FilesToShare(string[] Files, string Title);

/// <summary>What the buttons on the taskbar are called.</summary>
public sealed record TaskbarLabels(string Previous, string Play, string Pause, string Next);

public sealed record TaskbarPlaying(bool IsPlaying, bool HasMedia);

internal sealed record DesktopEventDto(string Event, DesktopKey? Command, uint Look, CastDevicesSeen? Seen, PlaceAccess? Access, long Window);

/// <summary>
/// The player's part in the desktop: media keys, casting, where the computer is, the file manager. What it does on each
/// system is in <c>rise-player-core/rise-desktop</c>. Failures are thrown as <see cref="RiseCoreException"/>.
/// </summary>
public static class RiseDesktop
{
    private static DesktopJson Json => DesktopJson.Default;

    static unsafe RiseDesktop() => Check(RiseNative.rise_desktop_listen(&OnEvent, 0));

    /// <summary>A media key was pressed. Raised on any thread, as are the others.</summary>
    public static event Action<DesktopKey>? KeyPressed;

    /// <summary>A button of a window on the taskbar was pressed. Raised on the thread of that window.</summary>
    public static event Action<nint, DesktopKey>? ButtonPressed;

    /// <summary>What a look for devices has found by now, with the number of that look.</summary>
    public static event Action<uint, CastDevicesSeen>? DevicesSeen;

    /// <summary>The listener gave or took back the permission to know where the computer is.</summary>
    public static event Action? PlaceAccessChanged;

    private static event Action<PlaceAccess>? PlaceAnswered;

    // Media keys
    public static void OpenKeys() => Do("keys.open");

    public static void CloseKeys() => Do("keys.close");

    public static void ShowState(DesktopPlayState state) => Do("keys.show", new RiseArguments().Add("state", state, Json.DesktopPlayState));

    public static void ShowSong(DesktopSong song, byte[]? cover) => Do("keys.describe", new RiseArguments().Add("song", song, Json.DesktopSong), cover);

    // The buttons of a window on the taskbar, for the thread of the window
    /// <summary>Gives a window its buttons, which are first seen once there is something to play.</summary>
    public static void OpenTaskbar(nint window, TaskbarLabels labels) => Do("taskbar.open", Of(window).Add("labels", labels, Json.TaskbarLabels));

    public static void ShowOnTaskbar(nint window, TaskbarPlaying playing) => Do("taskbar.show", Of(window).Add("playing", playing, Json.TaskbarPlaying));

    public static void CloseTaskbar(nint window) => Do("taskbar.close", Of(window));

    // Casting
    public static uint LookForDevices() => Ask("casting.look", null, Json.UInt32);

    public static void StopLooking(uint look) => Do("casting.stopLooking", new RiseArguments().Add("look", (long)look));

    public static bool CanCast(string path) => Ask("casting.can", At(path), Json.Boolean);

    /// <summary>Waits for the device.</summary>
    /// <returns>Null once it plays there.</returns>
    public static CastProblem? Cast(string device, string path) => Ask("casting.cast", At(path).Add("device", device), Json.CastProblem);

    /// <summary>Waits for the device.</summary>
    /// <returns>What went wrong with ending it.</returns>
    public static string? StopCasting() => Ask("casting.stop", null, Json.String);

    // Where the computer is
    public static void WatchPlaceAccess() => Do("place.watch");

    public static PlaceAccess PlaceAccess => Ask("place.access", null, Json.PlaceAccess);

    /// <summary>Has the system ask the listener. Needs the UI thread.</summary>
    public static async Task<PlaceAccess> AskPlaceAccessAsync()
    {
        var answer = new TaskCompletionSource<PlaceAccess>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnAnswer(PlaceAccess access) => answer.TrySetResult(access);
        PlaceAnswered += OnAnswer;
        try
        {
            Do("place.ask");
            return await answer.Task;
        }
        finally { PlaceAnswered -= OnAnswer; }
    }

    /// <summary>The geohash of roughly the city the computer is in. Takes up to eight seconds.</summary>
    public static string Here() => Ask("place.here", null, Json.String)!;

    public static string AreaOf(double latitude, double longitude) =>
        Ask("place.areaOf", new RiseArguments().Add("latitude", latitude).Add("longitude", longitude), Json.String)!;

    public static DesktopCity[] Cities() => Ask("place.cities", null, Json.DesktopCityArray)!;

    /// <summary>The country the clock of the computer is set to; null when it does not say.</summary>
    public static string? CountryOfClock() => Ask("place.countryOfClock", null, Json.String);

    /// <summary>The order that puts the time zones of a country first, and otherwise changes nothing.</summary>
    public static int[] CountryFirst(string?[] zones, string country) =>
        Ask("place.countryFirst", new RiseArguments().Add("zones", zones, Json.StringArray).Add("country", country), Json.Int32Array)!;

    /// <summary>The text of a calendar file.</summary>
    public static string CalendarFile(CalendarOccasion occasion) =>
        Ask("calendar.file", new RiseArguments().Add("occasion", occasion, Json.CalendarOccasion).Add("now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), Json.String)!;

    // The clipboard
    public static void CopyText(string text) => Do("clipboard.text", new RiseArguments().Add("text", text));

    /// <summary>Copies the picture in a PNG file, which can be deleted after this.</summary>
    public static void CopyPicture(string path) => Do("clipboard.picture", At(path));

    // The file manager, and other apps
    /// <summary>What of some files can be shared, and what to call it: without a title, the name of the first.</summary>
    public static FilesToShare ToShare(IEnumerable<string> paths, string title) =>
        Ask("shell.toShare", new RiseArguments().Add("paths", paths.ToArray(), Json.StringArray).Add("title", title), Json.FilesToShare)!;

    public static void Reveal(string path) => Do("shell.reveal", At(path));

    public static void OpenFolder(string path) => Do("shell.openFolder", At(path));

    public static void OpenFile(string path) => Do("shell.open", At(path));

    /// <summary>Opens a page in the browser, or an address of another app's in that app. False when nothing opens it, and for a file.</summary>
    public static bool OpenLink(string address) => Ask("shell.openLink", new RiseArguments().Add("address", address), Json.Boolean);

    /// <summary>Whether something is there to open a link like this one.</summary>
    public static bool CanOpenLink(string address) => Ask("shell.canOpenLink", new RiseArguments().Add("address", address), Json.Boolean);

    public static void OpenWith(string path) => Do("shell.openWith", At(path));

    public static void ShowProperties(string path, nint window) => Do("shell.properties", At(path).Add("window", (long)window));

    public static string? DefaultApp(string path) => Ask("shell.defaultApp", At(path), Json.String);

    /// <summary>Starts a program with an option and a file.</summary>
    public static void Start(string program, string option, string path) =>
        Do("shell.start", At(path).Add("program", program).Add("option", option));

    // The menu of files and discs in the file manager
    /// <summary>Puts the menu on every kind of media file, or takes it away.</summary>
    public static void RegisterFileMenu(FileMenuPlan menu) => Do("fileMenu.register", new RiseArguments().Add("menu", menu, Json.FileMenuPlan));

    /// <summary>Has discs offer to be played with a program.</summary>
    public static void RegisterDiscs(string program) => Do("fileMenu.registerDiscs", new RiseArguments().Add("program", program));

    /// <summary>Answers the file manager, which started the program to ask what is in the menu, until it has asked nothing for a while.</summary>
    public static void ServeFileMenu(FileMenuPlan menu) => Do("fileMenu.serve", new RiseArguments().Add("menu", menu, Json.FileMenuPlan));

    // The separate equaliser app, which may be in the folder of the player
    public static bool HasEqualiser(string folder) => Ask("equaliser.isThere", new RiseArguments().Add("folder", folder), Json.Boolean);

    public static void OpenEqualiser(string folder) => Do("equaliser.open", new RiseArguments().Add("folder", folder));

    // Use of the computer, and its memory
    public static DesktopUse Use => Ask("use", null, Json.DesktopUse)!;

    public static void GiveBackHeaps() => Do("memory.giveBackHeaps");

    public static void GiveBackPages() => Do("memory.giveBackPages");

    private static RiseArguments Of(nint window) => new RiseArguments().Add("window", (long)window);

    private static RiseArguments At(string path) => new RiseArguments().Add("path", path);

    private static void Do(string method, RiseArguments? arguments = null, byte[]? body = null) =>
        RiseCall.Invoke("desktop." + method, arguments, body, Json.JsonElement);

    private static T? Ask<T>(string method, RiseArguments? arguments, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) =>
        RiseCall.Invoke("desktop." + method, arguments, [], type);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnEvent(nint context, byte* json)
    {
        try
        {
            if (JsonSerializer.Deserialize(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(json), Json.DesktopEventDto) is not { } happened) return;
            switch (happened.Event)
            {
                case "key" when happened.Command is { } key: KeyPressed?.Invoke(key); break;
                case "button" when happened.Command is { } key: ButtonPressed?.Invoke((nint)happened.Window, key); break;
                case "casting" when happened.Seen is { } seen: DevicesSeen?.Invoke(happened.Look, seen); break;
                case "placeAccess": PlaceAccessChanged?.Invoke(); break;
                case "placeAnswer" when happened.Access is { } access: PlaceAnswered?.Invoke(access); break;
            }
        }
        catch (Exception ex)
        {
            // Nothing may be thrown into the system's thread.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters =
    [
        typeof(DesktopNames<DesktopKey>), typeof(DesktopNames<DesktopPlayState>),
        typeof(DesktopNames<PlaceAccess>), typeof(DesktopNames<CastProblemKind>),
    ])]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(CalendarOccasion))]
[JsonSerializable(typeof(CastProblem))]
[JsonSerializable(typeof(DesktopCity[]))]
[JsonSerializable(typeof(DesktopEventDto))]
[JsonSerializable(typeof(DesktopPlayState))]
[JsonSerializable(typeof(DesktopSong))]
[JsonSerializable(typeof(DesktopUse))]
[JsonSerializable(typeof(FileMenuPlan))]
[JsonSerializable(typeof(FilesToShare))]
[JsonSerializable(typeof(PlaceAccess))]
[JsonSerializable(typeof(TaskbarLabels))]
[JsonSerializable(typeof(TaskbarPlaying))]
internal sealed partial class DesktopJson : JsonSerializerContext;

internal sealed class DesktopNames<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase) where T : struct, Enum;
