using System;
using System.IO;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Detects 360° (spherical) video from container metadata only, so ordinary videos never enter 360 mode.
/// Delegates binary container scanning to the native Rust core (`rise_core`).
/// </summary>
public static class SphericalVideoDetector
{
    public static bool IsSpherical(string path) =>
        !string.IsNullOrEmpty(path) && RiseCoreNative.IsSphericalVideoFile(path);

    public static bool IsSpherical(Stream stream, string extension)
    {
        if (stream is null || string.IsNullOrEmpty(extension)) return false;

        if (stream is FileStream fs && !string.IsNullOrEmpty(fs.Name))
            return RiseCoreNative.IsSphericalVideoFile(fs.Name);

        if (stream is MemoryStream ms && ms.TryGetBuffer(out var segment))
            return RiseCoreNative.IsSphericalVideoBytes(segment.AsSpan(), extension);

        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return RiseCoreNative.IsSphericalVideoBytes(copy.GetBuffer().AsSpan(0, (int)copy.Length), extension);
    }
}
