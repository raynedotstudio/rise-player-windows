using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Shows a looping, silent video, such as Apple's and Spotify's motion art, as a picture. A MediaPlayerElement would put it
/// on a layer of its own, which Windows does not round at the corners while a visualiser, another such layer, plays behind
/// it. The shared <see cref="RiseVideoLoop"/> plays it. All members are for the UI thread.
/// </summary>
internal sealed class LoopingCover : IDisposable
{
    private readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    private readonly CancellationTokenSource closing = new();
    private readonly CancellationToken closed;
    // Made once, as each new one is wrapped for Windows, 30 times a second.
    private readonly DispatcherQueueHandler show;
    private RiseVideoLoop? video;
    private WriteableBitmap? picture;
    private bool isPlaying;

    /// <param name="most">How many pixels the longer side of a large video is made to have.</param>
    internal LoopingCover(Uri source, int most)
    {
        closed = closing.Token;
        show = Show;
        _ = Task.Run(() => OpenAsync(source, most));
    }

    /// <summary>What to show; null until <see cref="Shown"/>.</summary>
    internal ImageSource? Picture => picture;

    /// <summary>The first frame is on <see cref="Picture"/>.</summary>
    internal event Action? Shown;

    internal event Action<string>? Failed;

    /// <summary>Plays, or holds the current frame.</summary>
    internal void SetPlaying(bool playing)
    {
        isPlaying = playing;
        video?.Play(playing);
    }

    public void Dispose()
    {
        closing.Cancel();
        video?.Dispose();
        video = null;
    }

    private async Task OpenAsync(Uri source, int most)
    {
        try
        {
            var file = await FileOfAsync(source).ConfigureAwait(false);
            closed.ThrowIfCancellationRequested();
            var opened = new RiseVideoLoop(file, source.AbsoluteUri, most, OnHappened);
            if (!ui.TryEnqueue(() => Start(opened))) opened.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or RiseCoreException)
        {
            Fail(ex.Message);
        }
    }

    // A megabyte or so, which is kept, so that it is not fetched again on every round. Empty for a video that is not in one
    // file, which is played from where it is.
    private async Task<byte[]> FileOfAsync(Uri source)
    {
        try { return await StreamingShell.Client.ArtworkFileAsync(source, closed).ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or RiseCoreException)
        {
            AppLog.Append("render.log", $"Motion art is played from its address: {ex.Message}");
            return [];
        }
    }

    private void Start(RiseVideoLoop opened)
    {
        if (closed.IsCancellationRequested)
        {
            opened.Dispose();
            return;
        }
        video = opened;
        opened.Play(isPlaying);
    }

    // Comes on the thread that plays.
    private void OnHappened(string? why)
    {
        if (why is null) ui.TryEnqueue(show);
        else Fail(why);
    }

    private void Show()
    {
        if (video is null) return;
        var into = picture ?? new WriteableBitmap(video.Width, video.Height);
        if (!TakeInto(into, video)) return;
        into.Invalidate();
        if (picture is not null) return;
        picture = into;
        Shown?.Invoke();
    }

    // Straight into the picture's own memory, as a frame is up to a few megabytes.
    private static unsafe bool TakeInto(WriteableBitmap picture, RiseVideoLoop video)
    {
        var buffer = picture.PixelBuffer;
        if (!WindowsRuntimeMarshal.TryGetDataUnsafe(buffer, out var data)) return false;
        var isTaken = video.Take(new Span<byte>((void*)data, (int)buffer.Length));
        GC.KeepAlive(buffer);
        return isTaken;
    }

    private void Fail(string why) => ui.TryEnqueue(() =>
    {
        if (!closed.IsCancellationRequested) Failed?.Invoke(why);
    });
}
