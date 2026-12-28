using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Context menus for the queue panel. Every item drives the view model, so the menus hold no playback state.
internal static class QueueMenus
{
    private const string SelectGlyph = "\uE762";
    private const string SortGlyph = "\uE8CB";
    private const string ClearGlyph = "\uE894";
    private const string ToEndGlyph = "\uE896";

    /// <summary>One song in the queue.</summary>
    internal static MenuFlyout ForItem(PlayerViewModel model, QueueItem item, QueueNavigation navigation, Action<QueueItem> select)
    {
        var flyout = new MenuFlyout();
        var one = new[] { item };
        if (!item.IsCurrent)
        {
            flyout.Items.Add(Item("Queue_PlayItem.Text", Icons.Play, model.PlayQueueItemCommand, item));
            flyout.Items.Add(Item("Menu_PlayNext.Text", Icons.PlayNext, () => model.PlayQueueItemsNext(one)));
            flyout.Items.Add(Item("Queue_PlayLast", ToEndGlyph, () => model.PlayQueueItemsLast(one)));
            if (model.CanReorderQueue)
            {
                var row = model.ShownQueueItems.IndexOf(item);
                flyout.Items.Add(Item("Queue_MoveUp.Text", Icons.MoveUp, model.MoveQueueItemUpCommand, item, row > 0));
                flyout.Items.Add(Item("Queue_MoveDown.Text", Icons.MoveDown, model.MoveQueueItemDownCommand, item, row < model.ShownQueueItems.Count - 1));
            }
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        var entry = new LibraryHubEntry { Title = item.Title, Artist = item.Artist, Album = item.Album, Paths = new[] { item.Path } };
        flyout.Items.Add(LibraryContextMenu.AddToSubMenu(entry, model));
        if (navigation.ShowAlbum is { } showAlbum && MediaSource.HasDetailsPage(item.Path, item.Album))
            flyout.Items.Add(Item("Menu_ShowAlbum.Text", Icons.Album, () => showAlbum(entry)));
        if (navigation.ShowArtist is { } showArtist && MediaSource.HasDetailsPage(item.Path, item.Artist))
            flyout.Items.Add(Item("Menu_ShowArtist.Text", Icons.Artist, () => showArtist(entry)));
        if (ITunesStore.CanShow(item.Path)) flyout.Items.Add(ITunesStore.MenuItem(item.Path, model));
        if (PlayerViewModel.CanShareMedia(item.Path))
            flyout.Items.Add(Item("Menu_Share.Text", Icons.Share, () => model.Run(() => model.ShareMediaAsync(item.Path, item.Title, item.Artist))));
        if (EmbedCode.CanCopy(item.Path)) flyout.Items.Add(EmbedCode.MenuItem(item.Path, ofAlbum: false, model));
        flyout.Items.Add(new MenuFlyoutSeparator());
        var before = flyout.Items.Count;
        SongTasteMenu.AddTo(flyout.Items, entry, model);
        if (flyout.Items.Count > before) flyout.Items.Add(new MenuFlyoutSeparator());
        // Only files on this PC have a location; streamed items leave the item out rather than greying it.
        if (MediaSource.Allows(item.Path, MediaActions.ShowInExplorer))
            flyout.Items.Add(Item("Menu_Open_File_Location.Text", Icons.OpenFolder, model.OpenQueueItemFileLocationCommand, item, System.IO.File.Exists(item.Path)));
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (item.IsCurrent) flyout.Items.Add(StopAfter(model));
        else flyout.Items.Add(Item("Queue_Select", SelectGlyph, () => select(item)));
        flyout.Items.Add(Item("Queue_RemoveItem.Text", Icons.Delete, model.RemoveQueueItemCommand, item));
        var byArtist = string.IsNullOrWhiteSpace(item.Artist)
            ? []
            : model.QueueItems.Where(other => !other.IsCurrent && string.Equals(other.Artist, item.Artist, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        if (byArtist.Length > 1)
            flyout.Items.Add(MenuIcons.Item(Strings.Format("Queue_RemoveArtist", item.Artist), Icons.Artist, () => model.Run(() => model.RemoveQueueItemsAsync(byArtist))));
        return flyout;
    }

    /// <summary>Several selected songs.</summary>
    internal static MenuFlyout ForItems(PlayerViewModel model, IReadOnlyList<QueueItem> items, Action done)
    {
        var flyout = new MenuFlyout();
        void Add(string key, string glyph, Action action) => flyout.Items.Add(Item(key, glyph, () => { done(); action(); }));
        Add("Menu_PlayNext.Text", Icons.PlayNext, () => model.PlayQueueItemsNext(items));
        Add("Queue_PlayLast", ToEndGlyph, () => model.PlayQueueItemsLast(items));
        flyout.Items.Add(LibraryContextMenu.AddToSubMenu(new LibraryHubEntry { Title = Strings.Get("Queue_Title.Text"), Paths = items.Select(item => item.Path).ToArray() }, model));
        flyout.Items.Add(new MenuFlyoutSeparator());
        Add("Queue_RemoveItem.Text", Icons.Delete, () => model.Run(() => model.RemoveQueueItemsAsync(items)));
        return flyout;
    }

    /// <summary>The whole queue.</summary>
    /// <param name="search">Opens the search, where the panel has no buttons of its own for that and for adding files.</param>
    internal static MenuFlyout ForQueue(PlayerViewModel model, Action select, Action save, Action? search)
    {
        var flyout = new MenuFlyout();
        if (search is not null)
        {
            flyout.Items.Add(Item("Queue_Search.PlaceholderText", "\uE721", search));
            flyout.Items.Add(Item("Queue_Add.ToolTipService.ToolTip", "\uE710", model.AddToQueueCommand, enabled: model.CanOpenSource));
        }
        flyout.Items.Add(new ToggleMenuFlyoutItem { Text = Strings.Get("Queue_Shuffle.Text"), Icon = MenuIcons.Create(Icons.Shuffle), IsChecked = model.IsShuffling, Command = model.ToggleShuffleCommand, IsEnabled = model.CanShuffle });
        flyout.Items.Add(new ToggleMenuFlyoutItem { Text = model.RepeatText, Icon = MenuIcons.Create(model.RepeatGlyph), IsChecked = model.IsRepeating, Command = model.ToggleRepeatCommand, IsEnabled = model.CanRepeat });
        flyout.Items.Add(StopAfter(model));
        flyout.Items.Add(new MenuFlyoutSeparator());

        var several = model.UpNextCount > 1;
        var sort = new MenuFlyoutSubItem { Text = Strings.Get("Queue_Sort"), Icon = MenuIcons.Create(SortGlyph), IsEnabled = several };
        foreach (var by in Enum.GetValues<QueueSort>())
            sort.Items.Add(MenuIcons.Item(Strings.Get($"Queue_Sort_{by}"), null, () => model.SortUpNext(by)));
        sort.Items.Add(new MenuFlyoutSeparator());
        sort.Items.Add(Item("Queue_Sort_Reverse", null, model.ReverseUpNextCommand));
        sort.Items.Add(Item("Queue_Sort_Mix", null, model.MixUpNextCommand));
        flyout.Items.Add(sort);
        flyout.Items.Add(Item("Queue_Select", SelectGlyph, select, model.ShownQueueItems.Count > 0));
        flyout.Items.Add(Item("Queue_SaveTitle", Icons.Playlist, save, model.CanSaveQueue));
        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(Item("Queue_RemoveDuplicates", "\uE8C8", model.RemoveQueueDuplicatesCommand, enabled: model.HasMultipleFiles));
        flyout.Items.Add(Item("Queue_ClearPlayed", "\uE81C", model.ClearPlayedCommand, enabled: model.PlayedCount > 0));
        flyout.Items.Add(Item("Queue_ClearNext", ClearGlyph, model.ClearUpNextCommand, enabled: model.UpNextCount > 0));
        return flyout;
    }

    private static ToggleMenuFlyoutItem StopAfter(PlayerViewModel model)
    {
        var item = new ToggleMenuFlyoutItem { Text = Strings.Get("Queue_StopAfter"), Icon = MenuIcons.Create("\uE71A"), IsChecked = model.StopAfterCurrent, IsEnabled = model.HasMedia };
        item.Click += (_, _) => model.StopAfterCurrent = item.IsChecked;
        return item;
    }

    private static MenuFlyoutItem Item(string key, string? glyph, Action onClick, bool enabled = true)
    {
        var item = MenuIcons.Item(Strings.Get(key), glyph, onClick);
        item.IsEnabled = enabled;
        return item;
    }

    private static MenuFlyoutItem Item(string key, string? glyph, ICommand command, object? parameter = null, bool enabled = true) =>
        new()
        {
            Text = Strings.Get(key),
            Icon = glyph is null ? null : MenuIcons.Create(glyph),
            Command = command,
            CommandParameter = parameter,
            IsEnabled = enabled,
        };
}
