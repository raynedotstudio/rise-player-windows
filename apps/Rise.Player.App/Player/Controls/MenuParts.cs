using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player.Controls;

/// <summary>
/// Changes the menu of a <see cref="NavigationView"/> into another without making the items that stay again. An item with
/// others inside it goes on following the pane after it was taken out, and throws as the pane next opens or closes. So
/// each item is kept for as long as the menu has it, and one that does go is emptied first, which stops that.
/// </summary>
internal sealed class MenuParts
{
    private readonly record struct Part(object Item, string Look);

    private readonly record struct Menu(IList<object> Items, List<object> Wanted, Action? Filled);

    private Dictionary<string, Part> parts = [];
    private Dictionary<string, Part> next = [];
    private readonly List<Menu> menus = [];

    /// <summary>The item the menu has under this key, or a new one.</summary>
    /// <param name="look">What the item is made from.</param>
    /// <param name="isChanged">Whether it is new or was made from something else, and has to be filled in.</param>
    internal T Take<T>(string key, string look, out bool isChanged) where T : class, new()
    {
        var item = parts.TryGetValue(key, out var part) ? part.Item as T : null;
        isChanged = item is null || part.Look != look;
        item ??= new T();
        next[key] = new Part(item, look);
        return item;
    }

    /// <summary>Has <see cref="Apply"/> put these items in a menu. The menus inside others come before those.</summary>
    /// <param name="filled">Called once they are in it.</param>
    internal void Fill(IList<object> menu, List<object> wanted, Action? filled = null) => menus.Add(new Menu(menu, wanted, filled));

    internal void Apply()
    {
        var kept = next.Values.Select(part => part.Item).ToHashSet();
        foreach (var part in parts.Values)
            if (!kept.Contains(part.Item) && part.Item is NavigationViewItem { MenuItems.Count: > 0 } gone) gone.MenuItems.Clear();

        // An item can be in one menu only, so all are taken out before any is put in another.
        foreach (var menu in menus)
        {
            var wanted = menu.Wanted.ToHashSet();
            for (var i = menu.Items.Count - 1; i >= 0; i--)
                if (!wanted.Contains(menu.Items[i])) menu.Items.RemoveAt(i);
        }
        foreach (var menu in menus)
        {
            for (var i = 0; i < menu.Wanted.Count; i++)
            {
                if (i < menu.Items.Count && ReferenceEquals(menu.Items[i], menu.Wanted[i])) continue;
                menu.Items.Remove(menu.Wanted[i]);
                menu.Items.Insert(i, menu.Wanted[i]);
            }
            menu.Filled?.Invoke();
        }

        menus.Clear();
        parts = next;
        next = [];
    }
}
