using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Owns a native settings store.</summary>
internal sealed class SettingsHandle : SafeHandle
{
    public SettingsHandle() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        RiseNative.rise_settings_close(handle);
        return true;
    }
}

/// <summary>How a settings file came to be open.</summary>
public enum SettingsOpened
{
    /// <summary>The file was read.</summary>
    Existing = 0,
    /// <summary>There was no file yet: import settings from an earlier store.</summary>
    New = 1,
    /// <summary>The file was damaged; it was set aside and the store starts empty.</summary>
    Recovered = 2,
}

/// <summary>How often Smart queue suggests a song.</summary>
public enum Suggest
{
    Normally,
    Less,
    Never,
}

/// <summary>A song as Smart queue knows it: by its name, so that it is the same one from any source.</summary>
public sealed record NamedSong(string Path, string Title, string Artist);

/// <summary>How many songs are suggested less, and how many never.</summary>
public sealed record HeldBack(int Less, int Never);

/// <summary>Something that can be done with a key, and the keys that do it, such as "Ctrl+Shift+E".</summary>
/// <param name="Group">What it is shown with: "playback", "sound", "video" or "view".</param>
/// <param name="IsChanged">The keys are not the usual ones.</param>
public sealed record Shortcut(string Id, string Group, string[] Keys, bool IsChanged);

/// <summary>Whether a key can be a shortcut, and the id of the action that has it now.</summary>
public sealed record KeyUse(bool IsUsable, string? Owner);

/// <summary>What a view that changes a setting has to know of it.</summary>
/// <param name="Choices">All it can be; empty when that is not a list.</param>
public sealed record SettingRule(JsonElement Default, int? Min, int? Max, int? Step, JsonElement[] Choices)
{
    /// <param name="key">One of <see cref="SettingKey"/>.</param>
    public static SettingRule Of(string key) =>
        RiseCall.Invoke("settings.rule", new RiseArguments().Add("key", key), [], RiseJsonContext.Default.SettingRule)!;
}

/// <summary>
/// The persistent settings file. Every known key has its default and rules (ranges, allowed
/// values) in the shared core, so reads never need a fallback and writes are clamped or refused
/// there. Thread-safe.
/// </summary>
public sealed class RiseSettings : IDisposable
{
    private readonly SettingsHandle _handle;

    private RiseSettings(SettingsHandle handle) => _handle = handle;

    /// <exception cref="RiseCoreException">The file could not be read or created.</exception>
    public static RiseSettings Open(string path, out SettingsOpened opened)
    {
        Check(RiseNative.rise_settings_open(path, out var raw, out opened));
        var handle = new SettingsHandle();
        Marshal.InitHandle(handle, raw);
        return new RiseSettings(handle);
    }

    /// <summary>The value of <paramref name="key"/> as JSON: its default when nothing usable is stored.</summary>
    public JsonElement Get(string key)
    {
        Check(RiseNative.rise_settings_get(_handle, key, out var json));
        using var document = JsonDocument.Parse(TakeString(json));
        return document.RootElement.Clone();
    }

    public bool? GetBool(string key) => Get(key) is { ValueKind: JsonValueKind.True or JsonValueKind.False } v ? v.GetBoolean() : null;

    public int? GetInt(string key) => Get(key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;

    public double? GetDouble(string key) => Get(key) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;

    public string? GetString(string key) => Get(key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public string[] GetList(string key) => Get(key) is { ValueKind: JsonValueKind.Array } v
        ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToArray()
        : [];

    /// <exception cref="RiseCoreException">The value has the wrong shape for <paramref name="key"/>, or the file could not be written.</exception>
    public void Set(string key, bool value) => SetJson(key, value ? "true" : "false");

    public void Set(string key, long value) => SetJson(key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public void Set(string key, double value) => SetJson(key, JsonSerializer.Serialize(value, RiseJsonContext.Default.Double));

    public void Set(string key, string value) => SetJson(key, Json(value, RiseJsonContext.Default.String));

    public void Set(string key, IEnumerable<string> values) => SetJson(key, Json(values.ToArray(), RiseJsonContext.Default.StringArray));

    /// <summary>Forgets <paramref name="key"/>, so it reads as its default.</summary>
    public void Remove(string key) => Check(RiseNative.rise_settings_remove(_handle, key));

    /// <summary>Adds values to a list setting, skipping ones already there (compared without regard to case).</summary>
    public void ListAdd(string key, IEnumerable<string> items) =>
        Check(RiseNative.rise_settings_list_change(_handle, key, Json(items.ToArray(), RiseJsonContext.Default.StringArray), add: true));

    /// <summary>Removes values from a list setting (compared without regard to case).</summary>
    public void ListRemove(string key, IEnumerable<string> items) =>
        Check(RiseNative.rise_settings_list_change(_handle, key, Json(items.ToArray(), RiseJsonContext.Default.StringArray), add: false));

    /// <summary>
    /// Copies settings from an earlier store for keys not already set. Values may be booleans,
    /// whole or real numbers, or text; others are skipped, as are values that do not fit a key.
    /// </summary>
    public int Import(IEnumerable<KeyValuePair<string, object?>> values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in values)
            {
                switch (value)
                {
                    case bool b: writer.WriteBoolean(key, b); break;
                    case int i: writer.WriteNumber(key, i); break;
                    case long l: writer.WriteNumber(key, l); break;
                    case uint u: writer.WriteNumber(key, u); break;
                    case double d when double.IsFinite(d): writer.WriteNumber(key, d); break;
                    case float f when float.IsFinite(f): writer.WriteNumber(key, f); break;
                    case string s: writer.WriteString(key, s); break;
                }
            }
            writer.WriteEndObject();
        }
        Check(RiseNative.rise_settings_import(_handle, Encoding.UTF8.GetString(buffer.WrittenSpan), out var count));
        return checked((int)count);
    }

    /// <summary>How <paramref name="path"/> returns to where it was left, now that it is open.</summary>
    public ResumeStart ResumeStart(string path)
    {
        Check(RiseNative.rise_settings_resume_start(_handle, path, out var kind, out var ms));
        return new ResumeStart(kind, ms);
    }

    /// <summary>
    /// Applies a playback tick to a file's resume position: positions near the start or end are
    /// forgotten, small moves are not written, and only the newest files are kept. Streams and discs are ignored, and so
    /// is everything while the listener does not want positions kept.
    /// </summary>
    public bool ResumeUpdate(string path, long positionMs, long durationMs)
    {
        Check(RiseNative.rise_settings_resume_update(_handle, path, positionMs, durationMs, out var changed));
        return changed;
    }

    /// <summary>Forgets one file's resume position, or every position when <paramref name="path"/> is null.</summary>
    public void ResumeClear(string? path = null) => Check(RiseNative.rise_settings_resume_clear(_handle, path));

    /// <summary>What was played lately, newest first; nothing while the listener does not want it shown.</summary>
    public RecentItem[] Recent()
    {
        Check(RiseNative.rise_settings_recent(_handle, out var items));
        return TakeJson(items, RiseJsonContext.Default.RecentItemArray);
    }

    /// <summary>
    /// Puts <paramref name="item"/> first among what was played lately. A blank title becomes the file's name. Streams
    /// and discs are ignored, and so is everything while the listener does not want it kept.
    /// </summary>
    public void RecentRecord(RecentItem item) =>
        Check(RiseNative.rise_settings_recent_record(_handle, Json(item, RiseJsonContext.Default.RecentItem)));

    /// <summary>Gives a file that was played lately its new details, where it is in the list.</summary>
    public void RecentUpdate(RecentItem item) =>
        Check(RiseNative.rise_settings_recent_update(_handle, Json(item, RiseJsonContext.Default.RecentItem)));

    /// <summary>Forgets that one file was played, or everything that was when <paramref name="path"/> is null.</summary>
    public void RecentClear(string? path = null) => Check(RiseNative.rise_settings_recent_clear(_handle, path));

    /// <summary>
    /// Calls a function of the listener's playlists, whose list these settings hold (see <c>rise_playlists_call</c> in
    /// <c>rise_core.h</c>).
    /// </summary>
    /// <param name="folder">Where the playlists made in the app are kept.</param>
    /// <param name="library">Knows the running times of songs, for the functions that give those.</param>
    /// <exception cref="RiseCoreException">It could not be done. The message can be shown.</exception>
    public unsafe T? Playlists<T>(string folder, string method, RiseArguments? arguments, JsonTypeInfo<T> type, RiseLibraryIndex? library = null)
    {
        var index = library?.Handle;
        var isHeld = false;
        try
        {
            index?.DangerousAddRef(ref isHeld);
            fixed (byte* args = arguments is null ? "{}\0"u8 : arguments.Finish())
            {
                Check(RiseNative.rise_playlists_call(_handle, index?.DangerousGetHandle() ?? 0, folder, method, args, out var answer));
                return TakeJson(answer, type);
            }
        }
        finally
        {
            if (isHeld) index!.DangerousRelease();
        }
    }

    /// <summary>
    /// How often these songs are suggested, or null when that is not the same for all of them.
    /// </summary>
    public Suggest? SaidOf(IEnumerable<NamedSong> songs) => Ask("suggestions.saidOf", Songs(songs), RiseJsonContext.Default.NullableSuggest);

    public void SetSuggest(IEnumerable<NamedSong> songs, Suggest suggest) =>
        Ask("suggestions.set", Songs(songs).Add("suggest", suggest, RiseJsonContext.Default.Suggest), RiseJsonContext.Default.JsonElement);

    /// <summary>How many songs are held back.</summary>
    public HeldBack HeldBack() => Ask("suggestions.count", new RiseArguments(), RiseJsonContext.Default.HeldBack)!;

    /// <summary>Lets every song be suggested again.</summary>
    public void ClearSuggestions() => Ask("suggestions.clear", new RiseArguments(), RiseJsonContext.Default.JsonElement);

    /// <summary>What to suggest more, less and never, as <see cref="RiseHubCatalog.Similar"/> takes it.</summary>
    public JsonElement Taste(IEnumerable<NamedSong> favourites) =>
        Ask("suggestions.taste", Songs(favourites), RiseJsonContext.Default.JsonElement);

    /// <summary>Everything that can have a key, in the order it is shown.</summary>
    public Shortcut[] Shortcuts() => Ask("shortcuts.all", new RiseArguments(), RiseJsonContext.Default.ShortcutArray)!;

    public KeyUse ShortcutUse(string keys) =>
        Ask("shortcuts.useOf", new RiseArguments().Add("key", keys), RiseJsonContext.Default.KeyUse)!;

    /// <summary>
    /// Gives an action a key, in the place of <paramref name="insteadOf"/> when that is given. The action that had the
    /// key loses it.
    /// </summary>
    public void GiveShortcut(string id, string keys, string? insteadOf) =>
        Ask("shortcuts.give", new RiseArguments().Add("id", id).Add("key", keys).Add("insteadOf", insteadOf), RiseJsonContext.Default.JsonElement);

    public void TakeShortcut(string id, string keys) =>
        Ask("shortcuts.take", new RiseArguments().Add("id", id).Add("key", keys), RiseJsonContext.Default.JsonElement);

    /// <summary>Takes back the last change of a key.</summary>
    public void UndoShortcut() => Ask("shortcuts.undo", new RiseArguments(), RiseJsonContext.Default.JsonElement);

    /// <summary>Whether the user's own keys are used, and not the default ones.</summary>
    public bool HasCustomShortcuts => Ask("shortcuts.isCustom", new RiseArguments(), RiseJsonContext.Default.Boolean);

    public void UseCustomShortcuts(bool isCustom) => Ask("shortcuts.useCustom", new RiseArguments().Add("isCustom", isCustom), RiseJsonContext.Default.JsonElement);

    /// <summary>Goes back to the default keys, and forgets the user's own.</summary>
    public void ResetShortcuts() => Ask("shortcuts.resetAll", new RiseArguments(), RiseJsonContext.Default.JsonElement);

    /// <summary>Gives an action its usual keys, also those that another has now.</summary>
    public void ResetShortcut(string id) =>
        Ask("shortcuts.reset", new RiseArguments().Add("id", id), RiseJsonContext.Default.JsonElement);

    /// <summary>What was searched for lately, newest first; nothing while the listener does not want what they played shown.</summary>
    public string[] RecentSearches() => Ask("searches.recent", new RiseArguments(), RiseJsonContext.Default.StringArray)!;

    public void RecordSearch(string search) => Ask("searches.record", new RiseArguments().Add("search", search), RiseJsonContext.Default.JsonElement);

    /// <summary>Forgets one search, or all of them for null.</summary>
    public void ForgetSearch(string? search) => Ask("searches.forget", new RiseArguments().Add("search", search), RiseJsonContext.Default.JsonElement);

    /// <summary>How a page of the library was last shown, by a name such as <c>Albums.Year</c>; null when that is not known or not to be remembered.</summary>
    public string? ChosenView(string name) => Ask("views.chosen", new RiseArguments().Add("name", name), RiseJsonContext.Default.String);

    public void ChooseView(string name, string value) =>
        Ask("views.choose", new RiseArguments().Add("name", name).Add("value", value), RiseJsonContext.Default.JsonElement);

    private static RiseArguments Songs(IEnumerable<NamedSong> songs) =>
        new RiseArguments().Add("songs", songs.ToArray(), RiseJsonContext.Default.NamedSongArray);

    private unsafe T? Ask<T>(string method, RiseArguments arguments, JsonTypeInfo<T> type)
    {
        fixed (byte* args = arguments.Finish())
        {
            Check(RiseNative.rise_settings_call(_handle, method, args, out var answer));
            return TakeJson(answer, type);
        }
    }

    public void Dispose() => _handle.Dispose();

    private void SetJson(string key, string json) => Check(RiseNative.rise_settings_set(_handle, key, json));
}
