using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>The named arguments of a <see cref="RiseCall"/>, written straight to the JSON the core reads.</summary>
public sealed class RiseArguments
{
    // The text goes to the core, never into a page, so only what JSON itself needs is escaped.
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ArrayBufferWriter<byte> buffer = new();
    private readonly Utf8JsonWriter writer;

    public RiseArguments()
    {
        writer = new Utf8JsonWriter(buffer, Options);
        writer.WriteStartObject();
    }

    /// <summary>The members of a JSON object, for a caller that has them as JSON already.</summary>
    public static RiseArguments Of(JsonElement members)
    {
        var arguments = new RiseArguments();
        if (members.ValueKind != JsonValueKind.Object) return arguments;
        foreach (var member in members.EnumerateObject()) member.WriteTo(arguments.writer);
        return arguments;
    }

    public RiseArguments Add(string name, string? value)
    {
        writer.WriteString(name, value);
        return this;
    }

    public RiseArguments Add(string name, double value)
    {
        writer.WriteNumber(name, value);
        return this;
    }

    public RiseArguments Add(string name, long value)
    {
        writer.WriteNumber(name, value);
        return this;
    }

    public RiseArguments Add(string name, bool value)
    {
        writer.WriteBoolean(name, value);
        return this;
    }

    public RiseArguments Add<T>(string name, T value, JsonTypeInfo<T> type)
    {
        writer.WritePropertyName(name);
        JsonSerializer.Serialize(writer, value, type);
        return this;
    }

    // Closes the object and ends it with the NUL a C string needs.
    internal ReadOnlySpan<byte> Finish()
    {
        writer.WriteEndObject();
        writer.Dispose();
        buffer.Write("\0"u8);
        return buffer.WrittenSpan;
    }
}

/// <summary>
/// Calls one of the core's stateless functions by name (see <c>rise-player-core/rise-ffi/src/call.rs</c>). A call costs a few
/// microseconds and some JSON, so work over a whole library crosses in one call, not one for each song.
/// </summary>
public static class RiseCall
{
    /// <summary>Calls <paramref name="method"/>, and reads its answer as <paramref name="result"/>.</summary>
    /// <exception cref="JsonException">The core could not read <paramref name="body"/>.</exception>
    public static T? Invoke<T>(string method, RiseArguments? arguments, ReadOnlySpan<byte> body, JsonTypeInfo<T> result) =>
        TakeJson(Run(method, arguments, body), result);

    /// <summary>As the other overload, for a body that is text.</summary>
    /// <exception cref="JsonException">The core could not read <paramref name="body"/>.</exception>
    public static T? Invoke<T>(string method, RiseArguments? arguments, string body, JsonTypeInfo<T> result) =>
        Invoke(method, arguments, Encoding.UTF8.GetBytes(body), result);

    private static unsafe RiseBuffer Run(string method, RiseArguments? arguments, ReadOnlySpan<byte> body)
    {
        fixed (byte* name = Encoding.UTF8.GetBytes(method + '\0'))
        fixed (byte* args = arguments is null ? "{}\0"u8 : arguments.Finish())
        fixed (byte* input = body)
        {
            var status = RiseNative.rise_call(name, args, input, (nuint)body.Length, out var answer);
            if (status == RiseStatus.Ok) return answer;
            try
            {
                Check(status);
            }
            catch (RiseCoreException ex) when (ex.Status == RiseStatus.Parse && body.Length > 0)
            {
                // What System.Text.Json reports for the same input, so callers handle one kind of unreadable response.
                throw new JsonException(ex.Message, ex);
            }
            return answer;
        }
    }
}
