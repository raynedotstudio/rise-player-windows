using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// A YouTube Music search hit, with the fields the scorer uses to judge it.
/// </summary>
public sealed record YouTubeCandidate(string VideoId, string Title, TimeSpan Duration);

/// <summary>
/// Picks the search hit that is most likely the studio recording of an Apple track.
/// Delegates scoring to the native Rust core (`rise_core`).
/// </summary>
public static class YouTubeMatchScorer
{
    public static string? PickBest(MusicTrack track, IEnumerable<YouTubeCandidate> candidates)
    {
        var trackDurationMs = (long)track.Duration.TotalMilliseconds;
        YouTubeCandidate? best = null;
        var bestScore = int.MinValue;

        foreach (var candidate in candidates)
        {
            var score = RiseCoreNative.ScoreYouTubeCandidate(
                track.Title,
                trackDurationMs,
                candidate.Title,
                (long)candidate.Duration.TotalMilliseconds);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best?.VideoId;
    }
}
