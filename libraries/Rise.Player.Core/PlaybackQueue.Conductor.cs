using System;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What to find out about an item while it opens: nothing, its cover, or all of its details.</summary>
public enum OpenLookUp { Nothing, Cover, Details }

/// <summary>How the current item of the queue is opened.</summary>
/// <param name="Number">Tells this from what is opened before and after it.</param>
/// <param name="Refusal">Why it is not even tried.</param>
/// <param name="Leaves">The engine that played before, to be stopped.</param>
public sealed record OpenStart(long Number, string Path, OpenRefusal? Refusal, PlaybackEngine Engine, PlaybackEngine? Leaves, OpenLookUp LookUp);

/// <summary>What the app's own player missed while a service's player was at work.</summary>
/// <param name="Speed">Another speed was chosen.</param>
/// <param name="Repeats">Whether an item repeats by itself, when that is not what the player was told last.</param>
public sealed record MissedSettings(bool Speed, bool? Repeats);

/// <summary>What to do with an item that did not open. Nothing when something else was opened since.</summary>
public enum SentAction { Nothing, OpenCurrent, OpenAlone }

/// <summary>What to do for a song that another of Spotify's apps put on.</summary>
/// <param name="Forward">Whether the song comes later in the queue than the one before it.</param>
/// <param name="Turn">What to end a queue that is taken over by.</param>
public sealed record AfterSent(SentAction Do, bool Forward = false, long Turn = 0);

/// <param name="IsElsewhere">It plays on another device, and is only shown and controlled here.</param>
public sealed record SentPath(string Path, bool IsElsewhere);

public enum AfterFailure { Nothing, FindCopy, Close }

/// <summary>What follows an item that is over. Nothing when it was not the one that plays now.</summary>
public enum AfterEnd { Nothing, Replay, Next, Stop }

/// <summary>What Next or Previous came to. After <see cref="ToOther"/> the queue has moved, and its current item is to be opened.</summary>
public enum QueueMoved
{
    Nowhere,
    /// <summary>Start the item again.</summary>
    ToStart,
    /// <summary>Have the item's player skip to its next song, as for a radio station.</summary>
    Inside,
    ToOther,
}

/// <summary>Which way the listener goes, and what the open item allows.</summary>
/// <param name="RestartsFirst">Whether the listener has Previous start a song again first.</param>
public readonly record struct QueueMove(
    bool IsForward, bool RepeatsAll, bool IsShuffling, bool CanSkip = false, bool CanSeek = false, bool RestartsFirst = false, long PositionMs = 0);

/// <param name="IsReady">Whether the app's own player has the item open and takes questions.</param>
public readonly record struct PlaybackNow(bool IsPlaying, bool IsSeekable, long PositionMs, long DurationMs, bool IsReady);

/// <summary>What to do at this tick.</summary>
/// <param name="ResumeAtMs">Go on from where it was left the last time.</param>
/// <param name="KeepsPlace">Remember where it is, for the next time.</param>
/// <param name="IsSlow">Read what changes seldom.</param>
/// <param name="Readings">Read subtitles, speed and the like.</param>
/// <param name="Shape">Read the shape of the picture.</param>
public sealed record PlaybackTick(
    long? ResumeAtMs, bool KeepsPlace, bool IsSlow, bool Equaliser, bool Readings, bool Tracks, bool Chapters, bool Shape);

/// <summary>What the end of loading an album or playlist means.</summary>
/// <param name="IsNewest">Nothing else was loaded instead.</param>
/// <param name="EndsBusy">The player is not busy any more. An item that was opened, or another album, says so itself.</param>
public readonly record struct LoadingEnd(bool IsNewest, bool EndsBusy);

// What conducts the playing of the queue, which is in the shared core. It says what to do; the app does it and says how
// that went.
public sealed partial class PlaybackQueue
{
    /// <summary>Begins to open the current item. Whatever was being opened does not count any more.</summary>
    /// <param name="isKnown">Whether it is known what a streamed song is called.</param>
    public OpenStart Open(bool isStreamingOn, bool hasYtDlp, bool isKnown) =>
        native.Ask("open", new RiseArguments().Add("isStreamingOn", isStreamingOn).Add("hasYtDlp", hasYtDlp).Add("isKnown", isKnown), Json.OpenStart)
        ?? throw new InvalidOperationException("There is nothing to open.");

    /// <summary>The number of what was opened last. Work for any other item is not wanted any more.</summary>
    public long OpenNumber => native.Ask("newest", new RiseArguments(), Json.Int64);

    /// <summary>The item is open. Null when something else was opened since.</summary>
    public MissedSettings? Opened(long number, RepeatMode repeat) =>
        native.Ask("opened", new RiseArguments().Add("number", number).Add("repeats", repeat == RepeatMode.One), Json.MissedSettings);

    /// <param name="isUnavailable">Its service cannot play it here, which another source may.</param>
    public AfterFailure Failed(long number, bool isUnavailable) =>
        native.Ask("failed", new RiseArguments().Add("number", number).Add("why", isUnavailable ? "unavailable" : "other"), Json.AfterFailure);

    /// <summary>
    /// Puts a copy from another source in the place of a song that did not open. False when something else was opened, or
    /// the queue has moved on, since.
    /// </summary>
    public bool PlayCopy(long number, string path, string copy) => Update(() =>
        native.Ask("playCopy", new RiseArguments().Add("number", number).Add("path", path).Add("copy", copy), Json.Boolean));

    /// <summary>An engine says that its item is over. One that was switched away from can still do so.</summary>
    /// <param name="stopsAfter">The user has asked to stop after this track.</param>
    public AfterEnd Ended(PlaybackEngine engine, RepeatMode repeat, bool shuffling, bool stopsAfter) =>
        native.Ask("ended", new RiseArguments().Add("engine", engine, Json.PlaybackEngine).Add("repeat", (long)repeat)
            .Add("shuffling", shuffling).Add("stopsAfter", stopsAfter), Json.AfterEnd);

    /// <summary>Does what Next or Previous does.</summary>
    public QueueMoved Go(QueueMove move) => Update(() => native.Ask("go", new RiseArguments().Add("move", move, Json.QueueMove), Json.QueueMoved));

    /// <summary>The item is to go on from here once it can be sought in.</summary>
    public void ResumeAt(long positionMs) => Tell("resumeAt", new RiseArguments().Add("positionMs", positionMs));

    /// <summary>The app's own player was told whether to repeat the item.</summary>
    public void ToldRepeat(RepeatMode repeat) => Tell("toldRepeat", new RiseArguments().Add("repeats", repeat == RepeatMode.One));

    /// <summary>The listener chose a speed that the app's own player does not know of.</summary>
    public void ChoseOtherSpeed() => Tell("choseOtherSpeed");

    /// <summary>The app's own player sounds as it does in this version of the equaliser's settings.</summary>
    public void EqualiserSet(long revision) => Tell("equaliserSet", new RiseArguments().Add("revision", revision));

    /// <summary>Whether the equaliser's settings, as they were read just now, are new.</summary>
    public bool EqualiserChanged(long revision) => native.Ask("equaliserChanged", new RiseArguments().Add("revision", revision), Json.Boolean);

    /// <summary>Another item is shown, of which nothing has been read.</summary>
    public void ShowOther() => Tell("showOther");

    /// <summary>The next tick reads everything.</summary>
    public void LookAgain() => Tell("lookAgain");

    public PlaybackTick Tick(PlaybackNow now) => native.Ask("tick", new RiseArguments().Add("now", now, Json.PlaybackNow), Json.PlaybackTick)!;

    // The songs of an album or playlist are looked up one by one, while the first of them plays.

    /// <summary>
    /// An album or playlist is asked for: its songs are being found. What was loading before does not count any more.
    /// Gives the number to end it by.
    /// </summary>
    public long BeginLoading() => native.Ask("beginLoading", new RiseArguments(), Json.Int64);

    /// <summary>The songs of what was loading are not wanted any more.</summary>
    public void StopLoading() => Tell("stopLoading");

    /// <summary>All songs that could be found have been, or there were none.</summary>
    public LoadingEnd EndLoading(long number) => native.Ask("endLoading", new RiseArguments().Add("number", number), Json.LoadingEnd);

    /// <summary>
    /// Starts a queue with the first song of an album or playlist of <paramref name="total"/>, which is at
    /// <paramref name="place"/> in it.
    /// </summary>
    public void BeginGathering(string path, int place, int total) => Update(() =>
        Tell("beginGathering", new RiseArguments().Add("path", path).Add("place", place).Add("total", total)));

    /// <summary>The places of the songs to look up now, a few at a time in the order they are wanted. None when that is done.</summary>
    public int[] NextToGather() => native.Ask("nextToGather", new RiseArguments(), Json.Int32Array)!;

    /// <summary>
    /// Whether Smart queue is to look for songs now: the last one plays, and none are coming. It does so once at a time,
    /// until <see cref="EndExtending"/>. A station never runs out.
    /// </summary>
    public bool BeginExtending(RepeatMode repeat, bool shuffling, bool isVideo) =>
        native.Ask("beginExtending", new RiseArguments().Add("repeat", (long)repeat).Add("shuffling", shuffling).Add("isVideo", isVideo), Json.Boolean);

    /// <summary>Smart queue is done looking. Whether the queue is still the one it looked for, so that it may add what it found.</summary>
    public bool EndExtending() => native.Ask("endExtending", new RiseArguments(), Json.Boolean);

    /// <summary>
    /// Another of Spotify's apps has put a song on: it is opened as though it had been picked here. The queue may have
    /// gone on to it already.
    /// </summary>
    public AfterSent Sent(SentPath song, bool isBusy, bool hasMedia, bool shuffling) => Update(() =>
        native.Ask("sent", new RiseArguments().Add("song", song, Json.SentPath).Add("isBusy", isBusy).Add("hasMedia", hasMedia).Add("shuffling", shuffling), Json.AfterSent)!);

    /// <summary>The last song that was sent while something was opening.</summary>
    public SentPath? SentWhileBusy() => native.Ask("sentWhileBusy", new RiseArguments(), Json.SentPath);

    /// <summary>Spotify's queue was taken over, or could not be. Whether no other song was sent since.</summary>
    public bool EndFollowing(long turn) => native.Ask("endFollowing", new RiseArguments().Add("turn", turn), Json.Boolean);

    /// <summary>Whether the queue is about to be Spotify's, so that nothing is added to it or sent meanwhile.</summary>
    public bool IsFollowing => native.Ask("isFollowing", new RiseArguments(), Json.Boolean);

    private void Tell(string method, RiseArguments? arguments = null) => native.Ask(method, arguments ?? new RiseArguments(), Json.JsonElement);
}
