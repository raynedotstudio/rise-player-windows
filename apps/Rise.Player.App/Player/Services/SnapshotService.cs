using System;
using System.IO;
using System.Threading.Tasks;
using Rise.App.Player;

namespace Rise.App.Player.Services;

// Captures the current video frame through mpv and hands it to the clipboard or a file.
internal sealed class SnapshotService
{
    private readonly Func<IAdvancedPlaybackService?> advancedService;
    private readonly IClipboardImage clipboardImage;

    public SnapshotService(Func<IAdvancedPlaybackService?> advancedService, IClipboardImage clipboardImage)
    {
        this.advancedService = advancedService;
        this.clipboardImage = clipboardImage;
    }

    // Writes a frame to the path, in the format its name asks for. Returns false when mpv did not produce the file.
    public bool CaptureToFile(string path)
    {
        var saved = false;
        advancedService()?.Control("save the picture", player => saved = player.SavePicture(path));
        return saved;
    }

    // Captures a PNG to a temporary file and copies it to the clipboard. Returns false when no frame was captured.
    public async Task<bool> CopyToClipboardAsync()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"rise_snap_{Guid.NewGuid():N}.png");
        try
        {
            if (!CaptureToFile(temp)) return false;
            await clipboardImage.SetImageFromFileAsync(temp);
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
