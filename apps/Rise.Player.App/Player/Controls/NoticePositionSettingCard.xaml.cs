using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using System;

namespace Rise.App.Player;

// Notice position picker. The value is true for Bottom and false for Top.
public sealed partial class NoticePositionSettingCard : UserControl
{
    public static readonly DependencyProperty IsAtBottomProperty = DependencyProperty.Register(
        nameof(IsAtBottom),
        typeof(bool),
        typeof(NoticePositionSettingCard),
        new PropertyMetadata(false, OnIsAtBottomChanged));

    public NoticePositionSettingCard()
    {
        InitializeComponent();
        // The property callback does not run for the default value, so apply it once here.
        ComboBoxTagHelper.SelectByTag(PositionCombo, IsAtBottom ? "Bottom" : "Top", selectFirstWhenMissing: true);
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0) return;
            var minimum = Math.Clamp(e.NewSize.Width - 80, 96, 180);
            if (Math.Abs(PositionCombo.MinWidth - minimum) > 0.5) PositionCombo.MinWidth = minimum;
        };
    }

    public event EventHandler? Changed;

    public bool IsAtBottom
    {
        get => (bool)GetValue(IsAtBottomProperty);
        set => SetValue(IsAtBottomProperty, value);
    }

    private static void OnIsAtBottomChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ComboBoxTagHelper.SelectByTag(((NoticePositionSettingCard)d).PositionCombo, (bool)e.NewValue ? "Bottom" : "Top");

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PositionCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var atBottom = tag == "Bottom";
        if (atBottom == IsAtBottom) return;
        IsAtBottom = atBottom;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
