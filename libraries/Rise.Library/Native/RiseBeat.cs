using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>
/// The beat of whatever the speakers play, as a pulse from 0 to 1 that is as strong for a quiet song. The rules are in
/// <c>rise-player-core/rise-core/src/playback/pulse.rs</c>. For one that draws with it, on that one's own thread.
/// </summary>
public sealed class RiseBeat : IDisposable
{
    private readonly nint handle;
    private bool isListening;
    private bool isDisposed;

    public RiseBeat() => Check(RiseNative.rise_beat_open(out handle));

    /// <summary>What <see cref="Next"/> last gave.</summary>
    public double Value { get; private set; }

    /// <summary>Whether it follows the speakers, which takes a little of the processor. Without that the beat falls away.</summary>
    public void Listen(bool isOn)
    {
        if (isDisposed || isListening == isOn) return;
        isListening = isOn;
        Check(RiseNative.rise_beat_listen(handle, isOn));
    }

    /// <summary>How strong the beat is this long after it was last asked. Never waits.</summary>
    public double Next(double elapsedMs) => Value = isDisposed ? 0 : RiseNative.rise_beat_next(handle, elapsedMs);

    public void Dispose()
    {
        Close();
        GC.SuppressFinalize(this);
    }

    private void Close()
    {
        if (isDisposed) return;
        isDisposed = true;
        RiseNative.rise_beat_close(handle);
    }

    ~RiseBeat() => Close();
}

/// <summary>The network, as <c>rise-player-core/rise-system/src/network</c> follows it.</summary>
public static class RiseNetwork
{
    /// <summary>Whether the computer has internet access. Never waits: until the system has said so, it is taken to.</summary>
    public static bool IsOnline => RiseNative.rise_is_online();
}
