using System;
using Rise.Library.Native;

namespace Rise.App.Player;

internal static class EmbeddedArtwork
{
    internal readonly record struct Result(bool? IsVideo, byte[]? Data, string Error);

    public static Result Read(string path)
    {
        if (MediaSource.IsStream(path) || MediaSource.IsDisc(path)) return new(null, null, "");

        if (!RiseCoreNative.TryReadTags(path, includeArtwork: true, out var tags))
            return new(null, null, "");

        if (tags.IsVideo) return new(true, null, "");
        return new(false, tags.Artwork, "");
    }
}
