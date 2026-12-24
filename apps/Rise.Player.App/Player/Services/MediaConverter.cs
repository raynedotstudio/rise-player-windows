using System;
using System.Threading;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player;

// Writes media to files in other formats with the player's libmpv. Audio CD tracks can be converted too.
internal static class MediaConverter
{
    internal static Task ConvertAsync(RiseConversion conversion, Action<double> onProgress, CancellationToken cancellationToken)
    {
        if (DiscHelper.TryParseAudioCdUri(conversion.Source, out var device, out var trackNumber) && trackNumber is not null)
            conversion = conversion with { Source = CdStreamProtocol.BuildUri(device, trackNumber.Value) };
        return Task.Run(() => RiseConverter.Convert(MpvNative.RuntimePath, conversion, RegisterCds, onProgress, cancellationToken), cancellationToken);
    }

    private static void RegisterCds(nint mpv)
    {
        var error = CdStreamProtocol.Register(mpv);
        if (error < 0) throw new InvalidOperationException($"Unable to register audio CD stream: {MpvNative.ErrorMessage(error)}");
    }
}
