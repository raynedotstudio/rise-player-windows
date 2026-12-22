using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Rise.Lyrics;

/// <summary>Reads who made a song from its own tags, which work offline and say what the owner of the file wants.</summary>
internal static class FileCredits
{
    // Tags only FLAC and Ogg files have, by the names their taggers use.
    private static readonly (string Field, CreditSection Section, string Role)[] XiphFields =
    [
        ("LYRICIST", CreditSection.Writers, "Lyricist"),
        ("WRITER", CreditSection.Writers, "Songwriter"),
        ("ARRANGER", CreditSection.Writers, "Arranger"),
        ("PRODUCER", CreditSection.Production, "Producer"),
        ("ENGINEER", CreditSection.Production, "Engineer"),
        ("MIXER", CreditSection.Production, "Mixing"),
    ];

    // The jobs an MP3's "involved people" list names.
    private static readonly Dictionary<string, (CreditSection Section, string Role)> InvolvedPeople = new(StringComparer.OrdinalIgnoreCase)
    {
        ["producer"] = (CreditSection.Production, "Producer"),
        ["engineer"] = (CreditSection.Production, "Engineer"),
        ["mix"] = (CreditSection.Production, "Mixing"),
        ["mixer"] = (CreditSection.Production, "Mixing"),
        ["arranger"] = (CreditSection.Writers, "Arranger"),
    };

    internal static SongCredits Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains("://", StringComparison.Ordinal) || !File.Exists(path)) return SongCredits.None;
        var entries = new List<CreditEntry>();
        void Add(CreditSection section, string role, params string?[]? names) =>
            entries.AddRange((names ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => new CreditEntry(section, name!.Trim(), role)));

        try
        {
            using var file = TagLib.File.Create(path);
            Add(CreditSection.Performers, "Performer", file.Tag.Performers);
            Add(CreditSection.Performers, "Conductor", file.Tag.Conductor);
            Add(CreditSection.Writers, "Composer", file.Tag.Composers);
            Add(CreditSection.Production, "Remixer", file.Tag.RemixedBy);

            if (file.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment comment)
                foreach (var (field, section, role) in XiphFields) Add(section, role, comment.GetField(field));

            if (file.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag id3)
            {
                Add(CreditSection.Writers, "Lyricist", TagLib.Id3v2.TextInformationFrame.Get(id3, "TEXT", false)?.Text);
                // Pairs of a job and who did it.
                foreach (var list in new[] { "TIPL", "IPLS" })
                {
                    var pairs = TagLib.Id3v2.TextInformationFrame.Get(id3, list, false)?.Text ?? [];
                    for (var i = 0; i + 1 < pairs.Length; i += 2)
                        if (InvolvedPeople.TryGetValue(pairs[i], out var job)) Add(job.Section, job.Role, pairs[i + 1]);
                }
            }
        }
        catch (Exception ex)
        {
            // TagLib throws many kinds of error on damaged files, none of which should stop the lyrics.
            Debug.WriteLine($"Could not read credits from '{path}': {ex.Message}");
        }
        return new SongCredits(entries, fromMusicBrainz: false);
    }
}
