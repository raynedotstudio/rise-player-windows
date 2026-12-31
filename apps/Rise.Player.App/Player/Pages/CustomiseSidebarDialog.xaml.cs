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
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Rise.App.Player;

/// <summary>One of the dialog's tabs: a group of the sidebar, or what stands in none, with how much of it is shown.</summary>
public sealed partial class SidebarTabItem(string id, string label) : ObservableObject
{
    public string Id { get; } = id;

    [ObservableProperty] public partial string Label { get; set; } = label;

    [ObservableProperty] public partial int Count { get; set; }

    // What a screen reader reads out for the tab.
    public override string ToString() => $"{Label}, {Count}";
}

/// <summary>
/// Arranges the sidebar: a preview of it, a tab for each group and what is in that group. Pages and groups are moved alike,
/// into a group or between them. Each change is saved as it is made, and the sidebar behind the dialog follows.
/// </summary>
public sealed partial class CustomiseSidebarDialog : ContentDialog
{
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(8);
    private const double MaxLayoutWidth = 720;
    private const double MaxLayoutHeight = 720;
    // Below this the list needs the preview's room.
    private const double PreviewMinWidth = 560;

    // How near the edge of a group in the preview is beside it, not in it.
    private const double GroupEdge = 8;

    // Where a page or a group goes: ahead of another in that group, or to its end.
    private sealed record Place(string Group, string? Before);

    private readonly Dictionary<string, SidebarPage> pages = [];
    // What the preview has of the layout: a button for a page, a border for a group.
    private readonly Dictionary<string, FrameworkElement> previewParts = [];
    private readonly Stack<List<SidebarEntry>> undo = [];
    private readonly DispatcherTimer undoTimer = new() { Interval = UndoTime };
    private List<SidebarEntry> layout = [];
    // The group whose tab is open.
    private string group = SidebarLayout.Root;
    private string? selected;
    private string? dragged;
    // The groups that what is dragged can go in.
    private HashSet<string> allowed = [];
    private Place? droppedAt;
    private bool isDroppedOnPreview;
    private bool isRefreshing;

    internal CustomiseSidebarDialog(Func<Task> reset)
    {
        InitializeComponent();
        new ScrollEdge(ScrolledAway, ScrollEdgePlace.Panel).Follow(PageList);

        var title = Strings.Get("Settings_Group_Sidebar.Header");
        TitleText.Text = title;
        ResetPrompt.Attach(ResetButton, title, async () =>
        {
            HideUndo();
            undo.Clear();
            await reset();
            Refresh();
        });
        AutomationProperties.SetName(this, title);
        SetName(CloseButton, Strings.Get("Common_Close"));
        SetName(AddGroupButton, Strings.Get("Sidebar_AddGroup"));
        SetName(RemoveGroupButton, Strings.Get("Sidebar_RemoveGroup"));
        ToolTipService.SetToolTip(RemoveGroupButton, Strings.Get("Sidebar_RemoveGroupTip"));
        AutomationProperties.SetName(NameBox, Strings.Get("Sidebar_GroupName"));
        SetName(GroupUpButton, Strings.Get("Sidebar_GroupUp"));
        SetName(GroupDownButton, Strings.Get("Sidebar_GroupDown"));
        Label(GroupLabel, GroupSwitch, "Settings_SidebarShowGroup.Header");
        Label(HeadingLabel, HeadingSwitch, "Settings_SidebarShowHeader.Header");
        Label(CollapsibleLabel, CollapsibleSwitch, "Sidebar_Collapsible");
        ToolTipService.SetToolTip(CollapsibleLabel, Strings.Get("Sidebar_CollapsibleTip"));
        AutomationProperties.SetHelpText(CollapsibleSwitch, Strings.Get("Sidebar_CollapsibleTip"));
        Label(ColourLabel, ColourSwitch, "Sidebar_ColourfulIcons");

        undoTimer.Tick += (_, _) => HideUndo();
        Opened += OnOpened;
        Closing += OnClosing;
        Closed += OnClosed;
        Refresh();
    }

    public ObservableCollection<SidebarTabItem> TabItems { get; } = [];

    public ObservableCollection<SidebarPage> Rows { get; } = [];

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        HubSidebarStore.LayoutChanged += Refresh;
        PlayerSettingsStore.Instance.Changed += OnSettingChanged;
        XamlRoot.Changed += OnWindowChanged;
        FitToWindow();
        Refresh();
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        undoTimer.Stop();
        HubSidebarStore.LayoutChanged -= Refresh;
        PlayerSettingsStore.Instance.Changed -= OnSettingChanged;
        XamlRoot.Changed -= OnWindowChanged;
    }

    private void OnSettingChanged(string key)
    {
        if (key != SettingKey.HubColourfulIcons) return;
        foreach (var page in pages.Values) page.RefreshIcon();
        BuildPreview();
        ShowSelection();
    }

    private void OnWindowChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    // One size for every tab, so the dialog does not jump as they are changed.
    private void FitToWindow()
    {
        Layout.Width = Math.Clamp(XamlRoot.Size.Width - 96, 272, MaxLayoutWidth);
        Layout.Height = Math.Clamp(XamlRoot.Size.Height - 96, 320, MaxLayoutHeight);
        PreviewCard.Visibility = (Layout.Width >= PreviewMinWidth).ToVisibility();
    }

    private static void SetName(FrameworkElement element, string name)
    {
        AutomationProperties.SetName(element, name);
        ToolTipService.SetToolTip(element, name);
    }

    private static void Label(TextBlock label, FrameworkElement control, string key)
    {
        label.Text = Strings.Get(key);
        AutomationProperties.SetName(control, label.Text);
    }

    // ---- Showing the layout ----

    private SidebarEntry EntryOf(string id) => SidebarLayout.Find(layout, id)!;

    private SidebarTabItem TabOf(string id) => TabItems.First(tab => tab.Id == id);

    // Without the extension for them there are no devices to list, so there is nothing to arrange.
    private SidebarEntry[] EntriesIn(string of) =>
        [.. SidebarLayout.ItemsOf(layout, of).Where(entry => entry.Id != "devices" || ExtensionRegistry.HasDevices)];

    // Whether a group is in the sidebar, which it is not when one around it is hidden.
    private bool IsShown(string of) => of == SidebarLayout.Root || (EntryOf(of).Visible && IsShown(SidebarLayout.GroupOf(layout, of)));

    private void Refresh()
    {
        layout = HubSidebarStore.LoadLayout();
        // An added group can be gone again.
        if (group != SidebarLayout.Root && SidebarLayout.Find(layout, group) is null) group = SidebarLayout.Root;
        isRefreshing = true;
        try
        {
            foreach (var (entry, of) in SidebarLayout.All(layout))
            {
                if (!pages.TryGetValue(entry.Id, out var page)) pages[entry.Id] = page = new SidebarPage(entry, OnPageToggled);
                page.Label = SidebarPage.TitleOf(entry);
                page.IsShown = entry.Visible;
                page.IsGroupShown = IsShown(of);
            }
            ShowTabs();
            ShowGroupRows();
            BuildPreview();
        }
        finally
        {
            isRefreshing = false;
        }
        ShowSelection();
    }

    private void ShowTabs()
    {
        string[] shown = [SidebarLayout.Root, .. SidebarLayout.All(layout).Where(own => own.Entry.Group is not null).Select(own => own.Entry.Id)];
        for (var i = TabItems.Count - 1; i >= 0; i--)
            if (!shown.Contains(TabItems[i].Id)) TabItems.RemoveAt(i);
        for (var i = 0; i < shown.Length; i++)
        {
            var id = shown[i];
            var label = id == SidebarLayout.Root ? Strings.Get("Sidebar_Main") : pages[id].Label;
            if (TabItems.All(own => own.Id != id)) TabItems.Insert(i, new SidebarTabItem(id, label));
            var tab = TabOf(id);
            tab.Label = label;
            tab.Count = IsShown(id) ? EntriesIn(id).Count(entry => entry.Visible) : 0;
            if (TabItems.IndexOf(tab) is var from && from != i) TabItems.Move(from, i);
        }
    }

    // Changes only the rows that differ, so the list keeps its place and animates the move.
    private void ShowGroupRows()
    {
        Tabs.SelectedItem = TabOf(group);
        var entry = SidebarLayout.Find(layout, group);
        GroupCard.Visibility = (entry is not null).ToVisibility();
        NameBox.Tag = group;
        if (entry?.Group is { } own)
        {
            NameRow.Visibility = (own.Name is not null).ToVisibility();
            NameBox.Text = own.Name ?? string.Empty;
            GroupSwitch.IsOn = entry.Visible;
            // A group that folds away does so under its heading.
            HeadingSwitch.IsOn = own.ShowHeader || own.Collapsible;
            HeadingSwitch.IsEnabled = entry.Visible && !own.Collapsible;
            CollapsibleSwitch.IsOn = own.Collapsible;
            CollapsibleSwitch.IsEnabled = entry.Visible;
            var siblings = SidebarLayout.ItemsOf(layout, SidebarLayout.GroupOf(layout, group));
            GroupUpButton.IsEnabled = siblings[0] != entry;
            GroupDownButton.IsEnabled = siblings[^1] != entry;
        }

        var shown = EntriesIn(group).Select(item => pages[item.Id]).ToArray();
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (!shown.Contains(Rows[i])) Rows.RemoveAt(i);
        for (var i = 0; i < shown.Length; i++)
        {
            var from = Rows.IndexOf(shown[i]);
            if (from < 0) Rows.Insert(i, shown[i]);
            else if (from != i) Rows.Move(from, i);
        }
        EmptyState.Visibility = (shown.Length == 0).ToVisibility();
    }

    private void BuildPreview()
    {
        previewParts.Clear();
        Preview.Children.Clear();
        AddToPreview(Preview, SidebarLayout.Root);
    }

    private void AddToPreview(StackPanel to, string of)
    {
        foreach (var entry in EntriesIn(of).Where(entry => entry.Visible))
        {
            FrameworkElement part;
            if (entry.Group is null) part = PreviewButton(pages[entry.Id], of);
            else
            {
                var list = new StackPanel { Spacing = 2, Children = { PreviewHandle(entry) } };
                AddToPreview(list, entry.Id);
                part = new Border { Child = list, Style = (Style)Resources["PreviewGroupStyle"] };
            }
            previewParts[entry.Id] = part;
            to.Children.Add(part);
        }
    }

    // The top of a group, which the whole group is dragged by. It has the group's heading when the sidebar shows one.
    private ToggleButton PreviewHandle(SidebarEntry entry)
    {
        var page = pages[entry.Id];
        var isCollapsible = entry.Group!.Collapsible;
        var hasHeading = entry.Group.ShowHeader || isCollapsible;
        var grip = new FontIcon { Glyph = "\uE76F", FontSize = 12, Opacity = 0.6 };
        Grid.SetColumn(grip, 2);
        var content = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(), new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } }, Children = { grip } };
        if (isCollapsible)
        {
            var chevron = new FontIcon { Glyph = Icons.MoveDown, FontSize = 12 };
            Grid.SetColumn(chevron, 1);
            content.Children.Add(chevron);
            content.Children.Add(PreviewContent(page));
        }
        else if (hasHeading) content.Children.Add(new TextBlock { Text = page.Label, Style = (Style)Resources["PreviewHeadingStyle"] });
        var button = new ToggleButton { Style = (Style)Resources["PreviewPageStyle"], Content = content };
        if (!hasHeading) button.Height = 20;
        SetName(button, page.Label);
        MakeDraggable(button, page);
        button.Click += (_, _) =>
        {
            button.IsChecked = false;
            if (previewDrag is not { IsMoving: true }) ShowGroup(page.Id);
        };
        return button;
    }

    private ToggleButton PreviewButton(SidebarPage page, string of)
    {
        var button = new ToggleButton { Style = (Style)Resources["PreviewPageStyle"], Content = PreviewContent(page) };
        AutomationProperties.SetName(button, page.Label);
        MakeDraggable(button, page);
        button.Click += (_, _) =>
        {
            // The end of a drag over the button it began on is not a click.
            if (previewDrag is { IsMoving: true }) return;
            selected = page.Id;
            ShowGroup(of);
            PageList.ScrollIntoView(page);
        };
        return button;
    }

    private static Grid PreviewContent(SidebarPage page)
    {
        var label = new TextBlock { Text = page.Label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        return new Grid
        {
            ColumnSpacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions = { new() { Width = GridLength.Auto }, new() },
            Children = { SidebarIcons.Create(page.Id), label },
        };
    }

    private void ShowGroup(string of)
    {
        KeepName();
        if (group != of)
        {
            group = of;
            isRefreshing = true;
            ShowGroupRows();
            isRefreshing = false;
        }
        ShowSelection();
    }

    // The chosen row is marked in the list and in the preview.
    private void ShowSelection()
    {
        isRefreshing = true;
        PageList.SelectedItem = Rows.FirstOrDefault(row => row.Id == selected);
        isRefreshing = false;
        foreach (var (id, part) in previewParts)
            if (part is ToggleButton button) button.IsChecked = id == selected;
        ShowOpenGroup(group);
    }

    private void ShowOpenGroup(string open)
    {
        foreach (var (id, part) in previewParts)
            if (part is Border border) border.Style = (Style)Resources[id == open ? "PreviewOpenGroupStyle" : "PreviewGroupStyle"];
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // The selector also reports a choice before the rest of the dialog exists.
        if (isRefreshing || PageList is null || Tabs.SelectedItem is not SidebarTabItem tab) return;
        ShowGroup(tab.Id);
    }

    private void OnRowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (isRefreshing || dragged is not null || PageList.SelectedItem is not SidebarPage page) return;
        selected = page.Id;
        ShowSelection();
    }

    // ---- Changing it ----

    // Saving raises LayoutChanged, which shows the new layout here and in the sidebar.
    private void Save(List<SidebarEntry> changed, string? undoText = null)
    {
        undo.Push(HubSidebarStore.LoadLayout());
        HideUndo();
        HubSidebarStore.SaveLayout(changed);
        if (undoText is null) return;
        UndoText.Text = undoText;
        UndoBar.Visibility = Visibility.Visible;
        undoTimer.Start();
    }

    private void OnPageToggled(SidebarPage page)
    {
        if (isRefreshing) return;
        EntryOf(page.Id).Visible = page.IsShown;
        Save(layout);
    }

    private void OnGroupToggled(object sender, RoutedEventArgs e)
    {
        if (isRefreshing) return;
        EntryOf(group).Visible = GroupSwitch.IsOn;
        Save(layout);
    }

    private void OnHeadingToggled(object sender, RoutedEventArgs e)
    {
        if (isRefreshing) return;
        EntryOf(group).Group!.ShowHeader = HeadingSwitch.IsOn;
        Save(layout);
    }

    private void OnCollapsibleToggled(object sender, RoutedEventArgs e)
    {
        if (isRefreshing) return;
        var own = EntryOf(group).Group!;
        own.Collapsible = CollapsibleSwitch.IsOn;
        own.Expanded = true;
        Save(layout);
    }

    private void OnGroupUpClick(object sender, RoutedEventArgs e) => MoveOpenGroup(SidebarEdit.Up);

    private void OnGroupDownClick(object sender, RoutedEventArgs e) => MoveOpenGroup(SidebarEdit.Down);

    private void MoveOpenGroup(SidebarEdit edit)
    {
        if (SidebarLayoutEditor.Apply(layout, group, edit) is { } moved) Save(moved, Strings.Format("Controls_Reordered", pages[group].Label));
        // At either end the button pressed is switched off, and would lose the keyboard.
        if (!GroupUpButton.IsEnabled) GroupDownButton.Focus(FocusState.Programmatic);
        else if (!GroupDownButton.IsEnabled) GroupUpButton.Focus(FocusState.Programmatic);
    }

    private void OnAddGroupClick(object sender, RoutedEventArgs e)
    {
        KeepName();
        if (SidebarLayoutEditor.AddGroup(layout, Strings.Get("Sidebar_NewGroup")) is not { } added) return;
        Save(added);
        ShowGroup(added[^1].Id);
        // Ready to be given a name.
        PageList.UpdateLayout();
        NameBox.Focus(FocusState.Programmatic);
        NameBox.SelectAll();
    }

    private void OnRemoveGroupClick(object sender, RoutedEventArgs e)
    {
        var name = TabOf(group).Label;
        if (SidebarLayoutEditor.RemoveGroup(layout, group) is not { } left) return;
        Save(left, Strings.Format("Sidebar_GroupRemoved", name));
        AddGroupButton.Focus(FocusState.Programmatic);
    }

    // Takes up the name in the box. An empty one is put back.
    private void KeepName()
    {
        if (isRefreshing || NameBox.Tag is not string id || SidebarLayout.Find(layout, id)?.Group?.Name is not { } name) return;
        var typed = NameBox.Text.Trim();
        if (typed == name) return;
        if (SidebarLayoutEditor.RenameGroup(layout, id, typed) is { } renamed) Save(renamed);
        else NameBox.Text = name;
    }

    private void OnNameLostFocus(object sender, RoutedEventArgs e) => KeepName();

    private void OnNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        KeepName();
    }

    private static bool IsSameOrder(List<SidebarEntry> one, List<SidebarEntry> other) =>
        SidebarLayout.All(one).Select(own => (own.Entry.Id, own.Group)).SequenceEqual(SidebarLayout.All(other).Select(own => (own.Entry.Id, own.Group)));

    // Groups only go so deep, and never inside themselves.
    private HashSet<string> GroupsFor(string id) =>
        [.. TabItems.Select(tab => tab.Id).Where(of => SidebarLayoutEditor.Place(layout, id, of, null) is not null)];

    /// <param name="show">Whether something hidden is shown too, when it is put in the preview.</param>
    private void Move(string id, Place to, bool show = false)
    {
        selected = id;
        var from = SidebarLayout.GroupOf(layout, id);
        var moved = SidebarLayoutEditor.Place(layout, id, to.Group, to.Before);
        var isShown = show && !pages[id].IsShown;
        if (moved is null || (!isShown && IsSameOrder(moved, layout)))
        {
            Refresh();
            return;
        }
        if (isShown) SidebarLayout.Find(moved, id)!.Visible = true;
        var name = pages[id].Label;
        Save(moved, from == to.Group ? Strings.Format("Controls_Reordered", name) : Strings.Format("Controls_Moved", name, TabOf(to.Group).Label));
    }

    private void MoveBy(SidebarPage page, int steps)
    {
        var target = Rows.IndexOf(page) + steps;
        if (target < 0 || target >= Rows.Count) return;
        // Down is ahead of the row after the one it passes.
        var before = steps < 0 ? target : target + 1;
        Move(page.Id, new Place(group, before < Rows.Count ? Rows[before].Id : null));
        PageList.ScrollIntoView(page);
        PageList.UpdateLayout();
        (PageList.ContainerFromItem(page) as Control)?.Focus(FocusState.Keyboard);
    }

    private MenuFlyout MenuFor(SidebarPage page)
    {
        var menu = new MenuFlyout();
        void Add(string text, string? glyph, Action onClick, bool isEnabled = true)
        {
            var item = MenuIcons.Item(text, glyph, onClick);
            item.IsEnabled = isEnabled;
            menu.Items.Add(item);
        }
        if (page.IsGroup)
        {
            Add(Strings.Get("Sidebar_OpenGroup"), Icons.Open, () => ShowGroup(page.Id));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        var index = Rows.IndexOf(page);
        Add(Strings.Get("Queue_MoveUp.Text"), Icons.MoveUp, () => MoveBy(page, -1), index > 0);
        Add(Strings.Get("Queue_MoveDown.Text"), Icons.MoveDown, () => MoveBy(page, 1), index < Rows.Count - 1);
        menu.Items.Add(new MenuFlyoutSeparator());
        var groups = GroupsFor(page.Id);
        foreach (var tab in TabItems.Where(tab => tab.Id != group && groups.Contains(tab.Id)))
            Add(Strings.Format("Controls_MoveTo", tab.Label), null, () => Move(page.Id, new Place(tab.Id, null)));
        return menu;
    }

    private void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPage page } button) MenuFor(page).ShowAt(button);
    }

    private void OnRowMenuRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        // The keyboard asks from the row itself, the pointer from something inside it.
        var page = e.OriginalSource is ListViewItem { Content: SidebarPage own } ? own : (e.OriginalSource as FrameworkElement)?.DataContext as SidebarPage;
        if (page is null || PageList.ContainerFromItem(page) is not FrameworkElement row) return;
        e.Handled = true;
        if (e.TryGetPosition(row, out var point)) MenuFor(page).ShowAt(row, point);
        else MenuFor(page).ShowAt(row);
    }

    private void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SidebarPage { IsGroup: true } page) ShowGroup(page.Id);
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && FocusManager.GetFocusedElement(XamlRoot) is ListViewItem { Content: SidebarPage { IsGroup: true } opened })
        {
            e.Handled = true;
            ShowGroup(opened.Id);
            return;
        }
        if (e.Key is not (VirtualKey.Up or VirtualKey.Down)) return;
        var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!alt || FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem { Content: SidebarPage page }) return;
        e.Handled = true;
        MoveBy(page, e.Key == VirtualKey.Up ? -1 : 1);
    }

    // ---- Dragging a row or a tab ----

    private void OnDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        var id = e.Items.FirstOrDefault() switch
        {
            SidebarPage page => page.Id,
            SidebarTabItem tab => tab.Id,
            _ => SidebarLayout.Root,
        };
        // The first tab is the sidebar itself.
        if (id == SidebarLayout.Root)
        {
            e.Cancel = true;
            return;
        }
        dragged = id;
        allowed = GroupsFor(id);
        droppedAt = null;
        isDroppedOnPreview = false;
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    // Every drop is carried out in these two, once the list has finished with its rows.
    private void OnRowDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        if (EndDrag() is not { } id) return;
        if (droppedAt is { } place) Move(id, place, isDroppedOnPreview);
        else if (e.DropResult == DataPackageOperation.Move)
        {
            var next = Rows.IndexOf(pages[id]) + 1;
            Move(id, new Place(group, next < Rows.Count ? Rows[next].Id : null));
        }
        else ShowOpenGroup(group);
    }

    private void OnTabDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        if (EndDrag() is not { } id) return;
        if (droppedAt is { } place) Move(id, place, isDroppedOnPreview);
        else ShowOpenGroup(group);
    }

    private string? EndDrag()
    {
        var id = dragged;
        dragged = null;
        DropLine.Visibility = Visibility.Collapsed;
        return id;
    }

    private void AcceptDrag(DragEventArgs e, string to)
    {
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = Strings.Format("Controls_MoveTo", TabOf(to).Label);
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
    }

    private void OnTabsDragOver(object sender, DragEventArgs e)
    {
        if (dragged is not null && TabAt(e.GetPosition(Layout)) is { } tab) AcceptDrag(e, tab.Id);
    }

    private void OnTabsDrop(object sender, DragEventArgs e)
    {
        if (dragged is null || TabAt(e.GetPosition(Layout)) is not { } tab) return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.Handled = true;
        droppedAt = new Place(tab.Id, null);
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (dragged is null) return;
        var place = PlaceInPreview(e.GetPosition(Layout), dragged);
        AcceptDrag(e, place.Group);
        ShowDropLine(place, dragged);
        ShowOpenGroup(place.Group);
    }

    private void OnPreviewDragLeave(object sender, DragEventArgs e)
    {
        DropLine.Visibility = Visibility.Collapsed;
        ShowOpenGroup(group);
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        DropLine.Visibility = Visibility.Collapsed;
        if (dragged is null) return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.Handled = true;
        droppedAt = PlaceInPreview(e.GetPosition(Layout), dragged);
        isDroppedOnPreview = true;
    }

    // ---- Dragging in the preview ----

    // How far the pointer goes before a press becomes a drag.
    private const double DragThreshold = 6;
    // How far right of the pointer what is dragged floats, so it does not cover the line where it will land.
    private const double GhostGap = 16;

    // A press on a page or the top of a group, which becomes a drag once it moves.
    private sealed class PreviewDrag(SidebarPage page, ToggleButton button, Point start)
    {
        public SidebarPage Page { get; } = page;

        public ToggleButton Button { get; } = button;

        public Point Start { get; } = start;

        public bool IsMoving { get; set; }

        public Place? Target { get; set; }
    }

    private PreviewDrag? previewDrag;

    // The button holds the pointer from press to release, so its own events follow the whole drag. It also marks them as
    // handled, so they are asked for regardless.
    private void MakeDraggable(ToggleButton button, SidebarPage page)
    {
        // Otherwise a finger would scroll the preview.
        button.ManipulationMode = ManipulationModes.None;
        button.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(Layout);
            if (point.Properties.IsLeftButtonPressed) previewDrag = new(page, button, point.Position);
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
            allowed = GroupsFor(drag.Page.Id);
            previewParts[drag.Page.Id].Opacity = 0.35;
            DragGhost.Child = PreviewContent(drag.Page);
            DragGhost.Visibility = Visibility.Visible;
            DragGhost.UpdateLayout();
        }
        Canvas.SetLeft(DragGhost, point.X + GhostGap);
        Canvas.SetTop(DragGhost, point.Y - DragGhost.ActualHeight / 2);
        drag.Target = PlaceAt(point, drag.Page.Id);
        ShowDropLine(drag.Target, drag.Page.Id);
        ShowOpenGroup(drag.Target?.Group ?? group);
    }

    private void EndPreviewDrag(bool isDropped)
    {
        if (previewDrag is not { } drag) return;
        if (!drag.IsMoving)
        {
            previewDrag = null;
            return;
        }
        if (previewParts.TryGetValue(drag.Page.Id, out var part)) part.Opacity = 1;
        DragGhost.Visibility = DropLine.Visibility = Visibility.Collapsed;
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
            Move(drag.Page.Id, target);
            ShowGroup(target.Group);
            PageList.ScrollIntoView(drag.Page);
            if (previewParts.TryGetValue(drag.Page.Id, out var moved) && moved is ToggleButton button) button.Focus(FocusState.Programmatic);
        });
    }

    // Escape gives up a drag before it closes the dialog.
    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (previewDrag is not { IsMoving: true })
        {
            KeepName();
            return;
        }
        args.Cancel = true;
        EndPreviewDrag(isDropped: false);
    }

    private Rect BoundsOf(FrameworkElement element) =>
        element.TransformToVisual(Layout).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    // A place in the preview, or the end of the group whose tab is under the pointer. Null when it is over neither.
    private Place? PlaceAt(Point point, string moving) => BoundsOf(PreviewCard).Contains(point) ? PlaceInPreview(point, moving)
        : TabAt(point) is { } tab ? new Place(tab.Id, null)
        : null;

    // Only a tab that what is dragged can go to.
    private SidebarTabItem? TabAt(Point point) => TabItems.FirstOrDefault(tab =>
        allowed.Contains(tab.Id) && Tabs.ContainerFromItem(tab) is FrameworkElement container && BoundsOf(container).Contains(point));

    // In the group under the pointer when it can go there, or else beside it.
    private Place PlaceInPreview(Point point, string moving, string of = SidebarLayout.Root)
    {
        var others = OthersIn(of, moving);
        foreach (var id in others.Where(allowed.Contains))
        {
            var bounds = BoundsOf(previewParts[id]);
            if (point.Y > bounds.Top + GroupEdge && point.Y < bounds.Bottom - GroupEdge) return PlaceInPreview(point, moving, id);
        }
        return new Place(of, others.FirstOrDefault(id => BoundsOf(previewParts[id]) is var bounds && point.Y < bounds.Top + bounds.Height / 2));
    }

    // What the preview has in a group, but for what is on the move.
    private string[] OthersIn(string of, string moving) =>
        [.. SidebarLayout.ItemsOf(layout, of).Select(entry => entry.Id).Where(id => id != moving && previewParts.ContainsKey(id))];

    // A line where it will go. An empty group has none.
    private void ShowDropLine(Place? place, string moving)
    {
        var others = place is null ? [] : OthersIn(place.Group, moving);
        if (others.Length == 0)
        {
            DropLine.Visibility = Visibility.Collapsed;
            return;
        }
        var beside = BoundsOf(previewParts[place!.Before ?? others[^1]]);
        var top = place.Before is null ? beside.Bottom + 1 : beside.Top - 1;
        var view = BoundsOf(PreviewScroll);
        DropLine.Visibility = (top >= view.Top - 4 && top <= view.Bottom).ToVisibility();
        DropLine.Width = beside.Width;
        Canvas.SetLeft(DropLine, beside.Left);
        Canvas.SetTop(DropLine, top - DropLine.Height / 2);
    }

    // ---- Undo ----

    private void HideUndo()
    {
        undoTimer.Stop();
        UndoBar.Visibility = Visibility.Collapsed;
    }

    private void Undo()
    {
        HideUndo();
        if (undo.TryPop(out var before)) HubSidebarStore.SaveLayout(before);
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => Undo();

    private void OnUndoInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Undo();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
