using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A preset that can be downloaded.</summary>
/// <param name="Path">Where it is in its collection.</param>
/// <param name="Category">The kind of picture it makes, as its collection sorts them.</param>
/// <param name="FileName">What the file is called once it is here, which is also the id of the preset.</param>
internal sealed record OnlineVisualiser(string Path, string Category, string FileName, string Url, string Author, string Title);

internal sealed record PresetName(string Author, string Title)
{
    internal static PresetName Of(string file) => Ask("visualiser.nameOf", With("file", file), Json.PresetName)!;
}

/// <summary>Something the listener can change about a visualiser, in percent.</summary>
/// <param name="Key">Its name in <c>Tweaks</c> in <c>rise-player-core/rise-visual</c>.</param>
internal sealed record VisualiserTweak(string Key, int Least, int Most, int Step, int Usual);

/// <summary>What can be changed about a visualiser, what each is set to, and what was changed, to be sent to it.</summary>
internal sealed record VisualiserTuning(VisualiserTweak[] Tweaks, Dictionary<string, int> Values, JsonObject Changed)
{
    /// <param name="kept">What the settings have.</param>
    internal static VisualiserTuning Of(string id, string kept) => Ask("visualiser.tweaks", With("id", id).Add("kept", kept), Json.VisualiserTuning)!;

    /// <summary>Which of its styles Magnetosphere is to stay with; null is another with each song.</summary>
    internal static int? Style(string kept) => Ask("visualiser.style", With("kept", kept), Json.NullableInt32);

    /// <summary>How many styles that one has. They have no names.</summary>
    internal static int Styles => Ask("visualiser.styles", new RiseArguments(), Json.Int32);

    /// <summary>What the settings are to have once something is changed. Null puts it back to what is usual.</summary>
    internal static string Changing(string kept, string id, string key, int? value) =>
        Ask("visualiser.setTweak", CoreCall.With("kept", kept).Add("id", id).Add("key", key).Add("value", value, Json.NullableInt32), Json.String)!;

    /// <summary>What the settings are to have once everything about one is as usual.</summary>
    internal static string Without(string kept, string id) =>
        Ask("visualiser.setTweak", CoreCall.With("kept", kept).Add("id", id), Json.String)!;
}

/// <summary>The list of presets there are to download.</summary>
internal sealed class PresetCatalogue(byte[] list)
{
    internal OnlineVisualiser[] Presets { get; } = RiseCall.Invoke("visualiser.catalogue", null, list, Json.OnlineVisualiserArray)!;

    internal static string[] Categories => Ask("visualiser.categories", new RiseArguments(), Json.StringArray)!;

    /// <summary>The positions of the presets of a category (or any) that a search finds, but for those that are here already.</summary>
    internal HashSet<int> Find(string category, string text, IEnumerable<string> here) =>
        [.. RiseCall.Invoke("visualiser.find", With("category", category).Add("text", text).Add("here", here.ToArray(), Json.StringArray), list, Json.Int32Array)!];
}

/// <summary>How the visualiser is to look. It is set before there is one to set it on, and each one made later starts with it.</summary>
internal static class VisualiserLooks
{
    internal static void Change(JsonElement changes) => Ask("visualiser.look.change", With("changes", changes, Json.JsonElement), Json.JsonElement);

    /// <summary>All of it, as the changes to make to a new visualiser.</summary>
    internal static string All => Ask("visualiser.look.all", new RiseArguments(), Json.JsonElement).GetRawText();

    /// <summary>The id of the preset that is drawn.</summary>
    internal static string PresetId => Ask("visualiser.look.preset", new RiseArguments(), Json.String)!;
}

/// <summary>What there can be a picture of: one of the effects, of Magnetosphere's styles, of the listener's presets, or one to download.</summary>
internal sealed record VisualiserSubject(string Kind, string? Effect = null, int? Style = null, string? Id = null, string? Url = null, string? FileName = null)
{
    internal static VisualiserSubject OfEffect(string effect) => new("effect", Effect: effect);

    internal static VisualiserSubject OfStyle(int style) => new("style", Style: style);

    internal static VisualiserSubject OfPreset(string id) => new("preset", Id: id);

    internal static VisualiserSubject Of(OnlineVisualiser preset) => new("online", Url: preset.Url, FileName: preset.FileName);
}

/// <summary>The files of the listener's visualisers, those that were looked at before they are downloaded, and a picture of each.</summary>
/// <param name="Data">Where the visualiser extension keeps its own.</param>
/// <param name="Cache">For what can be made or fetched again.</param>
internal sealed record VisualiserShelf(string Data, string Cache)
{
    private RiseArguments Here => With("shelf", this, Json.VisualiserShelf);

    /// <summary>Deletes what was made longest ago, once there is a lot of it.</summary>
    internal void Tidy() => Ask("visualiser.shelf.tidy", Here, Json.JsonElement);

    /// <summary>The file of a picture that has been drawn before.</summary>
    internal string? KeptPicture(VisualiserSubject of) => Ask("visualiser.shelf.picture", Here.Add("of", of, Json.VisualiserSubject), Json.String);

    /// <summary>The file of a picture, which is drawn now if it has not been. Null when what it is of could not be had.</summary>
    internal Task<string?> PictureAsync(StreamingClient client, VisualiserSubject of, CancellationToken cancellationToken) =>
        client.AskAsync("visualiser.picture", Here.Add("of", of, Json.VisualiserSubject), Json.String, cancellationToken);

    /// <summary>Downloads a preset to the listener's own. False when it could not be had.</summary>
    internal Task<bool> InstallAsync(StreamingClient client, OnlineVisualiser preset) =>
        client.AskAsync("visualiser.install", Here.Add("url", preset.Url).Add("fileName", preset.FileName), Json.Boolean, CancellationToken.None);

    /// <summary>The listener's own by their ids, the last one that came first.</summary>
    internal string[] NewestFirst(IEnumerable<string> ids) => Ask("visualiser.shelf.newestFirst", Here.Add("ids", ids.ToArray(), Json.StringArray), Json.StringArray)!;

    /// <summary>Moves a preset of the listener's to the Recycle Bin.</summary>
    internal void Remove(string id) => Ask("visualiser.shelf.remove", Here.Add("id", id), Json.JsonElement);
}
