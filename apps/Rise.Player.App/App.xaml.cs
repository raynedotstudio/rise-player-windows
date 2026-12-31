using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Rise.App.Player;
using Rise.App.Player.Extensions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Rise.App.Player.Services;

namespace Rise.App;

public sealed partial class App : Application, Microsoft.UI.Xaml.Markup.IXamlMetadataProvider
{
    internal const string CrashLogFile = "crash.log";

    private Func<Type, Microsoft.UI.Xaml.Markup.IXamlType?>? generatedGetXamlTypeByType;
    private Func<string, Microsoft.UI.Xaml.Markup.IXamlType?>? generatedGetXamlTypeByName;
    private Func<Microsoft.UI.Xaml.Markup.XmlnsDefinition[]>? generatedGetXmlnsDefinitions;

    // WinUI can query metadata with a null type when a UIElement comes from an extension assembly.
    // Returning null keeps layout lookups quiet instead of throwing inside the generated metadata table.
    Microsoft.UI.Xaml.Markup.IXamlType Microsoft.UI.Xaml.Markup.IXamlMetadataProvider.GetXamlType(Type type)
    {
        if (type is null) return null!;
        generatedGetXamlTypeByType ??= CreateGeneratedDelegate<Func<Type, Microsoft.UI.Xaml.Markup.IXamlType?>>("GetXamlType", new[] { typeof(Type) });
        return generatedGetXamlTypeByType?.Invoke(type)!;
    }

    Microsoft.UI.Xaml.Markup.IXamlType Microsoft.UI.Xaml.Markup.IXamlMetadataProvider.GetXamlType(string fullName)
    {
        if (string.IsNullOrEmpty(fullName)) return null!;
        generatedGetXamlTypeByName ??= CreateGeneratedDelegate<Func<string, Microsoft.UI.Xaml.Markup.IXamlType?>>("GetXamlType", new[] { typeof(string) });
        return generatedGetXamlTypeByName?.Invoke(fullName)!;
    }

    Microsoft.UI.Xaml.Markup.XmlnsDefinition[] Microsoft.UI.Xaml.Markup.IXamlMetadataProvider.GetXmlnsDefinitions()
    {
        generatedGetXmlnsDefinitions ??= CreateGeneratedDelegate<Func<Microsoft.UI.Xaml.Markup.XmlnsDefinition[]>>("GetXmlnsDefinitions", Type.EmptyTypes);
        return generatedGetXmlnsDefinitions?.Invoke() ?? Array.Empty<Microsoft.UI.Xaml.Markup.XmlnsDefinition>();
    }

    private T? CreateGeneratedDelegate<T>(string methodName, Type[] argumentTypes) where T : Delegate
    {
        var method = typeof(App).GetMethod(methodName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public, null, argumentTypes, null);
        return method is null ? null : (T)Delegate.CreateDelegate(typeof(T), this, method);
    }

    private ShellWindow? window;

    internal static XamlRoot? MainXamlRoot => (Current as App)?.window?.Content?.XamlRoot;

    internal static IntPtr CurrentWindowHandle =>
        Current is App app && app.window != null ? WinRT.Interop.WindowNative.GetWindowHandle(app.window) : IntPtr.Zero;
    private Window? standaloneSettingsWindow;

    // Only once the app has started: replacing a font any earlier ends the app with no error.
    private void ApplyFont()
    {
        if (PlayerSettingsStore.Instance.Choice(Rise.Library.Native.SettingKey.AppFont) is not { Length: > 0 } font) return;
        foreach (var key in new[] { "ContentControlThemeFontFamily", "ControlContentThemeFontFamily", "TextControlThemeFontFamily" })
            Resources[key] = new Microsoft.UI.Xaml.Media.FontFamily(font);
        // The text styles name the system's font themselves.
        foreach (var key in TextStyles)
        {
            var style = new Style(typeof(TextBlock)) { BasedOn = (Style)Resources[key] };
            style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new Microsoft.UI.Xaml.Media.FontFamily(font)));
            Resources[key] = style;
        }
    }

    private static readonly string[] TextStyles =
    [
        "CaptionTextBlockStyle", "BodyTextBlockStyle", "BodyStrongTextBlockStyle", "SubtitleTextBlockStyle", "TitleTextBlockStyle",
        "TitleLargeTextBlockStyle", "DisplayTextBlockStyle", "SettingsSectionHeaderStyle",
        "NavigationViewItemHeaderTextStyle",
    ];

    public App()
    {
        PerfLog.Startup("app constructor");
        // Must be set before any XAML or resources are loaded, otherwise the new language only applies after a second launch.
        var appLanguage = PlayerSettingsStore.Instance.Language;
        Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = appLanguage;
        // Language names (e.g. subtitle tracks) use the app language rather than the system culture.
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(appLanguage);
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLog.Append(CrashLogFile, $"{e.Message}\n{e.Exception}\n");
            // WinUI's own menu can fail to redraw an item as the window changes size, with no more than this to say.
            // Nothing is broken by it, so the music plays on.
            if (e.Exception is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80004005) }) e.Handled = true;
        };
        // A missing or out-of-date rise_core.dll fails here with a clear message, not on first use.
        Rise.Library.Native.RiseCore.EnsureCompatible();
        Rise.Library.Native.RisePlayer.UseSoundFont(System.IO.Path.Combine(AppContext.BaseDirectory, "Native", "GeneralUser-GS.flac"));
        Rise.Library.Native.RiseVideoLoop.UsePlayer(MpvNative.RuntimePath);
        PerfLog.Startup("app ready");
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        => _ = ErrorDialog.Guard(window?.Content?.XamlRoot, () => LaunchAsync(args));

    private async Task LaunchAsync(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        LightText.Use(Resources);
        ApplyFont();
        // Defer background shell registration so it never contends with cold-start or "Open with" I/O.
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(2000).ConfigureAwait(false);
            FileMenu.RegisterDiscs();
            ExtensionLifecycle.RefreshShellMenuInBackground();
        });

        var cmdArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var plan = LaunchPlan.For(HowStarted(activation, cmdArgs));
        var isSelfTest = plan.IsSelfTest;

        foreach (var package in plan.Packages)
        {
            try { ExtensionStore.Packages.Install(package); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        // Captured here so extensions can build WinUI elements on the UI thread during the background load.
        ExtensionLoader.CaptureUiThread();
        AccentColourService.Initialize();

        // The window must exist before extension launches: extension dialogs take its handle as their owner.
        try
        {
            window = new ShellWindow();
            PerfLog.Startup("window created");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            AppLog.Append(CrashLogFile, $"ShellWindow construction failed\n{ex}\n");
            Exit();
            return;
        }

        // Only extension-only launches (--amm-properties <path>, etc.) need extensions loaded before showing UI.
        if (!isSelfTest && plan.Extension is { } forExtension)
        {
            ExtensionStore.InstallBundled();
            await window.ViewModel.LoadExtensionsInBackgroundAsync();
            if (await TryHandleExtensionLaunchAsync(forExtension))
            {
                StandaloneWindows.WhenClosed(EndUnseen);
                return;
            }
        }

        if (!isSelfTest && plan.IsSettings && await TryHandleSettingsLaunchAsync(activation))
        {
            StandaloneWindows.WhenClosed(EndUnseen);
            return;
        }

        // Start warming mpv and opening any "Open with" media immediately before/alongside window activation.
        if (!isSelfTest) window.ViewModel.WarmPlayback();
        System.Threading.Tasks.Task? opening = null;
        if (!isSelfTest && plan.Targets.Length > 0)
        {
            try
            {
                opening = window.ViewModel.OpenAsync(plan.Targets);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                window.ViewModel.Error = Strings.Get("Ui_Open_Media_Failed.Text");
            }
        }

        PerfLog.WatchFirstFrame();
        window.Activate();
        PerfLog.Startup("window activated");
        PerfLog.MemoryAfter(TimeSpan.FromSeconds(10));
        if (isSelfTest)
        {
            window.CompleteStartup();
            _ = SettingsSelfTest.RunAsync(window);
            return;
        }

        // First run shows the welcome in the shell, so the content hub waits until onboarding is done.
        var opensHub = opening == null && PlayerSettingsStore.Instance.HasSeenWelcome && PlayerSettingsStore.Instance.StartInContentHub;
        window.CompleteStartup(opensHub);
        _ = ArtworkCache.TidyLaterAsync();
        if (opening == null)
        {
            if (opensHub) window.OpenContentHubAtStartup();

            _ = LoadExtensionsDeferredAsync(window, delayMs: 250);
            return;
        }
        try
        {
            await opening;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            window.ViewModel.Error = Strings.Get("Ui_Open_Media_Failed.Text");
        }
        _ = LoadExtensionsDeferredAsync(window, delayMs: 0);
    }

    private static async Task LoadExtensionsDeferredAsync(ShellWindow window, int delayMs)
    {
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            await Task.Run(ExtensionStore.InstallBundled);
            await window.ViewModel.LoadExtensionsInBackgroundAsync();
            await Task.Run(Rise.Library.Native.RiseCoreFiles.Started);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static Launch HowStarted(AppActivationArguments activation, string[] commandLine) => new(
        activation.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs files
            ? files.Files.OfType<StorageFile>().Select(file => file.Path).ToArray() : null,
        activation.Kind == ExtendedActivationKind.Protocol && activation.Data is IProtocolActivatedEventArgs link ? link.Uri.AbsoluteUri : "",
        activation.Kind == ExtendedActivationKind.Launch && activation.Data is ILaunchActivatedEventArgs launch ? launch.Arguments ?? "" : "",
        commandLine);

    // The main window was never shown, so it has no place to keep and nothing to let go of but its player.
    private void EndUnseen()
    {
        window?.ViewModel.Dispose();
        Exit();
    }

    // Shows the settings on their own, in the window that has them already when there is one.
    private async System.Threading.Tasks.Task<bool> TryHandleSettingsLaunchAsync(AppActivationArguments activation)
    {
        var instance = AppInstance.FindOrRegisterForKey("RiseMediaSuiteSettings");
        if (!instance.IsCurrent)
        {
            await instance.RedirectActivationToAsync(activation);
            Environment.Exit(0);
            return true;
        }

        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        PlayerViewModel? vm = null;
        var settingsWin = new SettingsWindow(handle => vm = new PlayerViewModel(
            new MpvPlaybackService(),
            new WindowsFilePicker(handle),
            new WindowsFolderPicker(handle),
            new UiDispatcher(dispatcher),
            new WindowsClipboardImage()), _ => { });
        instance.Activated += (_, _) => dispatcher.TryEnqueue(() => settingsWin.Activate());
        settingsWin.Closed += (_, _) => vm?.Dispose();
        standaloneSettingsWindow = settingsWin;
        settingsWin.Activate();
        return true;
    }

    // Hands a file-launch argument (e.g. --amm-properties <path>) to the extension that owns it.
    // Returns true when an extension handled the launch, so the shell window is not opened.
    private static async Task<bool> TryHandleExtensionLaunchAsync(ExtensionLaunch launch)
    {
        var handled = await ExtensionRegistry.InvokeFirst(
            "launch.file",
            System.Text.Json.JsonSerializer.SerializeToElement(new LaunchFilePayload(launch.Mode, launch.Path), AppJsonContext.Default.LaunchFilePayload));
        return handled is { ValueKind: System.Text.Json.JsonValueKind.True };
    }
}
