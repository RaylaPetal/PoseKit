using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// The bend's sums, with no game in them (S&amp;G's DpsPath, reach, the push past the stop and the knot), so they can be
/// checked on their own.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static class DpsMath
{
    /// What's past the stop keeps this much of its length: bunched up just behind it.
    public const float PastStop = 0.08f;

    /// A joint all the way past the stop shrinks to this.
    public const float Smallest = 0.2f;

    /// The corners of the path are rounded at this share of the shaft's length.
    public const float Round = 0.22f;

    /// The weight eases in and out over this long (s).
    public const float EaseSeconds = 0.35f;

    /// The line a shaft follows: through its points one after the other (base, spot, the point between, the point inside)
    /// and straight on past the last, each corner rounded off. <paramref name="s"/>: how far along it.
    public static Vector3 Path(Vector3[] p, float round, float s)
    {
        var n = p.Length;
        if (n < 2) return n == 1 ? p[0] : default;
        var at = new float[n];
        var len = new float[n];
        for (var i = 0; i < n - 1; i++)
        {
            len[i] = Vector3.Distance(p[i + 1], p[i]);
            at[i + 1] = at[i] + len[i];
        }
        Vector3 Way(int i) => len[i] > 1e-6f ? (p[i + 1] - p[i]) / len[i] : i > 0 ? Way(i - 1) : Vector3.UnitZ;
        for (var i = 1; i < n - 1; i++)
        {
            var r = MathF.Min(round, MathF.Min(len[i - 1], len[i]) * 0.45f);
            if (r < 1e-4f || MathF.Abs(s - at[i]) >= r) continue;
            var t = (s - (at[i] - r)) / (2 * r);
            Vector3 a = p[i] - Way(i - 1) * r, c = p[i] + Way(i) * r;
            return Vector3.Lerp(Vector3.Lerp(a, p[i], t), Vector3.Lerp(p[i], c, t), t);
        }
        if (s <= 0) return p[0] + Way(0) * s;
        for (var i = 0; i < n - 1; i++)
            if (s < at[i + 1]) return p[i] + Way(i) * (s - at[i]);
        return p[n - 1] + Way(n - 2) * (s - at[n - 1]);
    }

    /// Out of reach, not bent at all; coming closer, it points at the spot more and more; in reach, all the way.
    public static float Reach(float length, float far) => Math.Clamp((2.2f * length - far) / (0.95f * length), 0f, 1f);

    /// The eased weight one frame on.
    public static float Ease(float eased, float reach, float dt) =>
        Math.Clamp(eased + (reach > 0 ? 1 : -1) * Math.Clamp(dt, 0f, 0.1f) / EaseSeconds, 0f, 1f);

    public static float SmoothStep(float x) => x * x * (3 - 2 * x);

    /// Where a point that far along the shaft goes once what's past <paramref name="room"/> is pushed into itself.
    public static float Pushed(float s, float room, float weight) => s <= room ? s : s + (room + (s - room) * PastStop - s) * weight;

    /// A knot: the shaft before it squeezed up while it's held at the opening (S&amp;G's Knot mapping).
    public static float Knot(float s, float far, float at, float hold, float creep)
    {
        if (hold <= 0f || at <= 1e-4f) return s;
        var held = far + creep;
        var mapped = s <= at ? s * held / at : s - at + held;
        return s + (mapped - s) * hold;
    }
}

/// <summary>A knot's state between frames, for one shaft in one spot (S&amp;G's KnotHold and DpsKnot).</summary>
public sealed class KnotState
{
    /// The pop: this quick (s).
    public const float PopSeconds = 0.12f;

    /// Held, it still goes on this much of what it's pushed.
    public const float Creep = 0.25f;

    private bool started;
    public bool In;
    public float Hold;

    /// This frame's knot in the body's own space: where along the shaft, how much it's held (0..1), how far it has crept.
    public (float At, float Hold, float Creep) Step(bool enabled, float atCm, float giveCm, float far, float size, float weight, float dt)
    {
        if (!enabled || atCm <= 0.05f || weight < 0.3f)
        {
            started = false;
            Hold = 0;
            return (0f, 0f, 0f);
        }
        var at = atCm / 100f / size;
        var give = Math.Clamp(giveCm, 0.5f, 10f) / 100f / size;
        if (!started)
        {
            started = true;
            In = far < at;
        }
        if (!In && far < at - give) In = true;
        else if (In && far > at + 0.01f / size) In = false;
        Hold = !In && far < at ? 1f : MathF.Max(0f, Hold - Math.Clamp(dt, 0.001f, 0.1f) / PopSeconds);
        return (at, Hold, Math.Clamp(at - far, 0f, give) * Creep);
    }
}

/// <summary>
/// What's done to a shaft's joints after PoseKit (Customize+ and the like), as measured each frame: each joint either on its
/// own (moved and turned by a fixed amount in its own space) or carried by the one before it. The bend is worked out on
/// the joints as they'll be drawn and written so that's what gets drawn (S&amp;G's DpsAfter).
/// </summary>
public sealed class DpsAfter
{
    public readonly Vector3[] Shift;
    public readonly Quaternion[] Turn, Lean, CarriedTurn;
    public readonly float[] Grow, ErrOwn, ErrCarried;
    public readonly bool[] Carried;

    public DpsAfter(int count)
    {
        Shift = new Vector3[count];
        Turn = new Quaternion[count];
        Lean = new Quaternion[count];
        CarriedTurn = new Quaternion[count];
        Grow = new float[count];
        ErrOwn = new float[count];
        ErrCarried = new float[count];
        Carried = new bool[count];
        for (var i = 0; i < count; i++)
        {
            Turn[i] = Lean[i] = CarriedTurn[i] = Quaternion.Identity;
            Grow[i] = 1f;
        }
    }

    /// Whether it still tells where the joints are drawn (out by centimetres: not gone by).
    public bool Usable()
    {
        for (var i = 0; i < Shift.Length; i++)
        {
            var wrong = i > 0 && Carried[i] ? ErrCarried[i] : ErrOwn[i];
            if (wrong <= 0.03f && (Carried[i] || Shift[i].Length() <= 1f) && float.IsFinite(wrong)) continue;
            return false;
        }
        return true;
    }

    /// The joints as they'll be drawn, from the joints as written.
    public static void Drawn(DpsAfter? m, Vector3[] at, Quaternion[] turn, Vector3[] drawnAt, Quaternion[] drawnTurn)
    {
        for (var i = 0; i < at.Length; i++)
        {
            if (m == null)
            {
                drawnAt[i] = at[i];
                drawnTurn[i] = turn[i];
                continue;
            }
            if (i == 0 || !m.Carried[i])
            {
                drawnAt[i] = at[i] + Vector3.Transform(m.Shift[i], turn[i]);
                drawnTurn[i] = Quaternion.Normalize(turn[i] * m.Turn[i]);
                continue;
            }
            var local = Vector3.Transform(at[i] - at[i - 1], Quaternion.Inverse(turn[i - 1]));
            drawnAt[i] = drawnAt[i - 1] + Vector3.Transform(Vector3.Transform(local, m.Lean[i]) * m.Grow[i], drawnTurn[i - 1]);
            var carry = drawnTurn[i - 1] * Quaternion.Inverse(turn[i - 1]);
            drawnTurn[i] = Quaternion.Normalize(carry * turn[i] * m.CarriedTurn[i]);
        }
    }

    /// The joints to write for them to be drawn as given.
    public static void Undrawn(DpsAfter? m, Vector3[] drawnAt, Quaternion[] drawnTurn, Vector3[] at, Quaternion[] turn)
    {
        for (var i = 0; i < at.Length; i++)
        {
            if (m == null)
            {
                at[i] = drawnAt[i];
                turn[i] = drawnTurn[i];
                continue;
            }
            if (i == 0 || !m.Carried[i])
            {
                turn[i] = Quaternion.Normalize(drawnTurn[i] * Quaternion.Inverse(m.Turn[i]));
                at[i] = drawnAt[i] - Vector3.Transform(m.Shift[i], turn[i]);
                continue;
            }
            var carry = drawnTurn[i - 1] * Quaternion.Inverse(turn[i - 1]);
            turn[i] = Quaternion.Normalize(Quaternion.Inverse(carry) * drawnTurn[i] * Quaternion.Inverse(m.CarriedTurn[i]));
            var local = Vector3.Transform(drawnAt[i] - drawnAt[i - 1], Quaternion.Inverse(drawnTurn[i - 1]));
            at[i] = at[i - 1] + Vector3.Transform(Vector3.Transform(local, Quaternion.Inverse(m.Lean[i])) / MathF.Max(m.Grow[i], 0.05f), turn[i - 1]);
        }
    }

    private static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(a, b)), 0f, 1f));

    /// Learns from the joints as left and as drawn; null when nothing came after (or nothing can be learnt).
    public static DpsAfter? Measure(DpsAfter? old, Vector3[] at, Quaternion[] turn, Vector3[] drawnAt, Quaternion[] drawnTurn)
    {
        var count = at.Length;
        var any = false;
        for (var i = 0; i < count; i++)
        {
            if (!float.IsFinite(drawnAt[i].X + drawnAt[i].Y + drawnAt[i].Z) || !float.IsFinite(drawnTurn[i].W) || Vector3.Distance(drawnAt[i], at[i]) > 3f)
                return null;
            any |= Vector3.Distance(drawnAt[i], at[i]) > 0.0005f || Angle(turn[i], drawnTurn[i]) > 0.01f;
        }
        if (!any) return null;
        if (old != null && old.Shift.Length != count) old = null;
        var m = new DpsAfter(count);
        for (var i = 0; i < count; i++)
        {
            var back = Quaternion.Inverse(turn[i]);
            var shift = Vector3.Transform(drawnAt[i] - at[i], back);
            var own = Quaternion.Normalize(back * drawnTurn[i]);
            var grow = old?.Grow[i] ?? 1f;
            var lean = old?.Lean[i] ?? Quaternion.Identity;
            var carriedTurn = Quaternion.Identity;
            float errOwn = 0, errCarried = 0;
            if (i > 0)
            {
                var local = Vector3.Transform(at[i] - at[i - 1], Quaternion.Inverse(turn[i - 1]));
                var localDrawn = Vector3.Transform(drawnAt[i] - drawnAt[i - 1], Quaternion.Inverse(drawnTurn[i - 1]));
                if (local.Length() > 1e-4f && localDrawn.Length() > 1e-5f)
                {
                    grow = Math.Clamp(localDrawn.Length() / local.Length(), 0.05f, 20f);
                    lean = Bones.FromTo(local, localDrawn);
                }
                var carry = drawnTurn[i - 1] * Quaternion.Inverse(turn[i - 1]);
                carriedTurn = Quaternion.Normalize(Quaternion.Inverse(carry * turn[i]) * drawnTurn[i]);
                if (old != null)
                {
                    var span = MathF.Max(localDrawn.Length(), 0.01f);
                    errOwn = Vector3.Distance(drawnAt[i], at[i] + Vector3.Transform(old.Shift[i], turn[i])) + span * Angle(old.Turn[i], own);
                    errCarried = Vector3.Distance(drawnAt[i], drawnAt[i - 1] + Vector3.Transform(Vector3.Transform(local, old.Lean[i]) * old.Grow[i], drawnTurn[i - 1]))
                                 + span * Angle(old.CarriedTurn[i], carriedTurn);
                }
            }
            if (!float.IsFinite(shift.X + shift.Y + shift.Z) || !float.IsFinite(own.W) || !float.IsFinite(carriedTurn.W) || !float.IsFinite(lean.W) || !float.IsFinite(grow))
                return old;
            if (old != null)
            {
                static Quaternion EaseTo(Quaternion before, Quaternion measured) =>
                    Quaternion.Normalize(Quaternion.Slerp(before, Quaternion.Dot(before, measured) < 0 ? Quaternion.Negate(measured) : measured, 0.5f));
                shift = Vector3.Lerp(old.Shift[i], shift, 0.5f);
                own = EaseTo(old.Turn[i], own);
                carriedTurn = EaseTo(old.CarriedTurn[i], carriedTurn);
                lean = EaseTo(old.Lean[i], lean);
                grow = old.Grow[i] + (grow - old.Grow[i]) * 0.5f;
                m.ErrOwn[i] = old.ErrOwn[i] * 0.8f + errOwn * 0.2f;
                m.ErrCarried[i] = old.ErrCarried[i] * 0.8f + errCarried * 0.2f;
                m.Carried[i] = old.Carried[i];
                if (i > 0 && !m.Carried[i] && m.ErrCarried[i] < 0.5f * m.ErrOwn[i] - 0.0003f) m.Carried[i] = true;
                else if (m.Carried[i] && m.ErrOwn[i] < 0.5f * m.ErrCarried[i] - 0.0003f) m.Carried[i] = false;
            }
            m.Shift[i] = shift;
            m.Turn[i] = own;
            m.Grow[i] = grow;
            m.Lean[i] = lean;
            m.CarriedTurn[i] = carriedTurn;
        }
        return m;
    }
}
