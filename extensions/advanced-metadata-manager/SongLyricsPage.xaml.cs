using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using System.ComponentModel;

namespace Rise.Amm;

public sealed class SongLyricsPage : Page
{
    private readonly StackPanel actionsPanel = new() { Spacing = 8 };
    private readonly Button emptyImportButton = new();
    private readonly Button emptyFetchButton = new();
    private readonly Button actionImportButton = new();
    private readonly Button actionFetchButton = new();
    private readonly TextBox topEditorBox = EditorTextBox();
    private readonly TextBox emptyEditorBox = EditorTextBox();
    private readonly TextBlock onlineSourceText = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush")
    };
    private readonly StackPanel emptyState = new();
    private readonly StackPanel lrcPanel = new();
    private readonly TextBlock staticLyricsText = new()
    {
        IsTextSelectionEnabled = true,
        TextWrapping = TextWrapping.WrapWholeWords
    };

    public SongPropertiesViewModel ViewModel { get; }

    public SongLyricsPage(SongPropertiesViewModel vm)
    {
        actionImportButton.Content = IconContent("\uE8E5", ResourceStrings.Get("Lyrics_Add_Lrc"));
        actionImportButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        actionImportButton.Style = UiHelpers.Theme<Style>("AccentButtonStyle");

        actionFetchButton.Content = IconContent("\uE774", ResourceStrings.Get("Lyrics_Fetch_Online"));
        actionFetchButton.HorizontalAlignment = HorizontalAlignment.Stretch;

        var openEditorButton = new Button
        {
            Content = IconContent("\uE70F", ResourceStrings.Get("Lyrics_Open_Editor")),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Flyout = BuildEditorFlyout(topEditorBox)
        };

        actionsPanel.Children.Add(actionImportButton);
        actionsPanel.Children.Add(actionFetchButton);
        actionsPanel.Children.Add(openEditorButton);

        emptyImportButton.Content = IconContent("\uE8E5", ResourceStrings.Get("Lyrics_Add_Lrc"));
        emptyImportButton.MinWidth = 210;
        emptyImportButton.HorizontalAlignment = HorizontalAlignment.Center;
        emptyImportButton.Style = UiHelpers.Theme<Style>("AccentButtonStyle");

        emptyFetchButton.Content = IconContent("\uE774", ResourceStrings.Get("Lyrics_Fetch_Online"));
        emptyFetchButton.MinWidth = 210;
        emptyFetchButton.HorizontalAlignment = HorizontalAlignment.Center;

        var emptyEditorButton = new Button
        {
            Content = IconContent("\uE70F", ResourceStrings.Get("Lyrics_Open_Editor")),
            MinWidth = 210,
            HorizontalAlignment = HorizontalAlignment.Center,
            Flyout = BuildEditorFlyout(emptyEditorBox)
        };

        var emptyButtons = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8
        };
        emptyButtons.Children.Add(emptyImportButton);
        emptyButtons.Children.Add(emptyFetchButton);
        emptyButtons.Children.Add(onlineSourceText);
        emptyButtons.Children.Add(emptyEditorButton);

        emptyState.Padding = new Thickness(12, 24, 12, 24);
        emptyState.HorizontalAlignment = HorizontalAlignment.Center;
        emptyState.VerticalAlignment = VerticalAlignment.Center;
        emptyState.Spacing = 10;
        emptyState.Children.Add(new FontIcon
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 40,
            Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
            Glyph = "\uF12E"
        });
        emptyState.Children.Add(new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Style = UiHelpers.Theme<Style>("SubtitleTextBlockStyle"),
            Text = ResourceStrings.Get("Lyrics_Empty_Title")
        });
        emptyState.Children.Add(new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
            Text = ResourceStrings.Get("Lyrics_Empty_Body"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        emptyState.Children.Add(emptyButtons);

        var contentGrid = new Grid();
        contentGrid.Children.Add(emptyState);
        contentGrid.Children.Add(lrcPanel);
        contentGrid.Children.Add(staticLyricsText);

        var card = UiHelpers.Card(contentGrid);
        card.MinHeight = 280;

        var root = new StackPanel { Orientation = Orientation.Vertical, Spacing = 10 };
        root.Children.Add(actionsPanel);
        root.Children.Add(card);
        Content = root;

        ViewModel = vm;
        Bind();

        // A new page is built each time the tab is opened, and the view model outlives them all.
        // Listening only while shown lets old pages be collected and stops them rebuilding their lines.
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        RebuildLrcLines();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ViewModel.PropertyChanged -= OnViewModelPropertyChanged;

    private void Bind()
    {
        var vm = ViewModel;

        actionImportButton.Command = vm.ImportLrcLyricsCommand;
        actionFetchButton.Command = vm.FetchOnlineLyricsCommand;
        emptyImportButton.Command = vm.ImportLrcLyricsCommand;
        emptyFetchButton.Command = vm.FetchOnlineLyricsCommand;

        topEditorBox.SetBinding(TextBox.TextProperty, UiHelpers.Bind(vm, nameof(vm.EditorLyrics), BindingMode.TwoWay));
        emptyEditorBox.SetBinding(TextBox.TextProperty, UiHelpers.Bind(vm, nameof(vm.EditorLyrics), BindingMode.TwoWay));
        onlineSourceText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.OnlineLyricsSource)));
        staticLyricsText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.Lyrics)));

        actionsPanel.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(vm, nameof(vm.HasLyrics)));
        emptyState.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(vm, nameof(vm.HasNoLyrics)));
        lrcPanel.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(vm, nameof(vm.IsLrcLyrics)));
        staticLyricsText.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(vm, nameof(vm.IsStaticLyrics)));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SongPropertiesViewModel.FormattedLrcLines))
        {
            RebuildLrcLines();
        }
    }

    // Rebuilt by hand because the original ItemsControl's DataTemplate has no code equivalent.
    private void RebuildLrcLines()
    {
        lrcPanel.Children.Clear();
        foreach (var line in ViewModel.FormattedLrcLines)
        {
            var text = new TextBlock
            {
                Margin = new Thickness(0, 0, 0, 6),
                FontSize = 14,
                IsTextSelectionEnabled = true,
                Text = line.Text,
                TextWrapping = TextWrapping.Wrap
            };
            ToolTipService.SetToolTip(text, line.TooltipText);
            lrcPanel.Children.Add(text);
        }
    }

    private Flyout BuildEditorFlyout(TextBox editor)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Bottom };

        var apply = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Content = ResourceStrings.Get("Common_Apply"),
            Style = UiHelpers.Theme<Style>("AccentButtonStyle")
        };
        apply.Click += (_, _) =>
        {
            ViewModel.ApplyEditorLyricsCommand.Execute(null);
            flyout.Hide();
        };

        var panel = new StackPanel { Width = 310, Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Style = UiHelpers.Theme<Style>("BodyStrongTextBlockStyle"),
            Text = ResourceStrings.Get("Lyrics_Editor_Title")
        });
        panel.Children.Add(editor);
        panel.Children.Add(apply);
        flyout.Content = panel;
        return flyout;
    }

    private static TextBox EditorTextBox() => new()
    {
        Height = 230,
        AcceptsReturn = true,
        PlaceholderText = ResourceStrings.Get("Lyrics_Editor_Placeholder"),
        TextWrapping = TextWrapping.Wrap
    };

    private static StackPanel IconContent(string glyph, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new FontIcon { FontSize = 15, Glyph = glyph });
        panel.Children.Add(new TextBlock { Text = text });
        return panel;
    }
}
