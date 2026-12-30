using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A format CDs can be copied to.</summary>
public sealed record CdRipFormat(string Name, bool IsLossless)
{
    /// <summary>The format of this name, or else the usual one.</summary>
    public static CdRipFormat Of(string? name) => Ask("cd.format", With("name", name ?? ""), Json.CdRipFormat)!;
}
