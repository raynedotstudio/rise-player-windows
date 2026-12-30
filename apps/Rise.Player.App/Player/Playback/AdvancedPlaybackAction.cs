using System;
using System.Collections.Generic;

namespace Rise.App.Player;

/// <summary>A <see cref="PlaybackAction"/> with the picture its menu item has.</summary>
public sealed record AdvancedPlaybackAction(string Group, string Label, string Glyph, string Command,
    PlaybackRequirement Requires = PlaybackRequirement.None, string? Aspect = null);

public static class AdvancedPlaybackActions
{
    public static IReadOnlyList<AdvancedPlaybackAction> All { get; } = Array.ConvertAll(PlaybackAction.All(),
        action => new AdvancedPlaybackAction(action.Group, action.Label, GlyphOf(action.Label), action.Command, (PlaybackRequirement)action.Requires, action.Aspect));

    private static string GlyphOf(string label) => label switch
    {
        "Action_Next_Audio_Track" => "\uED1F",
        "Action_Next_Video_Track" or "Action_Toggle_Deinterlace" or "Action_Toggle_Deband" => "\uE714",
        "Action_Next_Subtitle_Track" or "Action_Toggle_Sub_Visibility" => "\uED1E",
        "Action_Previous_Chapter" or "Action_Previous_Frame" => "\uE892",
        "Action_Next_Chapter" or "Action_Next_Frame" => "\uE893",
        "Action_Sub_Earlier" or "Action_Audio_Earlier" => "\uE845",
        "Action_Sub_Later" or "Action_Audio_Later" => "\uE846",
        "Action_Reset_Sub_Delay" or "Action_Reset_Audio_Delay" or "Action_Reset_Video" => "\uE777",
        "Action_Larger_Subs" => "\uE8E8",
        "Action_Smaller_Subs" => "\uE8E7",
        "Action_Rotate_Clockwise" => "\uE7AD",
        "Action_Brighter" or "Action_More_Gamma" => "\uE706",
        "Action_Darker" or "Action_Less_Gamma" => "\uE708",
        "Action_More_Contrast" or "Action_Less_Contrast" => "\uE793",
        "Action_More_Saturation" or "Action_Less_Saturation" => "\uE790",
        "Action_Aspect_Auto" or "Action_Aspect_16_9" or "Action_Aspect_4_3" or "Action_Aspect_21_9" or "Action_Aspect_1_85_1" or "Action_Aspect_1_1" => "\uE799",
        "Action_Set_Ab_Loop" => "\uE8EE",
        _ => "",
    };
}
