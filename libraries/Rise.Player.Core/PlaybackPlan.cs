using System.Text.Json.Serialization;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Why nothing is opened.</summary>
public enum OpenRefusal { NothingGiven, StreamingIsOff, Unsupported, NotAnAddress, HasCredentials, NeedsYtDlp }

/// <summary>What opening some items comes down to.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "does")]
[JsonDerivedType(typeof(Refuse), "refuse")]
[JsonDerivedType(typeof(LookUp), "lookUp")]
[JsonDerivedType(typeof(ReadDisc), "readDisc")]
[JsonDerivedType(typeof(Play), "play")]
public abstract record Opening
{
    public sealed record Refuse(OpenRefusal Why) : Opening;

    /// <summary>Look up the songs behind a music service's link.</summary>
    public sealed record LookUp(string Link) : Opening;

    /// <summary>Read a whole audio CD, and play its tracks.</summary>
    public sealed record ReadDisc(string Device) : Opening;

    /// <param name="FillsFromFolder">Whether the other media files in the folder follow the one that was opened.</param>
    public sealed record Play(string[] Paths, bool FillsFromFolder) : Opening;
}

/// <summary>What the player opens for a path.</summary>
/// <param name="Device">The drive or image file of a disc.</param>
/// <param name="IsVideo">Whether it has a picture, as far as its name tells. A stream has to be opened to know.</param>
public sealed record MediaItem(RiseMediaKind Kind, string Path, string? Device, bool IsVideo);

/// <summary>The settings that mpv is started with.</summary>
public sealed record MpvChoices
{
    public string UserAgent { get; init; } = "";
    /// <summary>Where yt-dlp keeps what it needs again.</summary>
    public string? CacheFolder { get; init; }
    /// <summary>The browser to take sign-ins from.</summary>
    public string? CookiesFrom { get; init; }
    public string Quality { get; init; } = "";
    public int ScreenWidth { get; init; }
    public int ScreenHeight { get; init; }
    public string AudioDevice { get; init; } = "";
}

/// <summary>What the player does when something is opened. The core decides; the app carries it out.</summary>
public static class PlaybackPlan
{
    /// <param name="wantsFolder">Whether a file that is opened alone may bring its folder.</param>
    public static Opening Open(string[] paths, bool isStreamingOn, bool wantsFolder) =>
        Ask("playback.open", With("paths", paths, Json.StringArray).Add("isStreamingOn", isStreamingOn).Add("wantsFolder", wantsFolder), Json.Opening)!;

    /// <summary>Why a song in the queue cannot start, or null when it can be tried.</summary>
    public static OpenRefusal? Obstacle(string path, bool isStreamingOn, bool hasYtDlp) =>
        Ask("playback.obstacle", With("path", path).Add("isStreamingOn", isStreamingOn).Add("hasYtDlp", hasYtDlp), Json.NullableOpenRefusal);

    /// <exception cref="RiseCoreException">It is an audio CD, but none of its tracks.</exception>
    public static MediaItem ItemOf(string path) => Ask("playback.item", With("path", path), Json.MediaItem)!;

    /// <summary>The order to try the songs of a list in until one of them plays.</summary>
    public static int[] Tries(int asked, int total) =>
        Ask("playback.tries", new RiseArguments().Add("asked", Math.Max(0, asked)).Add("total", total), Json.Int32Array)!;

    public static Dictionary<string, string> MpvOptions(MpvChoices choices) =>
        Ask("playback.options", With("choices", choices, Json.MpvChoices), Json.DictionaryStringString)!;

    /// <summary>The most lines to play a video with for the quality in the settings, or null for no limit.</summary>
    public static int? LineLimit(string quality, int screenWidth, int screenHeight) =>
        Ask("playback.lineLimit", With("quality", quality).Add("screenWidth", screenWidth).Add("screenHeight", screenHeight), Json.NullableInt32);

    /// <summary>Where a jump to the next or previous chapter goes, or null past the last or first.</summary>
    public static double? ChapterJump(double[] starts, double position, bool isForward) =>
        Ask("playback.chapterJump", With("starts", starts, Json.DoubleArray).Add("position", position, Json.Double).Add("isForward", isForward), Json.NullableDouble);
}
