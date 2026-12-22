using System;
using System.IO;

namespace Rise.Visualiser;

// Draws the user's imported preset, reloading it when a different one is chosen. Without a usable file the default MilkDrop look is drawn.
internal sealed class CustomVisualiserRenderer
{
    private bool loaded;
    private string? loadedPath;
    private MilkPreset milk = new(null);
    private AvsPreset? avs;

    // Forces the next frame to read the file again, for a preset re-imported under the same name.
    internal void Invalidate() => loaded = false;

    internal void Draw(
        string? presetPath,
        uint[] pixels,
        uint[] feedback,
        float[] levels,
        double phase,
        float bass,
        float mid,
        float treb)
    {
        if (!loaded || !string.Equals(loadedPath, presetPath, StringComparison.OrdinalIgnoreCase))
            Load(presetPath, pixels, feedback);

        if (avs != null) avs.Draw(pixels, feedback, levels, phase, bass, mid, treb);
        else milk.Draw(pixels, feedback, levels, phase, bass, mid, treb);
    }

    private void Load(string? path, uint[] pixels, uint[] feedback)
    {
        loaded = true;
        loadedPath = path;
        Array.Fill(pixels, 0xff000000u);
        Array.Fill(feedback, 0xff000000u);

        var usable = !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
        var isAvs = usable != null && Path.GetExtension(usable).Equals(".avs", StringComparison.OrdinalIgnoreCase);
        avs = isAvs ? new AvsPreset(usable!) : null;
        milk = new MilkPreset(isAvs ? null : usable);
    }
}
