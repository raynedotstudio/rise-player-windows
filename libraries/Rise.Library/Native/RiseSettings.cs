using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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

    /// <summary>The stored resume position for <paramref name="path"/>, or null.</summary>
    public long? ResumeGet(string path)
    {
        Check(RiseNative.rise_settings_resume_get(_handle, path, out var has, out var ms));
        return has ? ms : null;
    }

    /// <summary>
    /// Applies a playback tick to a file's resume position: positions near the start or end are
    /// forgotten, small moves are not written, and only the newest files are kept.
    /// </summary>
    public bool ResumeUpdate(string path, long positionMs, long durationMs)
    {
        Check(RiseNative.rise_settings_resume_update(_handle, path, positionMs, durationMs, out var changed));
        return changed;
    }

    /// <summary>Forgets one file's resume position, or every position when <paramref name="path"/> is null.</summary>
    public void ResumeClear(string? path = null) => Check(RiseNative.rise_settings_resume_clear(_handle, path));

    public void Dispose() => _handle.Dispose();

    private void SetJson(string key, string json) => Check(RiseNative.rise_settings_set(_handle, key, json));
}
