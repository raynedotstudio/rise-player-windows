using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.Amm;

/// <summary>A value of a field, in the list of all of them.</summary>
public sealed class ValueRow(string? original, string text, int count)
{
    /// <summary>What the songs have. Null for one the user added.</summary>
    public string? Original => original;
    public string Text { get; set; } = text;

    /// <summary>How many songs have it.</summary>
    public int Count => count;

    /// <summary>Whether it also goes to the songs that do not have it.</summary>
    public bool IsForAll { get; set; } = original is null;
}

/// <summary>
/// The separate values of a field. They are in its text, except while the songs of an album differ: the text is then
/// empty, and what is done to each value is kept here until the album is saved.
/// </summary>
/// <param name="saved">The text as the file has it, whose lists are only separated by ";".</param>
/// <param name="isList">Whether a song can have several.</param>
/// <param name="mixed">What the songs have. Null when they have it alike.</param>
public sealed class PropertyValues(Func<string> get, Action<string> set, string saved, bool isList, IReadOnlyList<AlbumValue>? mixed = null, int songs = 1)
{
    private readonly List<ValueRow> shared = (mixed ?? []).Select(value => new ValueRow(value.Text, value.Text, value.Count)).ToList();
    private readonly List<ValueRow> typed = [];

    public event EventHandler? Changed;

    public bool IsList => isList;
    public int Songs => songs;

    /// <summary>Whether the rows are what different songs have, and not what is in the text.</summary>
    public bool IsMixed => mixed is not null && (!isList || get().Length == 0);

    public IReadOnlyList<ValueRow> Rows => IsMixed ? shared : typed;

    /// <summary>All the values, for an empty field.</summary>
    public string Summary => mixed is null ? "" : string.Join("; ", shared.Select(row => row.Text.Trim()).Where(text => text.Length > 0));

    /// <summary>Takes the values from the text, which may have been typed in since.</summary>
    public void Load()
    {
        typed.Clear();
        if (!IsMixed) typed.AddRange(Split(get()).Select(text => new ValueRow(null, text, songs)));
    }

    public void Rename(ValueRow row, string text)
    {
        if (row.Text == text) return;
        row.Text = text;
        Apply();
    }

    public void Remove(ValueRow row)
    {
        (IsMixed ? shared : typed).Remove(row);
        Apply();
    }

    public void Add(string text)
    {
        if (text.Trim() is not { Length: > 0 } value || Rows.Any(row => row.Text == value)) return;
        (IsMixed ? shared : typed).Add(new ValueRow(null, value, songs));
        Apply();
    }

    /// <summary>Gives a value to every song. Where a song has only one, it takes the place of the others.</summary>
    public void UseForAll(ValueRow row)
    {
        if (isList) row.IsForAll = true;
        else set(row.Text.Trim());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Apply()
    {
        if (!IsMixed) set(Join(typed.Select(row => row.Text.Trim()).Where(text => text.Length > 0).ToArray()));
        // One that was chosen for all songs would hide what is changed here.
        else if (get().Length > 0) set("");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What to do with the values of the songs. Null when nothing, or when the text replaces them.</summary>
    public ValueChange? Change
    {
        get
        {
            if (mixed is null || get().Length > 0) return null;
            var replace = mixed
                .Select(value => new ValueReplace(value.Text, shared.FirstOrDefault(row => row.Original == value.Text)?.Text.Trim() ?? ""))
                .Where(value => value.From != value.To).ToArray();
            var add = shared.Where(row => row.IsForAll).Select(row => row.Text.Trim()).Where(text => text.Length > 0).ToArray();
            return replace.Length == 0 && add.Length == 0 ? null : new ValueChange(replace, add);
        }
    }

    private string[] Split(string text) =>
        text.Split(text == saved || text.Contains(';') ? ';' : ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // A comma separates too when there is nothing else, so a name with one in it needs a ";".
    private static string Join(string[] values) =>
        values is [var only] && only.Contains(',') && !only.Contains(';') ? only + ";" : string.Join("; ", values);
}
