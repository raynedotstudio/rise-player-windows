using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Rise.Lyrics;

/// <summary>
/// Loads the lyrics of one song at a time: its own first, then what the online services have. A song that is asked for
/// replaces the one before it, whose answers are then dropped.
/// </summary>
internal sealed class LyricsLoader(LyricsCore core)
{
    private readonly object sync = new();
    // Changes with every song, so that an answer for the last one is told apart.
    private object current = new();
    private LyricsState shown = LyricsState.Empty;

    internal string PlainText => State.Sheet.Text.Replace("\n", Environment.NewLine, StringComparison.Ordinal);

    internal int RowCount => State.Rows.Count;

    private LyricsState State
    {
        get
        {
            lock (sync) return shown;
        }
    }

    /// <summary>
    /// Loads a song, and tells <paramref name="show"/> what to show each time that changes. Never tells it anything once
    /// a newer song has been asked for, which shows its own.
    /// </summary>
    internal async Task LoadAsync(Song song, LyricsSettings settings, Action<LyricsState> show)
    {
        var load = new object();
        lock (sync)
        {
            current = load;
            shown = LyricsState.Empty;
        }

        void Show(LyricsState state)
        {
            lock (sync)
            {
                if (!ReferenceEquals(current, load)) return;
                shown = state;
                show(state);
            }
        }

        var (sheet, looksFurther) = await Try(() => core.ReadAsync(song, settings), new OwnLyrics(LyricsSheet.Empty, LooksFurther: false));
        if (looksFurther)
        {
            Show(LyricsState.Loading);
            sheet = await Try(async () => await core.FindAsync(song, settings) ?? LyricsSheet.Empty, LyricsSheet.Empty);
        }
        var state = new LyricsState(sheet);
        Show(state);

        // They are looked up after the lyrics, which must not wait for them.
        if (!settings.ShowCredits || sheet.Rows.Count == 0) return;
        var people = await Try(() => core.CreditsAsync(song, settings.InternetFallback), SongPeople.None);
        if (!people.IsEmpty) Show(state with { People = people });
    }

    // Lyrics are an extra: whatever goes wrong with one source, the panel shows what the others have.
    private static async Task<T> Try<T>(Func<Task<T>> work, T otherwise)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Lyrics lookup failed: {ex.Message}");
            return otherwise;
        }
    }
}
