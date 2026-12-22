using System;

namespace Rise.App.Player.Services;

/// <summary>
/// Turns the loudness coming out of the speakers into a pulse from 0 to 1 that jumps with each beat and falls away
/// after it. It is measured against how loud the song has been lately, so a quiet song or a low volume moves as much.
/// </summary>
internal sealed class MusicPulse
{
    private const double Silence = 0.004;
    private const double RiseMs = 35;
    private const double FallMs = 260;
    private const double LoudestFadesMs = 6_000;

    private double loudest = Silence;

    internal double Value { get; private set; }

    internal double Next(double peak, double elapsedMs)
    {
        loudest = Math.Max(peak, Math.Max(Silence, loudest * Math.Exp(-elapsedMs / LoudestFadesMs)));
        // Squared, so the beats stand out from the level the song holds between them.
        var loudness = peak < Silence ? 0 : Math.Pow(peak / loudest, 2);
        Value = Approach(Value, loudness, elapsedMs, loudness > Value ? RiseMs : FallMs);
        return Value;
    }

    /// <summary>Moves <paramref name="from"/> towards <paramref name="to"/> at a pace that does not depend on the frame rate.</summary>
    internal static double Approach(double from, double to, double elapsedMs, double paceMs) =>
        to + ((from - to) * Math.Exp(-elapsedMs / paceMs));
}
