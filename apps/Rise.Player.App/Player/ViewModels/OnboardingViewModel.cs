using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;
using Rise.Library;
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using Windows.UI;

namespace Rise.App.Player.ViewModels;

// Drives first-run setup. Every choice is saved as it is made, so Finish only records that setup is done.
internal sealed partial class OnboardingViewModel : ObservableObject
{
    // How many pages follow the greeting.
    public const int PageCount = 6;
    public const int OnlineStep = 5;
    public const int DefaultPlayerStep = 6;

    private const int CustomAccentIndex = 3;

    // In the order their lists show them.
    private static readonly string[] AccentModes =
        [PlayerSettingsStore.AccentColourAdaptive, PlayerSettingsStore.AccentColourAlbumArt, PlayerSettingsStore.AccentColourSystem];
    private static readonly string[] Materials = ["Tabbed", "Mica", "Acrylic"];

    private readonly PlayerViewModel player;
    private readonly IUiDispatcher dispatcher;
    private readonly PlayerSettingsStore settings = PlayerSettingsStore.Instance;
    private readonly bool loading = true;
    private bool finished;

    public OnboardingViewModel(PlayerViewModel player, IUiDispatcher dispatcher)
    {
        this.player = player;
        this.dispatcher = dispatcher;
        ThemeIndex = (int)settings.Theme;
        var accent = Array.IndexOf(AccentModes, settings.AccentColour);
        CustomAccent = SubtitleStyling.ParseColour(accent < 0 ? settings.AccentColour : PlayerSettingsStore.DefaultCustomColour);
        AccentIndex = accent < 0 ? CustomAccentIndex : accent;
        MaterialIndex = Array.IndexOf(Materials, settings.HubMaterial);
        ArtistInfo = settings.InternetArtistArt;
        loading = false;
        LibraryStatus = DescribeLibrary();
        LibraryFolders.CollectionChanged += OnLibraryFoldersChanged;
        player.LibraryIndexer.IndexingStarted += OnIndexingChanged;
        player.LibraryIndexer.IndexingFinished += OnIndexingChanged;
        player.LibraryIndexer.IndexChanged += OnIndexingChanged;
        // Scanning starts now, so the library is ready or on its way by the time setup is done.
        player.Run(player.EnsureLibraryIndexAsync);
    }

    public ObservableCollection<LibraryFolderItem> LibraryFolders => player.LibraryFolders;

    public IAsyncRelayCommand AddFolderCommand => player.AddFolderCommand;

    public IAsyncRelayCommand<LibraryFolderItem?> RemoveFolderCommand => player.RemoveFolderCommand;

    // What the folders hold so far.
    [ObservableProperty]
    public partial string LibraryStatus { get; private set; }

    // 0 is the greeting, which has no page dot and no Back or Next.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageIndex))]
    [NotifyPropertyChangedFor(nameof(NextLabel))]
    public partial int StepIndex { get; set; }

    // The dot for the page shown.
    public int PageIndex
    {
        get => Math.Max(0, StepIndex - 1);
        set
        {
            if (StepIndex > 0 && value >= 0) StepIndex = value + 1;
        }
    }

    public string NextLabel => Strings.Get(StepIndex == PageCount ? "Welcome_Done.Text" : "Welcome_Next.Text");

    // In the order of ElementTheme: system, light, dark.
    [ObservableProperty]
    public partial int ThemeIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomAccent))]
    public partial int AccentIndex { get; set; }

    public bool IsCustomAccent => AccentIndex == CustomAccentIndex;

    [ObservableProperty]
    public partial Color CustomAccent { get; set; }

    [ObservableProperty]
    public partial int MaterialIndex { get; set; }

    // Artist pictures are the main switch for artist and album info, so this one covers them all.
    [ObservableProperty]
    public partial bool ArtistInfo { get; set; }

    // Raised once, when setup is finished or skipped.
    public event EventHandler? Finished;

    // A list has nothing selected for a moment while it loads, which is not a choice.
    partial void OnThemeIndexChanged(int value)
    {
        if (loading || value < 0) return;
        settings.Theme = (ElementTheme)value;
    }

    partial void OnAccentIndexChanged(int value)
    {
        if (loading || value < 0) return;
        settings.AccentColour = value == CustomAccentIndex ? ToHex(CustomAccent) : AccentModes[value];
    }

    partial void OnCustomAccentChanged(Color value)
    {
        if (!loading && IsCustomAccent) settings.AccentColour = ToHex(value);
    }

    partial void OnMaterialIndexChanged(int value)
    {
        if (loading || value < 0) return;
        settings.HubMaterial = Materials[value];
    }

    partial void OnArtistInfoChanged(bool value)
    {
        if (!loading) settings.InternetArtistArt = value;
    }

    private static string ToHex(Color colour) => $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";

    private void OnLibraryFoldersChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        LibraryStatus = DescribeLibrary();

    // Comes on the thread that scans.
    private void OnIndexingChanged(object? sender, EventArgs e) =>
        dispatcher.Enqueue(() => LibraryStatus = DescribeLibrary());

    private string DescribeLibrary()
    {
        if (LibraryFolders.Count == 0) return Strings.Get("Welcome_NoFolders.Text");
        var indexer = player.LibraryIndexer;
        if (indexer.IsIndexing || indexer.LastIndexed is null) return Strings.Get("Welcome_Scanning.Text");
        var items = indexer.Items;
        var videos = items.Count(LibraryHubRules.IsVideo);
        return LibraryFolderHelper.GetMediaSummary(items.Count - videos, videos);
    }

    [RelayCommand]
    private void Next()
    {
        if (StepIndex == PageCount) Finish();
        else StepIndex++;
    }

    [RelayCommand]
    private void Back()
    {
        if (StepIndex > 0) StepIndex--;
    }

    [RelayCommand]
    private void Finish()
    {
        if (finished) return;
        finished = true;
        LibraryFolders.CollectionChanged -= OnLibraryFoldersChanged;
        player.LibraryIndexer.IndexingStarted -= OnIndexingChanged;
        player.LibraryIndexer.IndexingFinished -= OnIndexingChanged;
        player.LibraryIndexer.IndexChanged -= OnIndexingChanged;
        settings.HasSeenWelcome = true;
        Finished?.Invoke(this, EventArgs.Empty);
    }
}
