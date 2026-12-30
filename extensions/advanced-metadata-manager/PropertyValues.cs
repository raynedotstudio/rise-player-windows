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
/// <param name="core">Takes the values out of the text, and puts them back.</param>
/// <param name="saved">The text as the file has it.</param>
/// <param name="isList">Whether a song can have several.</param>
/// <param name="mixed">What the songs have. Null when they have it alike.</param>
public sealed class PropertyValues(TagCore core, Func<string> get, Action<string> set, string saved, bool isList, IReadOnlyList<AlbumValue>? mixed = null, int songs = 1)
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
        if (!IsMixed) typed.AddRange(core.ValuesIn(get(), saved).Select(text => new ValueRow(null, text, songs)));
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
        if (!IsMixed) set(core.TextOf(typed.Select(row => row.Text)));
        // One that was chosen for all songs would hide what is changed here.
        else if (get().Length > 0) set("");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What to do with the values of the songs. Null when nothing, or when the text replaces them.</summary>
    public ValueChange? Change => mixed is null || get().Length > 0
        ? null
        : core.ChangeOf(mixed.Select(value => value.Text), shared.Select(row => new TypedValue(row.Original, row.Text, row.IsForAll)));
}
