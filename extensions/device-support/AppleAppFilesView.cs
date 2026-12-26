using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace Rise.DeviceSupport;

// An app's shared files, shown in place of the app list. The breadcrumb leads back to the apps; double-clicking a
// folder opens it; files can be saved, added (also by dropping them on the list) and deleted.
internal sealed class AppleAppFilesView : UserControl
{
    private readonly AppleAppFilesViewModel viewModel;
    private readonly BreadcrumbBar breadcrumb;
    private readonly AppBarButton addButton;
    private readonly AppBarButton saveButton;
    private readonly AppBarButton deleteButton;
    private readonly AppBarButton refreshButton;
    private readonly ListView list;
    private readonly Grid emptyState;
    private readonly Grid unavailableState;
    private readonly StackPanel statusPanel;
    private readonly TextBlock statusText;

    public AppleAppFilesView(AppleAppFilesViewModel viewModel)
    {
        this.viewModel = viewModel;

        breadcrumb = new BreadcrumbBar { VerticalAlignment = VerticalAlignment.Center };
        breadcrumb.ItemClicked += OnBreadcrumbClicked;

        addButton = CommandButton("\uE710", "AppleDevice_Files_Add", AddFromPickerAsync);
        saveButton = CommandButton("\uE74E", "AppleDevice_Files_Save", SaveSelectionAsync);
        deleteButton = CommandButton("\uE74D", "AppleDevice_Files_Delete", DeleteSelectionAsync);
        refreshButton = CommandButton("\uE72C", "AppleDevice_Files_Refresh", viewModel.RefreshAsync);
        var commandBar = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
            IsDynamicOverflowEnabled = true,
            PrimaryCommands = { addButton, saveButton, deleteButton, new AppBarSeparator(), refreshButton },
        };

        var header = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { breadcrumb, Column(commandBar, 1) },
        };

        statusText = new TextBlock
        {
            Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        statusPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Visibility = Visibility.Collapsed,
            Children = { new ProgressRing { Width = 16, Height = 16, IsActive = true }, statusText },
        };

        list = new ListView
        {
            ItemTemplate = CreateFileRowTemplate(),
            SelectionMode = ListViewSelectionMode.Extended,
            AllowDrop = true,
        };
        list.SelectionChanged += (_, _) => UpdateCommands();
        list.DoubleTapped += OnListDoubleTapped;
        list.KeyDown += OnListKeyDown;
        list.DragOver += OnDragOver;
        list.Drop += OnDrop;

        emptyState = AppleDeviceDetailsPage.BuildEmptyState(
            "\uE8B7", ResourceStrings.Get("AppleDevice_Files_Empty_Title"), ResourceStrings.Get("AppleDevice_Files_Empty_Message"));
        emptyState.IsHitTestVisible = false;
        unavailableState = AppleDeviceDetailsPage.BuildEmptyState(
            "\uE72E", ResourceStrings.Get("AppleDevice_Files_Unavailable_Title"), ResourceStrings.Get("AppleDevice_Files_Unavailable_Message"));

        var body = new Grid { Children = { list, emptyState, unavailableState } };
        Grid.SetRow(statusPanel, 1);
        Grid.SetRow(body, 2);
        Content = new Grid
        {
            RowSpacing = 8,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { header, statusPanel, body },
        };

        viewModel.PropertyChanged += OnViewModelChanged;
        viewModel.Folders.CollectionChanged += (_, _) => UpdateBreadcrumb();
        UpdateBreadcrumb();
        SyncState();
    }

    // Raised when the breadcrumb's Apps item is clicked.
    public event EventHandler? CloseRequested;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppleAppFilesViewModel.Items))
            list.ItemsSource = viewModel.Items;
        SyncState();
    }

    private void SyncState()
    {
        statusText.Text = viewModel.StatusText;
        statusPanel.Visibility = viewModel.IsBusy && viewModel.StatusText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        unavailableState.Visibility = viewModel.IsUnavailable ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = viewModel.IsUnavailable ? Visibility.Collapsed : Visibility.Visible;
        emptyState.Visibility = !viewModel.IsUnavailable && !viewModel.IsBusy && viewModel.Items.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        var ready = !viewModel.IsBusy && !viewModel.IsUnavailable;
        var hasSelection = list.SelectedItems.Count > 0;
        addButton.IsEnabled = ready;
        refreshButton.IsEnabled = !viewModel.IsBusy;
        saveButton.IsEnabled = ready && hasSelection;
        deleteButton.IsEnabled = ready && hasSelection;
    }

    private void UpdateBreadcrumb() =>
        breadcrumb.ItemsSource = new[] { ResourceStrings.Get("AppleDevice_Tab_Apps") }
            .Concat(viewModel.Folders.Select(folder => folder.Name))
            .ToList();

    private void OnBreadcrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0) CloseRequested?.Invoke(this, EventArgs.Empty);
        else _ = viewModel.GoToFolderAsync(args.Index - 1);
    }

    private IReadOnlyList<AppleAppFileItem> SelectedItems() => list.SelectedItems.OfType<AppleAppFileItem>().ToList();

    private void OnListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is AppleAppFileItem { Entry.IsFolder: true } folder)
            _ = viewModel.OpenFolderAsync(folder);
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Delete && deleteButton.IsEnabled)
        {
            e.Handled = true;
            UiTask.Run(DeleteSelectionAsync);
        }
        else if (e.Key == VirtualKey.Enter && SelectedItems() is [{ Entry.IsFolder: true } folder])
        {
            e.Handled = true;
            _ = viewModel.OpenFolderAsync(folder);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) || viewModel.IsBusy || viewModel.IsUnavailable) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = ResourceStrings.Format("AppleDevice_Files_DropFormat", viewModel.App.Name);
    }

    private void OnDrop(object sender, DragEventArgs e) => UiTask.Run(() => AddDroppedAsync(e));

    private async Task AddDroppedAsync(DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            await viewModel.AddAsync(items.OfType<StorageFile>().Select(file => file.Path).ToList());
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task AddFromPickerAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, FileTypeFilter = { "*" } };
        if (!WindowPickers.Initialize(picker, XamlRoot)) return;
        var files = await picker.PickMultipleFilesAsync();
        await viewModel.AddAsync(files.Select(file => file.Path).ToList());
    }

    private async Task SaveSelectionAsync()
    {
        var items = SelectedItems();
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads, FileTypeFilter = { "*" } };
        if (items.Count == 0 || !WindowPickers.Initialize(picker, XamlRoot)) return;
        if (await picker.PickSingleFolderAsync() is { } folder)
            await viewModel.SaveAsync(items, folder.Path);
    }

    private async Task DeleteSelectionAsync()
    {
        var items = SelectedItems();
        if (items.Count == 0 || XamlRoot is null) return;
        var subject = items.Count == 1 ? items[0].Name : ResourceStrings.Format("AppleDevice_Files_ItemCountFormat", items.Count);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = ResourceStrings.Format("AppleDevice_Files_DeleteTitleFormat", subject),
            Content = ResourceStrings.Format("AppleDevice_Files_DeleteMessageFormat", viewModel.App.Name),
            PrimaryButtonText = ResourceStrings.Get("AppleDevice_Files_Delete"),
            CloseButtonText = ResourceStrings.Get("AppleDevice_Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowInAppThemeAsync() == ContentDialogResult.Primary)
            await viewModel.DeleteAsync(items);
    }

    private static AppBarButton CommandButton(string glyph, string labelKey, Func<Task> onClick)
    {
        var button = new AppBarButton { Icon = new FontIcon { Glyph = glyph }, Label = ResourceStrings.Get(labelKey) };
        button.Click += (_, _) => UiTask.Run(onClick);
        return button;
    }

    private static T Column<T>(T element, int column) where T : FrameworkElement
    {
        Grid.SetColumn(element, column);
        return element;
    }

    private static DataTemplate CreateFileRowTemplate() => (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Padding="4,8" ColumnSpacing="12" Background="Transparent">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="*" />
                    <ColumnDefinition Width="160" />
                    <ColumnDefinition Width="90" />
                </Grid.ColumnDefinitions>
                <FontIcon Glyph="{Binding Glyph}" FontSize="16" Foreground="{ThemeResource TextFillColorSecondaryBrush}" VerticalAlignment="Center" />
                <TextBlock Grid.Column="1" Text="{Binding Name}" Style="{ThemeResource BodyTextBlockStyle}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" VerticalAlignment="Center" />
                <TextBlock Grid.Column="2" Text="{Binding ModifiedText}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" VerticalAlignment="Center" />
                <TextBlock Grid.Column="3" Text="{Binding SizeText}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" HorizontalAlignment="Right" VerticalAlignment="Center" />
            </Grid>
        </DataTemplate>
        """);
}
