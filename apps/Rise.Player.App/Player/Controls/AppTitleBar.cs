using System;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// The toolkit's title bar, made safe to create at any moment. It makes room for the window's own buttons as wide as
/// Windows says they are, and closes the app when that is a negative number, which Windows gives while it is still
/// arranging the window. This waits for the real width instead. Beside the name it says when this is an experimental or preview version.
/// </summary>
public sealed partial class AppTitleBar : TitleBar
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    public AppTitleBar() => Subtitle = AppIdentity.Stage;

    protected override void OnApplyTemplate()
    {
        if (!AutoConfigureCustomTitleBar || Window is not { } window || HasRoomForButtons(window))
        {
            base.OnApplyTemplate();
            return;
        }

        AutoConfigureCustomTitleBar = false;
        base.OnApplyTemplate();
        AutoConfigureCustomTitleBar = true;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = RetryDelay;
        timer.Tick += (_, _) =>
        {
            if (!HasRoomForButtons(window)) return;
            timer.Stop();
            base.OnApplyTemplate();
        };
        timer.Start();
        Unloaded += (_, _) => timer.Stop();
    }

    // The widths are only given once the app draws its own title bar.
    private static bool HasRoomForButtons(Window window)
    {
        var bar = window.AppWindow.TitleBar;
        bar.ExtendsContentIntoTitleBar = true;
        return bar.LeftInset >= 0 && bar.RightInset >= 0;
    }
}
