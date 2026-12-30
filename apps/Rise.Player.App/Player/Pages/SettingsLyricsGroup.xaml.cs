using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>Where lyrics come from, and how they look and keep time.</summary>
public sealed partial class SettingsLyricsGroup : UserControl, ISettingsPart
{
    private bool syncingLyricsFonts;

    public SettingsLyricsGroup()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyResponsiveWidths(e.NewSize.Width);
    }

    private void ApplyResponsiveWidths(double width)
    {
        ResponsiveWidth.SetMinimum(LyricsFontCombo, 180, width);
        ResponsiveWidth.SetMinimum(LyricsFontWeightCombo, 180, width);
        ResponsiveWidth.SetMinimum(LyricsAlignmentCombo, 140, width);
        ResponsiveWidth.Set(LyricsFontSizeSlider, 180, width);
        ResponsiveWidth.Set(LyricsLineSpacingSlider, 180, width);
        ResponsiveWidth.Set(LyricsSyncOffsetSlider, 180, width);
    }

    public LyricsSettingsViewModel Lyrics { get; } = new();

    // They grey out without the lyrics extension, and come back once it is installed.
    public void SyncFromState()
    {
        Sections.Opacity = Lyrics.IsExtensionLoaded ? 1 : 0.5;
        Sections.IsHitTestVisible = Lyrics.IsExtensionLoaded;
        _ = ErrorDialog.Guard(XamlRoot, LoadLyricsAppearanceAsync);
    }

    internal async Task ResetLyricsFromDefaultsAsync()
    {
        await Lyrics.ResetAsync();
        await LoadLyricsFontControlsAsync();
    }

    private async Task LoadLyricsAppearanceAsync()
    {
        await Lyrics.LoadAsync();
        await LoadLyricsFontControlsAsync();
    }

    private async Task LoadLyricsFontControlsAsync()
    {
        if (!Lyrics.IsExtensionLoaded) return;
        var info = await Lyrics.LoadFontsAsync(Lyrics.FontFamily);

        syncingLyricsFonts = true;
        try
        {
            FontPicker.Fill(LyricsFontCombo, "Default", info.Families, Lyrics.FontFamily ?? "");

            PopulateLyricsWeights(info.Weights, Lyrics.FontWeight);
        }
        finally
        {
            syncingLyricsFonts = false;
        }
    }

    private void PopulateLyricsWeights(IReadOnlyList<string> weights, string desiredWeight)
    {
        LyricsFontWeightCombo.Items.Clear();
        ComboBoxItem? match = null;
        foreach (var weight in weights)
        {
            var item = new ComboBoxItem { Content = weight, Tag = weight };
            LyricsFontWeightCombo.Items.Add(item);
            if (string.Equals(weight, desiredWeight, StringComparison.OrdinalIgnoreCase))
                match = item;
        }
        LyricsFontWeightCombo.SelectedItem = match ?? (LyricsFontWeightCombo.Items.Count > 0 ? LyricsFontWeightCombo.Items[0] : null);
    }

    private async void OnLyricsFontSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingLyricsFonts || FontPicker.ChosenFamily(LyricsFontCombo) is not { } family) return;
        Lyrics.FontFamily = family;

        var info = await Lyrics.LoadFontsAsync(family);
        syncingLyricsFonts = true;
        try
        {
            PopulateLyricsWeights(info.Weights, Lyrics.FontWeight);
            if (LyricsFontWeightCombo.SelectedItem is ComboBoxItem weightItem &&
                weightItem.Tag?.ToString() is { Length: > 0 } selectedWeight &&
                !string.Equals(selectedWeight, Lyrics.FontWeight, StringComparison.OrdinalIgnoreCase))
            {
                Lyrics.FontWeight = selectedWeight;
            }
        }
        finally
        {
            syncingLyricsFonts = false;
        }
    }

    private void OnLyricsFontWeightSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingLyricsFonts || LyricsFontWeightCombo.SelectedItem is not ComboBoxItem item) return;
        var weight = item.Tag?.ToString();
        if (!string.IsNullOrEmpty(weight)) Lyrics.FontWeight = weight;
    }
}
