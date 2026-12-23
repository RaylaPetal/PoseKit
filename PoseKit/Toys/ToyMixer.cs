using System;
using System.Collections.Generic;

namespace PoseKit.Toys;

/// <summary>What a pulse is of: a toy takes the ones its route says (Test: every toy).</summary>
public enum ToyChannel { Impacts, Test }

/// <summary>
/// What a real toy should be doing right now: a steady level (how deep it is, set every frame) and short pulses on top
/// (an impact: held a moment, then fading out, ending by themselves). The toy gets the strongest of what it takes, never
/// more than the maximum; a stroker gets the depth itself. Pure: times are seconds on whatever clock the caller keeps.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ToyMixer.cs, without the two inputs
/// PoseKit has no source for.</remarks>
public sealed class ToyMixer {
    public const double StaleSeconds = 0.5;   // (the game quiet this long - a freeze, a loading screen, a missed stop: 0)
    private const int MostPulses = 16;

    private readonly List<(ToyChannel Channel, float Level, double From, double Hold, double Until)> pulses = new();
    private float steady, depthNow;
    private double heardAt = double.NegativeInfinity;

    /// <summary>The most the toy is ever driven at (0 to 1) - every level is scaled by it.</summary>
    public float Max = 1f;

    /// <summary>The steady level and how deep it is (both 0 to 1) - the game sets them every frame, 0 included: that's
    /// how the link knows it's alive.</summary>
    public void SetSteady(float level, float depth, double now) {
        steady = Clamp01(level);
        depthNow = Clamp01(depth);
        heardAt = now;
    }

    /// <summary>A short pulse: at this level for a moment (hold), then fading to 0 by the end.</summary>
    public void Pulse(ToyChannel channel, float level, double seconds, double now, double hold = 0.1) {
        level = Clamp01(level);
        heardAt = now;
        if(level <= 0f || seconds <= 0) return;
        pulses.RemoveAll(p => now >= p.Until);
        if(pulses.Count >= MostPulses) pulses.RemoveAt(0);
        pulses.Add((channel, level, now, Math.Min(hold, seconds), now + seconds));
    }

    /// <summary>Everything off at once: no steady level, no depth, no pulses.</summary>
    public void Clear() { steady = depthNow = 0f; pulses.Clear(); }

    private bool Stale(double now) {
        if(now - heardAt <= StaleSeconds) return false;
        Clear();
        return true;
    }

    /// <summary>The level to drive a toy at now (0 to Max), of what it takes (Test pulses always) - 0 if the game
    /// hasn't been heard from for a while.</summary>
    public float Level(double now, bool impacts, bool depth) {
        if(Stale(now)) return 0f;
        var most = depth ? steady : 0f;
        for(var i = pulses.Count - 1; i >= 0; i--) {
            var (channel, level, from, hold, until) = pulses[i];
            if(now >= until) { pulses.RemoveAt(i); continue; }
            if(channel == ToyChannel.Impacts && !impacts) continue;
            most = MathF.Max(most, At(level, from, hold, until, now));
        }
        return Clamp01(most) * Clamp01(Max);
    }

    /// <summary>How deep it is now (0 to 1, not scaled by anything) - a Test pulse too, so a stroker strokes once - 0 if
    /// the game hasn't been heard from for a while.</summary>
    public float Depth(double now) {
        if(Stale(now)) return 0f;
        var most = depthNow;
        foreach(var (channel, level, from, hold, until) in pulses)
            if(channel == ToyChannel.Test && now < until) most = MathF.Max(most, At(level, from, hold, until, now));
        return Clamp01(most);
    }

    // (a pulse now: its level for the hold, then fading to 0 by the end)
    private static float At(float level, double from, double hold, double until, double now) {
        var t = now - from;
        return t <= hold ? level : level * (float)(1 - (t - hold) / (until - from - hold));
    }

    public static float Clamp01(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
}

/// <summary>One act's strokes: how far in it is (m), as a share of how far in and out it's been going lately - so a stroker
/// goes its whole length, however little of the shaft the animation moves.</summary>
public sealed class ToyStroke {
    public const double Window = 5, StartSeconds = 3;   // (how far back "lately" goes; how long a new one takes to get to its whole length)
    public const float Least = 0.02f, LeastAtStart = 0.1f;   // (m: what a whole length is at least - a tremble isn't a stroke)
    private const double Slice = 0.05;

    private readonly Queue<(double At, float Low, float High)> before = new();
    private (double At, float Low, float High) slice;

    public readonly double StartedAt;
    /// <summary>It's been in at all, lately.</summary>
    public bool In { get; private set; }

    public ToyStroke(double now) { StartedAt = now; slice = (now, float.MaxValue, float.MinValue); }

    /// <summary>This far in now: 0 (as far out as it goes) to 1 (as deep). Kept still, in: deep.</summary>
    public float Follow(float metres, double now) {
        var at = float.IsFinite(metres) ? MathF.Max(metres, 0f) : 0f;
        if(now - slice.At >= Slice) { before.Enqueue(slice); slice = (now, at, at); }
        else slice = (slice.At, MathF.Min(slice.Low, at), MathF.Max(slice.High, at));
        while(before.Count > 0 && now - before.Peek().At > Window) before.Dequeue();
        var (_, low, high) = slice;
        foreach(var was in before) { low = MathF.Min(low, was.Low); high = MathF.Max(high, was.High); }
        In = high > 0f;
        var least = LeastAtStart + (Least - LeastAtStart) * (float)Math.Clamp((now - StartedAt) / StartSeconds, 0, 1);
        if(high - low < least) low = MathF.Max(0f, high - least);
        return ToyMixer.Clamp01((at - low) / MathF.Max(high - low, least));
    }
}

/// <summary>Whether a level is worth sending: a change of at least a step (or down to 0), and not sooner than the gap
/// after the last one - the toy gets the latest, never a backlog. One per toy (a stroker: one more for its position).</summary>
public sealed class ToyGate {
    public const float Step = 0.02f;
    public const double Gap = 0.066;

    public float Sent { get; private set; }
    private double sentAt = double.NegativeInfinity;
    private bool owed;

    /// <summary>True: send this level now - then Done (it went through) or Failed (it didn't: tried again after the gap).
    /// Owed (Owe, or the last one failed): whatever it is, as soon as the gap allows.</summary>
    public bool ShouldSend(float level, double now) {
        if(now - sentAt < Gap) return false;
        return owed || MathF.Abs(level - Sent) >= Step || (level <= 0f && Sent > 0f);
    }

    /// <summary>Sent again whatever it is (the toys or their routes changed).</summary>
    public void Owe() => owed = true;

    public void Done(float level, double now) { Sent = level; sentAt = now; owed = false; }

    /// <summary>It didn't go through: what the toy's at is still what was last sent - the gap starts again, then it's sent anyway.</summary>
    public void Failed(double now) { sentAt = now; owed = true; }

    /// <summary>The toy's known to be at 0 (stopped, or just connected).</summary>
    public void Reset() { Sent = 0f; sentAt = double.NegativeInfinity; }
}
