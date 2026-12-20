using System.IO;
using System.Text.Json;

namespace Rise.App.Player.Services;

// Describes a media file for extensions that work on files the player is not playing. The result is a generic shape:
// no extension-specific fields. Extensions build their own tag input from it.
internal static class MediaDescription
{
    internal static JsonElement For(string path)
    {
        var artwork = EmbeddedArtwork.Read(path);
        var fileInfo = new FileInfo(path);
        return JsonSerializer.SerializeToElement(
            new MediaDescriptionPayload(
                path,
                Path.GetFileNameWithoutExtension(path),
                fileInfo.Length,
                artwork.IsVideo ?? false,
                artwork.Data),
            AppJsonContext.Default.MediaDescriptionPayload);
    }

    internal static bool Exists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);
}
