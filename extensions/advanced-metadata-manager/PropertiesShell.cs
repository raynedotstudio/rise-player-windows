using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.Amm;

/// <summary>A part of a properties window. Its content is made each time it is chosen.</summary>
/// <param name="ScrollsItself">Whether it fills the window and has a list that scrolls, so the window does not.</param>
internal sealed record PropertiesTab(string Title, string Glyph, Func<UIElement> Content, bool ScrollsItself = false);

/// <summary>The window around the properties of an item: its tabs, and the buttons that save or leave.</summary>
public abstract class PropertiesShell : Window
{
    private const int BaseWidth = 380;
    private const int BaseHeight = 560;

    private readonly IPropertiesEditor editor;
    private readonly Segmented navigation = new() { Margin = new Thickness(14, 4, 14, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl propsHost = new() { Margin = new Thickness(0, 8, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ScrollViewer scroll;
    private readonly Button saveButton;
    private readonly TeachingTip errorTip;

    private protected PropertiesShell(IPropertiesEditor editor, AmmHostServices host, string title, WindowIcon icon, IEnumerable<PropertiesTab> tabs)
    {
        this.editor = editor;
        editor.SaveSucceeded += OnSaveSucceeded;
        editor.SaveFailed += OnSaveFailed;

        Title = title;
        UiHelpers.ApplyWindowBackdrop(this, host);

        var titleBar = new CommunityToolkit.WinUI.Controls.TitleBar
        {
            Title = title,
            Icon = UiHelpers.TitleIcon(icon),
            FontFamily = UiHelpers.Theme<FontFamily>("ContentControlThemeFontFamily"),
            DisplayMode = CommunityToolkit.WinUI.Controls.DisplayMode.Standard,
            Window = this
        };

        foreach (var tab in tabs)
            navigation.Items.Add(new SegmentedItem { Content = tab.Title, Tag = tab, Icon = new FontIcon { Glyph = tab.Glyph } });
        navigation.SelectionChanged += OnNavigationSelectionChanged;

        scroll = new ScrollViewer
        {
            Padding = new Thickness(14, 4, 14, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = propsHost
        };

        saveButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = ResourceStrings.Get("Common_Save_Changes"),
            Style = UiHelpers.Theme<Style>("AccentButtonStyle"),
            Command = editor.SaveCommand
        };
        var cancelButton = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Content = ResourceStrings.Get("Common_Cancel") };
        cancelButton.Click += (_, _) => Close();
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

        // Subtitles can take a while, as the whole video is written again.
        var progress = new ProgressBar { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Bottom };
        progress.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(editor, nameof(IPropertiesEditor.IsSaving)));

        errorTip = new TeachingTip
        {
            Title = ResourceStrings.Get("Properties_Unable_To_Save"),
            PreferredPlacement = TeachingTipPlacementMode.Bottom
        };

        var root = new Grid();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });
        Grid.SetRow(navigation, 1);
        Grid.SetRow(scroll, 2);
        Grid.SetRow(progress, 2);
        Grid.SetRow(footerBorder, 3);
        root.Children.Add(titleBar);
        root.Children.Add(navigation);
        root.Children.Add(scroll);
        root.Children.Add(progress);
        root.Children.Add(footerBorder);
        root.Children.Add(errorTip);
        Content = root;

        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        UiHelpers.SetUpFrame(this, BaseWidth, BaseHeight);

        root.Loaded += OnRootLoaded;
        Closed += (_, _) =>
        {
            editor.SaveSucceeded -= OnSaveSucceeded;
            editor.SaveFailed -= OnSaveFailed;
        };
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        ((FrameworkElement)sender).Loaded -= OnRootLoaded;
        navigation.SelectedIndex = 0;
    }

    private void OnNavigationSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (navigation.SelectedIndex < 0 || (navigation.Items[navigation.SelectedIndex] as SegmentedItem)?.Tag is not PropertiesTab tab) return;
        scroll.VerticalScrollMode = tab.ScrollsItself ? ScrollMode.Disabled : ScrollMode.Auto;
        scroll.VerticalScrollBarVisibility = tab.ScrollsItself ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        propsHost.Content = tab.Content();
        scroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void OnSaveSucceeded(object? sender, EventArgs e) => Close();

    private void OnSaveFailed(object? sender, string error)
    {
        errorTip.Subtitle = error;
        errorTip.Target = saveButton;
        errorTip.IsOpen = true;
    }
}
