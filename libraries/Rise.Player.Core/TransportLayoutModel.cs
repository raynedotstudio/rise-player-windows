using System;
using System.Collections.Generic;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

public enum TransportSection { Left, Center, Right, Overflow }

public enum TransportLayoutPreset { Default, Custom }

// Which transport controls sit in which section, and in what order.
public sealed class TransportLayoutModel
{
    private readonly string text;
    private readonly Dictionary<TransportSection, TransportControl[]> sections;

    private TransportLayoutModel(TransportLayoutDto layout)
    {
        text = layout.Text;
        sections = new()
        {
            [TransportSection.Left] = Array.ConvertAll(layout.Left, Enum.Parse<TransportControl>),
            [TransportSection.Center] = Array.ConvertAll(layout.Center, Enum.Parse<TransportControl>),
            [TransportSection.Right] = Array.ConvertAll(layout.Right, Enum.Parse<TransportControl>),
            [TransportSection.Overflow] = Array.ConvertAll(layout.Overflow, Enum.Parse<TransportControl>)
        };
    }

    public IReadOnlyList<TransportControl> Items(TransportSection section) => sections[section];

    public static TransportLayoutModel Default() => Parse(null);

    // The layout with a control moved to a place in a section. The place counts the controls the user can see there, without
    // the one moving; the hidden ones keep their places. One past the end is the end.
    public TransportLayoutModel Place(TransportControl control, TransportSection target, int place,
        TransportControl hidden = TransportControl.None)
    {
        var names = Enum.GetValues<TransportControl>()
            .Where(item => item != TransportControl.None && hidden.HasFlag(item)).Select(item => item.ToString()).ToArray();
        return new(Ask("settings.placeTransportControl",
            With("text", text).Add("control", control.ToString()).Add("section", target.ToString())
                .Add("place", Math.Max(0, place), Json.Int32).Add("hidden", names, Json.StringArray),
            Json.TransportLayoutDto)!);
    }

    // Format: "Left:Play,Next|Center:|Right:Volume". Missing controls return to their default section.
    public string Serialize() => text;

    // Tolerates damaged text: unknown or repeated names are dropped, and any control left out is placed in its default section.
    public static TransportLayoutModel Parse(string? text) =>
        new(Ask("settings.parseTransportLayout", With("text", text ?? ""), Json.TransportLayoutDto)!);
}
