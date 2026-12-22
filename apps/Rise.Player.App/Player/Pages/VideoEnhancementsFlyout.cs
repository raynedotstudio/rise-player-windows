using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Builds the video enhancements panel shown in the sidebar. Slider and checkbox values are read from mpv when the panel opens,
// so the UI reflects the live state.
internal sealed class VideoEnhancementsFlyout
{
    private readonly PlayerViewModel model;
    private readonly StackPanel panel = new() { Spacing = 12, Padding = new Thickness(0, 0, 0, 16) };
    private readonly ToggleSwitch enabledToggle = new()
    {
        OnContent = Strings.Get("Video_Enhancements_On.Text"),
        OffContent = Strings.Get("Video_Enhancements_Off.Text")
    };
    private readonly List<(string Property, Slider Slider)> sliders = new();
    private readonly List<FrameworkElement> advancedRows = new();
    private bool loading = true;

    private VideoEnhancementsFlyout(PlayerViewModel model)
    {
        this.model = model;
    }

    // Returns the enhancements content for the video sidebar panel.
    internal static StackPanel CreateContent(PlayerViewModel model) => new VideoEnhancementsFlyout(model).Build();

    private StackPanel Build()
    {
        panel.Children.Add(BuildHeader());
        AddSlider(Strings.Get("Menu_Brightness.Text"), "brightness");
        AddSlider(Strings.Get("Menu_Contrast.Text"), "contrast");
        AddSlider(Strings.Get("Menu_Saturation.Text"), "saturation", advanced: true);
        AddSlider(Strings.Get("Menu_Gamma.Text"), "gamma", advanced: true);
        AddSlider(Strings.Get("Menu_Hue.Text"), "hue", advanced: true);

        var deinterlace = new CheckBox { Content = Strings.Get("Menu_Deinterlace.Text") };
        var deband = new CheckBox { Content = Strings.Get("Menu_Deband.Text") };
        panel.Children.Add(deinterlace);
        panel.Children.Add(deband);
        WireFlags(deinterlace, deband);

        panel.Children.Add(BuildAdvancedToggle());

        var reset = new Button { Content = Strings.Get("Menu_Reset.Text"), HorizontalAlignment = HorizontalAlignment.Left };
        reset.Click += (_, _) => ResetAll();
        panel.Children.Add(reset);

        WireSliders();
        return panel;
    }

    private Grid BuildHeader()
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = Strings.Get("Menu_Video_Enhancements.Text"),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(enabledToggle, 1);
        header.Children.Add(enabledToggle);
        return header;
    }

    private void AddSlider(string label, string property, bool advanced = false)
    {
        var slider = new Slider { Minimum = -1, Maximum = 1, StepFrequency = 0.01, TickFrequency = 0.5 };
        sliders.Add((property, slider));
        var row = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label }, slider } };
        if (advanced) advancedRows.Add(row);
        panel.Children.Add(row);
    }

    private CheckBox BuildAdvancedToggle()
    {
        var showAdvanced = new CheckBox { Content = Strings.Get("Menu_Show_Advanced_Settings.Text"), IsChecked = false };
        foreach (var row in advancedRows) row.Visibility = Visibility.Collapsed;
        showAdvanced.Checked += (_, _) => advancedRows.ForEach(r => r.Visibility = Visibility.Visible);
        showAdvanced.Unchecked += (_, _) => advancedRows.ForEach(r => r.Visibility = Visibility.Collapsed);
        return showAdvanced;
    }

    private void WireFlags(CheckBox deinterlace, CheckBox deband)
    {
        deinterlace.IsChecked = model.ReadVideoFlag("deinterlace");
        deband.IsChecked = model.ReadVideoFlag("deband");
        deinterlace.Checked += (_, _) => model.SetVideoFlag("deinterlace", true);
        deinterlace.Unchecked += (_, _) => model.SetVideoFlag("deinterlace", false);
        deband.Checked += (_, _) => model.SetVideoFlag("deband", true);
        deband.Unchecked += (_, _) => model.SetVideoFlag("deband", false);
    }

    private void WireSliders()
    {
        foreach (var (property, slider) in sliders)
        {
            slider.Value = model.ReadVideoAdjustment(property);
            slider.ValueChanged += (_, args) =>
            {
                if (!loading && enabledToggle.IsOn) model.WriteVideoAdjustment(property, Math.Round(args.NewValue, 2));
            };
        }
        enabledToggle.IsOn = true;
        loading = false;
        // Values are written only while enhancements are on; turning them off clears mpv but keeps slider positions.
        enabledToggle.Toggled += (_, _) => ApplyAll();
    }

    private void ApplyAll()
    {
        foreach (var (property, slider) in sliders)
            model.WriteVideoAdjustment(property, enabledToggle.IsOn ? Math.Round(slider.Value, 2) : 0);
    }

    private void ResetAll()
    {
        loading = true;
        foreach (var (property, slider) in sliders)
        {
            slider.Value = 0;
            model.SetVideoAdjustmentValue(property, 0);
        }
        loading = false;
        model.ApplyVideoEnhancementsNow();
    }
}
