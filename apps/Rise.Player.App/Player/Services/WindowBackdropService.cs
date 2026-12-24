using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Extensions;

namespace Rise.App.Player.Services;

// Paints the single "Window background" setting behind every window, and keeps open windows in step when it changes.
// The background is an element at the back of the window, so a part of the window can have another material beside it.
internal static class WindowBackdropService
{
    private static readonly List<SystemBackdropElement> Backgrounds = [];
    private static readonly List<WeakReference<ConfigurableAcrylicBackdrop>> AcrylicBackdrops = [];

    static WindowBackdropService()
    {
        PlayerSettingsStore.Instance.HubMaterialChanged += _ => Refresh();
        PlayerSettingsStore.Instance.AcrylicOpacityChanged += opacity => UpdateAcrylicOpacity(opacity);
    }

    /// <summary>Gives a window its background until it closes.</summary>
    /// <param name="background">The element at the back of the window's content.</param>
    internal static void Apply(Window window, SystemBackdropElement background)
    {
        Backgrounds.Add(background);
        window.Closed += (_, _) => Backgrounds.Remove(background);
        background.SystemBackdrop = Create();
    }

    /// <summary>The material the user chose. Each element needs one of its own.</summary>
    internal static SystemBackdrop Create() => PlayerSettingsStore.Instance.HubMaterial switch
    {
        "Tabbed" => new MicaBackdrop { Kind = MicaKind.BaseAlt },
        "Acrylic" => CreateAcrylic(),
        _ => new MicaBackdrop { Kind = MicaKind.Base },
    };

    private static ConfigurableAcrylicBackdrop CreateAcrylic()
    {
        Prune();
        var acrylic = new ConfigurableAcrylicBackdrop(PlayerSettingsStore.Instance.AcrylicOpacity / 100f);
        AcrylicBackdrops.Add(new WeakReference<ConfigurableAcrylicBackdrop>(acrylic));
        return acrylic;
    }

    private static void UpdateAcrylicOpacity(int percent)
    {
        Prune();
        var opacity = Math.Clamp(percent, 0, 100) / 100f;
        foreach (var reference in AcrylicBackdrops)
        {
            if (reference.TryGetTarget(out var acrylic))
                acrylic.DispatcherQueue.TryEnqueue(() => acrylic.Opacity = opacity);
        }
    }

    private static void Refresh()
    {
        var material = PlayerSettingsStore.Instance.HubMaterial;
        foreach (var background in Backgrounds)
        {
            // The window can close before this runs.
            background.DispatcherQueue.TryEnqueue(() =>
            {
                if (Backgrounds.Contains(background)) background.SystemBackdrop = Create();
            });
        }
        ExtensionRegistry.Broadcast(PlayerEvents.WindowBackgroundChanged, JsonSerializer.SerializeToElement(material, AppJsonContext.Default.String));
    }

    private static void Prune() => AcrylicBackdrops.RemoveAll(reference => !reference.TryGetTarget(out _));
}

internal sealed partial class ConfigurableAcrylicBackdrop : SystemBackdrop
    {
        // Never let go of. Once the garbage collector releases a target whose element has closed, WinUI ends the app.
        // They are small, and there is one for each time an element with this backdrop is shown.
        private static readonly List<ICompositionSupportsSystemBackdrop> Targets = [];

        private DesktopAcrylicController? controller;
        private SystemBackdropConfiguration? configuration;
        private float opacity;

        public ConfigurableAcrylicBackdrop(float opacity) => this.opacity = opacity;

        public float Opacity
        {
            get => opacity;
            set
            {
                opacity = value;
                ApplyControllerValues();
            }
        }

        private void ApplyControllerValues()
        {
            if (controller is null) return;
            var dark = configuration?.Theme == SystemBackdropTheme.Dark;
            var baseColor = dark
                ? global::Windows.UI.Color.FromArgb(255, 32, 32, 32)
                : global::Windows.UI.Color.FromArgb(255, 243, 243, 243);
            controller.TintColor = baseColor;
            controller.FallbackColor = baseColor;
            controller.TintOpacity = opacity;
            controller.LuminosityOpacity = opacity;
        }

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            Targets.Add(connectedTarget);
            configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
            controller = new DesktopAcrylicController();
            ApplyControllerValues();
            controller.SetSystemBackdropConfiguration(configuration);
            controller.AddSystemBackdropTarget(connectedTarget);
        }

        protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
        {
            base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
            configuration = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
            ApplyControllerValues();
            controller?.SetSystemBackdropConfiguration(configuration);
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            base.OnTargetDisconnected(disconnectedTarget);
            controller?.Dispose();
            controller = null;
            configuration = null;
        }
}
