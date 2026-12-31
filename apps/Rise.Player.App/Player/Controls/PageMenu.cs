using System;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player.Controls;

/// <summary>
/// A menu of a button at the top of a page. What it does to its items as it opens can be done without opening it, so
/// that a <see cref="CommandRow"/> can show them in its own menu.
/// </summary>
public sealed partial class PageMenu : MenuFlyout
{
    public PageMenu() => Opening += (_, _) => Prepare();

    /// <summary>Raised when the items are about to be shown.</summary>
    internal event Action? Preparing;

    internal void Prepare() => Preparing?.Invoke();
}
