using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>A page or a group of the sidebar, as it is shown in the dialog that arranges them.</summary>
public sealed partial class SidebarPage(SidebarEntry entry, Action<SidebarPage> changed) : ObservableObject
{
    public string Id { get; } = entry.Id;

    public bool IsGroup { get; } = entry.Group is not null;

    // The user can rename a group they added.
    [ObservableProperty] public partial string Label { get; set; } = TitleOf(entry);

    // A new one each time, as each can only be in one place.
    public IconElement Icon => SidebarIcons.Create(Id, 18);

    public string Note { get; } = entry.Group is not null ? Strings.Get("Sidebar_NoteGroup") : entry.Id switch
    {
        "cd" or "dvd" => Strings.Get("Sidebar_NoteDisc"),
        "devices" => Strings.Get("Sidebar_NoteDevices"),
        _ => string.Empty,
    };

    public bool HasNote => Note.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Strength))]
    public partial bool IsShown { get; set; }

    // What is in a hidden group is not in the sidebar whatever its own switch says.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Strength))]
    public partial bool IsGroupShown { get; set; }

    public double Strength => IsShown && IsGroupShown ? 1 : 0.5;

    partial void OnIsShownChanged(bool value) => changed(this);

    internal void RefreshIcon() => OnPropertyChanged(nameof(Icon));

    // What a screen reader reads out for the row.
    public override string ToString() => HasNote ? $"{Label}, {Note}" : Label;

    internal static string TitleOf(SidebarEntry entry) => entry.Group?.Name ?? Strings.Get(entry.Id switch
    {
        SidebarLayout.Devices => "ContentHub_Devices.Content",
        SidebarLayout.Library => "ContentHub_Library.Content",
        SidebarLayout.Music => "ContentHub_Music.Content",
        SidebarLayout.Videos => "ContentHub_Videos.Content",
        "videos" => "ContentHub_AllVideos.Content",
        "cd" => "ContentHub_AudioCd.Content",
        "dvd" => "Sidebar_VideoDisc",
        "devices" => "Sidebar_Devices",
        var id => $"ContentHub_{char.ToUpperInvariant(id[0])}{id[1..]}.Content",
    });
}
