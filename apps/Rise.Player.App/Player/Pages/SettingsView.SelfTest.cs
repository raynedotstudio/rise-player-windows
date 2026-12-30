using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using System;
using System.Threading.Tasks;

namespace Rise.App.Player;

// UI self-test, run only by the --self-test launch flag. Drives each setting and logs PASS or FAIL.
public sealed partial class SettingsView
{
    internal async Task RunSettingsSelfTestAsync(Action<string> log)
    {
        void Check(string name, bool ok, string detail = "")
        {
            var suffix = string.IsNullOrEmpty(detail) ? "" : $" ({detail})";
            log($"{(ok ? "PASS" : "FAIL")}: Setting '{name}'{suffix}");
        }

        await Task.Delay(150);

        var origTheme = preferences.Theme;
        var origWindowBackground = preferences.HubMaterial;
        var origVis = ViewModel.Visualisation;
        var origVisMode = ViewModel.VisualiserMode;
        var origColourSource = preferences.VisualiserColourSource;
        var origPitch = ViewModel.IsPitchPreserved;
        var origSound = ViewModel.SoundProfile;
        var origAmm = preferences.AmmContextMenu;

        var p = AppearancePage;
        var np = (SettingsVisualiserGroup)PartOf(SettingsGroup.Visualiser);
        var pb = SoundPage;
        ShowPage(SettingsPage.Appearance);
        try
        {
            ComboBoxTagHelper.SelectByTag(p.ThemeCombo, "Light");
            await Task.Delay(50);
            Check("AppTheme=Light", preferences.Theme == ElementTheme.Light && RootGrid.ActualTheme == ElementTheme.Light);

            ComboBoxTagHelper.SelectByTag(p.WindowBackgroundCombo, "Mica");
            await Task.Delay(50);
            Check("WindowBackground=Mica", preferences.HubMaterial == "Mica");
            ComboBoxTagHelper.SelectByTag(p.WindowBackgroundCombo, "Tabbed");
            await Task.Delay(50);
            Check("WindowBackground=Tabbed", preferences.HubMaterial == "Tabbed");

            await np.Picker.ChooseAsync("Bars");
            await Task.Delay(650);
            Check("AudioVisualisation=Bars", ViewModel.Visualisation == AudioVisualisation.Bars);

            np.VisualiserModeToggle.IsOn = !origVisMode;
            await Task.Delay(50);
            Check("VisualiserMode", ViewModel.VisualiserMode == !origVisMode);

            ComboBoxTagHelper.SelectByTag(np.VisualiserColourSourceCombo, "Custom");
            await Task.Delay(50);
            Check("VisualiserColourSource=Custom", preferences.VisualiserColourSource == "Custom" && np.CustomColoursCard.Visibility == Visibility.Visible);
            ComboBoxTagHelper.SelectByTag(np.VisualiserColourSourceCombo, origColourSource);
            await Task.Delay(50);
            Check("VisualiserColourSource restored", preferences.VisualiserColourSource == origColourSource);

            if (ViewModel.IsEqualiserInstalled)
            {
                ComboBoxTagHelper.SelectByTag(pb.SoundProfileCombo, "BassBoost");
                await Task.Delay(50);
                Check("SoundProfile=BassBoost", ViewModel.SoundProfile == SoundProfile.BassBoost);
            }

            if (ShellContextMenuRegistrar.IsAmmInstalled())
            {
                ShowPage(SettingsPage.Library);
                var lib = LibraryPage;
                lib.AmmShowMenuToggle.IsOn = false;
                await Task.Delay(50);
                Check("AmmContextMenuDisabled", !preferences.AmmContextMenu.ShowMenu && !lib.AmmShowPropertiesToggle.IsEnabled && !lib.AmmShowConvertToggle.IsEnabled);
                lib.AmmShowMenuToggle.IsOn = origAmm.ShowMenu;
                lib.AmmShowPropertiesToggle.IsOn = origAmm.ShowProperties;
                lib.AmmShowConvertToggle.IsOn = origAmm.ShowConvert;
            }

            await ResetAsync(SettingsArea.Of(SettingsPage.Appearance));
            await ResetAsync(SettingsArea.Of(SettingsPage.Player));
            await Task.Delay(450);
            Check("ResetSettings",
                preferences.Theme == ElementTheme.Default &&
                ViewModel.Visualisation == AudioVisualisation.Ambience &&
                !ViewModel.VisualiserMode &&
                preferences.VisualiserColourSource == "AlbumArt" &&
                preferences.HubMaterial == PlayerSettingsStore.DefaultHubMaterial);
        }
        finally
        {
            settings.Theme = origTheme;
            await ViewModel.ChangeVisualisationCommand.ExecuteAsync(origVis.ToString());
            ViewModel.VisualiserMode = origVisMode;
            settings.VisualiserColourSource = origColourSource;
            preferences.HubMaterial = origWindowBackground;
            if (ViewModel.IsPitchPreserved != origPitch)
                ViewModel.TogglePreservePitchCommand.Execute(null);
            ViewModel.SelectSoundProfileCommand.Execute(origSound.ToString());
        }
    }
}
