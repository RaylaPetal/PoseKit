using System;

namespace PoseKit.Sync;

/// <summary>Where a body is in its main loop, in seconds into the animation. <paramref name="Start"/> is the loop's crop
/// start (past an intro in the same file), <paramref name="End"/> its duration less the crop end.</summary>
/// <param name="Control">The game's animation control: another one after a redraw or restart.</param>
/// <param name="Timeline">The base timeline: another one when the emote or pose changes.</param>
public readonly record struct LoopClock(nint Control, uint Timeline, float Time, float Start, float End)
{
    public float Period => End - Start;
    public float Phase => LoopMath.Wrap(Time - Start, Period);
}

/// <summary>
/// Matching one loop to another, in numbers only: which loops can match, where the follower goes and how far off it is.
/// The way a loop's time and crop work was learned from Entwine (MIT, see THIRD-PARTY-NOTICES.md).
/// </summary>
public static class LoopMath
{
    public const float ShortestLoop = 0.25f;
    public const float LongestLoop = 600f;

    /// Lengths this close are the same length: one animation frame.
    public const float SameLength = 1f / 30f;

    /// Further apart than this is out of step: two animation frames.
    public const float InStep = 1f / 15f;

    public static bool IsSane(in LoopClock clock) =>
        float.IsFinite(clock.Time) && float.IsFinite(clock.Start) && float.IsFinite(clock.End) &&
        clock.Start >= 0f && clock.Period is >= ShortestLoop and <= LongestLoop &&
        clock.Time >= clock.Start - SameLength && clock.Time <= clock.End + SameLength;

    public static float Wrap(float time, float period)
    {
        var wrapped = time % period;
        if (wrapped < 0f) wrapped += period;
        return wrapped >= period ? 0f : wrapped;
    }

    /// Where <paramref name="theirs"/> goes to match <paramref name="own"/>, in seconds into the animation. False when
    /// the lengths are neither the same nor a whole multiple of each other.
    public static bool TryMatch(in LoopClock own, in LoopClock theirs, out float time)
    {
        time = 0f;
        var (longer, shorter) = own.Period >= theirs.Period ? (own.Period, theirs.Period) : (theirs.Period, own.Period);
        var repeats = MathF.Round(longer / shorter);
        if (MathF.Abs(longer - repeats * shorter) > SameLength) return false;

        var phase = own.Phase;
        // Their loop holds several of ours: stay in the repeat they're in, so they move as little as possible.
        if (repeats > 1f && theirs.Period > own.Period)
            phase += MathF.Round((theirs.Phase - phase) / own.Period) * own.Period;

        time = theirs.Start + Wrap(phase, theirs.Period);
        return true;
    }

    /// How far a loop is from a time in it, the short way round.
    public static float Apart(in LoopClock clock, float time) =>
        MathF.Abs(MathF.IEEERemainder(time - clock.Time, clock.Period));
}

/// <summary>Gone: no loop to read (not drawn, between animations). Intro: an animation that plays before the loop.</summary>
public enum LoopState { Gone, Intro, Loop }

/// <summary>One body as read this tick. <paramref name="Pose"/> says which pose or emote it's in.</summary>
public readonly record struct BodyLoop(LoopState State, ulong Pose, LoopClock Clock);

/// <summary>Whether a loop may still be in an intro that's part of the same file. The game only shows that afterwards, by
/// moving the crop start, so a loop from 0 counts as a possible intro until it has come round once.</summary>
public struct FirstPass
{
    private nint control;
    private float lastTime;
    private bool cameRound;

    public bool MayBeIntro(in LoopClock clock)
    {
        if (clock.Control != control)
        {
            control = clock.Control;
            cameRound = false;
        }
        else if (clock.Time < lastTime - LoopMath.SameLength)
        {
            cameRound = true;
        }
        lastTime = clock.Time;
        return !cameRound && clock.Start < LoopMath.SameLength;
    }
}

public enum KeepAction { Nothing, Move, End }

public enum KeepEnd { None, Gone, Changed, Contested }

/// <summary>
/// The rules for keeping two matched loops in step: a redraw or restart is matched again, a changed or ended animation
/// ends it, and something else that keeps moving the loop is left to win.
/// </summary>
public sealed class LoopKeeper
{
    private const long GoneMs = 3000;
    private const long MoveSpacingMs = 1000;
    private const int MaxMoves = 5;
    private const long MovesWindowMs = 10_000;

    private struct Held
    {
        public ulong Pose;
        public uint Timeline;
        public float Start;
        public float End;

        public static Held From(in BodyLoop body) => new()
        {
            Pose = body.Pose, Timeline = body.Clock.Timeline, Start = body.Clock.Start, End = body.Clock.End,
        };
    }

    private Held own;
    private Held theirs;
    private long? goneSince;
    private long? mismatchSince;
    private long lastMoveAt;

    // When the last corrections were made, oldest first.
    private readonly long[] moves = new long[MaxMoves];
    private int moveCount;

    public KeepEnd EndedBecause { get; private set; }

    /// Both loops were just matched.
    public void Begin(in BodyLoop ownBody, in BodyLoop theirBody, long now)
    {
        own = Held.From(ownBody);
        theirs = Held.From(theirBody);
        goneSince = null;
        mismatchSince = null;
        lastMoveAt = now;
        moveCount = 0;
        EndedBecause = KeepEnd.None;
    }

    /// Once a tick. On Move, <paramref name="time"/> is where the partner's loop goes.
    public KeepAction Step(in BodyLoop ownBody, in BodyLoop theirBody, long now, out float time)
    {
        time = 0f;
        if (ownBody.State == LoopState.Gone || theirBody.State == LoopState.Gone)
        {
            goneSince ??= now;
            return now - goneSince > GoneMs ? End(KeepEnd.Gone) : KeepAction.Nothing;
        }
        goneSince = null;

        if (ownBody.Pose != own.Pose || theirBody.Pose != theirs.Pose) return End(KeepEnd.Changed);
        // The same pose starting over: its loop comes back by itself.
        if (ownBody.State == LoopState.Intro || theirBody.State == LoopState.Intro) return KeepAction.Nothing;

        var ownReady = Follow(ref own, ownBody.Clock);
        var theirsReady = Follow(ref theirs, theirBody.Clock);
        if (ownReady == null || theirsReady == null) return End(KeepEnd.Changed);
        if (ownReady == false || theirsReady == false) return KeepAction.Nothing;

        if (!LoopMath.TryMatch(ownBody.Clock, theirBody.Clock, out time))
        {
            // They matched before, so one has played its intro and the other is still in the same one. It's done within
            // one pass.
            mismatchSince ??= now;
            var pass = MathF.Max(ownBody.Clock.Period, theirBody.Clock.Period) * 1000f;
            return now - mismatchSince > pass ? End(KeepEnd.Changed) : KeepAction.Nothing;
        }
        mismatchSince = null;
        if (LoopMath.Apart(theirBody.Clock, time) <= LoopMath.InStep || now - lastMoveAt < MoveSpacingMs) return KeepAction.Nothing;

        if (moveCount == MaxMoves)
        {
            if (now - moves[0] < MovesWindowMs) return End(KeepEnd.Contested);
            Array.Copy(moves, 1, moves, 0, MaxMoves - 1);
            moveCount--;
        }
        moves[moveCount++] = now;
        lastMoveAt = now;
        return KeepAction.Move;
    }

    /// True when the body is in the loop that was matched, false while it's in that loop's intro, null when it plays
    /// something else. An intro in the same file reads as the loop with an earlier start, since the game only moves the
    /// crop start once the intro has played.
    private static bool? Follow(ref Held held, in LoopClock clock)
    {
        if (clock.Timeline != held.Timeline || MathF.Abs(clock.End - held.End) > LoopMath.SameLength) return null;
        if (clock.Start < held.Start - LoopMath.SameLength) return false;
        held.Start = clock.Start;
        return true;
    }

    private KeepAction End(KeepEnd reason)
    {
        EndedBecause = reason;
        return KeepAction.End;
    }
}
