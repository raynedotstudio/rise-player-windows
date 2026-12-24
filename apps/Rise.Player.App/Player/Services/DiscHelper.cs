using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Rise.App.Player;

internal static class DiscHelper
{
    private const string AudioCdScheme = "cdda://";

    // Finds a drive with a DVD or Blu-ray in it when dvd is true, otherwise one with an audio CD.
    internal static OpticalDrive? FindReadyDrive(bool dvd) => OpticalDrive.All().FirstOrDefault(drive =>
        dvd ? drive.Disc is DiscKind.Dvd or DiscKind.BluRay : drive.Disc == DiscKind.AudioCd);

    internal static string NormalizeDriveName(string? driveName) => DiscAddress.DriveName(driveName ?? "") ?? "";

    internal static bool IsAudioCdUri(string uri) => uri.StartsWith(AudioCdScheme, StringComparison.OrdinalIgnoreCase);

    // Parses a cdda URI into its drive and optional track number. Track numbers are only present on track URIs.
    internal static bool TryParseAudioCdUri(string uri, out string device, out int? trackNumber)
    {
        device = "";
        trackNumber = null;
        if (!IsAudioCdUri(uri)) return false;
        var disc = DiscAddress.Read(uri);
        // Only a real drive: this is opened as a device.
        device = NormalizeDriveName(disc.Device);
        trackNumber = disc.Track;
        return device.Length > 0;
    }

    internal static string BuildDiscUri(DiscKind kind, string driveName) => DiscAddress.Of(
        kind switch { DiscKind.Dvd => "dvd", DiscKind.BluRay => "bd", _ => "cdda" }, driveName);

    internal static string? TryResolveActivationTarget(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return null;
        var trimmed = arg.Trim().Trim('"');
        if (MediaSource.IsDisc(trimmed) || MediaSource.IsStream(trimmed)) return trimmed;

        if (trimmed.EndsWith(".cda", StringComparison.OrdinalIgnoreCase))
        {
            var root = Path.GetPathRoot(trimmed);
            if (!string.IsNullOrEmpty(root)) return BuildDiscUri(DiscKind.AudioCd, root);
        }

        if (Directory.Exists(trimmed))
        {
            var name = NormalizeDriveName(Path.GetPathRoot(trimmed));
            var drive = OpticalDrive.All().FirstOrDefault(drive => drive.Name == name);
            if (drive?.Disc is { } kind and not DiscKind.Data) return BuildDiscUri(kind, name);
        }

        return MediaFormats.IsSupported(trimmed) ? trimmed : null;
    }

    internal static void RegisterWindowsShellVerbs()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            RegisterVerb("AudioCD", "PlayWithRise", "Play with Rise Player", $"\"{exe}\" \"{AudioCdScheme}?device=%1\"", exe);
            RegisterVerb("DVD", "PlayWithRise", "Play with Rise Player", $"\"{exe}\" \"dvd://?device=%1\"", exe);
            RegisterVerb("BluRay", "PlayWithRise", "Play with Rise Player", $"\"{exe}\" \"bd://?device=%1\"", exe);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to register CD/DVD shell verbs: {ex.Message}");
        }
    }

    private static void RegisterVerb(string progId, string verb, string displayName, string command, string iconPath)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}\shell\{verb}");
        if (key == null) return;
        key.SetValue("", displayName);
        key.SetValue("Icon", $"\"{iconPath}\",0");
        using var cmd = key.CreateSubKey("command");
        cmd?.SetValue("", command);
    }
}
