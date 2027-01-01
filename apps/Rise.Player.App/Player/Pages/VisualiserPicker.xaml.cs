using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

/// <summary>
/// The visualisers as cards with a picture of each: those that are built in, those that were downloaded, and those that
/// can be. The first two have a button for what can be changed about them.
/// </summary>
public sealed partial class VisualiserPicker : UserControl
{
    private static readonly AudioVisualisation[] Effects =
    [
        AudioVisualisation.ArtistImages, AudioVisualisation.SpotifyCanvas, AudioVisualisation.Bars, AudioVisualisation.Ambience,
        AudioVisualisation.Plenoptic,
    ];

    // The thousands of cards to download wait until the dialog has opened.
    private static readonly TimeSpan DialogOpens = TimeSpan.FromMilliseconds(250);

    private readonly DispatcherQueueTimer searchDelay;
    private readonly Dictionary<string, VisualiserCard> onlineCards = new(StringComparer.Ordinal);
    private VisualiserCard[] builtIn = [];
    private readonly ObservableCollection<VisualiserCard> downloaded = [];
    private ObservableCollection<VisualiserCard> online = [];
    private PresetCatalogue? catalogue;
    // In the order they are shown, as positions in the catalogue.
    private int[] shuffled = [];
    private VisualiserCard[] styles = [];
    private ScrollViewer? scroller;
    private string? tweaked;
    private bool isFilling;

    public VisualiserPicker()
    {
        InitializeComponent();
        Downloaded.ItemsSource = downloaded;
        searchDelay = DispatcherQueue.CreateTimer();
        searchDelay.Interval = TimeSpan.FromMilliseconds(250);
        searchDelay.IsRepeating = false;
        searchDelay.OnTick(this, static picker => picker.ShowOnline());
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += OnPlayerChanged;
            scroller = this.FindAscendant<ScrollViewer>();
            if (scroller is not null) scroller.ViewChanged += OnScrolled;
            Sync();
            Run(ShowCatalogueAsync);
        };
        Unloaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnPlayerChanged;
            if (scroller is not null) scroller.ViewChanged -= OnScrolled;
            scroller = null;
            VisualiserCard.IsScrolling = false;
            searchDelay.Stop();
            Online.ItemsSource = null;
            online = [];
            onlineCards.Clear();
            Flights.Children.Clear();
            flying = null;
        };
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    private static void OnScrolled(object? sender, ScrollViewerViewChangedEventArgs e) => VisualiserCard.IsScrolling = e.IsIntermediate;

    // What is drawn now, by the id of its card.
    private string? Chosen => ViewModel.Visualisation == AudioVisualisation.Custom ? ViewModel.CurrentVisualiserPreset : ViewModel.Visualisation.ToString();

    /// <summary>Looks at what there is and what is chosen again. Files may have come to the presets' folder at any time.</summary>
    internal void Sync()
    {
        ViewModel.RefreshVisualiserPresets();
        var presets = ViewModel.VisualiserPresets;
        var own = Effects.Select(effect => effect.ToString()).Concat(presets.Where(IsBuiltIn).Select(preset => preset.Id)).ToArray();
        if (!builtIn.Select(card => card.Id).SequenceEqual(own))
        {
            builtIn =
            [
                .. Effects.Select(effect => new VisualiserCard(effect, Strings.Get($"Visualiser_{effect}")) { PictureSource = PictureOf(effect) }),
                .. presets.Where(IsBuiltIn).Select(preset => new VisualiserCard(preset.Id, preset.Id)),
            ];
            BuiltIn.ItemsSource = builtIn;
        }

        // The last one to come is first.
        var files = VisualiserLibrary.Shelf.NewestFirst(presets.Where(preset => !IsBuiltIn(preset)).Select(preset => preset.Id));
        if (!downloaded.Select(card => card.Id).SequenceEqual(files))
        {
            LetCardsGlide();
            for (var i = downloaded.Count - 1; i >= 0; i--)
                if (!files.Contains(downloaded[i].Id)) downloaded.RemoveAt(i);
            for (var i = 0; i < files.Length; i++)
            {
                if (i < downloaded.Count && downloaded[i].Id == files[i]) continue;
                var known = downloaded.FirstOrDefault(card => card.Id == files[i]);
                if (known is not null) downloaded.Remove(known);
                downloaded.Insert(i, known ?? new VisualiserCard(files[i], files[i]));
            }
        }
        NoneDownloaded.Visibility = (downloaded.Count == 0).ToVisibility();
        ShowChosen();
    }

    private static bool IsBuiltIn(VisualiserPreset preset) => preset.Id == VisualiserTweaks.Magnetosphere;

    // These two show the music that plays, and so do their cards.
    private Func<Task<ImageSource?>>? PictureOf(AudioVisualisation effect) => effect switch
    {
        AudioVisualisation.ArtistImages => async () =>
            await ArtistPictures.PhotoAsync(ViewModel.Properties?.Artist) is { } photo ? new BitmapImage { DecodePixelWidth = 320, UriSource = photo } : null,
        AudioVisualisation.SpotifyCanvas => () => ArtistPictures.CoverAsync(ViewModel.Properties?.AlbumArt, 320),
        _ => null,
    };

    /// <summary>Chooses the visualiser with this id, and turns it on.</summary>
    internal Task ChooseAsync(string id) => Enum.TryParse<AudioVisualisation>(id, out var effect) && Effects.Contains(effect)
        ? ViewModel.ChangeVisualisationCommand.ExecuteAsync(id)
        : ViewModel.ChooseVisualiserPresetCommand.ExecuteAsync(id);

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Visualisation) or nameof(PlayerViewModel.CurrentVisualiserPreset)) ShowChosen();
        else if (e.PropertyName == nameof(PlayerViewModel.VisualiserPresets)) DispatcherQueue.TryEnqueue(Sync);
    }

    private void ShowChosen()
    {
        var chosen = Chosen;
        foreach (var card in builtIn.Concat(downloaded))
            card.IsChosen = card.IsInstalled && string.Equals(card.Id, chosen, StringComparison.OrdinalIgnoreCase);
    }

    private void OnCardPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (sender.ItemsSourceView.GetAt(args.Index) is not VisualiserCard card) return;
        // One that is still on its way here is not here yet.
        args.Element.Opacity = card == flying ? 0 : 1;
        card.Show();
    }

    private void OnCardClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        // It is used again for another card somewhere else, which should not come from here.
        ElementCompositionPreview.GetElementVisual(args.Element).ImplicitAnimations = null;
        ((args.Element as FrameworkElement)?.Tag as VisualiserCard)?.Hide();
    }

    private static VisualiserCard CardOf(object sender) => (VisualiserCard)((FrameworkElement)sender).Tag;

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        var card = CardOf(sender);
        if (card.IsStyle)
        {
            VisualiserTweaks.Style = card.Style;
            ShowStyle();
            ShowTweaksChanged();
            return;
        }
        Run(async () =>
        {
            if (card.IsBusy || !card.IsInstalled && !await DownloadAsync(card)) return;
            await ChooseAsync(card.Id);
            ShowChosen();
        });
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var card = CardOf(sender);
        tweaked = card.Id;
        TweaksTitle.Text = card.Title;
        ShowTweaks(card.Id);
        TweaksFlyout.ShowAt((FrameworkElement)sender);
    }

    private void OnToolClick(object sender, RoutedEventArgs e)
    {
        var card = CardOf(sender);
        if (card.IsInstalled) AskToDelete(card, (FrameworkElement)sender);
        else Run(() => DownloadAsync(card));
    }

    private async Task<bool> DownloadAsync(VisualiserCard card)
    {
        if (card.Online is not { } preset || card.IsBusy) return false;
        Problem.IsOpen = false;
        card.IsBusy = true;
        try
        {
            card.IsInstalled = await VisualiserLibrary.Shelf.InstallAsync(StreamingShell.Client, preset);
        }
        finally
        {
            card.IsBusy = false;
        }
        if (card.IsInstalled) MoveToDownloaded(card);
        else ShowProblem(Strings.Format("Visualiser_DownloadFailed", card.Title));
        return card.IsInstalled;
    }

    // Another dialog cannot open over this one, so it asks right at the button.
    private void AskToDelete(VisualiserCard card, FrameworkElement button)
    {
        var confirm = new Button
        {
            Content = Strings.Get("Visualiser_DeleteConfirm"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        var flyout = new Flyout
        {
            Content = new StackPanel
            {
                MaxWidth = 260,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Strings.Format("Visualiser_DeleteAsk", card.Title), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Strings.Get("Visualiser_DeleteHint"), TextWrapping = TextWrapping.Wrap },
                    confirm,
                },
            },
        };
        confirm.Click += (_, _) =>
        {
            flyout.Hide();
            Run(() => DeleteAsync(card));
        };
        flyout.ShowAt(button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Bottom });
    }

    private async Task DeleteAsync(VisualiserCard card)
    {
        if (string.Equals(card.Id, Chosen, StringComparison.OrdinalIgnoreCase)) await ViewModel.SelectVisualisationAsync(AudioVisualisation.Bars);
        await Task.Run(() => VisualiserLibrary.Shelf.Remove(card.Id));
        VisualiserTweaks.Reset(card.Id);
        Sync();
        // It can be downloaded again.
        if (Wanted().FirstOrDefault(preset => string.Equals(preset.FileName, card.Id, StringComparison.OrdinalIgnoreCase)) is not { } known) return;
        LetCardsGlide();
        online.Insert(0, CardFor(known));
        ShowCount();
    }

    private void OnAddClick(object sender, RoutedEventArgs e) => Run(async () =>
    {
        await ViewModel.AddVisualiserCommand.ExecuteAsync(null);
        Sync();
    });

    private async Task ShowCatalogueAsync()
    {
        await Task.Delay(DialogOpens);
        if (catalogue is null)
        {
            var all = await VisualiserCatalogue.AllAsync();
            if (catalogue is null)
            {
                catalogue = all;
                shuffled = [.. Enumerable.Range(0, all.Presets.Length)];
                Random.Shared.Shuffle(shuffled);
                isFilling = true;
                CategoryCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("Visualiser_Category_All"), Tag = "" });
                foreach (var category in PresetCatalogue.Categories)
                    CategoryCombo.Items.Add(new ComboBoxItem { Content = Strings.Get($"Visualiser_Category_{category}"), Tag = category });
                CategoryCombo.SelectedIndex = 0;
                isFilling = false;
            }
        }
        ShowOnline();
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        searchDelay.Stop();
        if (IsLoaded) searchDelay.Start();
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isFilling) ShowOnline();
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        Random.Shared.Shuffle(shuffled);
        ShowOnline();
    }

    // In the order they were shuffled to, since by name the same few authors would always come first.
    private void ShowOnline()
    {
        if (!IsLoaded || catalogue is null) return;
        online = new(Wanted().Select(CardFor));
        Online.ItemsSource = online;
        ShowCount();
    }

    // What is being looked for and is not here yet, in the order it is shown.
    private IEnumerable<OnlineVisualiser> Wanted()
    {
        if (catalogue is not { } all) return [];
        var category = (CategoryCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        var found = all.Find(category, OnlineSearch.Text, downloaded.Select(card => card.Id));
        return shuffled.Where(found.Contains).Select(at => all.Presets[at]);
    }

    private void ShowCount() =>
        OnlineCount.Text = online.Count == 0 ? Strings.Get("Visualiser_NothingFound") : Strings.Format("Visualiser_Count", online.Count);

    private VisualiserCard CardFor(OnlineVisualiser preset)
    {
        if (!onlineCards.TryGetValue(preset.Path, out var card))
        {
            onlineCards[preset.Path] = card = new VisualiserCard(preset.FileName, preset.FileName, preset);
        }
        return card;
    }

    private void ShowTweaks(string id)
    {
        TweakRows.Children.Clear();
        var tuning = VisualiserTweaks.Of(id);
        foreach (var tweak in tuning.Tweaks) TweakRows.Children.Add(RowFor(id, tweak, tuning.Values[tweak.Key]));
        var hasStyles = id == VisualiserTweaks.Magnetosphere;
        StylesPanel.Visibility = hasStyles.ToVisibility();
        if (hasStyles)
        {
            if (styles.Length == 0)
            {
                styles = [new VisualiserCard(null), .. Enumerable.Range(0, VisualiserTuning.Styles).Select(style => new VisualiserCard(style))];
                Styles.ItemsSource = styles;
            }
            ShowStyle();
        }
        ShowTweaksChanged();
    }

    private void ShowStyle()
    {
        var chosen = VisualiserTweaks.Style;
        foreach (var style in styles) style.IsChosen = style.Style == chosen;
    }

    private StackPanel RowFor(string id, VisualiserTweak tweak, int value)
    {
        var (name, hint) = (Strings.Get($"Visualiser_Tweak_{tweak.Key}"), Strings.Get($"Visualiser_Tweak_{tweak.Key}_Hint"));
        var resources = Application.Current.Resources;
        var number = new TextBlock { Text = Percent(value), HorizontalAlignment = HorizontalAlignment.Right };
        var slider = new Slider { Minimum = tweak.Least, Maximum = tweak.Most, StepFrequency = tweak.Step, Value = value, IsThumbToolTipEnabled = false };
        AutomationProperties.SetName(slider, name);
        AutomationProperties.SetHelpText(slider, hint);
        slider.ValueChanged += (_, e) =>
        {
            var chosen = (int)Math.Round(e.NewValue);
            number.Text = Percent(chosen);
            VisualiserTweaks.Set(id, tweak, chosen);
            ShowTweaksChanged();
        };
        return new StackPanel
        {
            Children =
            {
                new Grid { Children = { new TextBlock { Text = name }, number } },
                new TextBlock { Text = hint, Style = (Style)resources["CaptionTextBlockStyle"], Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                slider,
            },
        };
    }

    private static string Percent(int value) => (value / 100.0).ToString("P0", System.Globalization.CultureInfo.CurrentCulture);

    private void ShowTweaksChanged() => ResetTweaksButton.IsEnabled = tweaked is { } id && VisualiserTweaks.Of(id).Changed.Count > 0;

    private void OnResetTweaksClick(object sender, RoutedEventArgs e)
    {
        if (tweaked is not { } id) return;
        VisualiserTweaks.Reset(id);
        ShowTweaks(id);
    }

    private void ShowProblem(string text)
    {
        Problem.Message = text;
        Problem.IsOpen = true;
    }

    // Errors are told here, as no other dialog can open over this one.
    private async void Run(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            AppLog.Append("visualiser.log", ex.ToString());
            ShowProblem(Strings.Get("Ui_Error_Message.Text"));
        }
    }
}
