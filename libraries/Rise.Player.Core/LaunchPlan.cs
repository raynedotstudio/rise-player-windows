using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>How the system started the app.</summary>
/// <param name="Files">The files it was started to open; null when it was started for something else.</param>
/// <param name="Address">The address of the app's own that was opened.</param>
/// <param name="Arguments">What the system passed on as one text.</param>
public sealed record Launch(string[]? Files, string Address, string Arguments, string[] CommandLine);

/// <summary>What an extension is asked to do with a file.</summary>
public sealed record ExtensionLaunch(string Mode, string Path);

/// <summary>What to do for it.</summary>
/// <param name="Packages">Extensions to install.</param>
/// <param name="Targets">What to play, each once.</param>
public sealed record LaunchPlan(string[] Packages, string[] Targets, bool IsSettings, bool IsSelfTest, ExtensionLaunch? Extension)
{
    /// <summary>Can wait for a disc drive.</summary>
    public static LaunchPlan For(Launch launch) => Ask("launch.plan", With("launch", launch, Json.Launch), Json.LaunchPlan)!;

    /// <summary>Whether the system wants the items of the file manager's menu, and nothing shown.</summary>
    public static bool IsForMenu(string[] commandLine) => Ask("launch.isForMenu", With("commandLine", commandLine, Json.StringArray), Json.Boolean);
}
