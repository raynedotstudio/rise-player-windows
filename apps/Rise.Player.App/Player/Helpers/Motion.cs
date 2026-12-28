using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Rise.App.Player.Helpers;

/// <summary>Whether things move. They do not while either the app's setting or the system's is off.</summary>
internal static class Motion
{
    private static readonly UISettings System = new();

    /// <summary>Set while a picture is shown in the window's place. What is behind it goes straight to how it will be.</summary>
    internal static bool IsUnseen { get; set; }

    internal static bool IsOn => !IsUnseen && Look.Current.Animations && System.AnimationsEnabled;

    /// <summary>Starts an animation, or goes straight to its end while animations are off. It must not repeat for ever.</summary>
    internal static void Play(this Storyboard storyboard)
    {
        storyboard.Begin();
        if (!IsOn) storyboard.SkipToFill();
    }
}
