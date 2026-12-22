using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.App.Player;

public enum TransportSection { Left, Center, Right, Overflow }

public enum TransportLayoutPreset { Default, Custom }

// Which transport controls sit in which section, and in what order. Pure state, so it can be tested without the UI.
public sealed class TransportLayoutModel
{
    private static readonly TransportControl[] Movable =
    {
        TransportControl.Play, TransportControl.SkipBack, TransportControl.Previous, TransportControl.Next,
        TransportControl.SkipForward, TransportControl.Chapters, TransportControl.Time,
        TransportControl.Volume, TransportControl.Tracks, TransportControl.Lyrics, TransportControl.Queue,
        TransportControl.Fit, TransportControl.FullScreen, TransportControl.Settings,
        TransportControl.Speed, TransportControl.Share, TransportControl.Cast, TransportControl.Open, TransportControl.OpenFileLocation,
        TransportControl.Shuffle, TransportControl.Repeat
    };

    private readonly Dictionary<TransportSection, List<TransportControl>> sections = new()
    {
        [TransportSection.Left] = new(),
        [TransportSection.Center] = new(),
        [TransportSection.Right] = new(),
        [TransportSection.Overflow] = new()
    };

    public IReadOnlyList<TransportControl> Items(TransportSection section) => sections[section];

    public static TransportLayoutModel Default()
    {
        var model = new TransportLayoutModel();
        foreach (var control in Movable) model.sections[DefaultSection(control)].Add(control);
        return model;
    }

    // Moves a control to the given section at the given index. The index is clamped to the section's length.
    public void Move(TransportControl control, TransportSection target, int index)
    {
        if (!Movable.Contains(control)) return;
        foreach (var items in sections.Values) items.Remove(control);
        var list = sections[target];
        list.Insert(Math.Clamp(index, 0, list.Count), control);
    }

    // Format: "Left:Play,Next|Center:|Right:Volume". Missing controls return to their default section.
    public string Serialize() => string.Join("|", Enum.GetValues<TransportSection>()
        .Select(section => $"{section}:{string.Join(",", sections[section])}"));

    // Tolerates damaged text: unknown or repeated names are dropped, and any control left out is placed in its default section.
    public static TransportLayoutModel Parse(string? text)
    {
        var model = new TransportLayoutModel();
        var placed = new HashSet<TransportControl>();
        foreach (var part in (text ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(':', 2);
            if (pair.Length != 2 || !Enum.TryParse<TransportSection>(pair[0], out var section)) continue;
            foreach (var name in pair[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Enum.TryParse<TransportControl>(name, out var control) || !Movable.Contains(control) || !placed.Add(control)) continue;
                model.sections[section].Add(control);
            }
        }
        foreach (var control in Movable.Where(control => !placed.Contains(control)))
            model.sections[DefaultSection(control)].Add(control);
        return model;
    }

    private static TransportSection DefaultSection(TransportControl control) => control switch
    {
        TransportControl.Volume or TransportControl.Tracks or TransportControl.Lyrics or TransportControl.Queue
            or TransportControl.Fit or TransportControl.FullScreen or TransportControl.Settings
            or TransportControl.Shuffle or TransportControl.Repeat => TransportSection.Right,
        TransportControl.Speed or TransportControl.Share or TransportControl.Cast or TransportControl.Open
            or TransportControl.OpenFileLocation => TransportSection.Overflow,
        _ => TransportSection.Left
    };
}
