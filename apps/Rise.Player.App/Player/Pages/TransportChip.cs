using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>One now-playing bar control as the customise dialog shows it: its icon, its name and when it is there.</summary>
public sealed class TransportChip(TransportControl control, string glyph, FontFamily font, string label, string note)
{
    public TransportControl Control { get; } = control;

    public string Glyph { get; } = glyph;

    public FontFamily Font { get; } = font;

    public string Label { get; } = label;

    public string Note { get; } = note;

    public bool HasNote => Note.Length > 0;

    // What a screen reader reads out for the row.
    public override string ToString() => HasNote ? $"{Label}, {Note}" : Label;

    internal static TransportChip For(TransportControl control)
    {
        var (glyph, isMedia) = control switch
        {
            TransportControl.Play => (Icons.Play, false),
            TransportControl.SkipBack => (Icons.SeekBack, true),
            TransportControl.Previous => ("\uE892", false),
            TransportControl.Next => ("\uE893", false),
            TransportControl.SkipForward => (Icons.SeekForward, true),
            TransportControl.Chapters => ("\uE8FD", false),
            TransportControl.Time => ("\uE916", false),
            TransportControl.Volume => ("\uE995", false),
            TransportControl.Tracks => (Icons.Tracks, false),
            TransportControl.Lyrics => (Icons.Lyrics, false),
            TransportControl.Queue => ("\uE90B", false),
            TransportControl.Fit => ("\uE799", false),
            TransportControl.CompactOverlay => (Icons.CompactOverlay, false),
            TransportControl.FullScreen => ("\uE740", false),
            TransportControl.Quality => (Icons.Quality, false),
            TransportControl.Speed => (Icons.Speed, false),
            TransportControl.Share => (Icons.Share, false),
            TransportControl.Open => (Icons.Open, false),
            TransportControl.OpenFileLocation => (Icons.OpenFileLocation, false),
            TransportControl.Shuffle => (Icons.Shuffle, false),
            TransportControl.Customise => (Icons.Customise, false),
            TransportControl.Repeat => ("\uE8EE", false),
            _ => (Icons.Settings, false),
        };
        var note = control switch
        {
            TransportControl.Lyrics => Strings.Get("Controls_WhenMusic"),
            TransportControl.Tracks or TransportControl.Fit => Strings.Get("Controls_WhenVideo"),
            TransportControl.Quality => Strings.Get("Controls_WhenOnline"),
            TransportControl.Chapters => Strings.Get("Controls_WhenChapters"),
            TransportControl.Queue => Strings.Get("Controls_WhenQueue"),
            _ => "",
        };
        var font = isMedia ? (FontFamily)Application.Current.Resources["MediaPlayerIcons"] : new FontFamily("Segoe Fluent Icons");
        return new(control, glyph, font, Strings.Get($"Controls_Name_{control}"), note);
    }
}
