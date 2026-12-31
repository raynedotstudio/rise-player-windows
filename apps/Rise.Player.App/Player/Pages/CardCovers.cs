using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Sees to it that only the cards on the screen hold a cover. One takes far more memory than the rest of its card, and
/// a library's cards are all kept.
/// </summary>
internal static class CardCovers
{
    /// <summary>Follows a card into a list and out of it again, for the list's ContainerContentChanging.</summary>
    internal static void Follow(ContainerContentChangingEventArgs args)
    {
        if (args.Item is not LibraryHubEntry { Card: { } card } entry) return;
        if (!args.InRecycleQueue)
        {
            TakeBack(card, args.ItemContainer, entry);
            return;
        }
        // A list that is filled anew can have the card in another place already.
        if (args.ItemContainer is { } left && ItemsControl.ItemsControlFromItemContainer(left) is ListViewBase list
            && list.ContainerFromItem(entry) is { } now && !ReferenceEquals(now, left)) return;
        LetGo(card);
    }

    /// <summary>Lets go of the covers in a list that is not seen any more.</summary>
    internal static void LetGoIn(ListViewBase list)
    {
        foreach (var (_, entry) in Realised(list)) LetGo(entry.Card);
    }

    /// <summary>Gives the cards in a list their covers back.</summary>
    internal static void TakeBackIn(ListViewBase list)
    {
        foreach (var (container, entry) in Realised(list)) TakeBack(entry.Card, container, entry);
    }

    private static IEnumerable<(SelectorItem Container, LibraryHubEntry Entry)> Realised(ListViewBase list) =>
        list.ItemsPanelRoot is not { } panel ? [] : panel.Children.OfType<SelectorItem>()
            .Select(container => (container, list.ItemFromContainer(container) as LibraryHubEntry))
            .Where(card => card.Item2 is not null).ToArray()!;

    internal static void LetGo(LibraryCardState card)
    {
        if (card.Cover is null || card.Picture is null) return;
        card.Cover = null;
        card.PlaceholderVisibility = card.ArtVisibility;
        MemoryTrimmer.TrimSoon();
    }

    private static async void TakeBack(LibraryCardState card, DependencyObject container, LibraryHubEntry entry)
    {
        if (card.Cover is not null || card.Picture is not { } picture) return;
        if (!LibraryHubController.HasBitmap(picture.Uri, picture.Width))
        {
            await LibraryHubController.WaitForCoverAsync();
            if (card.Cover is not null || ItemsControl.ItemsControlFromItemContainer(container) is not { } list
                || !ReferenceEquals(list.ItemFromContainer(container), entry)) return;
        }
        LibraryHubController.ApplyCover(card, picture.Uri, picture.Width);
    }
}
