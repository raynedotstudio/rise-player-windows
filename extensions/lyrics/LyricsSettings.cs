namespace Rise.Lyrics;

/// <summary>
/// The lyric preferences, which <c>rise-player-core/rise-core/src/lyrics/settings.rs</c> keeps in the extension's data folder. It has
/// what is usual, and what they can be.
/// </summary>
/// <param name="FontFamily">Blank for the player's own.</param>
/// <param name="Weight">The number of <paramref name="FontWeight"/>.</param>
internal sealed record LyricsSettings(
    bool InternetFallback, bool InternetUntimed, bool Unison, bool Lrcmux, bool Lrclib, bool Embed,
    string FontFamily, double FontSize, string FontWeight, ushort Weight, string TextAlignment, double LineSpacing,
    bool WordSync, bool FadeInactiveLines, bool ShowCredits, int SyncOffsetMs);

/// <param name="LooksAgain">Whether the change is about which lyrics there are, and not only how they look.</param>
internal sealed record LyricsSettingsChange(LyricsSettings Settings, bool LooksAgain);

/// <summary>What comes with a song, and whether to look further for it.</summary>
internal sealed record OwnLyrics(LyricsSheet Sheet, bool LooksFurther);
