using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player.Extensions;

/// <summary>
/// Lets extensions use the logic the player shares with its macOS and Linux versions (<c>native/rise-core</c>), so that
/// they do not bring a copy of it. A request names a <c>method</c> and gives its <c>args</c>.
/// </summary>
internal static class CoreServices
{
    /// <summary>Answers at once, from what it is given: a line in <c>native/rise-ffi/src/call.rs</c>.</summary>
    internal const string Call = "core.call";

    /// <summary>May ask online services first: a line in <c>native/rise-ffi/src/client.rs</c>.</summary>
    internal const string Ask = "core.ask";

    /// <summary>
    /// Draws the next frame of <c>effectId</c> between the pinned buffers at the addresses it is given, and answers with
    /// how many bytes it drew. It runs for every frame, on the caller's thread.
    /// </summary>
    internal const string VisualiserDraw = "core.visualiser.draw";

    /// <summary>Changes how frames are drawn. See <c>Changes</c> in <c>native/rise-core/src/visualiser</c>.</summary>
    internal const string VisualiserChange = "core.visualiser.change";

    // The parts meant for extensions. The rest is the player's own and may change with any version.
    private static readonly string[] Areas = ["lyrics.", "devices.", "tags.", "tracks.", "visualiser."];

    private static readonly Dictionary<string, CancellationTokenSource> Asked = new(StringComparer.Ordinal);

    // Made when an extension first draws, as it keeps two frames.
    private static readonly Lazy<RiseVisualiser> Visualiser = new();

    internal static void Register()
    {
        var services = ExtensionHost.Services;

        // Off the calling thread, as many of these read a file.
        services[Call] = request =>
        {
            var (method, arguments) = Read(request);
            var body = request!.Value.TryGetProperty("body", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()! : "";
            return Task.Run(() => Answer(RiseCall.Invoke(method, RiseArguments.Of(arguments), Encoding.UTF8.GetBytes(body), AppJsonContext.Default.JsonElement)));
        };

        services[Ask] = AskAsync;

        services[VisualiserDraw] = request => Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(Draw(request), AppJsonContext.Default.Int32));

        services[VisualiserChange] = request =>
        {
            if (request is { } changes) Visualiser.Value.Change(changes.GetRawText());
            return Task.FromResult<JsonElement?>(null);
        };
    }

    // The player names its own buffers in its request to the extension, and keeps them pinned until it is answered.
    private static unsafe int Draw(JsonElement? request)
    {
        if (request is not { ValueKind: JsonValueKind.Object } frame) throw new ArgumentException("The request describes no frame.");
        var frequencies = new ReadOnlySpan<byte>((void*)(nint)frame.GetProperty("frequencyAddress").GetInt64(), Number("frequencyLength"));
        var output = new Span<byte>((void*)(nint)frame.GetProperty("outputAddress").GetInt64(), Number("outputLength"));
        var effect = frame.GetProperty("effectId").GetString() ?? "";
        return Visualiser.Value.Draw(effect, frequencies, Number("width"), Number("height"), Number("stride"), output);

        int Number(string name) => frame.GetProperty(name).GetInt32();
    }

    // With "replacesLast", an earlier question to the same method is given up: the listener has moved on to another song.
    // Null is then its answer, as for a question that has none.
    private static async Task<JsonElement?> AskAsync(JsonElement? request)
    {
        var (method, arguments) = Read(request);
        var replacesLast = request!.Value.TryGetProperty("replacesLast", out var replaces) && replaces.ValueKind == JsonValueKind.True;
        using var cancellation = new CancellationTokenSource();
        CancellationTokenSource? last = null;
        if (replacesLast)
        {
            lock (Asked)
            {
                Asked.Remove(method, out last);
                Asked[method] = cancellation;
            }
        }
        try
        {
            if (last is not null) await last.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // It ended meanwhile.
        }
        try
        {
            return Answer(await StreamingShell.Client.AskAsync(method, arguments, cancellation.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (Asked)
            {
                if (Asked.TryGetValue(method, out var asked) && asked == cancellation) Asked.Remove(method);
            }
        }
    }

    private static (string Method, JsonElement Arguments) Read(JsonElement? request)
    {
        if (request is not { ValueKind: JsonValueKind.Object } asked || !asked.TryGetProperty("method", out var name) || name.GetString() is not { } method)
            throw new ArgumentException("The request names no method.");
        if (!Areas.Any(area => method.StartsWith(area, StringComparison.Ordinal))) throw new ArgumentException($"'{method}' is not for extensions.");
        return (method, asked.TryGetProperty("args", out var arguments) ? arguments : default);
    }

    private static JsonElement? Answer(JsonElement answer) => answer.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : answer;
}
