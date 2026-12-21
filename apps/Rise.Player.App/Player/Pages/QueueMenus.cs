using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Context menus for the queue list. Every item drives a view-model command, so the menus hold no playback state.
internal static class QueueMenus
{
    internal static MenuFlyout ForItem(PlayerViewModel model, QueueItem item)
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(Item(Strings.Get("Queue_PlayItem.Text"), Icons.Play, model.PlayQueueItemCommand, item, enabled: true));
        if (PlayerViewModel.CanShareMedia(item.Path))
            flyout.Items.Add(MenuIcons.Item(Strings.Get("Menu_Share.Text"), Icons.Share,
                () => model.Run(() => model.ShareMediaAsync(item.Path, item.Title, item.Artist))));
        // Only files on this PC have a location; streamed items leave the item out rather than greying it.
        if (MediaSource.Allows(item.Path, MediaActions.ShowInExplorer))
            flyout.Items.Add(Item(Strings.Get("Menu_Open_File_Location.Text"), Icons.OpenFolder, model.OpenQueueItemFileLocationCommand, item,
                enabled: System.IO.File.Exists(item.Path)));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item(Strings.Get("Queue_MoveUp.Text"), Icons.MoveUp, model.MoveQueueItemUpCommand, item, item.Index > 0));
        flyout.Items.Add(Item(Strings.Get("Queue_MoveDown.Text"), Icons.MoveDown, model.MoveQueueItemDownCommand, item, item.Index < model.QueueItems.Count - 1));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item(Strings.Get("Queue_RemoveItem.Text"), Icons.Delete, model.RemoveQueueItemCommand, item, enabled: true));
        return flyout;
    }

    internal static MenuFlyout ForArea(PlayerViewModel model)
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(new ToggleMenuFlyoutItem { Text = Strings.Get("Queue_Shuffle.Text"), IsChecked = model.IsShuffling, Command = model.ToggleShuffleCommand, IsEnabled = model.CanShuffle });
        flyout.Items.Add(new ToggleMenuFlyoutItem { Text = model.RepeatText, IsChecked = model.IsRepeating, Command = model.ToggleRepeatCommand, IsEnabled = model.CanRepeat });
        return flyout;
    }

    private static MenuFlyoutItem Item(string text, string glyph, System.Windows.Input.ICommand command, object parameter, bool enabled) =>
        new()
        {
            Text = text,
            Icon = MenuIcons.Create(glyph),
            Command = command,
            CommandParameter = parameter,
            IsEnabled = enabled,
        };
}
