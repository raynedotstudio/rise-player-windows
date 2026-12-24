using System;
using System.Threading;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player;

// Writes media to files in other formats with the player's libmpv. Audio CD tracks can be converted too.
internal static class MediaConverter
{
    internal static Task ConvertAsync(RiseConversion conversion, Action<double> onProgress, CancellationToken cancellationToken) =>
        Task.Run(() => RiseConverter.Convert(MpvNative.RuntimePath, conversion, onProgress, cancellationToken), cancellationToken);
}
