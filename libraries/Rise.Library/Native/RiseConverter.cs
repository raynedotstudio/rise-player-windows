using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <param name="Path">What mpv opens.</param>
public sealed record RiseRipTrack(int Number, string Title, string Artist, string Path);

/// <summary>An audio CD to copy, and how.</summary>
public sealed record RiseRip(string Folder, string Format, int Kbps, string Title, string Artist, string Genre, uint Year, RiseRipTrack[] Tracks);

/// <summary>Writes items to files in other formats, with an mpv of its own.</summary>
public static unsafe class RiseConverter
{
    private sealed record Run(Action<double> Progress)
    {
        public Exception? Error { get; set; }
    }

    /// <summary>
    /// Converts what an extension asked for, off this thread. False when <see cref="Stop"/> stopped it, which it does from
    /// now on. One that fails or is stopped leaves nothing behind.
    /// </summary>
    /// <param name="library">The path of libmpv.</param>
    /// <param name="request">JSON with the members of <c>ConvertRequest</c> in <c>native/rise-mpv/src/convert.rs</c>.</param>
    /// <param name="progress">Told how many hundredths are done, several times a second.</param>
    /// <exception cref="RiseCoreException">It cannot be converted.</exception>
    public static Task<bool> ConvertAsync(string library, string request, Action<double> progress)
    {
        Check(RiseNative.rise_conversion_new(request, out var conversion));
        return Task.Run(() => Convert(conversion, library, progress));
    }

    /// <summary>Stops the conversions of an item, if there are any.</summary>
    public static void Stop(string source) => Check(RiseNative.rise_conversion_stop(source));

    private static bool Convert(nint conversion, string library, Action<double> progress)
    {
        var run = new Run(progress);
        var context = GCHandle.Alloc(run);
        try
        {
            var status = RiseNative.rise_conversion_run(conversion, library, &OnProgress, GCHandle.ToIntPtr(context));
            if (run.Error is not null) throw new InvalidOperationException(run.Error.Message, run.Error);
            if (status == RiseStatus.Cancelled) return false;
            Check(status);
            return true;
        }
        finally
        {
            context.Free();
            RiseNative.rise_conversion_free(conversion);
        }
    }

    private sealed record RipRun(Action<int, double> Progress, CancellationToken Cancellation)
    {
        public Exception? Error { get; set; }
    }

    /// <summary>
    /// Copies an audio CD to files and tags them. Returns when the last file is there. The tracks that were done stay when it
    /// fails or is cancelled.
    /// </summary>
    /// <param name="progress">Told the position of the track being copied and how many hundredths of the disc are done.</param>
    /// <exception cref="OperationCanceledException"/>
    /// <exception cref="RiseCoreException">A track cannot be copied.</exception>
    public static void Rip(string library, RiseRip rip, ReadOnlySpan<byte> cover, Action<int, double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var run = new RipRun(progress, cancellationToken);
        var context = GCHandle.Alloc(run);
        try
        {
            RiseStatus status;
            fixed (byte* picture = cover)
                status = RiseNative.rise_rip(library, Json(rip, RiseConverterJson.Default.RiseRip), picture, (nuint)cover.Length,
                    &OnRipProgress, GCHandle.ToIntPtr(context));
            if (run.Error is not null) throw new InvalidOperationException(run.Error.Message, run.Error);
            if (status == RiseStatus.Cancelled) throw new OperationCanceledException(cancellationToken);
            Check(status);
        }
        finally
        {
            context.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnRipProgress(nint context, nuint track, double percent)
    {
        var run = (RipRun)GCHandle.FromIntPtr(context).Target!;
        if (run.Error is not null || run.Cancellation.IsCancellationRequested) return 0;
        try { run.Progress((int)track, percent); }
        catch (Exception ex) { run.Error = ex; }
        return run.Error is null ? (byte)1 : (byte)0;
    }

    // Nothing may be thrown into the core, so an exception waits there until it returns.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnProgress(nint context, double percent)
    {
        var run = (Run)GCHandle.FromIntPtr(context).Target!;
        try { run.Progress(percent); }
        catch (Exception ex) { run.Error = ex; }
        return run.Error is null ? (byte)1 : (byte)0;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RiseRip))]
internal sealed partial class RiseConverterJson : JsonSerializerContext;
