using System;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Rise.Library.Native;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public enum GlowKind { Off, Steady, Beat }

/// <summary>How the listener wants the app to look, kept at hand because lists ask for it with every row.</summary>
public sealed class Look : INotifyPropertyChanged
{
    private const string KeyStart = "Look.";
    // Never less than half of the largest artist picture.
    private const double Circle = 99;

    public static Look Current { get; } = new();

    private Look()
    {
        Read();
        PlayerSettingsStore.Instance.Changed += key =>
        {
            if (!key.StartsWith(KeyStart, StringComparison.Ordinal) && key != SettingKey.HubWindowGlazeEnabled) return;
            Read();
            // No name means that any of them may have changed.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Animations { get; private set; }
    public CornerRadius CoverCorners { get; private set; }
    public CornerRadius ArtistCorners { get; private set; }
    public bool ArtistsAreRound { get; private set; }
    public CornerRadius RowCoverCorners { get; private set; }
    /// <summary>For the cover at the top of an album's or playlist's page.</summary>
    public CornerRadius PageCoverCorners { get; private set; }
    public double PlayingCorners { get; private set; }
    /// <summary>The least height of a song's row, or null for the list's own.</summary>
    public double? RowHeight { get; private set; }
    public bool ShadeRows { get; private set; }
    public bool RowCovers { get; private set; }
    public bool RowArtist { get; private set; }
    public bool RowAlbum { get; private set; }
    public bool RowGenre { get; private set; }
    public bool RowYear { get; private set; }
    public bool RowLength { get; private set; }
    public bool ServiceLogos { get; private set; }
    public bool BarIsFullWidth { get; private set; }
    public double PlayingCoverScale { get; private set; }
    /// <summary>Where the song's details go, or null to go by the room there is.</summary>
    public MusicInfoPlacement? PlayingDetails { get; private set; }
    public bool PlayingArtist { get; private set; }
    public bool PlayingAlbum { get; private set; }
    public GlowKind Glow { get; private set; }
    public bool ShrinkWhenPaused { get; private set; }
    public double SeekBarHeight { get; private set; }
    public bool ActionSymbols { get; private set; }

    // What takes its colour from artwork. None of it does with colour tinting off.
    public TintTone Tone { get; private set; }
    /// <summary>The window, on the pages that have a colour of their own.</summary>
    public bool WindowTint { get; private set; }
    public bool AlbumTint { get; private set; }
    public bool ArtistTint { get; private set; }
    public bool PlaylistTint { get; private set; }
    /// <summary>The artwork behind the top of a page.</summary>
    public bool HeaderArt { get; private set; }
    public bool BarTint { get; private set; }
    public bool VideoTint { get; private set; }
    public bool PlayingTint { get; private set; }
    /// <summary>The queue and lyrics.</summary>
    public bool SidebarTint { get; private set; }
    public bool PopOutTint { get; private set; }

    private void Read()
    {
        var store = PlayerSettingsStore.Instance;
        Animations = store.IsOn(SettingKey.LookAnimations);
        var corners = store.Choice(SettingKey.LookCoverCorners);
        CoverCorners = new CornerRadius(corners switch { "Square" => 0, "Round" => 8, "Rounder" => 16, _ => 4 });
        PageCoverCorners = new CornerRadius(corners switch { "Square" => 0, "Round" => 14, "Rounder" => 24, _ => 8 });
        PlayingCorners = corners switch { "Square" => 0, "Round" => 18, "Rounder" => 32, _ => 10 };
        RowCoverCorners = new CornerRadius(corners == "Square" ? 0 : 8);
        ArtistsAreRound = store.Choice(SettingKey.LookArtistShape) != "Square";
        ArtistCorners = ArtistsAreRound ? new CornerRadius(Circle) : CoverCorners;
        RowHeight = store.Choice(SettingKey.LookRowHeight) switch { "Compact" => 36, "Roomy" => 60, _ => null };
        ShadeRows = store.IsOn(SettingKey.LookShadeRows);
        RowCovers = store.IsOn(SettingKey.LookRowCovers);
        RowArtist = store.IsOn(SettingKey.LookRowArtist);
        RowAlbum = store.IsOn(SettingKey.LookRowAlbum);
        RowGenre = store.IsOn(SettingKey.LookRowGenre);
        RowYear = store.IsOn(SettingKey.LookRowYear);
        RowLength = store.IsOn(SettingKey.LookRowLength);
        ServiceLogos = store.IsOn(SettingKey.LookServiceLogos);
        BarIsFullWidth = store.Choice(SettingKey.LookBarWidth) == "Full";
        PlayingCoverScale = store.Choice(SettingKey.LookPlayingCover) switch { "Small" => 0.75, "Large" => 1.5, _ => 1 };
        PlayingDetails = Enum.TryParse<MusicInfoPlacement>(store.Choice(SettingKey.LookPlayingDetails), out var place) ? place : null;
        PlayingArtist = store.IsOn(SettingKey.LookPlayingArtist);
        PlayingAlbum = store.IsOn(SettingKey.LookPlayingAlbum);
        Glow = Enum.Parse<GlowKind>(store.Choice(SettingKey.LookGlow));
        ShrinkWhenPaused = store.IsOn(SettingKey.LookShrinkWhenPaused);
        SeekBarHeight = store.Choice(SettingKey.LookSeekBar) switch { "Thin" => 2, "Thick" => 8, _ => 4 };
        ActionSymbols = store.IsOn(SettingKey.LookActionSymbols);

        Tone = Enum.Parse<TintTone>(store.Choice(SettingKey.LookTintColour));
        HeaderArt = store.IsOn(SettingKey.LookHeaderArt);
        var tints = store.IsOn(SettingKey.LookTint);
        WindowTint = tints && store.IsOn(SettingKey.HubWindowGlazeEnabled);
        AlbumTint = tints && store.IsOn(SettingKey.LookAlbumTint);
        ArtistTint = tints && store.IsOn(SettingKey.LookArtistTint);
        PlaylistTint = tints && store.IsOn(SettingKey.LookPlaylistTint);
        BarTint = tints && store.IsOn(SettingKey.LookBarTint);
        VideoTint = tints && store.IsOn(SettingKey.LookVideoTint);
        PlayingTint = tints && store.IsOn(SettingKey.LookPlayingTint);
        SidebarTint = tints && store.IsOn(SettingKey.LookSidebarTint);
        PopOutTint = tints && store.IsOn(SettingKey.LookPopOutTint);
    }
}
