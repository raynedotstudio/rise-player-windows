using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player.Extensions;

/// <summary>
/// Lets extensions use the logic the player shares with its macOS and Linux versions (<c>rise-player-core/rise-core</c>), so that
/// they do not bring a copy of it. A request names a <c>method</c> and gives its <c>args</c>. Which methods those can be is
/// in <c>rise-player-core/rise-core/src/extensions/services.rs</c>.
/// </summary>
internal static class CoreServices
{
    /// <summary>Answers at once, from what it is given: a line in <c>rise-player-core/rise-ffi/src/call.rs</c>.</summary>
    internal const string Call = "core.call";

    /// <summary>
    /// To take: <see cref="Call"/> as a function of the method, its arguments and a body, which answers before it returns.
    /// For rules that are needed while the user types.
    /// </summary>
    internal const string Now = "core.now";

    /// <summary>
    /// May ask online services first: a line in <c>rise-player-core/rise-ffi/src/client.rs</c>. With <c>replacesLast</c>, an earlier
    /// question to the same method is given up: the listener has moved on to another song. Null is then its answer.
    /// </summary>
    internal const string Ask = "core.ask";

    /// <summary>Changes how the visualiser draws. See <c>Changes</c> in <c>rise-player-core/rise-visual</c>.</summary>
    internal const string VisualiserChange = "core.visualiser.change";

    /// <summary>
    /// To take: the beat of what the speakers play, as one to turn listening on and off with, and one that gives how
    /// strong the beat is, 0 to 1, so many milliseconds after it was last asked.
    /// </summary>
    internal const string Beat = "player.beat";

    /// <summary>
    /// To take: a clock that follows a song between the positions the player reports. It is the functions to give it such a
    /// position and whether the song plays, to jump to a position (a negative one is the start of the next song), to set
    /// when each line of the lyrics starts, and to ask where it is so many milliseconds later: the position, the line (-1
    /// before the first) and whether it plays.
    /// </summary>
    internal const string LyricsClock = "core.lyricsClock";

    internal static void Register()
    {
        var services = ExtensionHost.Services;

        // Off the calling thread, as many of these read a file.
        services[Call] = request =>
        {
            var asked = request ?? default;
            return Task.Run(() => Invoke(asked, Text(asked, "body")));
        };

        services[Ask] = async request =>
            Answer(await StreamingShell.Client.AskAsync("extensions.ask", request ?? default).ConfigureAwait(false));

        services[VisualiserChange] = request =>
        {
            if (request is { } changes) VisualiserLook.Change(changes);
            return Task.FromResult<JsonElement?>(null);
        };

        ExtensionHost.Providers[Now] = () => (Func<string, JsonElement, string, JsonElement?>)((method, args, body) =>
            Answer(RiseCall.Invoke("extensions.call", new RiseArguments().Add("method", method).Add("args", args, AppJsonContext.Default.JsonElement),
                Encoding.UTF8.GetBytes(body), AppJsonContext.Default.JsonElement)));

        ExtensionHost.Providers[LyricsClock] = () =>
        {
            var clock = new RiseLyricsClock();
            return ValueTuple.Create<Action<double, bool>, Action<double>, Action<long[]>, Func<double, (double, int, bool)>>(
                clock.Sample, clock.Jump, clock.SetLines, offset => clock.Now(offset) is var now ? (now.PositionMs, now.Line, now.IsPlaying) : default);
        };

        ExtensionHost.Providers[Beat] = () =>
        {
            var beat = new RiseBeat();
            return ValueTuple.Create<Action<bool>, Func<double, double>>(beat.Listen, beat.Next);
        };
    }

    private static JsonElement? Invoke(JsonElement request, string body) =>
        Answer(RiseCall.Invoke("extensions.call", RiseArguments.Of(request), Encoding.UTF8.GetBytes(body), AppJsonContext.Default.JsonElement));

    private static string Text(JsonElement request, string name) =>
        request.ValueKind == JsonValueKind.Object && request.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()! : "";

    private static JsonElement? Answer(JsonElement answer) => answer.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : answer;
}
