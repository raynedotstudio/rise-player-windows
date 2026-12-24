using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Linq;

namespace Rise.App.Player;

// Crossfade toggle and length picker. The host supplies the length bounds.
public sealed partial class CrossfadeSettingExpander : UserControl
{
    public static new readonly DependencyProperty IsEnabledProperty = DependencyProperty.Register(
        nameof(IsEnabled),
        typeof(bool),
        typeof(CrossfadeSettingExpander),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty SecondsProperty = DependencyProperty.Register(
        nameof(Seconds),
        typeof(int),
        typeof(CrossfadeSettingExpander),
        new PropertyMetadata(1, OnSecondsChanged));

    public static readonly DependencyProperty MinSecondsProperty = DependencyProperty.Register(
        nameof(MinSeconds),
        typeof(int),
        typeof(CrossfadeSettingExpander),
        new PropertyMetadata(1, OnBoundsChanged));

    public static readonly DependencyProperty MaxSecondsProperty = DependencyProperty.Register(
        nameof(MaxSeconds),
        typeof(int),
        typeof(CrossfadeSettingExpander),
        new PropertyMetadata(12, OnBoundsChanged));

    private bool populating;

    public CrossfadeSettingExpander()
    {
        InitializeComponent();
        // Property callbacks do not fire for default values, so the default bounds need populating here.
        PopulateLengths();
    }

    public event EventHandler? EnabledChanged;

    public event EventHandler? SecondsChanged;

    public new bool IsEnabled
    {
        get => (bool)GetValue(IsEnabledProperty);
        set => SetValue(IsEnabledProperty, value);
    }

    public int Seconds
    {
        get => (int)GetValue(SecondsProperty);
        set => SetValue(SecondsProperty, value);
    }

    public int MinSeconds
    {
        get => (int)GetValue(MinSecondsProperty);
        set => SetValue(MinSecondsProperty, value);
    }

    public int MaxSeconds
    {
        get => (int)GetValue(MaxSecondsProperty);
        set => SetValue(MaxSecondsProperty, value);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CrossfadeSettingExpander)d).EnabledToggle.IsOn = (bool)e.NewValue;

    private static void OnSecondsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CrossfadeSettingExpander)d).SelectSeconds();

    private static void OnBoundsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CrossfadeSettingExpander)d).PopulateLengths();

    private void PopulateLengths()
    {
        populating = true;
        try
        {
            LengthCombo.Items.Clear();
            for (var s = MinSeconds; s <= MaxSeconds; s++)
                LengthCombo.Items.Add($"{s} s");
        }
        finally { populating = false; }
        SelectSeconds();
    }

    private void SelectSeconds()
    {
        if (LengthCombo.Items.Count == 0) return;
        LengthCombo.SelectedIndex = Math.Clamp(Seconds, MinSeconds, MaxSeconds) - MinSeconds;
    }

    private void OnToggled(object sender, RoutedEventArgs e)
    {
        if (IsEnabled == EnabledToggle.IsOn) return;
        IsEnabled = EnabledToggle.IsOn;
        EnabledChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLengthChanged(object sender, SelectionChangedEventArgs e)
    {
        if (populating || LengthCombo.SelectedIndex < 0) return;
        var value = LengthCombo.SelectedIndex + MinSeconds;
        if (value == Seconds) return;
        Seconds = value;
        SecondsChanged?.Invoke(this, EventArgs.Empty);
    }
}
