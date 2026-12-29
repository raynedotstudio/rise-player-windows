using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Documents;
using Microsoft.Web.WebView2.Core;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Launcher = Windows.System.Launcher;

namespace Rise.App.Player;

/// <summary>
/// Sets up Spotify's own player, which is the second half of signing in to Spotify: the listener's own key, and then
/// picking this computer in Spotify on a phone. The key comes from Spotify's page, which stays unseen while its terms
/// are shown here. The page itself only appears when it wants something else.
/// </summary>
public sealed partial class SpotifySetup : UserControl
{
    // A brush from the resources would be for the theme of Windows, which can be another than the one of the app.
    private const double Quiet = 0.7;

    private readonly DispatcherQueueTimer look;
    private readonly DispatcherQueueTimer keyTimer;
    private SoloistKeyPage? keyPage;
    private string acceptAction = "";
    private bool isClosed;
    private bool isLooking;
    private bool isOnPage;

    /// <summary>The player is ready.</summary>
    public event Action? Done;

    /// <summary>The listener does not want to go on.</summary>
    public event Action? Cancelled;

    public SpotifySetup()
    {
        InitializeComponent();

        look = DispatcherQueue.CreateTimer();
        look.Interval = TimeSpan.FromMilliseconds(500);
        look.Tick += (_, _) => Look();
        keyTimer = DispatcherQueue.CreateTimer();
        keyTimer.Interval = TimeSpan.FromMilliseconds(400);
        keyTimer.Tick += async (_, _) => await LookAtKeyAsync();

        AddSteps(PairSteps, "Soloist_Pair1", "Soloist_Pair2", "Soloist_Pair3");
        Loaded += OnLoaded;
        Unloaded += (_, _) => Stop();
    }

    private static void AddSteps(StackPanel panel, params string[] texts)
    {
        for (var i = 0; i < texts.Length; i++)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.Children.Add(new InfoBadge { Value = i + 1, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 2, 0, 0) });
            var text = new TextBlock { Text = Strings.Get(texts[i]), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            panel.Children.Add(row);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (StreamingShell.Client.SoloistStatus is SoloistStatus.Off or SoloistStatus.Blocked or SoloistStatus.Librespot)
        {
            OnStartClick(this, e);
            return;
        }
        // It may not have been needed yet.
        StreamingShell.Client.RetrySoloist();
        look.Start();
        Look();
    }

    public void Stop()
    {
        if (isClosed) return;
        isClosed = true;
        look.Stop();
        keyTimer.Stop();
        Browser.Close();
    }

    private async Task SetUpAsync(string key)
    {
        Show("Soloist_Downloading");
        SoloistProblem? problem;
        try
        {
            problem = await StreamingShell.Client.SetUpSoloistAsync(key);
        }
        catch (Exception)
        {
            // The log has it.
            problem = SoloistProblem.Run;
        }
        if (isClosed) return;
        if (problem is { } found)
        {
            ShowIntro($"Soloist_Problem_{found}");
            return;
        }
        look.Start();
        Look();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        LeavePage();
        Cancelled?.Invoke();
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        Show("Soloist_Connecting");
        try
        {
            if (!await OpenBrowserAsync()) return;
            if (keyPage is null)
            {
                keyPage = StreamingShell.Client.SoloistKeyPage;
                await Browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(keyPage.Script);
            }
            if (!isOnPage) return;
            Browser.CoreWebView2.Navigate(keyPage.Url);
            keyTimer.Start();
        }
        catch (Exception)
        {
            if (isClosed) return;
            LeavePage();
            ShowIntro("Soloist_Problem_Page");
        }
    }

    // Hands what the page has to the shared core, which says what to do next.
    private async Task LookAtKeyAsync()
    {
        if (isLooking || !isOnPage || keyPage is null || Browser.CoreWebView2 is not { } core) return;
        isLooking = true;
        try
        {
            var found = await core.ExecuteScriptAsync(keyPage.Look);
            var step = await StreamingShell.Client.LookAtSoloistKeyAsync(found);
            // It may have been left meanwhile.
            if (!isClosed && isOnPage && keyTimer.IsRunning) await FollowAsync(core, step);
        }
        catch (Exception)
        {
            // The page can be on its way elsewhere. The next look comes soon.
        }
        finally
        {
            isLooking = false;
        }
    }

    private async Task FollowAsync(CoreWebView2 core, SoloistKeyStep step)
    {
        switch (step.Stage)
        {
            case SoloistKeyStage.Page:
                ShowPanel(BrowserPanel);
                break;
            case SoloistKeyStage.DeveloperTerms or SoloistKeyStage.SpotifyTerms:
                keyTimer.Stop();
                acceptAction = step.Action;
                ShowTerms(step);
                break;
            case SoloistKeyStage.Working:
                await core.ExecuteScriptAsync(step.Action);
                break;
            case SoloistKeyStage.NeedsPremium:
                LeavePage();
                ShowIntro("Soloist_Problem_Premium");
                break;
            case SoloistKeyStage.Ready:
                LeavePage();
                // It takes a while, and this is not to be looked at meanwhile.
                _ = SetUpAsync(step.Key);
                break;
            default:
                Show("Soloist_Connecting");
                break;
        }
    }

    private void ShowTerms(SoloistKeyStep step)
    {
        var isDeveloper = step.Stage == SoloistKeyStage.DeveloperTerms;
        AcceptBox.Content = new TextBlock { Text = Strings.Get(isDeveloper ? "Soloist_AcceptDeveloperTerms" : "Soloist_AcceptSpotifyTerms"), TextWrapping = TextWrapping.Wrap };
        AcceptBox.IsChecked = false;
        TermsText.Children.Clear();
        var headings = new Dictionary<string, TextBlock>();
        for (var i = 0; i < step.Terms.Length; i++)
        {
            var block = step.Terms[i];
            var text = TermsParagraph(block, headings);
            // The date below the title.
            if (i == 1 && step.Terms[0].Heading == 1 && block is { Heading: 0, Indent: 0 })
                text.Opacity = Quiet;
            if (block.Id.Length > 0) headings.TryAdd(block.Id, text);
            TermsText.Children.Add(block.Indent > 0 ? InList(block, text) : text);
        }
        ShowPanel(TermsPanel);
        TermsScroller.ChangeView(null, 0, null, disableAnimation: true);
        TermsScroller.Focus(FocusState.Programmatic);
    }

    private static TextBlock TermsParagraph(SoloistTermsBlock block, Dictionary<string, TextBlock> headings)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 22, Margin = new(0, 0, 0, block.Indent > 0 ? 8 : 12) };
        if (block.Heading > 0)
        {
            (text.FontSize, text.LineHeight, text.Margin) = block.Heading switch
            {
                1 => (24, 32, new Thickness(0, 0, 0, 4)),
                2 => (18, 26, new Thickness(0, 24, 0, 8)),
                _ => (15, 22, new Thickness(0, 12, 0, 4)),
            };
            text.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetHeadingLevel(text, block.Heading switch
            {
                1 => AutomationHeadingLevel.Level2,
                2 => AutomationHeadingLevel.Level3,
                _ => AutomationHeadingLevel.Level4,
            });
        }
        foreach (var part in block.Parts)
        {
            var run = new Run { Text = part.Text };
            if (part.IsBold) run.FontWeight = FontWeights.SemiBold;
            if (part.Link is null || !Uri.TryCreate(part.Link, UriKind.Absolute, out var address))
            {
                text.Inlines.Add(run);
                continue;
            }
            var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
            link.Inlines.Add(run);
            // One to another place in the terms stays here.
            link.Click += async (_, _) =>
            {
                if (address.Fragment.Length > 1 && headings.TryGetValue(address.Fragment[1..], out var heading))
                    heading.StartBringIntoView(new() { VerticalAlignmentRatio = 0 });
                else
                    await Launcher.LaunchUriAsync(address);
            };
            text.Inlines.Add(link);
        }
        return text;
    }

    // The lines of an item start below each other, next to its number.
    private static Grid InList(SoloistTermsBlock block, TextBlock text)
    {
        var row = new Grid { Margin = new(28 * (block.Indent - 1), 0, 0, 0) };
        row.ColumnDefinitions.Add(new() { Width = new(28) });
        row.ColumnDefinitions.Add(new());
        row.Children.Add(new TextBlock { Text = block.Marker, LineHeight = 22, Opacity = Quiet });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private void OnAcceptBoxChanged(object sender, RoutedEventArgs e) => AcceptButton.IsEnabled = AcceptBox.IsChecked == true;

    private async void OnAcceptClick(object sender, RoutedEventArgs e)
    {
        if (AcceptBox.IsChecked != true || Browser.CoreWebView2 is not { } core) return;
        Show("Soloist_Connecting");
        try
        {
            // This ticks the same box on Spotify's page, and presses the button there.
            await core.ExecuteScriptAsync(acceptAction);
        }
        catch (Exception)
        {
            // The terms come back when they were not accepted.
        }
        if (!isClosed && isOnPage) keyTimer.Start();
    }

    private void OnPageDoneClick(object sender, RoutedEventArgs e)
    {
        if (!isOnPage || keyPage is null) return;
        Show("Soloist_Connecting");
        Browser.CoreWebView2.Navigate(keyPage.Url);
    }

    // The listener is signed in to Spotify in this browser. False when the dialog was closed meanwhile.
    private async Task<bool> OpenBrowserAsync()
    {
        isOnPage = true;
        BrowserPanel.Visibility = Visibility.Visible;
        await Browser.EnsureCoreWebView2Async(await StreamingWebEnvironment.GetAsync());
        if (isClosed || !isOnPage) return false;
        var core = Browser.CoreWebView2;
        core.Profile.PreferredColorScheme = ActualTheme == ElementTheme.Light ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Dark;
        return true;
    }

    private void LeavePage()
    {
        keyTimer.Stop();
        isOnPage = false;
        // It would go on running.
        Browser.CoreWebView2?.Navigate("about:blank");
    }

    private void ShowIntro(string? problem = null)
    {
        look.Stop();
        ShowPanel(IntroPanel);
        Problem.Message = problem is null ? "" : Strings.Get(problem);
        Problem.IsOpen = problem is not null;
        StartButton.Focus(FocusState.Programmatic);
    }

    // The page has to stay in the layout to load, so it is made invisible instead.
    private void ShowPanel(FrameworkElement shown)
    {
        foreach (FrameworkElement panel in new[] { (FrameworkElement)IntroPanel, TermsPanel, StatusPanel })
            panel.Visibility = (panel == shown).ToVisibility();
        var isPage = shown == BrowserPanel;
        BrowserPanel.Opacity = isPage ? 1 : 0;
        BrowserPanel.IsHitTestVisible = isPage;
        Browser.IsTabStop = isPage;
        PageDoneButton.IsTabStop = isPage;
        if (!isOnPage) BrowserPanel.Visibility = Visibility.Collapsed;
        Problem.IsOpen = false;
    }

    private void Look()
    {
        switch (StreamingShell.Client.SoloistStatus)
        {
            case SoloistStatus.Ready:
                look.Stop();
                Done?.Invoke();
                break;
            case SoloistStatus.Pairing:
                Show("Soloist_Pairing", action: "Soloist_StartAgain");
                break;
            case SoloistStatus.Off or SoloistStatus.Blocked or SoloistStatus.Librespot:
                look.Stop();
                ShowIntro();
                break;
            case SoloistStatus.Failed:
                look.Stop();
                Show("Soloist_Failed", glyph: "\uE783", action: "Soloist_StartAgain");
                break;
            default:
                Show("Soloist_Starting");
                break;
        }
    }

    // The names of the texts for a step start alike.
    private void Show(string step, string? glyph = null, string? action = null)
    {
        if (StatusPanel.Visibility != Visibility.Visible || BrowserPanel.Opacity > 0) ShowPanel(StatusPanel);
        PairSteps.Visibility = (step == "Soloist_Pairing").ToVisibility();
        Ring.IsActive = glyph is null;
        Ring.Visibility = (glyph is null).ToVisibility();
        StatusIcon.Visibility = (glyph is not null).ToVisibility();
        StatusIcon.Glyph = glyph ?? "";
        var title = Strings.Get(step);
        // Said again, a screen reader would read it out each time.
        if (StatusTitle.Text != title) StatusTitle.Text = title;
        StatusText.Text = step is "Soloist_Failed" or "Soloist_Pairing" ? Strings.Get($"{step}_Text") : "";
        StatusText.Visibility = (StatusText.Text.Length > 0).ToVisibility();
        ActionButton.Visibility = (action is not null).ToVisibility();
        if (action is not null) ActionButton.Content = Strings.Get(action);
        // Starting again is not what to do while the phone is being used.
        ActionButton.Style = (Style)Application.Current.Resources[step == "Soloist_Pairing" ? "DefaultButtonStyle" : "AccentButtonStyle"];
    }

    private void OnActionClick(object sender, RoutedEventArgs e) => ShowIntro();
}
