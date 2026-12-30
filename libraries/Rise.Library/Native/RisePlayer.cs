using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>What a <see cref="RisePlayer"/> starts with.</summary>
public sealed record RisePlayerSettings
{
    /// <summary>mpv options of this shell's own, such as the audio device. They win over the player's.</summary>
    public Dictionary<string, string> Options { get; init; } = [];

    /// <summary>Where measured loudness is kept. Songs are not measured without it.</summary>
    public string? LoudnessLog { get; init; }

    /// <summary>The folder with the listener's own mpv scripts and plugins.</summary>
    public string? Plugins { get; init; }

    public int Volume { get; init; }
    public int VolumeBoost { get; init; }
    public int CrossfadeSeconds { get; init; }
    public bool SmartVolume { get; init; }
}

public enum RiseMediaKind
{
    File,
    Stream,
    /// <summary>A song on a video site, of which only the sound is wanted.</summary>
    Music,
    /// <summary>A DVD or Blu-ray.</summary>
    Disc,
    AudioCd,
}

/// <summary>A media address that was looked up ahead of time, and the browser name it was given out to.</summary>
public sealed record RiseDirectStream(string Url, string? UserAgent);

/// <summary>The media behind a page, as an extractor found it.</summary>
public sealed record RiseFoundStream(string Url, string? Referrer);

/// <summary>What to open, and how the listener wants it. Only what goes with its kind is used.</summary>
public sealed record RiseLoadRequest(string Path)
{
    /// <summary>Where the media of a stream is, when that is not its own address.</summary>
    public RiseFoundStream? Found { get; init; }

    /// <summary>The sound of a song on a video site, when that was looked up ahead of time.</summary>
    public RiseDirectStream? Direct { get; init; }

    /// <summary>Whether a disc starts with its menu, if it has one, and not with its longest film.</summary>
    public bool DiscMenu { get; init; }

    public long PositionMs { get; init; }
    public bool Paused { get; init; }

    /// <summary>Preferred languages, as mpv's <c>alang</c>. Null leaves them as they are.</summary>
    public string? AudioLanguages { get; init; }

    public string? SubtitleLanguages { get; init; }

    /// <summary>Which quality an online video starts in.</summary>
    public RiseQualityLimit Quality { get; init; } = new(null, false);
}

/// <summary>The most lines to play an online video with. Null is no limit.</summary>
/// <param name="IsOfScreen">The limit is what the screen can show, and not what someone chose.</param>
public sealed record RiseQualityLimit(int? Lines, bool IsOfScreen);

/// <summary>One of the qualities an online video comes in, such as "1080p60 HD".</summary>
public sealed record RiseQuality(int Track, int Lines, string Name);

/// <summary>Small pictures of a video, many to a sheet, in rows from left to right.</summary>
/// <param name="IntervalMs">How much of the video each picture stands for.</param>
public sealed record RisePreview(int Width, int Height, int Columns, int Rows, double IntervalMs, string[] Sheets);

/// <summary>What an online video offers beside its picture and sound.</summary>
/// <param name="Qualities">Best first.</param>
/// <param name="Playing">The track of the quality that plays.</param>
/// <param name="Layout">How a 360° or 180° video is laid out.</param>
/// <param name="IsLayoutOpen">It is a 360° or 180° video, but its layout is only known once a picture has been decoded.</param>
public sealed record RiseOnline(RiseQuality[] Qualities, int Playing, string? Layout, bool IsLayoutOpen, RisePreview? Preview);

/// <summary>How many of each kind of track the open item has, and what can be done with it.</summary>
public sealed record RiseFeatures(int Audio, int Video, int Subtitles, int Chapters, bool Seekable);

/// <summary>What the open item says about itself. <see cref="MediaTitle"/> falls back to the file name.</summary>
public sealed record RiseMetadata(string Title, string MediaTitle, string Artist, string Album, string[] Tracks);

/// <param name="Path">What it was opened as.</param>
/// <param name="Title">Its own title, or else its name.</param>
/// <param name="IsVideo">Whether it has a picture that moves. The cover in a song is not one.</param>
/// <param name="DirectProblem">Why <see cref="RiseLoadRequest.Direct"/> could not be played, and the path itself was opened.</param>
public sealed record RiseLoaded(string Path, string Title, bool IsVideo, RiseFeatures Features, RiseMetadata Metadata, string? DirectProblem);

/// <summary>An item that was let go of, and how it was playing.</summary>
public sealed record RiseHeld(string Path, long PositionMs, bool Paused);

/// <summary>What can change at any moment while something plays.</summary>
/// <param name="Subtitle">The line that is said now. Empty when none is.</param>
/// <param name="SecondSubtitle">The same in the second language.</param>
/// <param name="Speed">Null while that is not known.</param>
public sealed record RiseReadings(string Subtitle, string SecondSubtitle, bool Muted, double? Speed, bool KeepsPitch);

public enum RiseTrackKind { Audio, Subtitle, Video }

/// <summary>What a track is chosen as. The second subtitles are another language, shown with the first.</summary>
public enum RiseTrackUse { Audio, Subtitles, SecondSubtitles }

/// <summary>How the picture fills the space there is for it: whole, with some of it cut off, or in another shape.</summary>
public enum RiseVideoFit { Fit, Fill, Stretch }

public sealed record RiseTrack(
    RiseTrackKind Kind, int Id, string Title, string Language, string Codec,
    bool Selected, bool Secondary, int Width, int Height, long Bitrate, bool IsPicture);

/// <summary>A film or an extra on a disc. Its number counts from 1.</summary>
public sealed record RiseDiscTitle(int Number, long DurationMs);

/// <summary>The DVD or Blu-ray that is open.</summary>
/// <param name="Title">The number of the title that is playing. Null in the menu.</param>
/// <param name="InMenu">The menu is on screen, and takes keys and clicks.</param>
public sealed record RiseDisc(RiseDiscTitle[] Titles, int? Title, bool InMenu, bool HasMenu)
{
    public bool Equals(RiseDisc? other) =>
        other is not null && Title == other.Title && InMenu == other.InMenu && HasMenu == other.HasMenu && Titles.SequenceEqual(other.Titles);

    public override int GetHashCode() => HashCode.Combine(Title, InMenu, HasMenu, Titles.Length);
}

public sealed record RiseAudioDevice(string Name, string Description);

public enum RisePlayerEventKind { Completed, Advanced, Failed, VideoSize }

/// <summary>Something that happened while playing. The members that go with other kinds are left at their defaults.</summary>
public sealed record RisePlayerEvent(RisePlayerEventKind Event, string Path = "", string Message = "", int Width = 0, int Height = 0);

/// <summary>Where the open item is.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct RisePlayerState
{
    private readonly byte playing;
    private readonly byte seekable;
    public readonly long PositionMs;
    public readonly long DurationMs;

    public bool Playing => playing != 0;
    public bool Seekable => seekable != 0;
}

/// <summary>A chapter of a video or a long recording. An intro is an opening the viewer may want to skip.</summary>
public sealed record RiseChapter(string Title, double TimeMs, double EndMs, bool IsIntro);

/// <summary>
/// The player shared with the macOS and Linux apps (<c>native/rise-mpv</c>): it opens items, moves on to the next one
/// without a gap or with a crossfade, and keeps songs at one loudness. This shell draws the picture, with a render
/// context it makes on <see cref="MpvHandle"/>. Every member may be used from any thread.
/// </summary>
public sealed unsafe class RisePlayer : IDisposable
{
    private readonly RisePlayerHandle player;
    private GCHandle events;

    /// <summary>
    /// Loads libmpv from <paramref name="library"/> and starts it. <paramref name="onEvent"/> is called on the player's
    /// own thread and must not throw.
    /// </summary>
    public RisePlayer(string library, RisePlayerSettings settings, Action<RisePlayerEvent> onEvent)
    {
        events = GCHandle.Alloc(onEvent);
        try
        {
            Check(RiseNative.rise_player_open(library, Json(settings, RisePlayerJson.Default.RisePlayerSettings),
                &OnEvent, GCHandle.ToIntPtr(events), out var handle));
            player = new RisePlayerHandle(handle);
        }
        catch
        {
            events.Free();
            throw;
        }
    }

    /// <summary>
    /// Has MIDI files played, and converted, with the instruments of a sound font (SF2). It is only read when one is.
    /// </summary>
    public static void UseSoundFont(string path) =>
        RiseCall.Invoke("midi.useSoundFont", new RiseArguments().Add("path", path), [], RisePlayerJson.Default.String);

    /// <summary>The <c>mpv_handle*</c>, valid until this is disposed of. It must not be waited on for events.</summary>
    public nint MpvHandle => RiseNative.rise_player_mpv_handle(player);

    /// <summary>Where the item is, as far on as it has played since that was read. Never waits, and nor does <see cref="Seek"/>.</summary>
    public RisePlayerState State
    {
        get
        {
            Check(RiseNative.rise_player_state(player, out var state));
            return state;
        }
    }

    /// <summary>Opens an item and blocks until it plays, or is ready if it is to start paused.</summary>
    /// <exception cref="OperationCanceledException">Something else was opened, or this was closed.</exception>
    /// <exception cref="TimeoutException">Nothing answered.</exception>
    /// <exception cref="RiseCoreException">It cannot be played.</exception>
    public RiseLoaded Load(RiseLoadRequest request)
    {
        try
        {
            Check(RiseNative.rise_player_load(player, Json(request, RisePlayerJson.Default.RiseLoadRequest), out var loaded));
            return TakeJson(loaded, RisePlayerJson.Default.RiseLoaded);
        }
        catch (RiseCoreException ex) when (ex.Status == RiseStatus.Cancelled)
        {
            throw new OperationCanceledException(ex.Message, ex);
        }
        catch (RiseCoreException ex) when (ex.Status == RiseStatus.TimedOut)
        {
            throw new TimeoutException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Says that something else is about to be opened. A <see cref="Load"/> in progress gives up, and seeks and next songs
    /// that still wait are let go of.
    /// </summary>
    public void BeginOpen() => Do("beginOpen");

    /// <summary>Makes a <see cref="Load"/> in progress give up.</summary>
    public void CancelLoad() => Do("cancelLoad");

    /// <summary>Says what follows the current item, so it can be got ready; null for nothing. Only the latest counts.</summary>
    public void SetNext(string? path, RiseDirectStream? direct = null) => Do("setNext", new RiseArguments().Add("next",
        path is null ? null : new RiseNextSong(path, direct), RisePlayerJson.Default.RiseNextSong!));

    /// <summary>Pauses or resumes, or plays the item again when it is over.</summary>
    public void TogglePause() => Do("togglePause");

    public void Stop() => Do("stop");

    /// <summary>
    /// Stops the open item when it is one of <paramref name="paths"/>, so that its file can be written to. Opened again
    /// as this says, it goes on where it was. Null when another one is open.
    /// </summary>
    public RiseHeld? LetGo(IReadOnlyList<string> paths) =>
        Ask("letGo", RisePlayerJson.Default.RiseHeld, new RiseArguments().Add("paths", paths.ToArray(), RisePlayerJson.Default.StringArray));

    public void Seek(long positionMs) => Do("seek", new RiseArguments().Add("positionMs", positionMs));
    public void SetVolume(int percent) => Do("setVolume", new RiseArguments().Add("percent", percent));
    public void SetVolumeBoost(int percent) => Do("setVolumeBoost", new RiseArguments().Add("percent", percent));
    public void SetCrossfade(int seconds) => Do("setCrossfade", new RiseArguments().Add("seconds", seconds));
    public void SetSmartVolume(bool on) => Do("setSmartVolume", new RiseArguments().Add("on", on));

    /// <summary>1 is the usual speed.</summary>
    public void SetSpeed(double speed) => Do("setSpeed", new RiseArguments().Add("speed", speed));

    /// <summary>Has voices keep their pitch at another speed, or not any more. Gives whether they do now.</summary>
    public bool TogglePitch() => Ask("togglePitch", RisePlayerJson.Default.Boolean);

    /// <summary>Whether the item starts again by itself at its end.</summary>
    public void SetRepeats(bool on) => Do("setRepeats", new RiseArguments().Add("on", on));

    /// <summary>Asked of mpv, so a mute from its console or a key binding is seen too.</summary>
    public bool IsMuted
    {
        get => Ask("isMuted", RisePlayerJson.Default.Boolean);
        set => Do("setMuted", new RiseArguments().Add("on", value));
    }

    /// <summary>Plays or shows this track, or none for null. False when the item does not have it any more.</summary>
    public bool ChooseTrack(RiseTrackUse of, int? track) => Ask("chooseTrack", RisePlayerJson.Default.Boolean,
        new RiseArguments().Add("of", of, RisePlayerJson.Default.RiseTrackUse).Add("track", track, RisePlayerJson.Default.NullableInt32));

    /// <summary>How many seconds later than the picture it comes.</summary>
    public double Delay(RiseTrackUse of) =>
        Ask("delay", RisePlayerJson.Default.Double, new RiseArguments().Add("of", of, RisePlayerJson.Default.RiseTrackUse));

    public void SetDelay(RiseTrackUse of, double seconds) =>
        Do("setDelay", new RiseArguments().Add("of", of, RisePlayerJson.Default.RiseTrackUse).Add("seconds", seconds));

    /// <summary>Stops repeating a part of the item.</summary>
    public void ClearLoop() => Do("clearLoop");

    /// <summary>Plays through the device with this name, or the usual one when it is empty.</summary>
    public void SetAudioDevice(string name) => Do("setAudioDevice", new RiseArguments().Add("name", name));

    /// <summary>Changes the picture, if this is not how it looks already.</summary>
    /// <param name="adjustments">Brightness, contrast and so on, by mpv's names. 0 is unchanged.</param>
    /// <param name="deband">Smooths the steps in dark or even areas.</param>
    public void SetVideoLook(Dictionary<string, double> adjustments, bool deinterlace, bool deband) =>
        Do("setVideoLook", new RiseArguments().Add("adjustments", adjustments, RisePlayerJson.Default.DictionaryStringDouble)
            .Add("deinterlace", deinterlace).Add("deband", deband));

    /// <param name="style">The settings' own record of it.</param>
    public void SetSubtitleStyle<T>(T style, JsonTypeInfo<T> type) => Do("setSubtitleStyle", new RiseArguments().Add("style", style, type));

    /// <summary>
    /// Has mpv draw the subtitles that are pictures, and nothing else. To be called after another track was chosen, and
    /// every now and then.
    /// </summary>
    public void FollowSubtitles() => Do("followSubtitles");

    /// <summary>How far a stream has come in, from its start. 0 when that is not known.</summary>
    public long LoadedMs => Ask("loadedMs", RisePlayerJson.Default.Int64);

    public RiseFeatures Features => Ask("features", RisePlayerJson.Default.RiseFeatures);

    /// <summary>What to show of the playback itself. Lines of subtitles are only looked for in a video.</summary>
    public RiseReadings Readings(bool isVideo) =>
        Ask("readings", RisePlayerJson.Default.RiseReadings, new RiseArguments().Add("isVideo", isVideo));

    /// <summary>The shape of the picture as it is shown. 0 until that is known.</summary>
    public double VideoAspect => Ask("videoAspect", RisePlayerJson.Default.Double);

    public RiseMetadata Metadata => Ask("metadata", RisePlayerJson.Default.RiseMetadata);
    public RiseTrack[] Tracks => Ask("tracks", RisePlayerJson.Default.RiseTrackArray);

    /// <summary>What the open online video offers. Null for anything else.</summary>
    public RiseOnline? Online => Ask("online", RisePlayerJson.Default.RiseOnline);

    /// <summary>
    /// Plays the open online video in this quality from where it is, and the next ones in one with as many lines. Null
    /// leaves that to the limit.
    /// </summary>
    public void ChooseQuality(RiseQuality? quality, RiseQualityLimit limit) =>
        Do("chooseQuality", new RiseArguments().Add("quality", quality, RisePlayerJson.Default.RiseQuality!)
            .Add("limit", limit, RisePlayerJson.Default.RiseQualityLimit));

    public bool IsQualityAutomatic => Ask("isQualityAutomatic", RisePlayerJson.Default.Boolean);

    /// <summary>Decodes videos with the graphics card where it can.</summary>
    public void SetHardwareDecoding(bool on) => Do("setHardwareDecoding", new RiseArguments().Add("on", on));

    public void SetFit(RiseVideoFit fit) => Do("setFit", new RiseArguments().Add("fit", fit, RisePlayerJson.Default.RiseVideoFit));

    /// <summary>Shows a 360° video as seen from its middle, with this shader. Null shows the picture as it is.</summary>
    public void LookAround<T>(T? view, JsonTypeInfo<T> type, string shader) where T : class =>
        Do("lookAround", new RiseArguments().Add("view", view, type!).Add("shader", shader));

    /// <summary>The chapters of the current item, which is this long.</summary>
    public RiseChapter[] Chapters(double durationMs) =>
        Ask("chapters", RisePlayerJson.Default.RiseChapterArray, new RiseArguments().Add("durationMs", (long)durationMs));

    /// <summary>The disc that is open. Null when something else is.</summary>
    public RiseDisc? Disc => Ask("disc", RisePlayerJson.Default.RiseDisc);

    public void PlayTitle(int number) => Do("playTitle", new RiseArguments().Add("number", number));

    public void OpenDiscMenu() => Do("openDiscMenu");

    /// <summary>Does what a key does in the disc's menu: up, down, left, right, select or prev.</summary>
    public void PressInDiscMenu(string key) => Do("pressInDiscMenu", new RiseArguments().Add("key", key));

    /// <summary>Points at a place in the disc's menu, or clicks it. Both numbers go from 0 to 1 over the view.</summary>
    public void PointInDiscMenu(double x, double y, bool click) =>
        Do("pointInDiscMenu", new RiseArguments().Add("x", x).Add("y", y).Add("click", click));

    /// <summary>Reads the cover of a song that may be played soon, in the background. The next one's is read by itself.</summary>
    public void PreloadCover(string path) => Do("preloadCover", new RiseArguments().Add("path", path));

    /// <summary>The picture in a song. Null when it has none, or is not a file.</summary>
    public byte[]? Cover(string path) =>
        TakeBytes(Call("cover", new RiseArguments().Add("path", path))) is { Length: > 0 } cover ? cover : null;

    public RiseAudioDevice[] AudioDevices => Ask("audioDevices", RisePlayerJson.Default.RiseAudioDeviceArray);

    /// <summary>Reads an mpv property; empty when it is unavailable right now.</summary>
    public string Get(string property) => Ask("get", RisePlayerJson.Default.String, new RiseArguments().Add("name", property));

    public void Set(string property, string value) =>
        Do("set", new RiseArguments().Add("name", property).Add("value", value));

    /// <summary>Runs an mpv command, one word for each of its arguments.</summary>
    public void Command(params string[] words) =>
        Do("command", new RiseArguments().Add("words", words, RisePlayerJson.Default.StringArray));

    /// <summary>Adds the sound or subtitles in a file to what is open, and chooses them.</summary>
    public void AddTrack(RiseTrackUse of, string file) =>
        Do("addTrack", new RiseArguments().Add("of", of, RisePlayerJson.Default.RiseTrackUse).Add("file", file));

    /// <summary>Starts one of the listener's own scripts or plugins.</summary>
    public void LoadPlugin(string file) => Do("loadPlugin", new RiseArguments().Add("file", file));

    /// <summary>Writes the picture that shows to a file, in the kind its name asks for. False when there was none.</summary>
    public bool SavePicture(string file) => Ask("savePicture", RisePlayerJson.Default.Boolean, new RiseArguments().Add("file", file));

    /// <summary>Runs commands written as in mpv's <c>input.conf</c>.</summary>
    public void CommandLine(string line) => Do("commandLine", new RiseArguments().Add("line", line));

    /// <summary>Stops the player. Render contexts on <see cref="MpvHandle"/> must have been freed.</summary>
    public void Dispose()
    {
        if (player.IsClosed) return;
        RiseNative.rise_player_shut_down(player);
        // Calls still running on other threads keep the player itself alive until they return.
        player.Dispose();
        if (events.IsAllocated) events.Free();
    }

    private void Do(string method, RiseArguments? arguments = null) =>
        RiseNative.rise_buffer_free(Call(method, arguments));

    private T Ask<T>(string method, JsonTypeInfo<T> type, RiseArguments? arguments = null) =>
        TakeJson(Call(method, arguments), type);

    private RiseBuffer Call(string method, RiseArguments? arguments)
    {
        fixed (byte* args = arguments is null ? "{}\0"u8 : arguments.Finish())
        {
            Check(RiseNative.rise_player_call(player, method, args, out var answer));
            return answer;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(nint context, byte* json)
    {
        try
        {
            var text = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(json);
            if (System.Text.Json.JsonSerializer.Deserialize(text, RisePlayerJson.Default.RisePlayerEvent) is { } happened)
                (GCHandle.FromIntPtr(context).Target as Action<RisePlayerEvent>)?.Invoke(happened);
        }
        catch (Exception ex)
        {
            // Nothing may be thrown into the player's thread.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}

internal sealed class RisePlayerHandle : SafeHandle
{
    public RisePlayerHandle(nint handle) : base(0, true) => SetHandle(handle);

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        RiseNative.rise_player_close(handle);
        return true;
    }
}

internal sealed record RiseNextSong(string Path, RiseDirectStream? Direct);

internal sealed class CamelCaseEnum<T>() : JsonStringEnumConverter<T>(System.Text.Json.JsonNamingPolicy.CamelCase) where T : struct, Enum;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(CamelCaseEnum<RiseMediaKind>), typeof(CamelCaseEnum<RiseTrackKind>), typeof(CamelCaseEnum<RiseTrackUse>), typeof(CamelCaseEnum<RiseVideoFit>), typeof(CamelCaseEnum<RisePlayerEventKind>)])]
[JsonSerializable(typeof(RisePlayerSettings))]
[JsonSerializable(typeof(RiseLoadRequest))]
[JsonSerializable(typeof(RiseNextSong))]
[JsonSerializable(typeof(RiseLoaded))]
[JsonSerializable(typeof(RiseHeld))]
[JsonSerializable(typeof(RiseReadings))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(Dictionary<string, double>))]
[JsonSerializable(typeof(RiseTrackUse))]
[JsonSerializable(typeof(RiseTrack[]))]
[JsonSerializable(typeof(RiseAudioDevice[]))]
[JsonSerializable(typeof(RiseChapter[]))]
[JsonSerializable(typeof(RiseDisc))]
[JsonSerializable(typeof(RiseOnline))]
[JsonSerializable(typeof(RiseQualityLimit))]
[JsonSerializable(typeof(RiseQuality))]
[JsonSerializable(typeof(RiseVideoFit))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(RisePlayerEvent))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
internal sealed partial class RisePlayerJson : JsonSerializerContext;
