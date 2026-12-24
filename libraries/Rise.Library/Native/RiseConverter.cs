using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>
/// An item to write to a file in another format. The formats have FFmpeg's names. Without a
/// <paramref name="VideoCodec"/> only the sound is written.
/// </summary>
/// <param name="Source">What mpv opens.</param>
/// <param name="Quality">From 0 to 100.</param>
/// <param name="Kbps">Of the sound; 0 goes by <paramref name="Quality"/>.</param>
public sealed record RiseConversion(
    string Source, string Destination, string Container, string AudioCodec, string? VideoCodec = null,
    bool IsLossless = false, int Quality = 0, int Kbps = 0, bool Deinterlace = false);

/// <summary>Writes items to files in other formats, with an mpv of its own.</summary>
public static unsafe class RiseConverter
{
    private sealed record Run(Action<nint> Prepare, Action<double> Progress, CancellationToken Cancellation)
    {
        public Exception? Error { get; set; }
    }

    /// <summary>
    /// Converts, and returns when the file is there. One that fails or is cancelled leaves nothing behind.
    /// </summary>
    /// <param name="library">The path of libmpv.</param>
    /// <param name="prepare">Gets the <c>mpv_handle*</c>, to add streams of this shell's own.</param>
    /// <param name="progress">Told how many hundredths are done, several times a second.</param>
    /// <exception cref="OperationCanceledException"/>
    /// <exception cref="RiseCoreException">It cannot be converted.</exception>
    public static void Convert(string library, RiseConversion conversion, Action<nint> prepare, Action<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var run = new Run(prepare, progress, cancellationToken);
        var context = GCHandle.Alloc(run);
        try
        {
            var status = RiseNative.rise_convert(library, Json(conversion, RiseConverterJson.Default.RiseConversion),
                &OnPrepare, &OnProgress, GCHandle.ToIntPtr(context));
            if (run.Error is not null) throw new InvalidOperationException(run.Error.Message, run.Error);
            if (status == RiseStatus.Cancelled) throw new OperationCanceledException(cancellationToken);
            Check(status);
        }
        finally
        {
            context.Free();
        }
    }

    // Nothing may be thrown into the core, so an exception waits there until it returns.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnPrepare(nint context, nint mpv)
    {
        var run = (Run)GCHandle.FromIntPtr(context).Target!;
        try { run.Prepare(mpv); }
        catch (Exception ex) { run.Error = ex; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnProgress(nint context, double percent)
    {
        var run = (Run)GCHandle.FromIntPtr(context).Target!;
        if (run.Error is not null || run.Cancellation.IsCancellationRequested) return 0;
        try { run.Progress(percent); }
        catch (Exception ex) { run.Error = ex; }
        return run.Error is null ? (byte)1 : (byte)0;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RiseConversion))]
internal sealed partial class RiseConverterJson : JsonSerializerContext;
