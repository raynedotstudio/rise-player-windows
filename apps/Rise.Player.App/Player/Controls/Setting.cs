using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player.Controls;

/// <summary>
/// Joins a control to a setting by its key: a switch, a slider, or a list whose items carry the choices as their tags.
/// The control shows what is stored and stores what is chosen, and follows changes made elsewhere while it is on screen.
/// </summary>
public static class Setting
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(Setting), new PropertyMetadata(null, OnKeyChanged));

    private const double UsualWidth = 180;

    private static readonly ConditionalWeakTable<FrameworkElement, Link> Links = [];

    public static string GetKey(FrameworkElement element) => (string)element.GetValue(KeyProperty);

    public static void SetKey(FrameworkElement element, string value) => element.SetValue(KeyProperty, value);

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement control && e.NewValue is string key) Links.AddOrUpdate(control, new Link(control, key));
    }

    private sealed class Link
    {
        private readonly FrameworkElement control;
        private readonly string key;
        private readonly bool isNumber;
        private bool isShowing;
        private UserControl? page;

        internal Link(FrameworkElement control, string key)
        {
            this.control = control;
            this.key = key;
            var rule = SettingRule.Of(key);
            isNumber = rule.Default.ValueKind == JsonValueKind.Number;
            if (control is Slider slider)
            {
                isShowing = true;
                slider.Maximum = rule.Max ?? slider.Maximum;
                slider.Minimum = rule.Min ?? slider.Minimum;
                isShowing = false;
            }
            control.Loaded += (_, _) =>
            {
                Show();
                PlayerSettingsStore.Instance.Changed -= OnChanged;
                PlayerSettingsStore.Instance.Changed += OnChanged;
                if (page is not null) page.SizeChanged -= OnPageSizeChanged;
                page = VisualTreeHelpers.FindAncestor<UserControl>(control);
                if (page is null) return;
                page.SizeChanged += OnPageSizeChanged;
                Fit(page.ActualWidth);
            };
            control.Unloaded += (_, _) =>
            {
                PlayerSettingsStore.Instance.Changed -= OnChanged;
                if (page is not null) page.SizeChanged -= OnPageSizeChanged;
                page = null;
            };
            switch (control)
            {
                case ToggleSwitch toggle: toggle.Toggled += (_, _) => Store(toggle.IsOn); break;
                case Slider range: range.ValueChanged += (_, e) => Store((int)Math.Round(e.NewValue)); break;
                case ComboBox list: list.SelectionChanged += (_, _) => StoreChosen(list); break;
            }
        }

        private void OnChanged(string changed)
        {
            if (changed == key) control.DispatcherQueue.TryEnqueue(Show);
        }

        private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => Fit(e.NewSize.Width);

        private void Fit(double pageWidth)
        {
            if (control is ComboBox) ResponsiveWidth.SetMinimum(control, UsualWidth, pageWidth);
            else if (control is Slider slider) ResponsiveWidth.Set(slider, UsualWidth, pageWidth);
        }

        private void Show()
        {
            var store = PlayerSettingsStore.Instance;
            isShowing = true;
            switch (control)
            {
                case ToggleSwitch toggle: toggle.IsOn = store.IsOn(key); break;
                case Slider range: range.Value = store.Number(key); break;
                case ComboBox list:
                    var value = isNumber ? store.Number(key).ToString(CultureInfo.InvariantCulture) : store.Choice(key);
                    list.SelectedItem = list.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == value);
                    break;
            }
            isShowing = false;
        }

        private void StoreChosen(ComboBox list)
        {
            if (list.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            if (isNumber) Store(int.Parse(value, CultureInfo.InvariantCulture));
            else if (!isShowing) PlayerSettingsStore.Instance.Put(key, value);
        }

        private void Store(bool value)
        {
            if (!isShowing) PlayerSettingsStore.Instance.Put(key, value);
        }

        private void Store(int value)
        {
            if (!isShowing) PlayerSettingsStore.Instance.Put(key, value);
        }
    }
}
