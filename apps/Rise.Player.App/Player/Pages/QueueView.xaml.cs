using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace Rise.App.Player;

public enum QueueTabSize { Icon, Name, Full }

/// <summary>One of the queue panel's tabs, with how many songs its list has.</summary>
public sealed partial class QueueTabItem(QueueTab tab, string label) : ObservableObject
{
    public QueueTab Tab { get; } = tab;

    public string Label { get; } = label;

    public string Glyph { get; } = tab switch
    {
        QueueTab.History => "\uE81C",
        QueueTab.Album => "\uE93C",
        _ => "\uE90B",
    };

    [ObservableProperty] public partial int Count { get; set; }

    /// <summary>How much of the tab there is room for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIcon), nameof(IsNamed), nameof(IsCounted), nameof(Hint))]
    public partial QueueTabSize Size { get; set; } = QueueTabSize.Full;

    public bool IsIcon => Size == QueueTabSize.Icon;

    public bool IsNamed => Size != QueueTabSize.Icon;

    public bool IsCounted => Size == QueueTabSize.Full;

    // An icon does not say what it stands for.
    public string? Hint => IsIcon ? ToString() : null;

    // What a screen reader reads out for the tab.
    public override string ToString() => $"{Label}, {Count}";
}

/// <summary>
/// The queue panel: the song playing, what is up next and what has played, with search, selection and undo. The view
/// model holds the queue; this only shows it and passes on what is asked of it.
/// </summary>
public sealed partial class QueueView : UserControl
{
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(8);

    private readonly QueueListAnimator animator;
    private readonly DispatcherTimer undoTimer = new() { Interval = UndoTime };
    // While one song gives way to the next, the album has no other songs for a moment, which is no reason to take its tab.
    private readonly DispatcherTimer albumTabTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Func<QueueNavigation> navigation;
    private readonly bool isUnderPlayer;
    private double width;
    private readonly Dictionary<QueueTab, QueueTabItem> tabs;

    /// <param name="isUnderPlayer">In a compact overlay, where the song playing is right above and there is less room.</param>
    internal QueueView(PlayerViewModel viewModel, Func<QueueNavigation> navigation, bool isUnderPlayer = false)
    {
        ViewModel = viewModel;
        this.isUnderPlayer = isUnderPlayer;
        this.navigation = navigation;
        tabs = PlayerSettingsStore.Instance.QueueTabs.ToDictionary(tab => tab, tab => new QueueTabItem(tab, Strings.Get($"Queue_Tab{tab}.Text")));
        InitializeComponent();
        PinButton.Visibility = SmartQueueCard.Visibility = (!isUnderPlayer).ToVisibility();
        if (isUnderPlayer)
        {
            // Search and adding files are in the menu.
            TitleArea.Visibility = AddButton.Visibility = SearchButton.Visibility = Visibility.Collapsed;
            // Without the title the buttons lie over the end of the tabs.
            Grid.SetRow(QueueTools, Grid.GetRow(Tabs));
            QueueTools.Margin = new Thickness(0, -5, 4, 0);
            QueueTools.VerticalAlignment = VerticalAlignment.Top;
        }
        ShowTabCounts();
        ShowTabs();
        SidebarPanelLook.Apply(Root, QueueTools);
        animator = new QueueListAnimator(QueueList, WaveformBars, DispatcherQueue);
        undoTimer.Tick += (_, _) => HideUndo();
        albumTabTimer.Tick += (_, _) => ShowTabs();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.QueueChanged += (_, _) => OnQueueChanged();
        ViewModel.QueueShuffleChanging += (_, _) => { if (IsShown) animator.SlideIn(); };
        ShowEmptyState();
    }

    public PlayerViewModel ViewModel { get; }

    /// <summary>The tabs in the user's order. The album's is only there while other songs of it are in the queue.</summary>
    public ObservableCollection<QueueTabItem> TabItems { get; } = new();

    private bool IsShown => ActualHeight > 0 && Visibility == Visibility.Visible && Parent is not FrameworkElement { Visibility: Visibility.Collapsed };

    private bool IsSelecting => QueueList.SelectionMode == ListViewSelectionMode.Multiple;

    public Visibility NowPlayingVisibility(object? song) => (song is not null && !isUnderPlayer).ToVisibility();

    /// <summary>Shuffle and repeat are only in the menu where there is less room.</summary>
    public Visibility ShuffleRepeatVisibility(bool isWanted) => (isWanted && !isUnderPlayer).ToVisibility();

    /// <summary>Runs the bars on the song playing, only while they can be seen moving.</summary>
    internal void SetWaveformRunning(bool isRunning) => animator.SetWaveformRunning(isRunning);

    /// <summary>What the panel looks like each time it opens: the tab the user keeps first, from the top.</summary>
    internal void ShowFromTop()
    {
        StopSelecting();
        CloseSearch();
        // The tabs may have been put in another order in the other sidebar.
        ShowTabs();
        ViewModel.QueueTab = TabItems[0].Tab;
        ShowTab();
        if (ViewModel.ShownQueueItems.Count > 0) QueueList.ScrollIntoView(ViewModel.ShownQueueItems[0]);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.UpNextCount) or nameof(PlayerViewModel.PlayedCount) or nameof(PlayerViewModel.AlbumCount)) ShowTabCounts();
        if (e.PropertyName == nameof(PlayerViewModel.AlbumCount))
        {
            if (ViewModel.AlbumCount > 0) ShowTabs();
            else albumTabTimer.Start();
        }
        if (e.PropertyName != nameof(PlayerViewModel.QueueUndoText)) return;
        undoTimer.Stop();
        var canUndo = ViewModel.QueueUndoText.Length > 0;
        UndoBar.Visibility = canUndo.ToVisibility();
        if (canUndo) undoTimer.Start();
    }

    // The bar goes, but Ctrl+Z still undoes the change.
    private void HideUndo()
    {
        undoTimer.Stop();
        UndoBar.Visibility = Visibility.Collapsed;
    }

    private void OnQueueChanged()
    {
        ShowEmptyState();
        ShowSelectionCount();
    }

    private void ShowEmptyState()
    {
        var isEmpty = ViewModel.ShownQueueItems.Count == 0;
        EmptyState.Visibility = isEmpty.ToVisibility();
        if (!isEmpty) return;
        var isSearching = !string.IsNullOrWhiteSpace(ViewModel.QueueFilter);
        var (glyph, text) = ViewModel.QueueTab switch
        {
            _ when isSearching => ("\uE721", "Queue_NoMatches"),
            QueueTab.History => ("\uE81C", "Queue_HistoryEmpty"),
            QueueTab.Album => ("\uE93C", "Queue_AlbumEmpty"),
            _ => ("\uE90B", "Queue_UpNextEmpty"),
        };
        EmptyIcon.Glyph = glyph;
        EmptyText.Text = Strings.Get(text);
        EmptyAddButton.Visibility = (!isSearching && ViewModel.QueueTab == QueueTab.UpNext).ToVisibility();
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // The selector also reports the choice it starts with, before the rest of the panel exists, and loses its choice
        // for a moment while the chosen tab is moved.
        if (QueueList is null || Tabs.SelectedItem is not QueueTabItem item || item.Tab == ViewModel.QueueTab) return;
        StopSelecting();
        ViewModel.QueueTab = item.Tab;
        FitTabs();
        if (ViewModel.ShownQueueItems.Count > 0) QueueList.ScrollIntoView(ViewModel.ShownQueueItems[0]);
    }

    private void ShowTab()
    {
        FitTabs();
        Tabs.SelectedItem = TabItems.FirstOrDefault(item => item.Tab == ViewModel.QueueTab);
    }

    // Before the tabs are laid out, as they only look once at whether they need their scroll buttons.
    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize)
    {
        width = availableSize.Width;
        FitTabs();
        return base.MeasureOverride(availableSize);
    }

    // How much the chosen tab and the others show, from the most to the least.
    private static readonly (QueueTabSize Chosen, QueueTabSize Others)[] TabFits =
        [(QueueTabSize.Full, QueueTabSize.Full), (QueueTabSize.Full, QueueTabSize.Name), (QueueTabSize.Full, QueueTabSize.Icon), (QueueTabSize.Name, QueueTabSize.Icon), (QueueTabSize.Icon, QueueTabSize.Icon)];

    // Under the player there is not always room for every name.
    private void FitTabs()
    {
        if (!isUnderPlayer || double.IsInfinity(width) || width <= 0) return;
        const double tabSides = 26, iconWidth = 16, gap = 5, countGap = 8;
        var room = width - Root.Padding.Left - Root.Padding.Right - Tabs.Margin.Right;
        var fit = TabFits.FirstOrDefault(fit => TabItems.Sum(item => tabSides + gap + ContentWidth(item, SizeIn(fit, item))) - gap <= room, TabFits[^1]);
        foreach (var item in TabItems) item.Size = SizeIn(fit, item);

        QueueTabSize SizeIn((QueueTabSize Chosen, QueueTabSize Others) fit, QueueTabItem item) => item.Tab == ViewModel.QueueTab ? fit.Chosen : fit.Others;

        static double ContentWidth(QueueTabItem item, QueueTabSize size) => size switch
        {
            QueueTabSize.Icon => iconWidth,
            QueueTabSize.Name => WidthOf(item.Label),
            _ => WidthOf(item.Label) + countGap + WidthOf(item.Count.ToString()),
        };
    }

    private static double WidthOf(string text)
    {
        var block = new TextBlock { Text = text };
        block.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return block.DesiredSize.Width;
    }

    private void ShowTabs()
    {
        albumTabTimer.Stop();
        var shown = PlayerSettingsStore.Instance.QueueTabs.Where(tab => tab != QueueTab.Album || ViewModel.AlbumCount > 0).Select(tab => tabs[tab]).ToArray();
        if (!shown.SequenceEqual(TabItems))
        {
            foreach (var gone in TabItems.Except(shown).ToArray()) TabItems.Remove(gone);
            for (var i = 0; i < shown.Length; i++)
            {
                var from = TabItems.IndexOf(shown[i]);
                if (from < 0) TabItems.Insert(i, shown[i]);
                else if (from != i) TabItems.Move(from, i);
            }
        }
        if (shown.All(item => item.Tab != ViewModel.QueueTab))
        {
            StopSelecting();
            ViewModel.QueueTab = shown[0].Tab;
        }
        ShowTab();
    }

    private void ShowTabCounts()
    {
        foreach (var item in tabs.Values)
            item.Count = item.Tab switch
            {
                QueueTab.History => ViewModel.PlayedCount,
                QueueTab.Album => ViewModel.AlbumCount,
                _ => ViewModel.UpNextCount,
            };
        FitTabs();
    }

    // The tabs' own panel does not reorder by itself, so a dropped tab is put where the pointer is.
    private void OnTabDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        draggedTab = e.Items.OfType<QueueTabItem>().FirstOrDefault();
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnTabDragOver(object sender, DragEventArgs e)
    {
        if (draggedTab is null) return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
        e.Handled = true;
    }

    private void OnTabDrop(object sender, DragEventArgs e)
    {
        if (draggedTab is null) return;
        e.Handled = true;
        MoveTab(draggedTab, IndexAt(e.GetPosition(Tabs).X, draggedTab));
    }

    private void OnTabDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => draggedTab = null;

    // How many of the other tabs the pointer is past the middle of.
    private int IndexAt(double x, QueueTabItem moving) => TabItems.Count(item =>
        item != moving && Tabs.ContainerFromItem(item) is FrameworkElement tab &&
        tab.TransformToVisual(Tabs).TransformPoint(new Windows.Foundation.Point(tab.ActualWidth / 2, 0)).X < x);

    private void MoveTab(QueueTabItem item, int target)
    {
        var index = TabItems.IndexOf(item);
        if (index == target) return;
        TabItems.Move(index, target);
        KeepTabOrder();
    }

    private void KeepTabOrder()
    {
        var order = TabItems.Select(item => item.Tab).ToList();
        // A tab that is not shown keeps its place.
        var before = PlayerSettingsStore.Instance.QueueTabs;
        for (var i = 0; i < before.Count; i++)
            if (!order.Contains(before[i])) order.Insert(Math.Min(i, order.Count), before[i]);
        PlayerSettingsStore.Instance.QueueTabs = order;
        ShowTab();
    }

    // The same as dragging, for the keyboard and for screen readers. Opened by right-click, press and hold, or Shift+F10.
    private void OnTabMenuRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var token = args.OriginalSource as DependencyObject;
        while (token is not null and not ListViewItem) token = VisualTreeHelper.GetParent(token);
        if (token is not ListViewItem container || Tabs.ItemFromContainer(container) is not QueueTabItem item) return;
        args.Handled = true;

        var index = TabItems.IndexOf(item);
        var menu = new MenuFlyout();
        void Add(string key, string glyph, int target)
        {
            var move = MenuIcons.Item(Strings.Get(key), glyph, () => MoveTab(item, target));
            move.IsEnabled = target >= 0 && target < TabItems.Count;
            menu.Items.Add(move);
        }
        Add("Queue_MoveTabLeft", "\uE76B", index - 1);
        Add("Queue_MoveTabRight", "\uE76C", index + 1);
        menu.ShowAt(container);
    }

    // ---- Search ----

    private void OnSearchButtonClick(object sender, RoutedEventArgs e)
    {
        if (SearchButton.IsChecked == true) OpenSearch();
        else CloseSearch();
    }

    private void OnSearchInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OpenSearch();
    }

    private void OpenSearch()
    {
        SearchButton.IsChecked = true;
        SearchBox.Visibility = Visibility.Visible;
        SearchBox.UpdateLayout();
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void CloseSearch()
    {
        SearchButton.IsChecked = false;
        SearchBox.Visibility = Visibility.Collapsed;
        SearchBox.Text = "";
        ViewModel.QueueFilter = "";
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ViewModel.QueueFilter = sender.Text;

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        CloseSearch();
    }

    // ---- Rows ----

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (!IsSelecting && e.ClickedItem is QueueItem item) ViewModel.PlayQueueItemCommand.Execute(item);
    }

    private void OnRowPlayClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: QueueItem item }) ViewModel.PlayOrTogglePauseQueueItem(item);
    }

    private void OnRowRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: QueueItem item }) ViewModel.RemoveQueueItemCommand.Execute(item);
    }

    private void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: QueueItem item } button) QueueMenus.ForItem(ViewModel, item, navigation(), Select).ShowAt(button);
    }

    private void OnRowRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: QueueItem item } row) return;
        e.Handled = true;
        var chosen = Selected();
        var menu = IsSelecting && chosen.Contains(item)
            ? QueueMenus.ForItems(ViewModel, chosen, StopSelecting)
            : QueueMenus.ForItem(ViewModel, item, navigation(), Select);
        menu.ShowAt(row, e.GetPosition(row));
    }

    private void OnListRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (!e.Handled) QueueMenu().ShowAt(QueueList, e.GetPosition(QueueList));
    }

    private MenuFlyout QueueMenu() => QueueMenus.ForQueue(ViewModel, StartSelecting, SaveAsPlaylist, isUnderPlayer ? OpenSearch : null);

    private void OnMoreClick(object sender, RoutedEventArgs e) => QueueMenu().ShowAt(MoreButton);

    private void OnRowPointerEntered(object sender, PointerRoutedEventArgs e) => SetRowHovered(sender, true);

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e) => SetRowHovered(sender, false);

    // Pointing at a row swaps its length for its buttons, and offers to play it.
    private void SetRowHovered(object row, bool isHovered)
    {
        if (row is not FrameworkElement element) return;
        isHovered &= !IsSelecting;
        void Set(string name, bool isVisible)
        {
            if (VisualTreeHelpers.FindDescendant<FrameworkElement>(element, part => part.Name == name) is { } part) part.Visibility = isVisible.ToVisibility();
        }
        Set("PlayOverlay", isHovered);
        Set("RowActions", isHovered);
        Set("RowLength", !isHovered);
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot) is ListViewItem { Content: QueueItem item } ? item : null;
        var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Delete when IsSelecting:
                RemoveSelected();
                break;
            case VirtualKey.Delete when focused is not null:
                ViewModel.RemoveQueueItemCommand.Execute(focused);
                break;
            case VirtualKey.Up when alt && focused is not null && ViewModel.CanReorderQueue:
                ViewModel.MoveQueueItemUpCommand.Execute(focused);
                break;
            case VirtualKey.Down when alt && focused is not null && ViewModel.CanReorderQueue:
                ViewModel.MoveQueueItemDownCommand.Execute(focused);
                break;
            case VirtualKey.Escape when IsSelecting:
                StopSelecting();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ---- The song playing ----

    private void OnNowPlayingPointerEntered(object sender, PointerRoutedEventArgs e) => ShowNowPlayingButton(true);

    private void OnNowPlayingPointerExited(object sender, PointerRoutedEventArgs e) => ShowNowPlayingButton(false);

    private void OnNowPlayingButtonFocusChanged(object sender, RoutedEventArgs e) => ShowNowPlayingButton(false);

    private void ShowNowPlayingButton(bool isPointerOver)
    {
        var isShown = isPointerOver || NowPlayingButton.FocusState == FocusState.Keyboard;
        NowPlayingButton.Opacity = isShown ? 1 : 0;
        WaveformBars.Opacity = isShown ? 0 : 1;
    }

    private void OnNowPlayingRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (ViewModel.CurrentQueueItem is not { } item) return;
        e.Handled = true;
        QueueMenus.ForItem(ViewModel, item, navigation(), Select).ShowAt(NowPlayingCard, e.GetPosition(NowPlayingCard));
    }

    // ---- Dragging ----

    private IReadOnlyList<QueueItem> dragged = Array.Empty<QueueItem>();
    private QueueTabItem? draggedTab;

    private void OnDragStarting(object sender, DragItemsStartingEventArgs e) => dragged = e.Items.OfType<QueueItem>().ToArray();

    // The list has already moved its rows; where they landed says which song they now come before.
    private void OnDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        var moved = dragged;
        dragged = Array.Empty<QueueItem>();
        if (moved.Count == 0 || e.DropResult != DataPackageOperation.Move) return;
        var last = moved.Max(ViewModel.ShownQueueItems.IndexOf);
        ViewModel.MoveQueueItems(moved, last + 1 < ViewModel.ShownQueueItems.Count ? ViewModel.ShownQueueItems[last + 1] : null);
    }

    private void OnFilesDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Get("Queue_Add.ToolTipService.ToolTip");
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private void OnFilesDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var data = e.DataView;
        ViewModel.Run(async () =>
        {
            var items = await data.GetStorageItemsAsync();
            var paths = items.SelectMany(item => item is StorageFolder folder
                ? DiscAddress.InFolder(folder.Path) is { } disc ? [disc] : Directory.EnumerateFiles(folder.Path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Order(StringComparer.CurrentCultureIgnoreCase)
                : Enumerable.Repeat(item.Path, 1)).ToList();
            ViewModel.AddFilesToQueue(paths);
        });
    }

    // ---- Selecting several ----

    private IReadOnlyList<QueueItem> Selected() => QueueList.SelectedItems.OfType<QueueItem>().ToArray();

    private void StartSelecting()
    {
        QueueList.SelectionMode = ListViewSelectionMode.Multiple;
        QueueList.IsItemClickEnabled = false;
        SelectionBar.Visibility = Visibility.Visible;
        ShowSelectionCount();
    }

    private void Select(QueueItem item)
    {
        StartSelecting();
        if (ViewModel.ShownQueueItems.Contains(item)) QueueList.SelectedItems.Add(item);
    }

    private void StopSelecting()
    {
        if (!IsSelecting) return;
        QueueList.SelectionMode = ListViewSelectionMode.None;
        QueueList.IsItemClickEnabled = true;
        SelectionBar.Visibility = Visibility.Collapsed;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelectionCount();

    private void ShowSelectionCount()
    {
        if (!IsSelecting) return;
        var count = QueueList.SelectedItems.Count;
        SelectionText.Text = Strings.Format("Queue_Selected", count);
        SelectionMoreButton.IsEnabled = SelectionRemoveButton.IsEnabled = count > 0;
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        if (QueueList.SelectedItems.Count == ViewModel.ShownQueueItems.Count) QueueList.SelectedItems.Clear();
        else QueueList.SelectAll();
    }

    private void OnSelectionMoreClick(object sender, RoutedEventArgs e) =>
        QueueMenus.ForItems(ViewModel, Selected(), StopSelecting).ShowAt(SelectionMoreButton);

    private void OnSelectionRemoveClick(object sender, RoutedEventArgs e) => RemoveSelected();

    private void RemoveSelected()
    {
        var chosen = Selected();
        if (chosen.Count == 0) return;
        StopSelecting();
        ViewModel.Run(() => ViewModel.RemoveQueueItemsAsync(chosen));
    }

    private void OnSelectDoneClick(object sender, RoutedEventArgs e) => StopSelecting();

    // ---- The whole queue ----

    private void SaveAsPlaylist() => ViewModel.Run(async () =>
    {
        var playlist = await NewPlaylistDialog.AskAsync(XamlRoot, ViewModel, Strings.Get("Queue_SaveTitle"), Strings.Get("Queue_SaveButton"));
        if (playlist is not null) await ViewModel.SaveQueueAsPlaylistAsync(playlist);
    });

    private void OnUndoInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // In the search box Ctrl+Z undoes typing.
        if (SearchBox.FocusState != FocusState.Unfocused || FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
        args.Handled = true;
        ViewModel.UndoQueueCommand.Execute(null);
    }
}

/// <summary>Opens a queued song's album or artist in the library. Null where there is no library page to open them on.</summary>
internal sealed record QueueNavigation(Action<LibraryHubEntry>? ShowAlbum, Action<LibraryHubEntry>? ShowArtist);
