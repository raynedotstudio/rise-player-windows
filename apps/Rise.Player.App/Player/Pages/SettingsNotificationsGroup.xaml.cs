using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>Where notices show, for how long, and which.</summary>
public sealed partial class SettingsNotificationsGroup : UserControl, ISettingsPart
{
    private bool initializing;

    public SettingsNotificationsGroup()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            ResponsiveWidth.SetMinimum(NoticeTimeoutBox, 180, e.NewSize.Width);
        };
    }

    internal IPlayerSettings Preferences { get; set; } = null!;

    public void SyncFromState()
    {
        initializing = true;
        try
        {
            NoticePositionCard.IsAtBottom = Preferences.NoticeAtBottom;
            NoticeTimeoutBox.Value = Preferences.NoticeTimeoutSeconds;
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnNoticePositionChanged(object sender, EventArgs e)
    {
        if (initializing) return;
        Preferences.NoticeAtBottom = NoticePositionCard.IsAtBottom;
    }

    private void OnNoticeTimeoutChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (initializing || double.IsNaN(args.NewValue)) return;
        Preferences.NoticeTimeoutSeconds = (int)Math.Round(args.NewValue);
    }
}
