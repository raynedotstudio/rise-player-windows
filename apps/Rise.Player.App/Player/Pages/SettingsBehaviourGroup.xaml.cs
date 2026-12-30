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

/// <summary>What skipping, the mouse and minimising do.</summary>
public sealed partial class SettingsBehaviourGroup : UserControl, ISettingsPart
{
    private bool initializing;

    public SettingsBehaviourGroup()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            ResponsiveWidth.SetMinimum(SeekBackCombo, 180, e.NewSize.Width);
            ResponsiveWidth.SetMinimum(SeekForwardCombo, 180, e.NewSize.Width);
        };
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    public void SyncFromState()
    {
        initializing = true;
        try
        {
            ComboBoxTagHelper.SelectByTag(SeekBackCombo, ViewModel.SeekBackSeconds.ToString(CultureInfo.InvariantCulture), selectFirstWhenMissing: true);
            ComboBoxTagHelper.SelectByTag(SeekForwardCombo, ViewModel.SeekForwardSeconds.ToString(CultureInfo.InvariantCulture), selectFirstWhenMissing: true);
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnSeekBackSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TryGetSelectedSeconds(SeekBackCombo, out var seconds))
            ViewModel.SeekBackSeconds = seconds;
    }

    private void OnSeekForwardSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TryGetSelectedSeconds(SeekForwardCombo, out var seconds))
            ViewModel.SeekForwardSeconds = seconds;
    }

    private bool TryGetSelectedSeconds(ComboBox combo, out int seconds)
    {
        seconds = 0;
        return !initializing
            && combo.SelectedItem is ComboBoxItem item
            && int.TryParse(item.Tag?.ToString(), out seconds);
    }
}
