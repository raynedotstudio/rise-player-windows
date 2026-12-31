using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>The end of a settings page, where the page or every setting can be put back.</summary>
public sealed partial class SettingsResetPart : UserControl
{
    private readonly SettingsPage page;
    private readonly string pageName;
    private readonly Func<SettingsArea, Task> reset;

    internal SettingsResetPart(SettingsPage page, string pageName, Func<SettingsArea, Task> reset)
    {
        (this.page, this.pageName, this.reset) = (page, pageName, reset);
        InitializeComponent();
        PageCard.Header = Strings.Format("Settings_Reset_Page", pageName);
        PageCard.Description = Strings.Get("Settings_Reset_PageNote");
        PageButton.Content = Strings.Get("Settings_ResetConfirm.PrimaryButtonText");
        AutomationProperties.SetName(PageButton, (string)PageCard.Header);
        PageCard.Visibility = SettingsArea.IsOn(page).ToVisibility();
        // One place for everything is enough on the pages, and About is where it is often looked for.
        AllCard.Visibility = (page is SettingsPage.All or SettingsPage.General or SettingsPage.About).ToVisibility();
    }

    private void OnPageClick(object sender, RoutedEventArgs e) => _ = ErrorDialog.Guard(XamlRoot, async () =>
    {
        if (await ResetPrompt.AskAsync(XamlRoot, Strings.Format("Settings_Reset_AskPage", pageName), Strings.Get("Settings_Reset_WarnPage")))
            await reset(SettingsArea.Of(page));
    });

    private void OnAllClick(object sender, RoutedEventArgs e) => _ = ErrorDialog.Guard(XamlRoot, async () =>
    {
        if (await ResetPrompt.AskAsync(XamlRoot, Strings.Get("Settings_Reset_AskAll"), Strings.Get("Settings_Reset_WarnAll")))
            await reset(SettingsArea.Everything);
    });
}
