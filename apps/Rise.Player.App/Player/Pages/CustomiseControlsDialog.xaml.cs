using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Rise.App.Player;

/// <summary>One of the dialog's tabs: a part of the now-playing bar, with how many controls it has.</summary>
public sealed partial class ControlsTabItem(TransportSection section, string label) : ObservableObject
{
    public TransportSection Section { get; } = section;

    public string Label { get; } = label;

    [ObservableProperty] public partial int Count { get; set; }

    // What a screen reader reads out for the tab.
    public override string ToString() => $"{Label}, {Count}";
}

/// <summary>
/// Arranges the now-playing bar: a preview of it, a tab for each part and the controls in that part. The view model holds
/// the layout and saves each change; this only shows it and passes on what is asked of it.
/// </summary>
public sealed partial class CustomiseControlsDialog : ContentDialog
{
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(8);
    private const double MaxLayoutWidth = 640;
    private const double MaxLayoutHeight = 720;
    // Below this the list needs the preview's room.
    private const double PreviewMinHeight = 520;

    private readonly PlayerViewModel viewModel;
    private readonly Dictionary<TransportControl, TransportChip> chips = Enum.GetValues<TransportControl>()
        .Where(control => control is not (TransportControl.None or TransportControl.Mute))
        .ToDictionary(control => control, TransportChip.For);
    private readonly Dictionary<TransportControl, ToggleButton> previewButtons = new();
    private readonly DispatcherTimer undoTimer = new() { Interval = UndoTime };
    private TransportSection section = TransportSection.Left;
    private TransportControl selected;
    private TransportControl dragged;
    private (TransportSection Section, int Index)? droppedAt;
    private bool isRefreshing;

    internal CustomiseControlsDialog(PlayerViewModel viewModel, Func<Task> reset)
    {
        this.viewModel = viewModel;
        TabItems =
        [
            new(TransportSection.Left, Strings.Get("Settings_ControlsLeft.Text")),
            new(TransportSection.Center, Strings.Get("Settings_ControlsCentre.Text")),
            new(TransportSection.Right, Strings.Get("Settings_ControlsRight.Text")),
            new(TransportSection.Overflow, Strings.Get("Settings_ControlsOverflow.Text")),
        ];
        InitializeComponent();
        new Controls.ScrollEdge(ScrolledAway, Controls.ScrollEdgePlace.Panel).Follow(ControlList);

        var title = Strings.Get("Settings_CustomiseControls.Header");
        TitleText.Text = title;
        ResetPrompt.Attach(ResetButton, title, async () =>
        {
            HideUndo();
            await reset();
        });
        AutomationProperties.SetName(this, title);
        SetName(CloseButton, Strings.Get("Common_Close"));
        SetName(MenuButton, LabelOf(TransportSection.Overflow));
        EmptyText.Text = Strings.Get("Controls_Empty");
        Describe(TimeRow, TimeLabel, TimeSwitch, "Settings_TimeOnSeekBar");
        Describe(ShuffleRow, ShuffleLabel, ShuffleSwitch, "Settings_ShuffleRepeatInQueue");

        undoTimer.Tick += (_, _) => HideUndo();
        Opened += OnOpened;
        Closing += OnClosing;
        Closed += OnClosed;
        Refresh();
    }

    public ObservableCollection<ControlsTabItem> TabItems { get; }

    public ObservableCollection<TransportChip> Rows { get; } = new();

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        viewModel.TransportLayoutChanged += OnLayoutChanged;
        XamlRoot.Changed += OnWindowChanged;
        FitToWindow();
        Refresh();
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        undoTimer.Stop();
        viewModel.TransportLayoutChanged -= OnLayoutChanged;
        XamlRoot.Changed -= OnWindowChanged;
    }

    private void OnWindowChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    // One size for every tab, so the dialog does not jump as they are changed.
    private void FitToWindow()
    {
        Layout.Width = Math.Clamp(XamlRoot.Size.Width - 96, 272, MaxLayoutWidth);
        Layout.Height = Math.Clamp(XamlRoot.Size.Height - 96, 320, MaxLayoutHeight);
        Preview.Visibility = (Layout.Height >= PreviewMinHeight).ToVisibility();
    }

    private static void SetName(FrameworkElement element, string name)
    {
        AutomationProperties.SetName(element, name);
        ToolTipService.SetToolTip(element, name);
    }

    private static void Describe(Grid row, TextBlock label, ToggleSwitch toggle, string key)
    {
        label.Text = Strings.Get($"{key}.Header");
        var description = Strings.Get($"{key}.Description");
        ToolTipService.SetToolTip(row, description);
        AutomationProperties.SetName(toggle, label.Text);
        AutomationProperties.SetHelpText(toggle, description);
    }

    private string LabelOf(TransportSection of) => TabItems.First(tab => tab.Section == of).Label;

    // ---- Showing the layout ----

    private void OnLayoutChanged(object? sender, EventArgs e) => Refresh();

    private TransportChip[] ChipsIn(TransportSection of) => viewModel.TransportLayout.Items(of)
        .Where(control => (viewModel.TransportShownElsewhere & control) == 0).Select(control => chips[control]).ToArray();

    private void Refresh()
    {
        isRefreshing = true;
        try
        {
            foreach (var tab in TabItems) tab.Count = ChipsIn(tab.Section).Length;
            Tabs.SelectedItem = TabItems.First(tab => tab.Section == section);
            PresetSwitch.SelectedIndex = viewModel.TransportPreset == TransportLayoutPreset.Custom ? 1 : 0;
            TimeSwitch.IsOn = viewModel.TimeOnSeekBar;
            ShuffleSwitch.IsOn = viewModel.ShuffleRepeatInQueue;
            ElapsedText.Visibility = TotalText.Visibility = viewModel.TimeOnSeekBar.ToVisibility();
            ShowRows();
            BuildPreview();
        }
        finally
        {
            isRefreshing = false;
        }
        ShowSelection();
    }

    // Changes only the rows that differ, so the list keeps its place and animates the move.
    private void ShowRows()
    {
        var shown = ChipsIn(section);
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (!shown.Contains(Rows[i])) Rows.RemoveAt(i);
        for (var i = 0; i < shown.Length; i++)
        {
            var from = Rows.IndexOf(shown[i]);
            if (from < 0) Rows.Insert(i, shown[i]);
            else if (from != i) Rows.Move(from, i);
        }
        EmptyState.Visibility = (shown.Length == 0).ToVisibility();
        // The menu has an order of its own, so there its rows can only be moved out.
        ControlList.CanReorderItems = section != TransportSection.Overflow;
    }

    private Border SectionBorder(TransportSection of) => of switch
    {
        TransportSection.Left => LeftSection,
        TransportSection.Center => CentreSection,
        TransportSection.Right => RightSection,
        _ => MenuSection,
    };

    private void BuildPreview()
    {
        previewButtons.Clear();
        foreach (var of in new[] { TransportSection.Left, TransportSection.Center, TransportSection.Right })
        {
            var panel = (TransportPanel)SectionBorder(of).Child;
            panel.Children.Clear();
            foreach (var chip in ChipsIn(of)) panel.Children.Add(previewButtons[chip.Control] = PreviewButton(chip, of));
        }
    }

    private ToggleButton PreviewButton(TransportChip chip, TransportSection of)
    {
        var button = new ToggleButton { Style = (Style)Application.Current.Resources["SidebarToolToggleButtonStyle"] };
        if (chip.Control == TransportControl.Time)
        {
            button.Width = double.NaN;
            button.Padding = new Thickness(8, 0, 8, 0);
        }
        button.Content = PreviewContent(chip);
        SetName(button, chip.Label);
        MakeDraggable(button, chip);
        button.Click += (_, _) =>
        {
            // The end of a drag over the button it began on is not a click.
            if (previewDrag is { IsMoving: true }) return;
            selected = chip.Control;
            ShowSection(of);
            ControlList.ScrollIntoView(chip);
        };
        return button;
    }

    private FrameworkElement PreviewContent(TransportChip chip) => chip.Control == TransportControl.Time
        ? new TextBlock { Text = ElapsedText.Text, VerticalAlignment = VerticalAlignment.Center }
        : new FontIcon { Glyph = chip.Glyph, FontFamily = chip.Font, FontSize = chip.Control == TransportControl.Play ? 20 : 15 };

    private void ShowSection(TransportSection of)
    {
        if (section != of)
        {
            section = of;
            isRefreshing = true;
            Tabs.SelectedItem = TabItems.First(tab => tab.Section == of);
            ShowRows();
            isRefreshing = false;
        }
        ShowSelection();
    }

    // The chosen control is marked in the list and in the preview.
    private void ShowSelection()
    {
        isRefreshing = true;
        ControlList.SelectedItem = Rows.FirstOrDefault(row => row.Control == selected);
        isRefreshing = false;
        foreach (var (control, button) in previewButtons) button.IsChecked = control == selected;
        ShowOpenSection(section);
    }

    private void ShowOpenSection(TransportSection open)
    {
        foreach (var tab in TabItems)
            SectionBorder(tab.Section).Style = (Style)Resources[tab.Section == open ? "PreviewOpenSectionStyle" : "PreviewSectionStyle"];
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // The selector also reports a choice before the rest of the dialog exists.
        if (isRefreshing || ControlList is null || Tabs.SelectedItem is not ControlsTabItem tab) return;
        ShowSection(tab.Section);
    }

    private void OnMenuSectionClick(object sender, RoutedEventArgs e) => ShowSection(TransportSection.Overflow);

    private void OnRowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (isRefreshing || dragged != TransportControl.None || ControlList.SelectedItem is not TransportChip chip) return;
        selected = chip.Control;
        ShowSelection();
    }

    // ---- Moving ----

    private void Move(TransportControl control, TransportSection to, int index)
    {
        var isSameSection = viewModel.TransportLayout.Items(to).Contains(control);
        selected = control;
        if (!viewModel.MoveTransportItem(control, to, index))
        {
            Refresh();
            return;
        }
        var name = chips[control].Label;
        UndoText.Text = isSameSection ? Strings.Format("Controls_Reordered", name) : Strings.Format("Controls_Moved", name, LabelOf(to));
        UndoBar.Visibility = Visibility.Visible;
        undoTimer.Stop();
        undoTimer.Start();
    }

    private void MoveBy(TransportChip chip, int steps)
    {
        var target = Rows.IndexOf(chip) + steps;
        if (section == TransportSection.Overflow || target < 0 || target >= Rows.Count) return;
        Move(chip.Control, section, target);
        ControlList.ScrollIntoView(chip);
        ControlList.UpdateLayout();
        (ControlList.ContainerFromItem(chip) as Control)?.Focus(FocusState.Keyboard);
    }

    private MenuFlyout MenuFor(TransportChip chip)
    {
        var menu = new MenuFlyout();
        void Add(string text, string? glyph, Action onClick, bool isEnabled = true)
        {
            var item = MenuIcons.Item(text, glyph, onClick);
            item.IsEnabled = isEnabled;
            menu.Items.Add(item);
        }
        if (section != TransportSection.Overflow)
        {
            var index = Rows.IndexOf(chip);
            Add(Strings.Get("Queue_MoveUp.Text"), Icons.MoveUp, () => MoveBy(chip, -1), index > 0);
            Add(Strings.Get("Queue_MoveDown.Text"), Icons.MoveDown, () => MoveBy(chip, 1), index < Rows.Count - 1);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        foreach (var tab in TabItems.Where(tab => tab.Section != section))
            Add(Strings.Format("Controls_MoveTo", tab.Label), null, () => Move(chip.Control, tab.Section, int.MaxValue));
        return menu;
    }

    private void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TransportChip chip } button) MenuFor(chip).ShowAt(button);
    }

    private void OnRowMenuRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        // The keyboard asks from the row itself, the pointer from something inside it.
        var chip = e.OriginalSource is ListViewItem { Content: TransportChip own } ? own : (e.OriginalSource as FrameworkElement)?.DataContext as TransportChip;
        if (chip is null || ControlList.ContainerFromItem(chip) is not FrameworkElement row) return;
        e.Handled = true;
        if (e.TryGetPosition(row, out var point)) MenuFor(chip).ShowAt(row, point);
        else MenuFor(chip).ShowAt(row);
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Up or VirtualKey.Down)) return;
        var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!alt || FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem { Content: TransportChip chip }) return;
        e.Handled = true;
        MoveBy(chip, e.Key == VirtualKey.Up ? -1 : 1);
    }

    // ---- Dragging ----

    private void OnRowDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not TransportChip chip) return;
        dragged = chip.Control;
        droppedAt = null;
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    // Every drop is carried out here, once the list has finished with its rows.
    private void OnRowDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        var control = dragged;
        dragged = TransportControl.None;
        if (control == TransportControl.None) return;
        if (droppedAt is { } place) Move(control, place.Section, place.Index);
        else if (e.DropResult == DataPackageOperation.Move && section != TransportSection.Overflow) Move(control, section, Rows.IndexOf(chips[control]));
        droppedAt = null;
    }

    private void AcceptDrag(DragEventArgs e, TransportSection to)
    {
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = Strings.Format("Controls_MoveTo", LabelOf(to));
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
    }

    private void OnTabsDragOver(object sender, DragEventArgs e)
    {
        if (dragged != TransportControl.None && TabAt(e) is { } tab) AcceptDrag(e, tab.Section);
    }

    private void OnTabsDrop(object sender, DragEventArgs e)
    {
        if (dragged == TransportControl.None || TabAt(e) is not { } tab) return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.Handled = true;
        droppedAt = (tab.Section, int.MaxValue);
    }

    private ControlsTabItem? TabAt(DragEventArgs e) => TabItems.FirstOrDefault(tab =>
        Tabs.ContainerFromItem(tab) is FrameworkElement container && e.GetPosition(container).X is var x && x >= 0 && x <= container.ActualWidth);

    private TransportSection SectionOf(object border) => TabItems.First(tab => SectionBorder(tab.Section) == border).Section;

    private void OnSectionDragOver(object sender, DragEventArgs e)
    {
        if (dragged != TransportControl.None) AcceptDrag(e, SectionOf(sender));
    }

    private void OnSectionDrop(object sender, DragEventArgs e)
    {
        if (dragged == TransportControl.None) return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.Handled = true;
        var to = SectionOf(sender);
        droppedAt = (to, IndexAt(to, e.GetPosition(Layout).X, dragged));
    }

    // ---- Dragging in the preview ----

    // How far the pointer goes before a press becomes a drag.
    private const double DragThreshold = 6;
    // How far above or below the bar still counts as on it.
    private const double DropReach = 20;
    // How far above the pointer the dragged button floats.
    private const double GhostLift = 12;

    // A press on a preview button, which becomes a drag once it moves.
    private sealed class PreviewDrag(TransportChip chip, ToggleButton button, Point start)
    {
        public TransportChip Chip { get; } = chip;

        public ToggleButton Button { get; } = button;

        public Point Start { get; } = start;

        public bool IsMoving { get; set; }

        public (TransportSection Section, int Index)? Target { get; set; }
    }

    private PreviewDrag? previewDrag;

    // The button holds the pointer from press to release, so its own events follow the whole drag. It also marks them as
    // handled, so they are asked for regardless.
    private void MakeDraggable(ToggleButton button, TransportChip chip)
    {
        // Otherwise a finger would pan the dialog.
        button.ManipulationMode = ManipulationModes.None;
        button.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(Layout);
            if (point.Properties.IsLeftButtonPressed) previewDrag = new(chip, button, point.Position);
        }), true);
        button.AddHandler(PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (previewDrag?.Button == button) DragPreviewTo(e.GetCurrentPoint(Layout).Position);
        }), true);
        // The button lets go of the pointer as it is released, and either event can come first.
        void Release(PointerRoutedEventArgs e)
        {
            if (previewDrag?.Button == button) EndPreviewDrag(isDropped: !e.GetCurrentPoint(Layout).IsInContact);
        }
        button.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, e) => Release(e)), true);
        button.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, e) => Release(e)), true);
        button.AddHandler(PointerCanceledEvent, new PointerEventHandler((_, _) =>
        {
            if (previewDrag?.Button == button) EndPreviewDrag(isDropped: false);
        }), true);
    }

    private void DragPreviewTo(Point point)
    {
        if (previewDrag is not { } drag) return;
        if (!drag.IsMoving)
        {
            if (Math.Abs(point.X - drag.Start.X) < DragThreshold && Math.Abs(point.Y - drag.Start.Y) < DragThreshold) return;
            drag.IsMoving = true;
            drag.Button.Opacity = 0.35;
            DragGhost.Child = PreviewContent(drag.Chip);
            DragLayer.Visibility = Visibility.Visible;
            DragGhost.UpdateLayout();
        }
        Canvas.SetLeft(DragGhost, point.X - DragGhost.ActualWidth / 2);
        // Above the pointer, so it does not cover the line where it will land.
        Canvas.SetTop(DragGhost, point.Y - DragGhost.ActualHeight - GhostLift);
        drag.Target = PlaceAt(point, drag.Chip.Control);
        ShowDropLine(drag);
        ShowOpenSection(drag.Target?.Section ?? section);
    }

    private void EndPreviewDrag(bool isDropped)
    {
        if (previewDrag is not { } drag) return;
        if (!drag.IsMoving)
        {
            previewDrag = null;
            return;
        }
        drag.Button.Opacity = 1;
        DragLayer.Visibility = Visibility.Collapsed;
        DragGhost.Child = null;
        // Left until the release is over, as its click may still be to come and the move replaces the button.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (previewDrag != drag) return;
            previewDrag = null;
            if (!isDropped || drag.Target is not { } target)
            {
                Refresh();
                return;
            }
            Move(drag.Chip.Control, target.Section, target.Index);
            ShowSection(target.Section);
            ControlList.ScrollIntoView(drag.Chip);
            if (previewButtons.TryGetValue(drag.Chip.Control, out var moved)) moved.Focus(FocusState.Programmatic);
        });
    }

    // Escape gives up a drag before it closes the dialog.
    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (previewDrag is not { IsMoving: true }) return;
        args.Cancel = true;
        EndPreviewDrag(isDropped: false);
    }

    private Rect BoundsOf(FrameworkElement element) =>
        element.TransformToVisual(Layout).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    // The part of the bar nearest the pointer, or the tab under it. Null when it is over neither.
    private (TransportSection Section, int Index)? PlaceAt(Point point, TransportControl moving)
    {
        var bar = BoundsOf(LeftSection);
        if (point.Y >= bar.Top - DropReach && point.Y <= bar.Bottom + DropReach)
        {
            var nearest = TabItems.Select(tab => tab.Section).MinBy(of =>
            {
                var bounds = BoundsOf(SectionBorder(of));
                return Math.Max(0, Math.Max(bounds.Left - point.X, point.X - bounds.Right));
            });
            return (nearest, IndexAt(nearest, point.X, moving));
        }
        return TabItems.FirstOrDefault(tab => Tabs.ContainerFromItem(tab) is FrameworkElement container && BoundsOf(container).Contains(point)) is { } over
            ? (over.Section, int.MaxValue)
            : null;
    }

    private ToggleButton[] OtherButtons(TransportSection of, TransportControl moving) => SectionBorder(of).Child is TransportPanel panel
        ? panel.Children.OfType<ToggleButton>().Where(button => button != previewButtons.GetValueOrDefault(moving)).ToArray()
        : [];

    // How many of the part's other buttons the pointer is past the middle of.
    private int IndexAt(TransportSection of, double x, TransportControl moving) => of == TransportSection.Overflow
        ? int.MaxValue
        : OtherButtons(of, moving).Count(button => BoundsOf(button) is var bounds && x > bounds.Left + bounds.Width / 2);

    // A line where the button will go. An empty part and the menu are filled in instead.
    private void ShowDropLine(PreviewDrag drag)
    {
        var others = drag.Target is { } place ? OtherButtons(place.Section, drag.Chip.Control) : [];
        DropLine.Visibility = (others.Length > 0).ToVisibility();
        if (others.Length == 0) return;
        var index = drag.Target!.Value.Index;
        var beside = BoundsOf(others[Math.Min(index, others.Length - 1)]);
        DropLine.Height = beside.Height;
        Canvas.SetLeft(DropLine, (index < others.Length ? beside.Left - 1 : beside.Right + 1) - DropLine.Width / 2);
        Canvas.SetTop(DropLine, beside.Top);
    }

    // ---- Undo and options ----

    private void HideUndo()
    {
        undoTimer.Stop();
        UndoBar.Visibility = Visibility.Collapsed;
    }

    private void Undo()
    {
        HideUndo();
        viewModel.UndoTransportMove();
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => Undo();

    private void OnUndoInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Undo();
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isRefreshing || ControlList is null || PresetSwitch.SelectedIndex < 0) return;
        HideUndo();
        viewModel.SelectTransportPreset(PresetSwitch.SelectedIndex == 1 ? TransportLayoutPreset.Custom : TransportLayoutPreset.Default);
    }

    private void OnTimeToggled(object sender, RoutedEventArgs e)
    {
        if (!isRefreshing) viewModel.SetTimeOnSeekBar(TimeSwitch.IsOn);
    }

    private void OnShuffleToggled(object sender, RoutedEventArgs e)
    {
        if (!isRefreshing) viewModel.SetShuffleRepeatInQueue(ShuffleSwitch.IsOn);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
