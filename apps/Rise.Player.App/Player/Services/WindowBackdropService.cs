using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Extensions;

namespace Rise.App.Player.Services;

// Applies the single "Window background" setting to every window, and keeps open windows in step when it changes.
internal static class WindowBackdropService
{
    private static readonly List<WeakReference<Window>> Windows = [];
    private static readonly List<WeakReference<ConfigurableAcrylicBackdrop>> AcrylicBackdrops = [];

    static WindowBackdropService()
    {
        PlayerSettings.HubMaterialChanged += _ => Refresh();
        PlayerSettings.AcrylicOpacityChanged += opacity => UpdateAcrylicOpacity(opacity);
    }

    internal static void Apply(Window window)
    {
        Prune();
        Windows.Add(new WeakReference<Window>(window));
        window.SystemBackdrop = Create(PlayerSettingsStore.Instance.HubMaterial);
    }

    internal static SystemBackdrop Create(string material)
    {
        if (material == "Tabbed") return new MicaBackdrop { Kind = MicaKind.BaseAlt };
        if (material == "Acrylic")
        {
            var acrylic = new ConfigurableAcrylicBackdrop(PlayerSettings.LoadAcrylicOpacity() / 100f);
            AcrylicBackdrops.Add(new WeakReference<ConfigurableAcrylicBackdrop>(acrylic));
            return acrylic;
        }
        return new MicaBackdrop { Kind = MicaKind.Base };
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
        Prune();
        var material = PlayerSettingsStore.Instance.HubMaterial;
        foreach (var reference in Windows)
        {
            if (reference.TryGetTarget(out var window))
                window.DispatcherQueue.TryEnqueue(() => window.SystemBackdrop = Create(material));
        }
        ExtensionRegistry.Broadcast(PlayerEvents.WindowBackgroundChanged, JsonSerializer.SerializeToElement(material, AppJsonContext.Default.String));
    }

    private static void Prune()
    {
        Windows.RemoveAll(reference => !reference.TryGetTarget(out _));
        AcrylicBackdrops.RemoveAll(reference => !reference.TryGetTarget(out _));
    }
}

internal sealed partial class ConfigurableAcrylicBackdrop : SystemBackdrop
    {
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
