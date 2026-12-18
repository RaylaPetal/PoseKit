using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Reactions;

/// <summary>
/// The reactions' pure maths, kept apart from the game so a scratch project can run it: the soft limit, the react spring,
/// the gape curve, the face reaction's envelope and the shape fit the mouth, holes and faces place their poses with.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Physics.cs, React.cs, HoleOpen.cs,
/// Faces.cs, MouthFace.cs.</remarks>
public static class ReactionMath
{
    /// Shortened toward <paramref name="max"/> smoothly: small values as they are, big ones rounded off below it.
    public static Vector3 SoftLimit(Vector3 v, float max)
    {
        var length = v.Length();
        if (length < 1e-6f || max <= 0) return Vector3.Zero;
        return v * (max * MathF.Tanh(length / max) / length);
    }

    /// A turn vector (axis times angle, radians) as a turn, scaled by <paramref name="by"/>.
    public static Quaternion TurnOf(Vector3 v, float by = 1f)
    {
        var angle = v.Length() * by;
        return angle < 1e-7f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(v), angle);
    }

    /// A turn, taken this many times over (0: none).
    public static Quaternion ScaleTurn(Quaternion q, float by)
    {
        q = Quaternion.Normalize(q);
        if (q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        var axis = new Vector3(q.X, q.Y, q.Z);
        var s = axis.Length();
        if (s < 1e-6f || by <= 0f) return Quaternion.Identity;
        return Quaternion.CreateFromAxisAngle(axis / s, 2f * MathF.Atan2(s, q.W) * by);
    }

    public static float SmoothStep(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3 - 2 * x);
    }

    // ---------------------------------------------------------------- gapes (HoleOpen.cs)

    public const float GapeFlutter = 8f;

    /// How open a used hole is left <paramref name="t"/> s after the shaft came out: open, clenching now and then, then
    /// closing slowly over <paramref name="close"/> s.
    public static float GapeOpen(float size, float close, float seed, float t)
    {
        if (t < 0f) return 0f;
        if (t < GapeFlutter)
        {
            var beat = MathF.Sin(t * (5.2f + 1.3f * MathF.Sin(t * 0.9f + seed)) + seed * 3f);
            var squeeze = MathF.Pow(MathF.Max(beat, 0f), 6f) * (1f - t / GapeFlutter * 0.6f);
            return size * (1f - 0.55f * squeeze);
        }
        var c = Math.Clamp((t - GapeFlutter) / MathF.Max(close, 1f), 0f, 1f);
        return size * (1f - c * c * (3f - 2f * c)) * (1f - 0.1f * MathF.Pow(MathF.Max(MathF.Sin(t * 1.7f + seed), 0f), 8f) * (1f - c));
    }

    // ---------------------------------------------------------------- faces (Faces.cs)

    public const double FlashRise = 0.2;

    /// A face reaction's strength <paramref name="t"/> s after it started: eased in, held, eased out.
    public static float FlashEnvelope(double t, double hold, double fade)
    {
        var e = t < FlashRise ? t / FlashRise : t < FlashRise + hold ? 1.0 : Math.Max(0.0, 1.0 - (t - FlashRise - hold) / fade);
        e = Math.Clamp(e, 0, 1);
        return (float)(e * e * (3 - 2 * e));
    }

    /// How much of a replaced reaction is left <paramref name="t"/> s after (over a third of a second).
    public static float PrevFade(double t)
    {
        var x = Math.Clamp(1.0 - t / 0.35, 0, 1);
        return (float)(x * x * (3 - 2 * x));
    }

    // ---------------------------------------------------------------- the shape fit (MouthFace.cs)

    /// A body's own directions against those a hand-made shape was made in, from marker points here and there:
    /// <paramref name="o"/> takes the shape's left / up / out to here, <paramref name="big"/> is how much bigger it is,
    /// <paramref name="flipped"/> whether its left and right are the other way round. At least four points.
    public static bool Fit(List<(Vector3 Here, Vector3 There)> fit, out double[,] o, out float big, out bool flipped)
    {
        o = new double[3, 3];
        big = 1f;
        flipped = false;
        if (fit.Count < 4) return false;
        Vector3 hc = Vector3.Zero, tc = Vector3.Zero;
        foreach (var (h, t) in fit)
        {
            hc += h;
            tc += t;
        }
        hc /= fit.Count;
        tc /= fit.Count;
        var hm = new double[3, 3];
        var am = new double[3, 3];
        foreach (var (h0, t0) in fit)
        {
            var h = h0 - hc;
            var t = t0 - tc;
            double[] hv = [h.X, h.Y, h.Z], tv = [t.X, t.Y, t.Z];
            for (var r = 0; r < 3; r++)
                for (var c = 0; c < 3; c++)
                {
                    hm[r, c] += hv[r] * tv[c];
                    am[r, c] += tv[r] * tv[c];
                }
        }
        if (!Inverse(am, out var ai)) return false;
        var m = Mul(hm, ai);
        var det = Det(m);
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-9) return false;
        // The turn in it without the size: m and its inverse's transpose averaged till they meet.
        o = m;
        for (var n = 0; n < 20; n++)
        {
            if (!Inverse(o, out var oi)) return false;
            var ot = Transpose(oi);
            for (var r = 0; r < 3; r++)
                for (var c = 0; c < 3; c++) o[r, c] = 0.5 * (o[r, c] + ot[r, c]);
        }
        big = (float)Math.Clamp(Math.Cbrt(Math.Abs(det)), 0.3, 3.0);
        flipped = Det(o) < 0;
        return true;
    }

    /// A shape's vector as it is here.
    public static Vector3 Map(double[,] o, Vector3 v) => new(
        (float)(o[0, 0] * v.X + o[0, 1] * v.Y + o[0, 2] * v.Z),
        (float)(o[1, 0] * v.X + o[1, 1] * v.Y + o[1, 2] * v.Z),
        (float)(o[2, 0] * v.X + o[2, 1] * v.Y + o[2, 2] * v.Z));

    /// A turn in the shape's directions, as it is here.
    public static Quaternion TurnHere(double[,] o, Quaternion q)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var rq = new double[3, 3]
        {
            { 1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w) },
            { 2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w) },
            { 2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y) },
        };
        var rm = Mul(Mul(o, rq), Transpose(o));
        var turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            (float)rm[0, 0], (float)rm[1, 0], (float)rm[2, 0], 0,
            (float)rm[0, 1], (float)rm[1, 1], (float)rm[2, 1], 0,
            (float)rm[0, 2], (float)rm[1, 2], (float)rm[2, 2], 0, 0, 0, 0, 1));
        return float.IsFinite(turn.W) ? Quaternion.Normalize(turn) : Quaternion.Identity;
    }

    public static double[,] Mul(double[,] a, double[,] b)
    {
        var r = new double[3, 3];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++) r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
        return r;
    }

    public static double[,] Transpose(double[,] a)
    {
        var r = new double[3, 3];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++) r[i, j] = a[j, i];
        return r;
    }

    public static double Det(double[,] a) =>
        a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) - a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0]) +
        a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);

    public static bool Inverse(double[,] a, out double[,] r)
    {
        r = new double[3, 3];
        var det = Det(a);
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-15) return false;
        r[0, 0] = (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) / det;
        r[0, 1] = (a[0, 2] * a[2, 1] - a[0, 1] * a[2, 2]) / det;
        r[0, 2] = (a[0, 1] * a[1, 2] - a[0, 2] * a[1, 1]) / det;
        r[1, 0] = (a[1, 2] * a[2, 0] - a[1, 0] * a[2, 2]) / det;
        r[1, 1] = (a[0, 0] * a[2, 2] - a[0, 2] * a[2, 0]) / det;
        r[1, 2] = (a[0, 2] * a[1, 0] - a[0, 0] * a[1, 2]) / det;
        r[2, 0] = (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]) / det;
        r[2, 1] = (a[0, 1] * a[2, 0] - a[0, 0] * a[2, 1]) / det;
        r[2, 2] = (a[0, 0] * a[1, 1] - a[0, 1] * a[1, 0]) / det;
        return true;
    }
}

/// <summary>
/// A lean as a turn vector (axis times angle, radians, body space) on a spring: the torso's, and the neck and head's on
/// top, looser. Each knock is fed in over six frames, so it reads as a shove, not a snap (S&amp;G's ReactSpring).
/// </summary>
public sealed class ReactSpring
{
    public const int SpreadFrames = 6;
    public const float Stiff = 90f;
    private static readonly float[] Spread = [0.22f, 0.26f, 0.2f, 0.15f, 0.1f, 0.07f];

    public Vector3 Torso, TorsoSpeed, Head, HeadSpeed;
    private readonly Vector3[] torsoIn = new Vector3[SpreadFrames], headIn = new Vector3[SpreadFrames];
    private int at;
    public bool Active;

    public void Kick(Vector3 torsoSpeed, Vector3 headSpeed)
    {
        for (var j = 0; j < SpreadFrames; j++)
        {
            torsoIn[(at + j) % SpreadFrames] += torsoSpeed * Spread[j];
            headIn[(at + j) % SpreadFrames] += headSpeed * Spread[j];
        }
        Active = true;
    }

    public void Step(float dt)
    {
        if (!Active || dt <= 0) return;
        TorsoSpeed += torsoIn[at];
        HeadSpeed += headIn[at];
        torsoIn[at] = headIn[at] = Vector3.Zero;
        at = (at + 1) % SpreadFrames;
        const float k = Stiff, kHead = Stiff * 0.55f;
        var steps = Math.Clamp((int)MathF.Ceiling(dt * 240f), 1, 24);
        var h = dt / steps;
        for (var i = 0; i < steps; i++)
        {
            TorsoSpeed += (-k * Torso - 2f * 0.6f * MathF.Sqrt(k) * TorsoSpeed) * h;
            Torso += TorsoSpeed * h;
            HeadSpeed += (-kHead * Head - 2f * 0.45f * MathF.Sqrt(kHead) * HeadSpeed) * h;
            Head += HeadSpeed * h;
        }
        var pending = false;
        for (var j = 0; j < SpreadFrames; j++) pending |= torsoIn[j] != Vector3.Zero || headIn[j] != Vector3.Zero;
        if (!float.IsFinite(Torso.X + Torso.Y + Torso.Z + TorsoSpeed.X + TorsoSpeed.Y + TorsoSpeed.Z + Head.X + Head.Y + Head.Z + HeadSpeed.X + HeadSpeed.Y + HeadSpeed.Z) ||
            (!pending && Torso.Length() < 1e-4f && TorsoSpeed.Length() < 1e-3f && Head.Length() < 1e-4f && HeadSpeed.Length() < 1e-3f))
        {
            Torso = TorsoSpeed = Head = HeadSpeed = Vector3.Zero;
            Array.Clear(torsoIn);
            Array.Clear(headIn);
            Active = false;
        }
    }
}

/// <summary>
/// One soft part's spring (S&amp;G's JigglePart): a weight trailing its tip, swung by what the tip speeds up or slows down
/// by, shoved by impacts spread over four frames; and its twist on its own spring.
/// </summary>
public sealed class JiggleSpring
{
    public static readonly float[] Spread = [0.35f, 0.35f, 0.2f, 0.1f];

    public bool On;
    public Vector3 Lag, LagSpeed, TipWas, TipSpeed;
    public float Spin, SpinSpeed;
    public readonly Vector3[] Push = new Vector3[4];
    public readonly float[] SpinPush = new float[4];
    public int Head;

    public void Shove(Vector3 push, float spin)
    {
        for (var j = 0; j < 4; j++)
        {
            Push[(Head + j) % 4] += push * Spread[j];
            SpinPush[(Head + j) % 4] += spin * Spread[j];
        }
    }

    /// This frame's shove, taken off the queue whatever happens.
    public (Vector3 Push, float Spin) Take()
    {
        var push = Push[Head];
        var spin = SpinPush[Head];
        Push[Head] = Vector3.Zero;
        SpinPush[Head] = 0f;
        Head = (Head + 1) % 4;
        return (push, spin);
    }

    /// Starts over at the tip (first frame, a jump of the tip, or a value gone bad).
    public void Reset(Vector3 tip)
    {
        On = true;
        Lag = LagSpeed = TipSpeed = Vector3.Zero;
        Spin = SpinSpeed = 0f;
        TipWas = tip;
    }

    /// A frame on: the tip now (world), the shove taken this frame, the spring's rate (rad/s for the lag and the twist),
    /// damping; the lag is held to <paramref name="mostLag"/>.
    public void Step(Vector3 tip, Vector3 push, float spinPush, float w, float sw, float damp, float dt, float mostLag)
    {
        var tipSpeed = (tip - TipWas) / dt;
        var tipPush = tipSpeed - TipSpeed;
        if (tipPush.Length() > 3f) tipPush = Vector3.Normalize(tipPush) * 3f;
        TipWas = tip;
        TipSpeed = tipSpeed;
        LagSpeed += push - tipPush;
        SpinSpeed += spinPush;
        const int steps = 2;
        var h = dt / steps;
        for (var n = 0; n < steps; n++)
        {
            LagSpeed += (-w * w * Lag - 2 * damp * w * LagSpeed) * h;
            Lag += LagSpeed * h;
            SpinSpeed += (-sw * sw * Spin - 2 * damp * sw * SpinSpeed) * h;
            Spin += SpinSpeed * h;
        }
        if (Lag.Length() > mostLag) Lag = Vector3.Normalize(Lag) * mostLag;
    }

    public bool Finite => float.IsFinite(Lag.X + LagSpeed.X + Spin + SpinSpeed);
}
