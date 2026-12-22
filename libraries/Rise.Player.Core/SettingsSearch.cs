using System.Globalization;
using System.Text;

namespace Rise.App.Player;

/// <summary>What the settings search knows about one setting.</summary>
/// <param name="Title">Its name on the page.</param>
/// <param name="Details">Its description, and the choices it offers.</param>
/// <param name="Section">The headings it is under.</param>
public sealed record SettingsSearchEntry(string Title, string Details = "", string Section = "");

/// <summary>
/// Finds settings from inexact words: misspelt, half typed, run together, in any order, or another word for the same
/// thing ("dark mode" finds Theme).
/// </summary>
public static class SettingsSearch
{
    // Below this the words have too little in common to be what was meant.
    private const double LowestScore = 0.5;

    private const double DetailsWeight = 0.72;
    private const double SectionWeight = 0.55;
    // Another word for it is nearly as good as the word itself.
    private const double SynonymWeight = 0.9;

    // Each row is one idea in the words people use for it. Any of them finds settings that use another.
    private static readonly string[][] Synonyms =
    {
        ["theme", "dark", "light", "night", "appearance", "colour", "color", "mode", "look", "tema", "oscuro", "claro"],
        ["background", "backdrop", "mica", "acrylic", "glass", "transparent", "transparency", "blur", "glaze", "tint", "fondo"],
        ["subtitle", "subtitles", "caption", "captions", "cc", "subs", "subtitulos"],
        ["lyrics", "words", "karaoke", "letra", "letras"],
        ["equaliser", "equalizer", "eq", "bass", "treble", "sound", "profile", "sonido", "ecualizador"],
        ["volume", "loud", "louder", "loudness", "boost", "gain", "volumen"],
        ["device", "output", "speaker", "speakers", "headphones", "headset", "dispositivo", "altavoces"],
        ["device", "devices", "ipod", "iphone", "ipad", "phone", "usb", "dispositivos"],
        ["crossfade", "gapless", "fade", "blend", "transition", "mix"],
        ["resume", "continue", "remember", "position", "history", "bookmark", "reanudar"],
        ["recent", "recently", "history", "last", "recientes"],
        ["library", "folder", "folders", "location", "locations", "music", "scan", "biblioteca", "carpetas"],
        ["streaming", "stream", "online", "internet", "apple", "spotify", "youtube", "service", "account", "login", "signin", "sign"],
        ["quality", "bitrate", "resolution", "hd", "4k", "calidad"],
        ["sidebar", "menu", "navigation", "pane", "items", "barra"],
        ["extension", "extensions", "plugin", "plugins", "addon", "addons", "extensiones"],
        ["notification", "notifications", "notice", "message", "popup", "toast", "alert", "avisos"],
        ["cd", "disc", "rip", "ripping", "import", "disco"],
        ["font", "text", "size", "typeface", "fuente"],
        ["visualiser", "visualizer", "visualisation", "visualization", "bars", "spectrum", "wave", "visualizador"],
        ["cache", "storage", "space", "disk", "clear", "memory"],
        ["default", "open", "associations", "defaults", "predeterminado"],
        ["button", "buttons", "controls", "transport", "layout", "botones", "controles"],
        ["window", "resize", "fullscreen", "size", "ventana"],
        ["about", "version", "credits", "licence", "license", "github", "acerca"],
        ["update", "updates", "upgrade", "actualizar"],
        ["language", "locale", "idioma"],
        ["shuffle", "repeat", "queue", "smart", "autoplay", "cola"],
        ["artwork", "cover", "covers", "art", "picture", "thumbnail", "thumbnails", "image", "caratula"],
    };

    // Words that say nothing about which setting is wanted.
    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "of", "to", "for", "in", "on", "and", "or", "my", "how", "do", "i", "change", "set", "setting",
        "settings", "turn", "enable", "disable", "off", "with", "is", "it", "el", "la", "los", "las", "de", "en", "y"
    };

    /// <summary>The places in <paramref name="entries"/> of the settings that match, best first; empty when nothing does.</summary>
    public static IReadOnlyList<int> Find(string query, IReadOnlyList<SettingsSearchEntry> entries, int limit = 8)
    {
        var words = Words(query);
        // A search made only of filler ("on") is still a search.
        var wanted = words.Where(word => !Filler.Contains(word)).ToArray();
        if (wanted.Length == 0) wanted = words;
        if (wanted.Length == 0) return Array.Empty<int>();
        var joined = string.Concat(wanted);

        return entries
            .Select((entry, index) => (Index: index, Score: Score(wanted, joined, entry)))
            .Where(match => match.Score >= LowestScore)
            .OrderByDescending(match => match.Score)
            .ThenBy(match => entries[match.Index].Title.Length)
            .ThenBy(match => match.Index)
            .Take(limit)
            .Select(match => match.Index)
            .ToArray();
    }

    private static double Score(string[] wanted, string joined, SettingsSearchEntry entry)
    {
        var title = Words(entry.Title);
        var details = Words(entry.Details);
        var section = Words(entry.Section);

        var total = 0.0;
        foreach (var word in wanted)
        {
            var best = Best(word, title);
            if (best < 1) best = Math.Max(best, DetailsWeight * Best(word, details));
            if (best < 1) best = Math.Max(best, SectionWeight * Best(word, section));
            if (best < SynonymWeight) best = Math.Max(best, SynonymWeight * BestSynonym(word, title, details));
            total += best;
        }
        var score = total / wanted.Length;

        // The words can be run together, or split where the setting's are not: "crossfade" and "cross fade".
        var squashed = string.Concat(title);
        if (joined.Length >= 3 && squashed.Length > 0) score = Math.Max(score, Alike(joined, squashed));
        return score;
    }

    private static double Best(string word, string[] candidates)
    {
        var best = 0.0;
        foreach (var candidate in candidates) best = Math.Max(best, Alike(word, candidate));
        return best;
    }

    private static double BestSynonym(string word, string[] title, string[] details)
    {
        var best = 0.0;
        foreach (var group in Synonyms)
        {
            // Close enough to one of the group's words, so a misspelt synonym works too.
            var closeness = Best(word, group);
            if (closeness < 0.75) continue;
            foreach (var other in group)
            {
                best = Math.Max(best, closeness * ExactOrStart(other, title));
                best = Math.Max(best, closeness * DetailsWeight * ExactOrStart(other, details));
            }
        }
        return best;
    }

    // Synonyms are matched strictly, or two guesses in a row would find anything.
    private static double ExactOrStart(string word, string[] candidates) =>
        candidates.Any(candidate => candidate == word || (word.Length >= 4 && candidate.StartsWith(word, StringComparison.Ordinal))) ? 1 : 0;

    /// <summary>How alike two words are, from 0 to 1. The first may be only the beginning of the second.</summary>
    internal static double Alike(string typed, string word)
    {
        if (typed == word) return 1;
        if (word.StartsWith(typed, StringComparison.Ordinal)) return 0.9 + (0.09 * typed.Length / word.Length);
        if (typed.Length >= 4 && word.Length >= 4 && typed.StartsWith(word, StringComparison.Ordinal)) return 0.85;
        if (typed.Length >= 3 && word.Contains(typed, StringComparison.Ordinal)) return 0.8;
        if (typed.Length < 3 || word.Length < 3) return 0;

        // One slip in a short word, more in a longer one.
        var allowed = typed.Length switch { <= 4 => 1, <= 7 => 2, _ => 3 };
        var edits = Edits(typed, word);
        // A slip in a word not yet finished is judged against as much of the word as has been typed.
        if (word.Length > typed.Length) edits = Math.Min(edits, Edits(typed, word[..typed.Length]) + 0.5);
        if (edits <= allowed) return 0.88 - (0.55 * edits / Math.Max(typed.Length, 4));

        // Letters left out: "thmbnls" for thumbnails.
        return typed.Length >= 4 && typed[0] == word[0] && typed.Length * 2 >= word.Length && IsSubsequence(typed, word) ? 0.62 : 0;
    }

    private static bool IsSubsequence(string letters, string word)
    {
        var next = 0;
        foreach (var letter in word)
            if (next < letters.Length && letters[next] == letter) next++;
        return next == letters.Length;
    }

    // Letters to change, add or remove to turn one word into the other. Two swapped neighbours count as one slip.
    private static double Edits(string a, string b)
    {
        var rows = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) rows[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) rows[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                rows[i, j] = Math.Min(Math.Min(rows[i - 1, j] + 1, rows[i, j - 1] + 1), rows[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    rows[i, j] = Math.Min(rows[i, j], rows[i - 2, j - 2] + 1);
            }
        }
        return rows[a.Length, b.Length];
    }

    // Lower case, without accents or punctuation.
    private static string[] Words(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) == UnicodeCategory.NonSpacingMark || letter is '\'' or '’') continue;
            plain.Append(char.IsLetterOrDigit(letter) ? char.ToLowerInvariant(letter) : ' ');
        }
        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
