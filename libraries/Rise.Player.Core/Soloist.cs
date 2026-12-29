namespace Rise.App.Player;

/// <summary>How far Spotify's player without a browser is.</summary>
public enum SoloistStatus
{
    /// <summary>Spotify has none for this computer.</summary>
    Unsupported,
    Off,
    /// <summary>It has yet to say whether it is signed in.</summary>
    Starting,
    /// <summary>It waits to be picked in one of Spotify's apps.</summary>
    Pairing,
    Ready,
    /// <summary>The same, with librespot instead, which Spotify had no part in.</summary>
    Librespot,
    /// <summary>It does not run, although it should.</summary>
    Failed,
    /// <summary>Turned off, as Spotify gives librespot no songs with this account.</summary>
    Blocked,
}

/// <summary>A device of the listener's that Spotify can play on.</summary>
/// <param name="Kind">In lower case, such as smartphone, computer, speaker or tv.</param>
/// <param name="IsActive">Whether it is the one that plays, or would.</param>
/// <param name="IsHere">Whether it is this computer.</param>
/// <param name="Volume">From 0 to 100. Null for one whose volume can only be changed on itself, as iPhones are.</param>
public sealed record SpotifyDevice(string Id, string Name, string Kind, bool IsActive, bool IsHere, int? Volume);

/// <summary>A song that the listener put on from another of Spotify's apps.</summary>
/// <param name="IsElsewhere">It plays on another device, and is only shown and controlled here.</param>
public sealed record SentSong(StationSong Song, bool IsElsewhere);

/// <summary>Why Spotify's player without a browser could not be set up.</summary>
public enum SoloistProblem
{
    Unsupported,
    /// <summary>That is not what a key looks like.</summary>
    Key,
    Download,
    /// <summary>The program does not run on this computer.</summary>
    Run,
    /// <summary>The listener, or Spotify, did not approve of librespot.</summary>
    Refused,
    /// <summary>Spotify gives librespot no songs with this account.</summary>
    Blocked,
}

/// <summary>How far the listener's approval of librespot is.</summary>
public enum LibrespotApproval
{
    Waiting,
    Approved,
    Refused,
    /// <summary>Spotify gives librespot no songs with this account.</summary>
    Blocked,
}

/// <summary>
/// Spotify's page with the listener's own Soloist key: where it is, a script to run before it does anything, and one
/// whose result says what is on it.
/// </summary>
public sealed record SoloistKeyPage(string Url, string Script, string Look);

/// <summary>How far the way to the key is.</summary>
public enum SoloistKeyStage
{
    Loading,
    /// <summary>The listener has to do something on the page itself.</summary>
    Page,
    /// <summary><see cref="Action"/> accepts <see cref="Terms"/>, for when the listener does.</summary>
    DeveloperTerms,
    SpotifyTerms,
    /// <summary><see cref="Action"/> is to be run right now.</summary>
    Working,
    NeedsPremium,
    Ready,
}

/// <summary>What to do next on the way to the key.</summary>
public sealed record SoloistKeyStep(SoloistKeyStage Stage, SoloistTermsBlock[] Terms, string Action, string Key)
{
    // The key is a secret.
    public override string ToString() => Stage.ToString();
}

/// <summary>
/// A paragraph of Spotify's terms. <see cref="Heading"/> is 0 for one that is no heading, and <see cref="Id"/> is what
/// the links to a heading have after their <c>#</c>.
/// </summary>
public sealed record SoloistTermsBlock(int Heading, string Id, int Indent, string Marker, SoloistTermsPart[] Parts);

public sealed record SoloistTermsPart(string Text, bool IsBold, string? Link);
