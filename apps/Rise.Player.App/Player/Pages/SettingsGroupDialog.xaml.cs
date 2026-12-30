using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>One of the dialog's tabs: a section of the group, named by the section's own heading.</summary>
public sealed class SettingsGroupTab
{
    internal SettingsGroupTab(StackPanel section)
    {
        Section = section;
        Heading = section.Children.OfType<TextBlock>().First();
        Glyph = section.Tag as string ?? "";
    }

    public string Label => Heading.Text;

    public string Glyph { get; }

    internal StackPanel Section { get; }

    internal TextBlock Heading { get; }

    // What a screen reader reads out for the tab.
    public override string ToString() => Label;
}

/// <summary>
/// Shows a group of settings. A group made of several sections gets a tab for each. Each change is saved as it is made.
/// </summary>
public sealed partial class SettingsGroupDialog : ContentDialog
{
    private const double MaxLayoutWidth = 640;
    private const double MaxLayoutHeight = 644;

    private readonly SettingsGroupTab[] tabs = [];
    private readonly FrameworkElement? target;

    /// <param name="part">Goes back to its page's keeping once the dialog is closed, as it was.</param>
    /// <param name="target">A setting in it to go to.</param>
    internal SettingsGroupDialog(string title, string hint, UserControl part, Func<Task> reset, FrameworkElement? target = null)
    {
        this.target = target;
        InitializeComponent();
        new ScrollEdge(ScrolledAway, ScrollEdgePlace.Panel).Follow(SettingsScroll);
        TitleText.Text = title;
        HintText.Text = hint;
        ResetPrompt.Attach(ResetButton, title, reset);
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetName(CloseButton, Strings.Get("Common_Close"));
        ToolTipService.SetToolTip(CloseButton, Strings.Get("Common_Close"));

        var sections = ((Panel)part.Content).Children.OfType<StackPanel>().ToArray();
        if (sections.Length > 1)
        {
            tabs = sections.Select(section => new SettingsGroupTab(section)).ToArray();
            foreach (var tab in tabs) tab.Heading.Visibility = Visibility.Collapsed;
            Tabs.ItemsSource = tabs;
            ShowTab(FirstTab);
            // The tabs go back to the first one when their template is applied.
            Tabs.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() => Tabs.SelectedItem = FirstTab);
        }
        Tabs.Visibility = (tabs.Length > 0).ToVisibility();
        Host.Child = part;
        MainSwitch.Content = (part as SettingsVisualiserGroup)?.VisualiserModeToggle;

        Opened += OnOpened;
        Closed += OnClosed;
    }

    private SettingsGroupTab FirstTab => tabs.FirstOrDefault(tab => IsIn(target, tab.Section)) ?? tabs[0];

    private static bool IsIn(FrameworkElement? element, FrameworkElement section)
    {
        for (; element is not null; element = element.Parent as FrameworkElement)
            if (ReferenceEquals(element, section)) return true;
        return false;
    }

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        XamlRoot.Changed += OnWindowChanged;
        FitToWindow();
        if (target is null) return;
        // Once the chosen tab has been laid out.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3 });
            SettingsView.PickOut(target);
        });
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        XamlRoot.Changed -= OnWindowChanged;
        Host.Child = null;
        MainSwitch.Content = null;
        // The search reads the group's headings and passes over what is hidden.
        foreach (var tab in tabs) tab.Heading.Visibility = tab.Section.Visibility = Visibility.Visible;
    }

    private void OnWindowChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    // One size for every tab, so the dialog does not jump as they are changed, nor while visualisers are looked through.
    // Others are as tall as they need to be.
    private void FitToWindow()
    {
        Layout.Width = Math.Clamp(XamlRoot.Size.Width - 96, 272, MaxLayoutWidth);
        Layout.MaxHeight = Math.Clamp(XamlRoot.Size.Height - 72, 320, MaxLayoutHeight);
        if (tabs.Length > 0 || Host.Child is SettingsVisualiserGroup) Layout.Height = Layout.MaxHeight;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // Until they are on screen the tabs choose the first one by themselves.
        if (!Tabs.IsLoaded || Tabs.SelectedItem is not SettingsGroupTab chosen) return;
        ShowTab(chosen);
        SettingsScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void ShowTab(SettingsGroupTab chosen)
    {
        foreach (var tab in tabs) tab.Section.Visibility = (tab == chosen).ToVisibility();
    }
}
