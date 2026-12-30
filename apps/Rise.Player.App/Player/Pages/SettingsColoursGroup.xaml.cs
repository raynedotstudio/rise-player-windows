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

/// <summary>What takes its colours from artwork, and how strongly.</summary>
public sealed partial class SettingsColoursGroup : UserControl
{
    public SettingsColoursGroup()
    {
        InitializeComponent();
    }
}
