using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using System;
using System.Linq;

namespace Rise.Amm;

/// <summary>Builds the cards of the properties windows, bound to <paramref name="editor"/>.</summary>
internal sealed class PropertyForm(IPropertiesEditor editor)
{
    internal const double FieldHeight = 34;
    internal const double ValueHeight = 30;

    /// <summary>A field the user can type in, except when the item cannot be changed.</summary>
    public (string Label, FrameworkElement Value, double Height) Field(string label, string property, string placeholder = "")
    {
        var box = MakeBox(placeholder);
        box.VerticalAlignment = VerticalAlignment.Center;
        Bind(box, property);
        return (label, box, FieldHeight);
    }

    /// <summary>A field for more than a line, below its label.</summary>
    public StackPanel LongField(string label, string property, PropertyValues? values = null)
    {
        var box = MakeBox();
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.MinHeight = 72;
        Bind(box, property);
        var name = values is null ? (FrameworkElement)Label(label) : WithValues(Label(label), box, label, values);
        return new StackPanel { Spacing = 6, Children = { name, box } };
    }

    /// <summary>A field with a button that shows its separate values.</summary>
    public (string Label, FrameworkElement Value, double Height) Field(string label, string property, PropertyValues values)
    {
        var field = Field(label, property);
        return editor.IsReadOnly ? field : (label, WithValues(field.Value, (TextBox)field.Value, label, values), FieldHeight);
    }

    private static Grid WithValues(FrameworkElement content, TextBox box, string label, PropertyValues values)
    {
        // An empty field shows what the songs have, as long as that differs.
        void ShowSummary() => box.PlaceholderText = values.Summary;
        ShowSummary();
        box.Loaded += (_, _) => values.Changed += OnChanged;
        box.Unloaded += (_, _) => values.Changed -= OnChanged;
        void OnChanged(object? sender, EventArgs e) => ShowSummary();

        var button = UiHelpers.IconButton("\uE70D", ResourceStrings.Get("Values_Show"));
        ((FontIcon)button.Content).FontSize = 10;
        AutomationProperties.SetName(button, $"{ResourceStrings.Get("Values_Show")}: {label}");
        button.Flyout = new ValuesFlyout(label, values);
        Grid.SetColumn(button, 1);
        var grid = new Grid { Children = { content, button } };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return grid;
    }

    public static (string Label, FrameworkElement Value, double Height) Value(string label, string text) =>
        (label, ValueText(text), 0);

    public static TextBlock ValueText(string text) => new()
    {
        Text = text,
        // Lines up with the text in a field.
        Margin = new Thickness(10, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true
    };

    public (string Label, FrameworkElement Value, double Height) Rating(double value, Action<double> changed, string caption = "")
    {
        var rating = new RatingControl
        {
            Margin = new Thickness(8, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsClearEnabled = true,
            IsReadOnly = editor.IsReadOnly,
            Value = value > 0 ? (int)Math.Round(value) : -1,
            Caption = caption
        };
        rating.ValueChanged += (_, _) =>
        {
            rating.Caption = "";
            changed(rating.Value);
        };
        return (ResourceStrings.Get("Common_Rating"), rating, FieldHeight);
    }

    /// <summary>Labels beside their values. A height of 0 fits the value.</summary>
    public static Grid Rows(params (string Label, FrameworkElement Value, double Height)[] rows)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var (label, value, height) in rows)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = height > 0 ? new GridLength(height) : GridLength.Auto,
                MinHeight = height > 0 ? 0 : ValueHeight
            });
            var name = Label(label);
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(name);
            grid.Children.Add(value);
        }
        return grid;
    }

    /// <summary>A card of what is only shown. Null when none of it is known.</summary>
    public static Border? ValueCard(string title, params (string Label, string Text)[] rows) => ValueCard(title, [], rows);

    /// <summary>The same, after some rows that are always there.</summary>
    public static Border? ValueCard(string title, (string Label, FrameworkElement Value, double Height)[] first, params (string Label, string Text)[] rows)
    {
        var known = first.Concat(rows.Where(row => row.Text.Length > 0).Select(row => Value(row.Label, row.Text))).ToArray();
        return known.Length == 0 ? null : UiHelpers.Card(new StackPanel { Spacing = 8, Children = { Heading(title), Rows(known) } });
    }

    public static TextBlock Heading(string text) => new()
    {
        Text = text,
        Style = UiHelpers.Theme<Style>("BodyStrongTextBlockStyle"),
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    public static TextBlock Label(string text) => new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
        TextWrapping = TextWrapping.Wrap,
        Text = text
    };

    public static StackPanel Cards(params UIElement?[] cards)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var card in cards)
            if (card is not null) panel.Children.Add(card);
        return panel;
    }

    /// <summary>The picture beside the name of the item. <paramref name="stillProperty"/> is shown while it has no picture of its own.</summary>
    public Grid Header(double width, double height, string glyph, string titleProperty, string subtitleProperty, string? stillProperty = null)
    {
        var picture = new Grid
        {
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 32, Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush") }
            }
        };
        if (stillProperty is not null) picture.Children.Add(Picture(stillProperty));
        picture.Children.Add(Picture(nameof(IPropertiesEditor.Artwork)));
        var frame = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            Background = UiHelpers.Theme<Brush>("CardBackgroundFillColorSecondaryBrush"),
            Child = picture
        };

        var title = new TextBlock { FontSize = 20, MaxLines = 2, TextWrapping = TextWrapping.WrapWholeWords, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(editor, titleProperty));
        var subtitle = new TextBlock { Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        subtitle.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(editor, subtitleProperty));

        var export = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("Common_Export_Thumbnail"),
            Icon = new FontIcon { Glyph = "\uE159" },
            Command = editor.ExportArtworkCommand
        };
        var remove = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("Common_Remove_Thumbnail"),
            Icon = new FontIcon { Glyph = "\uE74D" },
            Command = editor.RemoveArtworkCommand
        };
        foreach (var item in new[] { export, remove })
            item.SetBinding(Control.IsEnabledProperty, UiHelpers.Bind(editor, nameof(IPropertiesEditor.HasArtwork)));
        var edit = new SplitButton
        {
            Content = ResourceStrings.Get("Common_Edit_Thumbnail"),
            Command = editor.PickArtworkCommand,
            IsEnabled = editor.CanEditArtwork,
            Flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, Items = { export, remove } }
        };

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6, Children = { title, subtitle, edit } };
        var header = new Grid { ColumnSpacing = 14 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(info, 1);
        header.Children.Add(frame);
        header.Children.Add(info);
        return header;
    }

    private Image Picture(string property)
    {
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        image.SetBinding(Image.SourceProperty, new Binding
        {
            Source = editor,
            Path = new PropertyPath(property),
            Mode = BindingMode.OneWay,
            Converter = new ArtworkBitmapConverter()
        });
        return image;
    }

    private void Bind(TextBox box, string property)
    {
        box.SetBinding(TextBox.TextProperty, UiHelpers.Bind(editor, property, BindingMode.TwoWay));
        box.IsReadOnly = editor.IsReadOnly;
    }

    public static TextBox MakeBox(string placeholder = "") => new()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        PlaceholderText = placeholder
    };
}
