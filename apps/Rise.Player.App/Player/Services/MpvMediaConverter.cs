using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

internal sealed record MpvConvertProfile(
    string ContainerFormat,
    string VideoCodec,
    string AudioCodec,
    bool IsVideoOutput,
    bool IsLossless);

internal sealed record MpvConvertRequest(
    string SourcePath,
    string DestinationPath,
    MpvConvertProfile Profile,
    int QualityPercent,
    bool Deinterlace,
    int BitrateKbps = 0);

internal sealed class MpvMediaConverter
{
    private const int EventShutdown = 1;
    private const int EventEndFile = 7;
    private const int EndReasonError = 4;

    public Task ConvertAsync(MpvConvertRequest request, IProgress<double> progress, CancellationToken cancellationToken) =>
        Task.Run(() => ConvertToDestination(request, progress, cancellationToken), cancellationToken);

    // Written aside and moved into place once finished. A conversion that fails or is cancelled leaves nothing behind,
    // and a file that already has the destination's name stays as it was.
    private static void ConvertToDestination(MpvConvertRequest request, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var partialPath = request.DestinationPath + ".part";
        try
        {
            ConvertCore(request, partialPath, progress, cancellationToken);
            File.Move(partialPath, request.DestinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not delete the unfinished '{path}': {ex.Message}");
        }
    }

    private static void ConvertCore(MpvConvertRequest request, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var handle = MpvNative.mpv_create();
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("Unable to allocate libmpv converter instance.");

        try
        {
            var protocolError = CdStreamProtocol.Register(handle);
            if (protocolError < 0)
                throw new InvalidOperationException($"Unable to register audio CD stream: {MpvNative.ErrorMessage(protocolError)}");
            SetOption(handle, "config", "no");
            SetOption(handle, "terminal", "no");
            SetOption(handle, "vo", "null");
            SetOption(handle, "ao", "null");
            SetOption(handle, "o", outputPath);
            // Named here because the unfinished file's extension does not say.
            SetOption(handle, "of", request.Profile.ContainerFormat);

            if (request.Profile.IsVideoOutput)
            {
                SetOption(handle, "ovc", request.Profile.VideoCodec);
                var crf = request.Profile.VideoCodec == "libvpx-vp9"
                    ? (int)Math.Round(42 - request.QualityPercent * 0.24)
                    : (int)Math.Round(34 - request.QualityPercent * 0.20);
                var vopts = request.Profile.VideoCodec == "libvpx-vp9"
                    ? $"crf={crf},b=0"
                    : $"crf={crf},preset=medium";
                SetOption(handle, "ovcopts", vopts);
                if (request.Deinterlace)
                    SetOption(handle, "vf", "yadif");
            }
            else
            {
                SetOption(handle, "vid", "no");
            }

            SetOption(handle, "oac", request.Profile.AudioCodec);
            if (!request.Profile.IsLossless)
            {
                var kbps = request.BitrateKbps > 0 ? request.BitrateKbps : (int)Math.Round(96 + request.QualityPercent * 2.24);
                SetOption(handle, "oacopts", $"b={kbps}k");
            }

            var init = MpvNative.mpv_initialize(handle);
            if (init < 0)
                throw new InvalidOperationException($"Unable to initialize converter: {MpvNative.ErrorMessage(init)}");

            var source = DiscHelper.TryParseAudioCdUri(request.SourcePath, out var device, out var trackNumber) && trackNumber is not null
                ? CdStreamProtocol.BuildUri(device, trackNumber.Value)
                : request.SourcePath;
            var load = MpvNative.Command(handle, "loadfile", source, "replace");
            if (load < 0)
                throw new InvalidOperationException($"Unable to load source media: {MpvNative.ErrorMessage(load)}");

            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    MpvNative.Command(handle, "quit");
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var eventPtr = MpvNative.mpv_wait_event(handle, 0.15);
                if (eventPtr == IntPtr.Zero) continue;

                var ev = Marshal.PtrToStructure<MpvNative.Event>(eventPtr);
                if (ev.Id == EventShutdown) break;
                if (ev.Id == EventEndFile)
                {
                    var end = Marshal.PtrToStructure<MpvNative.EndFileEvent>(ev.Data);
                    if (end.Reason == EndReasonError)
                        throw new InvalidOperationException($"Conversion failed: {MpvNative.ErrorMessage(end.Error)}");
                    break;
                }

                var pctText = MpvNative.GetProperty(handle, "percent-pos");
                if (double.TryParse(pctText, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                    progress.Report(pct);
            }
        }
        finally
        {
            MpvNative.mpv_terminate_destroy(handle);
        }
    }

    private static void SetOption(IntPtr handle, string name, string value)
    {
        var err = MpvNative.mpv_set_option_string(handle, name, value);
        if (err < 0)
            throw new InvalidOperationException($"Unable to set '{name}': {MpvNative.ErrorMessage(err)}");
    }
}
