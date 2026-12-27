using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>A language to choose. The code is blank for one that is not known.</summary>
public sealed record SubtitleLanguage(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A file of subtitles that goes into the video when it is saved.</summary>
public sealed class AddedSubtitles(string path, SubtitleFile file)
{
    public string Path => path;
    public int Count => file.Count;
    public string Language { get; set; } = file.Language;
    public bool IsForced { get; set; } = file.IsForced;
}

/// <summary>The subtitles of a video, and what is to be put in or taken out when it is saved.</summary>
public sealed partial class SubtitlesViewModel(string path, AmmHostServices host) : ObservableObject
{
    private readonly HashSet<ulong> removed = [];
    private readonly List<AddedSubtitles> added = [];

    /// <summary>The list has changed.</summary>
    public event EventHandler? Changed;

    public bool CanEdit { get; private set; }
    public IReadOnlyList<SubtitleTrack> Tracks { get; private set; } = [];
    public IReadOnlyList<AddedSubtitles> Added => added;
    public IReadOnlyList<SubtitleLanguage> Languages { get; private set; } = [];
    public string Problem { get; private set; } = "";

    public async Task LoadAsync()
    {
        if (await host.Tags.ReadSubtitlesAsync(path) is not { } found) return;
        CanEdit = found.CanEdit;
        Tracks = found.Tracks;
    }

    public bool IsRemoved(SubtitleTrack track) => removed.Contains(track.Id);

    public void Toggle(SubtitleTrack track)
    {
        if (!removed.Remove(track.Id)) removed.Add(track.Id);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(AddedSubtitles subtitles)
    {
        added.Remove(subtitles);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task AddAsync()
    {
        if (await host.PickSubtitlesAsync() is not { } picked) return;
        await AddFileAsync(picked);
    }

    internal async Task AddFileAsync(string picked)
    {
        if (Languages.Count == 0)
        {
            var known = (await host.Tags.ReadLanguagesAsync()).Select(code => new SubtitleLanguage(code, MediaText.Language(code)));
            Languages = known.OrderBy(language => language.Name, StringComparer.CurrentCulture)
                .Prepend(new SubtitleLanguage("", ResourceStrings.Get("Subtitles_No_Language"))).ToArray();
        }
        var file = await host.Tags.CheckSubtitlesAsync(picked);
        Problem = file is null ? ResourceStrings.Format("Subtitles_None_Found", Path.GetFileName(picked)) : "";
        if (file is not null && !added.Any(other => string.Equals(other.Path, picked, StringComparison.OrdinalIgnoreCase)))
            added.Add(new AddedSubtitles(picked, file));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What to do when the video is saved. Null when nothing.</summary>
    public SubtitleEdit? Edit => removed.Count == 0 && added.Count == 0
        ? null
        : new SubtitleEdit(removed.ToArray(), added.Select(file => new NewSubtitles(file.Path, file.Language, "", file.IsForced)).ToArray());
}
