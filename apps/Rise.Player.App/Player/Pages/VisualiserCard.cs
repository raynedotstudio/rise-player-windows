using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>A visualiser to choose, or to download first.</summary>
public sealed partial class VisualiserCard : ObservableObject
{
    // A card that is only scrolled past needs no picture.
    private static readonly TimeSpan Settles = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan Rests = TimeSpan.FromMilliseconds(60);
    // One of Magnetosphere's styles that looks good, for the card of all of them.
    private const int UsualStyle = 13;

    private readonly AudioVisualisation effect;
    private CancellationTokenSource? showing;

    /// <summary>Whether the cards are moving. Drawing and downloading wait until they rest.</summary>
    internal static bool IsScrolling { get; set; }

    internal VisualiserCard(AudioVisualisation effect, string title)
    {
        this.effect = effect;
        (Id, Title, Author) = (effect.ToString(), title, "");
        IsInstalled = true;
    }

    internal VisualiserCard(string id, string fileName, OnlineVisualiser? online = null)
    {
        effect = AudioVisualisation.Custom;
        (Id, Online) = (id, online);
        // Their files are called "who made it - what it is".
        var name = Path.HasExtension(fileName) ? Path.GetFileNameWithoutExtension(fileName) : fileName;
        var split = name.IndexOf(" - ", StringComparison.Ordinal);
        (Author, Title) = split > 0 ? (name[..split].Trim(), name[(split + 3)..].Trim()) : ("", name.Trim());
        if (Title.Length == 0) Title = name;
        IsInstalled = online is null;
    }

    /// <summary>One of Magnetosphere's styles, or another with each song when there is none.</summary>
    internal VisualiserCard(int? style)
    {
        effect = AudioVisualisation.Custom;
        IsStyle = true;
        Style = style;
        (Id, Author) = (VisualiserTweaks.Magnetosphere, "");
        Title = style is { } number ? Strings.Format("Visualiser_Style", number + 1) : Strings.Get("Visualiser_StyleEachSong");
        IsInstalled = true;
    }

    /// <summary>The effect's name, or the id of the preset.</summary>
    public string Id { get; }

    public string Title { get; }

    public string Author { get; }

    public string FullName => Author.Length > 0 ? $"{Title}\n{Author}" : Title;

    public string Glyph => IsStyle && Style is null ? "\uE8B1"
        : effect == AudioVisualisation.ArtistImages ? "\uE77B"
        : effect == AudioVisualisation.SpotifyCanvas ? "\uE714"
        : "\uEDA8";

    /// <summary>Where the picture comes from when it is not one that is drawn.</summary>
    internal Func<Task<ImageSource?>>? PictureSource { get; init; }

    /// <summary>Has the picture from the start, as the card it takes the place of had it.</summary>
    internal void Take(ImageSource? picture) => Picture ??= picture;

    /// <summary>Whether this is a style of a visualiser rather than one of its own.</summary>
    internal bool IsStyle { get; }

    internal int? Style { get; }

    public bool IsPreset => effect == AudioVisualisation.Custom;

    internal OnlineVisualiser? Online { get; }

    [ObservableProperty]
    public partial ImageSource? Picture { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial bool IsChosen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload), nameof(HasTool), nameof(HasSettings), nameof(ToolGlyph), nameof(ToolName), nameof(Status))]
    public partial bool IsInstalled { get; set; }

    /// <summary>Whether it is being downloaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload), nameof(HasTool), nameof(Status))]
    public partial bool IsBusy { get; set; }

    public bool CanDownload => !IsInstalled && !IsBusy;

    public bool CanDelete => IsInstalled && IsPreset && Id != VisualiserTweaks.Magnetosphere;

    // One button does for both, as there is only ever one of them.
    public bool HasTool => CanDownload || CanDelete && !IsBusy;

    /// <summary>Whether something about it can be changed.</summary>
    public bool HasSettings => IsInstalled && !IsStyle && VisualiserTweaks.For(Id).Count > 0;

    public string SettingsName => Strings.Format("Visualiser_Tweaks", Title);

    public string ToolGlyph => IsInstalled ? "\uE74D" : "\uE896";

    public string ToolName => Strings.Get(IsInstalled ? "Visualiser_Delete" : "Visualiser_Download");

    /// <summary>What a screen reader adds to the name.</summary>
    public string Status =>
        IsBusy ? Strings.Get("Visualiser_Status_Downloading")
        : IsChosen ? Strings.Get("Visualiser_Status_Chosen")
        : IsInstalled ? "" : Strings.Get("Visualiser_Status_Online");

    /// <summary>It can be seen, so its picture is needed.</summary>
    internal async void Show()
    {
        if (showing is not null || Picture is not null || IsStyle && Style is null) return;
        var started = showing = new CancellationTokenSource();
        var token = started.Token;
        try
        {
            await Task.Delay(Settles, token);
            if (PictureSource is { } source)
            {
                if (await source() is { } own && !token.IsCancellationRequested) Picture = own;
                return;
            }
            // Neither looking for files nor working out their names holds up the scrolling.
            var path = await Task.Run(() => VisualiserLibrary.KeptPicture(PictureName()), token);
            if (path is null)
            {
                while (IsScrolling) await Task.Delay(Rests, token);
                path = await Task.Run(() => DrawAsync(token), token);
            }
            if (path is not null && !token.IsCancellationRequested) Picture = new BitmapImage { DecodePixelWidth = 320, UriSource = new Uri(path) };
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // It keeps its symbol.
            AppLog.Append("visualiser.log", $"There is no picture of '{Id}': {ex.Message}");
        }
        finally
        {
            if (showing == started) showing = null;
            started.Dispose();
        }
    }

    private string PictureName() =>
        !IsPreset ? VisualiserLibrary.PictureName(effect)
        : Online is { } online ? VisualiserLibrary.PictureName(online)
        : Id == VisualiserTweaks.Magnetosphere ? VisualiserLibrary.PictureName(Style ?? UsualStyle)
        : VisualiserLibrary.PictureName(Id);

    private Task<string?> DrawAsync(CancellationToken token) =>
        !IsPreset ? VisualiserLibrary.DrawAsync(effect, token)
        : Online is { } online ? VisualiserLibrary.DrawAsync(online, token)
        : Id == VisualiserTweaks.Magnetosphere ? VisualiserLibrary.DrawAsync(Style ?? UsualStyle, token)
        : VisualiserLibrary.DrawAsync(Id, token);

    /// <summary>It has gone out of sight.</summary>
    internal void Hide()
    {
        showing?.Cancel();
        showing = null;
        Picture = null;
    }

    public override string ToString() => Title;
}
