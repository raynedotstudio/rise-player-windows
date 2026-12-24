using System;
using System.Collections.Generic;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

public enum TransportSection { Left, Center, Right, Overflow }

public enum TransportLayoutPreset { Default, Custom }

// Which transport controls sit in which section, and in what order. Pure state, so it can be tested without the UI.
public sealed class TransportLayoutModel
{
    private readonly Dictionary<TransportSection, List<TransportControl>> sections = new()
    {
        [TransportSection.Left] = new(),
        [TransportSection.Center] = new(),
        [TransportSection.Right] = new(),
        [TransportSection.Overflow] = new()
    };

    public IReadOnlyList<TransportControl> Items(TransportSection section) => sections[section];

    public static TransportLayoutModel Default() => Parse(null);

    // Moves a control to the given section at the given index. The index is clamped to the section's length.
    public void Move(TransportControl control, TransportSection target, int index)
    {
        // Every control that can be moved is always in a section.
        if (!sections.Values.Any(items => items.Remove(control))) return;
        var list = sections[target];
        list.Insert(Math.Clamp(index, 0, list.Count), control);
    }

    // Turns a place among the controls the user can see into an index for Move. The hidden controls keep their places,
    // and the control being moved is not counted.
    public int IndexAmongShown(TransportControl control, TransportSection target, int shownIndex, TransportControl hidden)
    {
        var others = sections[target].Where(item => item != control).ToList();
        var next = others.Where(item => (hidden & item) == 0).Skip(Math.Max(0, shownIndex)).FirstOrDefault();
        return next == TransportControl.None ? others.Count : others.IndexOf(next);
    }

    // Format: "Left:Play,Next|Center:|Right:Volume". Missing controls return to their default section.
    public string Serialize() => string.Join("|", Enum.GetValues<TransportSection>()
        .Select(section => $"{section}:{string.Join(",", sections[section])}"));

    // Tolerates damaged text: unknown or repeated names are dropped, and any control left out is placed in its default section.
    public static TransportLayoutModel Parse(string? text)
    {
        var layout = Ask("settings.parseTransportLayout", With("text", text ?? ""), Json.TransportLayoutDto)!;
        var model = new TransportLayoutModel();
        model.sections[TransportSection.Left].AddRange(layout.Left.Select(Enum.Parse<TransportControl>));
        model.sections[TransportSection.Center].AddRange(layout.Center.Select(Enum.Parse<TransportControl>));
        model.sections[TransportSection.Right].AddRange(layout.Right.Select(Enum.Parse<TransportControl>));
        model.sections[TransportSection.Overflow].AddRange(layout.Overflow.Select(Enum.Parse<TransportControl>));
        return model;
    }
}
