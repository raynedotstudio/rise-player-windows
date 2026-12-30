using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using JPSoftworks.DesktopToolkit.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.System;

namespace Rise.App.Player;

/// <summary>
/// Chooses the keys that control the player: a picture of the keyboard, a tab for each group of actions and the actions
/// in it. <see cref="ShortcutStore"/> holds the keys and saves each change.
/// </summary>
public sealed partial class ShortcutsDialog : ContentDialog
{
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(8);
    private const double MaxLayoutWidth = 640;
    private const double MaxLayoutHeight = 720;
    // Below this the list needs the keyboard's room.
    private const double PreviewMinHeight = 560;

    private readonly DispatcherTimer undoTimer = new() { Interval = UndoTime };
    private readonly Dictionary<string, ShortcutRow> rows;
    private readonly List<KeyCap> caps = [];
    private string group;
    private string? selected;
    // The action a key is being pressed for, and the key it takes the place of.
    private (ShortcutRow Row, string? InsteadOf)? waiting;
    // A key that was pressed for it, but does something else now.
    private string? takenKey;
    private bool isRefreshing;

    internal ShortcutsDialog(Func<Task> reset)
    {
        rows = ShortcutStore.All.ToDictionary(shortcut => shortcut.Id, ShortcutRow.For);
        TabItems = [.. ShortcutStore.All.GroupBy(shortcut => shortcut.Group).Select(items => new ShortcutsTabItem(items.Key, Strings.Get($"Shortcuts_Group_{items.Key}"), items.Count()))];
        group = TabItems.FirstOrDefault()?.Group ?? "";
        InitializeComponent();
        new Controls.ScrollEdge(ScrolledAway, Controls.ScrollEdgePlace.Panel).Follow(ActionList);

        var title = Strings.Get("Settings_Shortcuts.Header");
        TitleText.Text = title;
        ResetPrompt.Attach(ResetButton, title, async () =>
        {
            StopWaiting();
            HideNotice();
            await reset();
        });
        AutomationProperties.SetName(this, title);
        var close = Strings.Get("Common_Close");
        AutomationProperties.SetName(CloseButton, close);
        ToolTipService.SetToolTip(CloseButton, close);
        CancelButton.Content = Strings.Get("Shortcuts_Cancel");
        BuildKeyboard();

        undoTimer.Tick += (_, _) => HideNotice();
        Opened += OnOpened;
        Closing += OnClosing;
        Closed += OnClosed;
        Refresh();
    }

    public ObservableCollection<ShortcutsTabItem> TabItems { get; }

    public ObservableCollection<ShortcutRow> Rows { get; } = [];

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        ShortcutStore.Changed += OnShortcutsChanged;
        XamlRoot.Changed += OnWindowChanged;
        FitToWindow();
    }

    // Escape gives up choosing a key before it closes the dialog.
    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (waiting is null) return;
        args.Cancel = true;
        StopWaiting();
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        undoTimer.Stop();
        ShortcutStore.Changed -= OnShortcutsChanged;
        XamlRoot.Changed -= OnWindowChanged;
    }

    private void OnWindowChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    // One size for every tab, so the dialog does not jump as they are changed.
    private void FitToWindow()
    {
        Layout.Width = Math.Clamp(XamlRoot.Size.Width - 96, 272, MaxLayoutWidth);
        Layout.Height = Math.Clamp(XamlRoot.Size.Height - 96, 320, MaxLayoutHeight);
        var hasRoom = Layout.Height >= PreviewMinHeight;
        var isOn = PlayerSettingsStore.Instance.IsOn(SettingKey.PlayerShortcutsKeyboard);
        KeyboardToggle.Visibility = hasRoom.ToVisibility();
        KeyboardToggle.IsChecked = isOn;
        SetName(KeyboardToggle, Strings.Get(isOn ? "Shortcuts_HideKeyboard" : "Shortcuts_ShowKeyboard"));
        Preview.Visibility = (hasRoom && isOn).ToVisibility();
        KeyboardCard.RowSpacing = hasRoom && isOn ? 12 : 0;
        ShowKeyboardTitle();
    }

    private void OnKeyboardToggleClick(object sender, RoutedEventArgs e)
    {
        PlayerSettingsStore.Instance.Put(SettingKey.PlayerShortcutsKeyboard, KeyboardToggle.IsChecked == true);
        FitToWindow();
    }

    private void ShowKeyboardTitle() => KeyText.Text = selected is { } id ? rows[id].Label
        : Preview.Visibility == Visibility.Visible ? Strings.Get("Shortcuts_Keyboard") : "";

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        StopWaiting();
        Hide();
    }

    // ---- Showing the keys ----

    private void OnShortcutsChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        isRefreshing = true;
        foreach (var shortcut in ShortcutStore.All) ShowKeysOf(rows[shortcut.Id], shortcut);
        PresetSwitch.SelectedIndex = ShortcutStore.IsCustom ? 1 : 0;
        ShowGroup(group);
        isRefreshing = false;
        ShowKeyboard();
    }

    private void ShowKeysOf(ShortcutRow row, Shortcut shortcut) =>
        row.Show(shortcut, waiting is { } now && now.Row == row ? now.InsteadOf ?? "" : null);

    private void ShowGroup(string shown)
    {
        var wasRefreshing = isRefreshing;
        isRefreshing = true;
        if (group != shown || Rows.Count == 0)
        {
            group = shown;
            Rows.Clear();
            foreach (var row in rows.Values.Where(row => row.Group == shown)) Rows.Add(row);
        }
        Tabs.SelectedItem = TabItems.FirstOrDefault(tab => tab.Group == shown);
        ActionList.SelectedItem = Rows.FirstOrDefault(row => row.Id == selected);
        isRefreshing = wasRefreshing;
    }

    private void Select(ShortcutRow row)
    {
        selected = row.Id;
        ShowGroup(row.Group);
        ActionList.ScrollIntoView(row);
        // The keyboard turns to the first of its keys, unless it shows one already.
        if (row.Shortcut.Keys.Length > 0 && !row.Shortcut.Keys.Any(IsShown)) Hold(row.Shortcut.Keys[0].Split('+'));
        ShowKeyboard();
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // The selector also reports a choice before the rest of the dialog exists.
        if (isRefreshing || ActionList is null || Tabs.SelectedItem is not ShortcutsTabItem tab) return;
        StopWaiting();
        if (selected is { } id && rows[id].Group != tab.Group)
        {
            selected = null;
            Hold([]);
        }
        ShowGroup(tab.Group);
        ShowKeyboard();
    }

    private void OnRowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (isRefreshing || ActionList.SelectedItem is not ShortcutRow row) return;
        if (waiting is { } now && now.Row != row) StopWaiting();
        Select(row);
    }

    // ---- The keyboard ----

    private const double KeyWidth = 37;
    private const double KeyHeight = 28;
    private const double KeyGap = 4;

    /// <summary>A key in the picture. One without a name cannot be a shortcut; Ctrl, Alt and Shift have their own.</summary>
    private sealed record KeyCap(string? Name, string? Modifier, string Label, KeyVisual Face, ToggleButton Button, Rectangle Line);

    private bool ctrl, alt, shift;

    // By place, as a letter is elsewhere on another layout. Each has its scan code, and its width when that is not one key.
    private static readonly (uint Code, double Width)[][] LetterRows =
    [
        [(0x29, 1), (0x02, 1), (0x03, 1), (0x04, 1), (0x05, 1), (0x06, 1), (0x07, 1), (0x08, 1), (0x09, 1), (0x0A, 1), (0x0B, 1), (0x0C, 1), (0x0D, 1)],
        [(0x10, 1), (0x11, 1), (0x12, 1), (0x13, 1), (0x14, 1), (0x15, 1), (0x16, 1), (0x17, 1), (0x18, 1), (0x19, 1), (0x1A, 1), (0x1B, 1), (0x2B, 1.5)],
        [(0x1E, 1), (0x1F, 1), (0x20, 1), (0x21, 1), (0x22, 1), (0x23, 1), (0x24, 1), (0x25, 1), (0x26, 1), (0x27, 1), (0x28, 1)],
        [(0x2C, 1), (0x2D, 1), (0x2E, 1), (0x2F, 1), (0x30, 1), (0x31, 1), (0x32, 1), (0x33, 1), (0x34, 1), (0x35, 1)],
    ];

    private void BuildKeyboard()
    {
        double x = 0;
        var line = 0;
        void Key(string? name, double width = 1, string? modifier = null, string label = "")
        {
            var isUsable = name is not null || modifier is not null;
            var text = name is not null ? ShortcutKeys.TextOf(name) : label;
            // The keycap is only the picture; the button over it is what is pointed at, chosen and read out.
            var face = new KeyVisual
            {
                Content = name is not null ? ShortcutKeys.CapsOf(name)[0] : modifier == "Shift" ? modifier : label,
                RenderKeyAsGlyph = true,
                IsEnabled = isUsable,
                IsHitTestVisible = false,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(2),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            AutomationProperties.SetAccessibilityView(face, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var button = new ToggleButton { Style = (Style)Resources["KeyButtonStyle"], IsEnabled = isUsable };
            var mark = new Rectangle { Style = (Style)Resources["KeyLineStyle"], Visibility = Visibility.Collapsed };
            var key = new Grid
            {
                Width = width * (KeyWidth + KeyGap) - KeyGap,
                Height = KeyHeight,
                Children = { face, button, mark },
            };
            Canvas.SetLeft(key, x);
            Canvas.SetTop(key, line * (KeyHeight + KeyGap));
            x += width * (KeyWidth + KeyGap);
            var cap = new KeyCap(name, modifier, text, face, button, mark);
            button.Click += (_, _) => OnCapClick(cap);
            caps.Add(cap);
            Keyboard.Children.Add(key);
        }
        void NextLine() => (x, line) = (0, line + 1);
        void Letters(int row)
        {
            foreach (var (code, width) in LetterRows[row]) Key(ShortcutKeys.NameAt(code), width);
        }
        void Held(string modifier, double width) => Key(null, width, modifier, Strings.Get($"Key_{modifier}"));

        Key(null, label: "Esc");
        for (var i = 1; i <= 12; i++) Key($"F{i}");
        Key("Delete", 2);
        NextLine();
        Letters(0);
        Key("Backspace", 2);
        NextLine();
        Key(null, 1.5, label: "Tab");
        Letters(1);
        NextLine();
        Key(null, 1.75, label: "Caps");
        Letters(2);
        Key(null, 2.25, label: "Enter");
        NextLine();
        Held("Shift", 2.25);
        Letters(3);
        Held("Shift", 1.75);
        Key("Up");
        NextLine();
        Held("Ctrl", 1.5);
        Key(null, label: "Windows");
        Held("Alt", 1.5);
        Key("Space", 6);
        Held("Alt", 1);
        Held("Ctrl", 1);
        Key("Left");
        Key("Down");
        Key("Right");
        Keyboard.Width = x - KeyGap;
        Keyboard.Height = (line + 1) * (KeyHeight + KeyGap) - KeyGap;
    }

    private string WithHeld(string name) => ShortcutKeys.With(name, ctrl, alt, shift);

    private bool IsShown(string keys) => caps.Any(cap => cap.Name is { } name && WithHeld(name) == keys);

    private void Hold(string[] keys) => (ctrl, alt, shift) = (keys.Contains("Ctrl"), keys.Contains("Alt"), keys.Contains("Shift"));

    private void ShowKeyboard()
    {
        foreach (var cap in caps)
        {
            if (cap.Modifier is { } modifier)
            {
                cap.Button.IsChecked = modifier switch { "Ctrl" => ctrl, "Alt" => alt, _ => shift };
                ShowFace(cap, cap.Button.IsChecked == true, isUsed: false);
                SetName(cap.Button, cap.Label);
                continue;
            }
            var keys = cap.Name is { } name ? WithHeld(name) : null;
            var use = keys is null ? null : ShortcutStore.With(keys);
            var does = keys is null ? null : ShortcutStore.ExtensionWith(keys) ?? (use is null ? null : rows[use.Id].Label);
            cap.Button.IsChecked = use is not null && use.Id == selected;
            ShowFace(cap, cap.Button.IsChecked == true, does is not null);
            cap.Line.Visibility = (does is not null && cap.Button.IsChecked != true).ToVisibility();
            SetName(cap.Button, keys is null ? cap.Label : does is null ? ShortcutKeys.TextOf(keys) : $"{ShortcutKeys.TextOf(keys)}: {does}");
        }
        ShowKeyboardTitle();
    }

    private void ShowFace(KeyCap cap, bool isChosen, bool isUsed) =>
        cap.Face.Style = (Style)Resources[isChosen ? "AccentKeyVisualStyle" : isUsed ? "UsedKeyStyle" : "KeyStyle"];

    private static void SetName(FrameworkElement element, string name)
    {
        AutomationProperties.SetName(element, name);
        ToolTipService.SetToolTip(element, name.Length > 0 ? name : null);
    }

    private void OnCapClick(KeyCap cap)
    {
        if (cap.Modifier is { } modifier)
        {
            if (modifier == "Ctrl") ctrl = !ctrl;
            else if (modifier == "Alt") alt = !alt;
            else shift = !shift;
        }
        else if (cap.Name is { } name)
        {
            if (waiting is not null)
            {
                Choose(WithHeld(name));
                return;
            }
            if (ShortcutStore.With(WithHeld(name)) is { } use)
            {
                Select(rows[use.Id]);
                return;
            }
        }
        // Clicking has already turned the button over.
        ShowKeyboard();
    }

    // ---- Choosing a key ----

    private void WaitFor(ShortcutRow row, string? insteadOf)
    {
        StopWaiting();
        waiting = (row, insteadOf);
        Select(row);
        ShowKeysOf(row, row.Shortcut);
        ShowNotice(insteadOf is null
            ? Strings.Format("Shortcuts_PressToAdd", row.Label)
            : Strings.Format("Shortcuts_PressToChange", ShortcutKeys.TextOf(insteadOf), row.Label), button: null, canCancel: true);
        FocusRow(row);
    }

    private void StopWaiting()
    {
        if (waiting is not { } was) return;
        waiting = null;
        takenKey = null;
        ShowKeysOf(was.Row, was.Row.Shortcut);
        HideNotice();
        FocusRow(was.Row);
    }

    // The button that was chosen is made anew, so the focus goes to its row. Keys are only heard while it is in the dialog.
    private void FocusRow(ShortcutRow row)
    {
        ActionList.UpdateLayout();
        (ActionList.ContainerFromItem(row) as Control)?.Focus(FocusState.Programmatic);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (waiting is null) return;
        // While it asks about a key that is taken, its buttons have the keyboard.
        if (takenKey is not null && e.Key is (VirtualKey.Enter or VirtualKey.Space or VirtualKey.Tab)) return;
        e.Handled = true;
        if (e.Key == VirtualKey.Escape)
        {
            StopWaiting();
            return;
        }
        // The key that began this may still be down.
        if (e.KeyStatus.WasKeyDown || ShortcutKeys.IsModifier(e.Key)) return;
        if (ShortcutKeys.Pressed(e.Key) is { } keys) Choose(keys);
        else ShowNotice(Strings.Get("Shortcuts_NotThatKey"), button: null, canCancel: true);
    }

    private void Choose(string keys)
    {
        if (waiting is not { } now) return;
        takenKey = null;
        var text = ShortcutKeys.TextOf(keys);
        var use = ShortcutStore.UseOf(keys);
        if (use.IsUsable) Hold(keys.Split('+'));
        ShowKeyboard();
        if (!use.IsUsable) ShowNotice(Strings.Format("Shortcuts_Unusable", text), button: null, canCancel: true);
        else if (ShortcutStore.ExtensionWith(keys) is { } title) ShowNotice(Strings.Format("Shortcuts_UsedByExtension", text, title), button: null, canCancel: true);
        else if (use.Owner is { } owner && owner != now.Row.Id)
        {
            takenKey = keys;
            ShowNotice(Strings.Format("Shortcuts_Taken", text, rows[owner].Label), Strings.Get("Shortcuts_Replace"), canCancel: true);
            NoticeButton.Focus(FocusState.Programmatic);
        }
        else Give(keys);
    }

    private void Give(string keys)
    {
        if (waiting is not { } now) return;
        waiting = null;
        takenKey = null;
        var row = now.Row;
        if (row.Shortcut.Keys.Contains(keys) && (now.InsteadOf is null || now.InsteadOf == keys))
        {
            // It has this key already.
            ShowKeysOf(row, row.Shortcut);
            HideNotice();
        }
        else
        {
            ShortcutStore.Give(row.Id, keys, now.InsteadOf);
            OfferUndo(Strings.Format("Shortcuts_Given", row.Label, ShortcutKeys.TextOf(keys)));
        }
        FocusRow(row);
    }

    private void OnKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ShortcutKeyItem item }) WaitFor(item.Row, item.Keys);
    }

    private MenuFlyout MenuFor(ShortcutRow row)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuIcons.Item(Strings.Get("Shortcuts_Add"), Icons.Add, () => WaitFor(row, null)));
        foreach (var keys in row.Shortcut.Keys)
        {
            var text = ShortcutKeys.TextOf(keys);
            menu.Items.Add(MenuIcons.Item(Strings.Format("Shortcuts_Remove", text), Icons.Delete, () =>
            {
                StopWaiting();
                ShortcutStore.Take(row.Id, keys);
                OfferUndo(Strings.Format("Shortcuts_Removed", text, row.Label));
            }));
        }
        if (row.Shortcut.IsChanged)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuIcons.Item(Strings.Get("Shortcuts_Reset"), "\uE777", () =>
            {
                StopWaiting();
                ShortcutStore.Reset(row.Id);
                OfferUndo(Strings.Format("Shortcuts_WasReset", row.Label));
            }));
        }
        return menu;
    }

    private void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ShortcutRow row } button) MenuFor(row).ShowAt(button);
    }

    private void OnRowMenuRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        // The keyboard asks from the row itself, the pointer from something inside it.
        var source = e.OriginalSource is ListViewItem own ? own.Content : (e.OriginalSource as FrameworkElement)?.DataContext;
        var row = source as ShortcutRow ?? (source as ShortcutKeyItem)?.Row;
        if (row is null || ActionList.ContainerFromItem(row) is not FrameworkElement container) return;
        e.Handled = true;
        if (e.TryGetPosition(container, out var point)) MenuFor(row).ShowAt(container, point);
        else MenuFor(row).ShowAt(container);
    }

    // ---- The bar at the bottom, undo and presets ----

    private void ShowNotice(string text, string? button, bool canCancel)
    {
        undoTimer.Stop();
        NoticeText.Text = text;
        NoticeButton.Content = button;
        NoticeButton.Visibility = (button is not null).ToVisibility();
        CancelButton.Visibility = canCancel.ToVisibility();
        NoticeBar.Visibility = Visibility.Visible;
    }

    private void HideNotice()
    {
        undoTimer.Stop();
        NoticeBar.Visibility = Visibility.Collapsed;
    }

    private void OfferUndo(string text)
    {
        ShowNotice(text, Strings.Get("Queue_Undo.Content"), canCancel: false);
        undoTimer.Start();
    }

    private void OnNoticeClick(object sender, RoutedEventArgs e)
    {
        if (takenKey is { } keys) Give(keys);
        else Undo();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => StopWaiting();

    private void Undo()
    {
        HideNotice();
        ShortcutStore.Undo();
    }

    private void OnUndoInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (waiting is null) Undo();
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isRefreshing || ActionList is null || PresetSwitch.SelectedIndex < 0) return;
        StopWaiting();
        HideNotice();
        ShortcutStore.UseCustom(PresetSwitch.SelectedIndex == 1);
    }
}
