using System.Text.Json;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

public enum ExtensionActionKind
{
    Seek,
    ShowVisualisation,
    LeaveVisualiser,
    CloseSidebar,
    ToggleSidebarPin,
    Write,
    PickFiles,
    PickFolders,
    OpenSettings,
    Open,
    Queue,
    Shuffle,
    CloseUnder,
    ShowPerson,
    ShowNotice,
}

/// <summary>What the player does for an extension. Only what goes with its kind is there.</summary>
public sealed record ExtensionAction(ExtensionActionKind Do)
{
    public double PositionMs { get; init; }
    public string[] Paths { get; init; } = [];
    public int StartIndex { get; init; }
    public bool IsLyrics { get; init; }

    /// <summary>The folder nothing may play from any more.</summary>
    public string Root { get; init; } = "";

    /// <summary>Of the person to show.</summary>
    public string Name { get; init; } = "";

    public string Message { get; init; } = "";
    public string? Glyph { get; init; }

    /// <summary>
    /// What a request or event of an extension's asks for. Null when it is not for the player, or leaves out what it needs.
    /// </summary>
    public static ExtensionAction? Of(string name, JsonElement? payload)
    {
        var arguments = With("name", name);
        if (payload is { ValueKind: not JsonValueKind.Undefined } sent) arguments.Add("payload", sent, Json.JsonElement);
        return Ask("extensions.action", arguments, Json.ExtensionAction);
    }
}
