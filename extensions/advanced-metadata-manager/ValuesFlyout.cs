using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Rise.Amm;

/// <summary>All the values of a field, to change, take away or add to.</summary>
internal sealed partial class ValuesFlyout : Flyout
{
    private readonly PropertyValues values;
    private readonly StackPanel rows = new() { Spacing = 4 };
    private readonly TextBox entry = new() { PlaceholderText = ResourceStrings.Get("Values_Add") };

    public ValuesFlyout(string label, PropertyValues values)
    {
        this.values = values;
        Placement = FlyoutPlacementMode.BottomEdgeAlignedRight;
        var panel = new StackPanel
        {
            Width = 290,
            Spacing = 12,
            Children =
            {
                PropertyForm.Heading(label),
                // The space on the right is for the scroll bar.
                new ScrollViewer { MaxHeight = 260, Padding = new Thickness(0, 0, 14, 0), Margin = new Thickness(0, 0, -14, 0), Content = rows }
            }
        };
        if (values.IsList)
        {
            var add = UiHelpers.IconButton("\uE710", ResourceStrings.Get("Values_Add"));
            add.Click += (_, _) => AddTyped();
            entry.KeyDown += (_, args) =>
            {
                if (args.Key != VirtualKey.Enter) return;
                args.Handled = true;
                AddTyped();
            };
            AutomationProperties.SetName(entry, ResourceStrings.Get("Values_Add"));
            panel.Children.Add(Row(entry, add));
        }
        Content = panel;
        Opening += (_, _) =>
        {
            values.Load();
            entry.Text = "";
            Show();
        };
        // What was typed and not added would otherwise be lost without a word.
        Closing += (_, _) => AddTyped();
    }

    private void AddTyped()
    {
        if (string.IsNullOrWhiteSpace(entry.Text)) return;
        values.Add(entry.Text);
        entry.Text = "";
        Show();
    }

    private void Show()
    {
        rows.Children.Clear();
        foreach (var value in values.Rows) rows.Children.Add(RowOf(value));
        if (values.Rows.Count == 0) rows.Children.Add(PropertyForm.Label(ResourceStrings.Get("Values_None")));
    }

    private Grid RowOf(ValueRow value)
    {
        var box = PropertyForm.MakeBox();
        box.Text = value.Text;
        AutomationProperties.SetName(box, value.Text);
        box.TextChanged += (_, _) => values.Rename(value, box.Text);
        var remove = UiHelpers.IconButton("\uE74D", ResourceStrings.Get("Values_Remove"));
        remove.Click += (_, _) =>
        {
            values.Remove(value);
            Show();
        };
        if (!values.IsMixed) return Row(box, remove);

        var isForAll = value.IsForAll || value.Count == values.Songs;
        var text = new StackPanel
        {
            Children =
            {
                box,
                new TextBlock
                {
                    Text = isForAll ? ResourceStrings.Get("Values_All_Songs") : ResourceStrings.Format("Values_Some_Songs", value.Count, values.Songs),
                    Margin = new Thickness(11, 0, 0, 4),
                    Style = UiHelpers.Theme<Style>("CaptionTextBlockStyle"),
                    Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush")
                }
            }
        };
        if (isForAll) return Row(text, remove);
        var all = UiHelpers.IconButton("\uE8B3", ResourceStrings.Get(values.IsList ? "Values_Add_To_All" : "Values_Use_For_All"));
        all.Click += (_, _) =>
        {
            values.UseForAll(value);
            // The field shows the one value now, so there is nothing more to choose.
            if (values.IsList) Show();
            else Hide();
        };
        return Row(text, all, remove);
    }

    private static Grid Row(FrameworkElement value, params Button[] buttons)
    {
        var grid = new Grid { ColumnSpacing = 4, Children = { value } };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var button in buttons)
        {
            Grid.SetColumn(button, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(button);
        }
        return grid;
    }
}
