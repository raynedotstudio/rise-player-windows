using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Rise.Player.Extensions;

#if !RISE_BUILTIN_EXTENSION
[assembly: RiseExtension(typeof(Rise.GitHub.GitHubExtension))]
#endif

namespace Rise.GitHub;

internal sealed record FeedbackMenuPayload(
    [property: JsonPropertyName("glyph")] string Glyph,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("ctrl")] bool Ctrl,
    [property: JsonPropertyName("shift")] bool Shift);

[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(FeedbackMenuPayload))]
internal sealed partial class GitHubJsonContext : JsonSerializerContext
{
}

public sealed class GitHubExtension : IRiseExtension
{
    private const string FeedbackUri = "https://github.com/raynedotstudio/rise-media-player/issues/new/choose";

    public void Initialize(IExtensionHost host)
    {
        host.Handle("github.feedbackUri", _ =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(FeedbackUri, GitHubJsonContext.Default.String)));

        // Describes the feedback menu item and its keyboard shortcut. The host builds both from this, so it has no GitHub details of its own.
        host.Handle("github.feedbackMenu", _ =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(
                new FeedbackMenuPayload("\uED15", "G", Ctrl: true, Shift: false),
                GitHubJsonContext.Default.FeedbackMenuPayload)));
    }
}
