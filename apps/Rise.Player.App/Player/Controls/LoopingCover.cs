using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>A looping, silent video shown as a picture. All members are for the UI thread.</summary>
internal interface ICoverVideo : IDisposable
{
    /// <summary>What to show; null until <see cref="Shown"/>.</summary>
    ImageSource? Picture { get; }

    /// <summary>The first frame is on <see cref="Picture"/>.</summary>
    event Action? Shown;

    event Action<string>? Failed;

    /// <summary>Plays, or holds the current frame.</summary>
    void SetPlaying(bool isPlaying);
}

/// <summary>
/// Plays Apple's and Spotify's motion art with the shared core's small decoder. The file is a megabyte or so, so it is fetched once
/// and kept, where the system's player would fetch it again on every round. <see cref="AnimatedCover"/> plays what this
/// cannot, for about three times the memory.
/// </summary>
internal sealed class LoopingCover : ICoverVideo
{
    // Beyond this, copying each frame on the UI thread would be felt.
    private const int MaxPixels = 800 * 800;
    // The gap between two frames whose times say nothing of use: where a round starts again, and where Apple's clips
    // skip ten seconds after their first few.
    private static readonly TimeSpan FrameTime = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan MostApart = TimeSpan.FromMilliseconds(250);

    private readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    private readonly CancellationTokenSource closing = new();
    private readonly CancellationToken closed;
    private readonly ManualResetEventSlim playing = new(false);
    // Set when the UI thread has taken the last frame, so the next may be drawn over it.
    private readonly ManualResetEventSlim taken = new(true);
    private WriteableBitmap? picture;

    internal LoopingCover(Uri playlist)
    {
        closed = closing.Token;
        _ = Task.Run(() => OpenAsync(playlist));
    }

    /// <summary>Whether to try <paramref name="source"/> here first.</summary>
    internal static bool CanPlay(Uri source) => source.IsAbsoluteUri &&
        (source.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || source.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));

    public ImageSource? Picture => picture;

    public event Action? Shown;

    public event Action<string>? Failed;

    public void SetPlaying(bool isPlaying)
    {
        if (closed.IsCancellationRequested) return;
        if (isPlaying) playing.Set();
        else playing.Reset();
    }

    // The thread that draws lets go of the video itself.
    public void Dispose() => closing.Cancel();

    private async Task OpenAsync(Uri playlist)
    {
        try
        {
            var video = new RiseVideoLoop(await StreamingShell.Client.ArtworkFileAsync(playlist, closed).ConfigureAwait(false));
            if (video.Width * video.Height > MaxPixels)
            {
                video.Dispose();
                throw new InvalidDataException($"The video is {video.Width} by {video.Height}.");
            }
            new Thread(() => Play(video), maxStackSize: 256 * 1024) { IsBackground = true, Name = "Cover video", Priority = ThreadPriority.BelowNormal }.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or OperationCanceledException or RiseCoreException)
        {
            Fail(ex);
        }
    }

    private void Play(RiseVideoLoop video)
    {
        try
        {
            using var owned = video;
            var pixels = new byte[video.Width * video.Height * 4];
            // When the round being played started, had it never been held up.
            var origin = Stopwatch.GetTimestamp();
            var last = TimeSpan.MinValue;
            while (true)
            {
                taken.Wait(closed);
                if (!playing.IsSet)
                {
                    playing.Wait(closed);
                    last = TimeSpan.MinValue;
                }
                var due = video.Next(pixels);
                var wait = due - Stopwatch.GetElapsedTime(origin);
                if (due <= last || last == TimeSpan.MinValue || wait.Duration() > MostApart)
                {
                    wait = last == TimeSpan.MinValue ? TimeSpan.Zero : FrameTime;
                    origin = Stopwatch.GetTimestamp() - (long)((due - wait).TotalSeconds * Stopwatch.Frequency);
                }
                last = due;
                if (wait > TimeSpan.Zero && closed.WaitHandle.WaitOne(wait)) return;
                taken.Reset();
                if (!ui.TryEnqueue(() => Show(pixels, video.Width, video.Height))) return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or RiseCoreException)
        {
            Fail(ex);
        }
    }

    private void Show(byte[] pixels, int width, int height)
    {
        if (closed.IsCancellationRequested) return;
        var isNew = picture is null;
        picture ??= new WriteableBitmap(width, height);
        pixels.CopyTo(0, picture.PixelBuffer, 0, pixels.Length);
        picture.Invalidate();
        taken.Set();
        if (isNew) Shown?.Invoke();
    }

    private void Fail(Exception ex) => ui.TryEnqueue(() =>
    {
        if (!closed.IsCancellationRequested) Failed?.Invoke(ex.Message);
    });
}
