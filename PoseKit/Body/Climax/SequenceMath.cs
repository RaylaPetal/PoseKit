using System;

namespace PoseKit.Body.Climax;

/// <summary>One part of the climax sequence: how long, the speed it eases between, held deep or not, how far gone the
/// faces are at least (a minus: calmed to that) and how often they moan.</summary>
public sealed record SequencePart(string Name, double Length, float From, float To, bool Held, float Mood, float Moans);

/// <summary>
/// The climax sequence's pure rules: the same loop played at other speeds (building, hard, flat out), then eased into the
/// deepest frame of a thrust and held there, pushed home on each wave; then rest, and back at it.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): TimelineSequence.cs. Its DPS speed
/// control isn't in PoseKit, so the sequence always starts from 100%.</remarks>
public static class SequenceMath
{
    public const float Fps = 30f;

    /// The wait before the heart can start another, from when they came.
    public const double Wait = 15;

    public static readonly SequencePart[] Parts =
    [
        new("Speeding up", 4, 1.0f, 1.3f, false, 0.45f, 1.2f),
        new("Hard", 5, 1.3f, 1.5f, false, 0.6f, 1.5f),
        new("Faster", 3, 1.5f, 1.7f, false, 0.75f, 1.8f),
        new("About to come", 1.5, 1.7f, 1.85f, false, 0.9f, 2.2f),
        new("Came", 6, 0f, 0f, true, 1f, 0.6f),
        new("Rest", 7, 0.75f, 0.75f, false, -0.35f, 0.35f),
        new("Back at it", 3, 0.75f, 1.0f, false, 0.4f, 1f),
    ];

    public const int AboutToCome = 3, Came = 4, Rest = 5;

    public static double Total
    {
        get
        {
            var total = 0.0;
            foreach (var part in Parts) total += part.Length;
            return total;
        }
    }

    /// How long it builds before they come.
    public static double Build
    {
        get
        {
            var build = 0.0;
            foreach (var part in Parts)
            {
                if (part.Held) break;
                build += part.Length;
            }
            return build;
        }
    }

    /// Which part plays <paramref name="t"/> seconds in and how far into it; -1 once it's over.
    public static int PartAt(double t, out double into)
    {
        var start = 0.0;
        for (var i = 0; i < Parts.Length; i++)
        {
            if (t < start + Parts[i].Length)
            {
                into = t - start;
                return i;
            }
            start += Parts[i].Length;
        }
        into = 0;
        return -1;
    }

    /// The speed of a part that plays, against the animation's own.
    public static float Speed(int part, double into)
    {
        var p = Parts[part];
        var ease = (float)Math.Clamp(into / p.Length, 0, 1);
        return p.From + (p.To - p.From) * (ease * ease * (3 - 2 * ease));
    }

    /// The speed of a part that plays when the DPS was already going at <paramref name="from"/> (S&amp;G's seqBase): never
    /// slower than that on the way up, resting slower than it and back at it to it. Already fast, it still builds from
    /// there, less the faster it was: 100% up to 185%, 200% to about 265%, 300% to about 350%, 400% to 430%.
    public static float SpeedFrom(int part, double into, float from)
    {
        var p = Parts[part];
        var ease = (float)Math.Clamp(into / p.Length, 0, 1);
        var rest = MathF.Min(0.75f, from);
        float Climb(float at)
        {
            if (from <= 1f) return MathF.Max(at, from);
            var extra = 0.85f - 0.55f * Math.Clamp((from - 1f) / 3f, 0f, 1f);
            return from + extra * Math.Clamp((at - 1f) / 0.85f, 0f, 1f);
        }
        var (a, b) = part == Rest ? (rest, rest) : part == Rest + 1 ? (rest, from) : (Climb(p.From), Climb(p.To));
        return a + (b - a) * (ease * ease * (3 - 2 * ease));
    }

    /// The held frame: slid forward into <paramref name="holdTo"/> at the pace of the last part, slowing as it arrives,
    /// then pushed home on each of the body's waves and drifting back a few frames as each lets go, shallower as it goes
    /// on. <paramref name="bodyTime"/> is how far into its climax the body that comes is, below 0 when none does.
    public static float HeldFrame(float holdFrom, float holdTo, double into, double length, double bodyTime)
    {
        const float pace = 1.85f * Fps;
        var reach = MathF.Max(holdTo - holdFrom, 0.01f);
        var needs = reach / pace * 1.6f;
        var slide = (float)Math.Clamp(into / needs, 0, 1);
        var eased = 1f - (1f - slide) * (1f - slide);
        if (slide < 1f) return holdFrom + reach * eased;
        var since = (float)(into - needs);
        var left = MathF.Max(0f, (float)length - needs);
        var fade = 1f - 0.6f * Math.Clamp(since / MathF.Max(left, 0.1f), 0f, 1f);
        var home = bodyTime > ClimaxMath.BodyBuild && bodyTime < ClimaxMath.BodyLength
            ? MathF.Min(1f, ClimaxMath.Wave(bodyTime - ClimaxMath.BodyBuild) * 1.3f)
            : 0.5f + 0.5f * MathF.Cos(MathF.PI * 2f * since / 1.3f);
        return holdTo - 3.5f * fade * (1f - home) - 0.5f * (0.5f + 0.5f * MathF.Sin(since * 2.4f));
    }
}

/// <summary>
/// How deep the shaft is at each frame of the running loop, seen as it plays, so the sequence can hold at the deepest frame
/// of a thrust. S&amp;G reads this from recordings its author made per animation; PoseKit plays any animation, so it
/// records as it goes, and until one whole loop has been seen the hold is where the animation is (S&amp;G's own fallback).
/// </summary>
/// <remarks>The search is Slappy &amp; Grabby's (GPL-3.0): TimelineSequence.cs (SequenceFind, SequenceThrust).</remarks>
public sealed class DepthTrack
{
    private float[] depth = [];
    private bool[] seen = [];
    private float lastFrame = -1, travelled;

    public int Frames => depth.Length;

    /// One whole loop has gone by since the track began.
    public bool Whole => depth.Length > 0 && travelled >= depth.Length;

    /// Starts over for a loop this many frames long.
    public void Reset(int frames)
    {
        frames = Math.Clamp(frames, 1, 36000);
        depth = new float[frames];
        seen = new bool[frames];
        lastFrame = -1;
        travelled = 0;
    }

    /// The depth (metres) at this frame of the loop.
    public void Note(float frame, float metres)
    {
        var frames = depth.Length;
        if (frames == 0 || !float.IsFinite(frame) || !float.IsFinite(metres)) return;
        var i = ((int)frame % frames + frames) % frames;
        depth[i] = metres;
        seen[i] = true;
        if (lastFrame >= 0)
        {
            var step = frame - lastFrame;
            if (step < 0) step += frames;
            // A jump (a restart, a correction) isn't the loop going by.
            if (step < frames / 2f) travelled += step;
        }
        lastFrame = frame;
    }

    /// The nearest frame ahead of <paramref name="from"/>, going round, as deep as the deepest within the next thrust;
    /// <paramref name="from"/> itself until a whole loop has been seen.
    public int Deepest(int from)
    {
        var frames = depth.Length;
        if (!Whole) return from;
        from = (from % frames + frames) % frames;
        var within = Math.Min(frames, Thrust() + 2);
        var best = from;
        var bestDepth = float.MinValue;
        for (var step = 0; step < within; step++)
        {
            var i = (from + step) % frames;
            if (!seen[i]) continue;
            if (depth[i] > bestDepth + 1e-5f)
            {
                bestDepth = depth[i];
                best = i;
            }
        }
        return best;
    }

    /// How many frames one thrust takes, from the depth's ups and downs; 30 when it can't tell.
    public int Thrust()
    {
        var frames = depth.Length;
        float lo = float.MaxValue, hi = float.MinValue;
        for (var i = 0; i < frames; i++)
            if (seen[i])
            {
                lo = MathF.Min(lo, depth[i]);
                hi = MathF.Max(hi, depth[i]);
            }
        if (hi - lo < 0.002f) return 30;
        var middle = (lo + hi) / 2;
        var crossings = 0;
        for (var i = 1; i < frames; i++)
            if (seen[i] && seen[i - 1] && depth[i - 1] < middle && depth[i] >= middle) crossings++;
        return crossings > 0 ? Math.Clamp(frames / crossings, 6, 120) : 30;
    }
}
