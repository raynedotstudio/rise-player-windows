using System;

namespace Rise.Lyrics;

/// <summary>
/// The song's position at any moment, from the samples the player sends twice a second. A sample arrives a little
/// early or late, so a small difference is made up gradually and the highlight glides instead of twitching; a large
/// one is a seek and is followed at once. Times are milliseconds on any clock that only goes forward.
/// </summary>
internal sealed class PlaybackClock
{
    private const double SeekMs = 350;
    private const double CatchUpMs = 500;
    // After a jump the player goes on reporting the old place for a moment.
    private const double JumpSettlesMs = 900;

    private double anchorPosition;
    private double anchorTime;
    private double toMakeUp;
    private double jumpedAt = double.NegativeInfinity;

    internal bool IsPlaying { get; private set; }

    internal double PositionAt(double now)
    {
        if (!IsPlaying) return anchorPosition;
        var elapsed = Math.Max(0, now - anchorTime);
        return anchorPosition + elapsed + (toMakeUp * Math.Min(1, elapsed / CatchUpMs));
    }

    /// <summary>Takes a position the player reports.</summary>
    internal void Sample(double positionMs, bool isPlaying, double now)
    {
        var expected = PositionAt(now);
        var difference = positionMs - expected;
        if (now - jumpedAt < JumpSettlesMs && Math.Abs(difference) > SeekMs)
        {
            Anchor(expected, now, isPlaying);
            return;
        }
        // Paused, the player's word is exact.
        var follow = !isPlaying || !IsPlaying || Math.Abs(difference) > SeekMs;
        Anchor(follow ? positionMs : expected, now, isPlaying);
        toMakeUp = follow ? 0 : difference;
    }

    /// <summary>Goes to a position the player has been asked to seek to, before it reports being there.</summary>
    internal void Jump(double positionMs, double now)
    {
        Anchor(positionMs, now, IsPlaying);
        jumpedAt = now;
    }

    /// <summary>Forgets the last song.</summary>
    internal void Reset(double now)
    {
        Anchor(0, now, IsPlaying);
        jumpedAt = double.NegativeInfinity;
    }

    private void Anchor(double positionMs, double now, bool isPlaying)
    {
        anchorPosition = positionMs;
        anchorTime = now;
        toMakeUp = 0;
        IsPlaying = isPlaying;
    }
}
