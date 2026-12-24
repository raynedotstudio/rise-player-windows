using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Rise.App.Player;

internal static class DiscHelper
{
    private const string AudioCdScheme = "cdda://";

    internal static IReadOnlyList<DriveInfo> GetOpticalDrives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).ToArray(); }
        catch { return Array.Empty<DriveInfo>(); }
    }

    internal static bool IsDvd(DriveInfo drive) => Directory.Exists(Path.Combine(drive.RootDirectory.FullName, "VIDEO_TS"));

    internal static bool IsBluRay(DriveInfo drive) => Directory.Exists(Path.Combine(drive.RootDirectory.FullName, "BDMV"));

    internal static bool IsVideoDisc(DriveInfo drive) => IsDvd(drive) || IsBluRay(drive);

    // Finds a ready DVD or Blu-ray drive when dvd is true, otherwise a ready audio CD drive.
    internal static DriveInfo? FindReadyDrive(bool dvd)
    {
        try
        {
            var drives = GetOpticalDrives().Where(d => d.IsReady).ToArray();
            if (drives.Length == 0) return null;

            if (dvd)
                return drives.FirstOrDefault(IsVideoDisc);

            return drives.FirstOrDefault(d =>
                !IsVideoDisc(d) &&
                (Directory.EnumerateFiles(d.RootDirectory.FullName, "*.cda").Any() ||
                 string.Equals(d.DriveFormat, "CDFS", StringComparison.OrdinalIgnoreCase)));
        }
        catch { return null; }
    }

    internal static string NormalizeDriveName(string? driveName) => DiscAddress.DriveName(driveName ?? "") ?? "";

    internal static bool IsAudioCdUri(string uri) => uri.StartsWith(AudioCdScheme, StringComparison.OrdinalIgnoreCase);

    internal static string BuildAudioCdTrackUri(string driveName, int trackNumber) => DiscAddress.Of("cdda", driveName, trackNumber);

    // Parses a cdda URI into its drive and optional track number. Track numbers are only present on track URIs.
    internal static bool TryParseAudioCdUri(string uri, out string device, out int? trackNumber)
    {
        if (IsAudioCdUri(uri)) return TryParseDeviceAndTrack(uri, out device, out trackNumber);
        device = "";
        trackNumber = null;
        return false;
    }

    internal static bool TryParseDeviceAndTrack(string uri, out string device, out int? trackNumber)
    {
        var disc = DiscAddress.Read(uri);
        // Only a real drive: this is opened as a device.
        device = NormalizeDriveName(disc.Device);
        trackNumber = disc.Track;
        return device.Length > 0;
    }

    internal static string BuildDiscUri(DiscKind kind, string driveName) => DiscAddress.Of(
        kind switch { DiscKind.Dvd => "dvd", DiscKind.BluRay => "bd", _ => "cdda" }, driveName);

    internal enum DiscKind { AudioCd, Dvd, BluRay }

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
            var root = Path.GetPathRoot(trimmed);
            if (!string.IsNullOrEmpty(root))
            {
                try
                {
                    var drive = new DriveInfo(root);
                    if (drive.DriveType == DriveType.CDRom && drive.IsReady)
                    {
                        var kind = IsBluRay(drive) ? DiscKind.BluRay : IsDvd(drive) ? DiscKind.Dvd : DiscKind.AudioCd;
                        return BuildDiscUri(kind, drive.Name);
                    }
                }
                catch { }
            }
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
