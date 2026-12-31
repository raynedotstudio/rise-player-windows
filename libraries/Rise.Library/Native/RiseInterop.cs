using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization.Metadata;

namespace Rise.Library.Native;

/// <summary>The outcome of a native call. Mirrors <c>RiseStatus</c> in <c>rise_core.h</c>.</summary>
public enum RiseStatus
{
    Ok = 0,
    InvalidArgument = 1,
    NotFound = 2,
    Unsupported = 3,
    Parse = 4,
    Io = 5,
    Database = 6,
    Metadata = 7,
    Engine = 8,
    Cancelled = 9,
    TimedOut = 10,
    Panic = 99,
}

/// <summary>A native call failed. <see cref="Status"/> says how; the message says why.</summary>
public sealed class RiseCoreException(RiseStatus status, string message) : Exception(message)
{
    public RiseStatus Status { get; } = status;

    /// <summary>
    /// True for failures caused by the input or the file system (missing, unsupported or malformed
    /// files) as opposed to bugs (invalid arguments, panics).
    /// </summary>
    public bool IsExpected => Status is RiseStatus.NotFound or RiseStatus.Unsupported or RiseStatus.Parse
        or RiseStatus.Io or RiseStatus.Metadata or RiseStatus.Database;
}

/// <summary>Bytes owned by the native library. Copy them out, then free with <c>rise_buffer_free</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RiseBuffer
{
    public nint Data;
    public nuint Length;
    public nuint Capacity;
}

/// <summary>Turns status codes into exceptions and native buffers into managed values.</summary>
internal static class RiseInterop
{
    /// <summary>The ABI version these bindings were written against (<c>RISE_ABI_VERSION</c>).</summary>
    public const uint ExpectedAbiVersion = 5;

    public static void Check(RiseStatus status)
    {
        if (status != RiseStatus.Ok) throw new RiseCoreException(status, LastErrorMessage(status));
    }

    /// <summary>Copies a buffer's bytes and frees it.</summary>
    public static byte[] TakeBytes(RiseBuffer buffer)
    {
        try
        {
            if (buffer.Data == 0 || buffer.Length == 0) return [];
            var bytes = new byte[checked((int)buffer.Length)];
            Marshal.Copy(buffer.Data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            RiseNative.rise_buffer_free(buffer);
        }
    }

    /// <summary>Decodes a buffer of UTF-8 text and frees it.</summary>
    public static unsafe string TakeString(RiseBuffer buffer)
    {
        try
        {
            return buffer.Data == 0 || buffer.Length == 0
                ? string.Empty
                : Encoding.UTF8.GetString((byte*)buffer.Data, checked((int)buffer.Length));
        }
        finally
        {
            RiseNative.rise_buffer_free(buffer);
        }
    }

    /// <summary>Deserialises a buffer of JSON and frees it.</summary>
    public static unsafe T TakeJson<T>(RiseBuffer buffer, JsonTypeInfo<T> type)
    {
        try
        {
            if (buffer.Data == 0 || buffer.Length == 0)
                throw new RiseCoreException(RiseStatus.Panic, "The native library returned no JSON.");
            var json = new ReadOnlySpan<byte>((byte*)buffer.Data, checked((int)buffer.Length));
            return System.Text.Json.JsonSerializer.Deserialize(json, type)!;
        }
        finally
        {
            RiseNative.rise_buffer_free(buffer);
        }
    }

    /// <summary>Serialises <paramref name="value"/> for a JSON argument.</summary>
    public static string Json<T>(T value, JsonTypeInfo<T> type) => System.Text.Json.JsonSerializer.Serialize(value, type);

    private static string LastErrorMessage(RiseStatus status)
    {
        if (RiseNative.rise_last_error_message(out var buffer) != RiseStatus.Ok) return $"Native call failed ({status}).";
        var message = TakeString(buffer);
        return message.Length > 0 ? message : $"Native call failed ({status}).";
    }
}

/// <summary>Process-wide checks on the native library.</summary>
public static class RiseCore
{
    /// <summary>
    /// Loads <c>rise_core</c> and verifies it implements the ABI these bindings expect. Call once at
    /// startup so a stale or missing DLL fails clearly instead of on first use.
    /// </summary>
    public static void EnsureCompatible()
    {
        var actual = RiseNative.rise_abi_version();
        if (actual != RiseInterop.ExpectedAbiVersion)
        {
            throw new InvalidOperationException(
                $"rise_core implements ABI {actual}, but this build expects {RiseInterop.ExpectedAbiVersion}. Rebuild rise-player-core (cargo build --release -p rise-ffi).");
        }
    }
}
