using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Threading.Tasks;

namespace Rise.Amm;

public sealed class PropertiesWindow : Window
{
    private const int BaseWidth = 380;
    private const int BaseHeight = 560;

    private readonly Segmented navigation;
    private readonly SegmentedItem detailsItem;
    private readonly SegmentedItem lyricsItem;
    private readonly ContentControl propsHost;
    private readonly Button saveButton;
    private readonly TeachingTip errorTip;

    public SongPropertiesViewModel ViewModel { get; }

    public PropertiesWindow(
        MediaTagData data,
        AmmHostServices host,
        Func<MediaTagUpdate, Task<(bool Success, string? Error)>> saveAsync,
        bool lyricsAvailable)
    {
        ViewModel = new SongPropertiesViewModel(data, host, saveAsync, lyricsAvailable);
        ViewModel.SaveSucceeded += OnSaveSucceeded;
        ViewModel.SaveFailed += OnSaveFailed;

        Title = ResourceStrings.Get("Properties_Title");
        UiHelpers.ApplyWindowBackdrop(this, host);

        var titleBar = new CommunityToolkit.WinUI.Controls.TitleBar
        {
            Title = ResourceStrings.Get("Properties_Title"),
            FontFamily = UiHelpers.Theme<FontFamily>("ContentControlThemeFontFamily"),
            DisplayMode = CommunityToolkit.WinUI.Controls.DisplayMode.Standard,
            Window = this
        };

        detailsItem = new SegmentedItem { Content = ResourceStrings.Get("Properties_Tab_Details"), Tag = "Details", Icon = new FontIcon { Glyph = "\uE946" } };
        lyricsItem = new SegmentedItem { Content = ResourceStrings.Get("Properties_Tab_Lyrics"), Tag = "Lyrics", Icon = new FontIcon { Glyph = "\uF12E" } };
        var fileItem = new SegmentedItem { Content = ResourceStrings.Get("Properties_Tab_File"), Tag = "File", Icon = new FontIcon { Glyph = "\uE130" } };

        navigation = new Segmented
        {
            Margin = new Thickness(14, 4, 14, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        navigation.Items.Add(detailsItem);
        navigation.Items.Add(lyricsItem);
        navigation.Items.Add(fileItem);
        navigation.SelectionChanged += OnNavigationSelectionChanged;

        propsHost = new ContentControl { Margin = new Thickness(0, 8, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch };

        var scroll = new ScrollViewer
        {
            Padding = new Thickness(14, 4, 14, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = propsHost
        };
        Grid.SetRow(scroll, 2);

        saveButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = ResourceStrings.Get("Common_Save_Changes"),
            Style = UiHelpers.Theme<Style>("AccentButtonStyle"),
            Command = ViewModel.SaveCommand
        };
        Grid.SetColumn(saveButton, 0);

        var cancelButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = ResourceStrings.Get("Common_Cancel")
        };
        cancelButton.Click += OnCancelClick;
        Grid.SetColumn(cancelButton, 1);

        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.Children.Add(saveButton);
        footer.Children.Add(cancelButton);

        var footerBorder = new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            BorderBrush = UiHelpers.Theme<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footer
        };
        Grid.SetRow(footerBorder, 3);

        errorTip = new TeachingTip
        {
            Title = ResourceStrings.Get("Properties_Unable_To_Save"),
            PreferredPlacement = TeachingTipPlacementMode.Bottom
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(titleBar, 0);
        Grid.SetRow(navigation, 1);
        root.Children.Add(titleBar);
        root.Children.Add(navigation);
        root.Children.Add(scroll);
        root.Children.Add(footerBorder);
        root.Children.Add(errorTip);
        Content = root;

        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        UiHelpers.SetUpFrame(this, BaseWidth, BaseHeight);

        lyricsItem.Visibility = lyricsAvailable && ViewModel.SupportsEmbeddedLyrics ? Visibility.Visible : Visibility.Collapsed;
        Closed += OnClosed;
        if (Content is FrameworkElement rootElement)
            rootElement.Loaded += OnRootLoaded;
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
            element.Loaded -= OnRootLoaded;
        navigation.SelectedIndex = 0;
    }

    private void OnNavigationSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (navigation.SelectedIndex < 0 || navigation.Items[navigation.SelectedIndex] is not SegmentedItem item) return;
        propsHost.Content = item.Tag?.ToString() switch
        {
            "Lyrics" => new SongLyricsPage(ViewModel),
            "File" => new SongFilePage(ViewModel),
            _ => new SongDetailsPage(ViewModel)
        };
    }

    private void OnSaveSucceeded(object? sender, EventArgs e) => Close();

    private void OnSaveFailed(object? sender, string error)
    {
        errorTip.Subtitle = error;
        errorTip.Target = saveButton;
        errorTip.IsOpen = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosed(object sender, WindowEventArgs e)
    {
        ViewModel.SaveSucceeded -= OnSaveSucceeded;
        ViewModel.SaveFailed -= OnSaveFailed;
    }
}
