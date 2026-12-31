using System.Runtime.InteropServices;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Where the lyrics of a song are.</summary>
/// <param name="Line">The line that is sung, or -1 before the first.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct RiseLyricsNow(double PositionMs, int Line, byte Playing)
{
    public bool IsPlaying => Playing != 0;
}

/// <summary>
/// Follows a song between the positions a player reports, and which line of its lyrics is sung
/// (<c>rise-player-core/rise-core/src/lyrics/clock.rs</c>). May be used from any thread.
/// </summary>
public sealed class RiseLyricsClock
{
    private readonly nint handle;

    public RiseLyricsClock() => Check(RiseNative.rise_lyrics_clock_open(out handle));

    /// <summary>Takes a position the player reports, which it need only do now and then.</summary>
    public void Sample(double positionMs, bool isPlaying) => Check(RiseNative.rise_lyrics_clock_sample(handle, positionMs, isPlaying));

    /// <summary>Goes to a position the player is asked to seek to. A negative one is the start of the next song.</summary>
    public void Jump(double positionMs) => Check(RiseNative.rise_lyrics_clock_jump(handle, positionMs));

    /// <summary>Sets when each line starts, in order; none for lyrics without times.</summary>
    public unsafe void SetLines(long[] starts)
    {
        fixed (long* first = starts) Check(RiseNative.rise_lyrics_clock_lines(handle, first, (nuint)starts.Length));
    }

    /// <summary>Where the lyrics are, this much later than the song.</summary>
    public RiseLyricsNow Now(double offsetMs) => RiseNative.rise_lyrics_clock_now(handle, offsetMs);

    ~RiseLyricsClock() => RiseNative.rise_lyrics_clock_close(handle);
}
