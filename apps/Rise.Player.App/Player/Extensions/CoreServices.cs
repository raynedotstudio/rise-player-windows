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

    /// <summary>Changes how the visualiser draws. See <c>Changes</c> in <c>native/rise-visual</c>.</summary>
    internal const string VisualiserChange = "core.visualiser.change";

    /// <summary>
    /// To take: the beat of what the speakers play, as one to turn listening on and off with, and one that gives how
    /// strong the beat is, 0 to 1, so many milliseconds after it was last asked.
    /// </summary>
    internal const string Beat = "player.beat";

    // The parts meant for extensions. The rest is the player's own and may change with any version.
    private static readonly string[] Areas = ["lyrics.", "devices.", "tags.", "tracks.", "visualiser."];

    private static readonly Dictionary<string, CancellationTokenSource> Asked = new(StringComparer.Ordinal);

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

        services[VisualiserChange] = request =>
        {
            if (request is { } changes) VisualiserLook.Change(changes);
            return Task.FromResult<JsonElement?>(null);
        };

        ExtensionHost.Providers[Beat] = () =>
        {
            var beat = new RiseBeat();
            return ValueTuple.Create<Action<bool>, Func<double, double>>(beat.Listen, beat.Next);
        };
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
