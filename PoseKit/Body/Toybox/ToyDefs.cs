using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Toybox;

public enum ToyForm
{
    Single,
    Double,
    Sleeve,
    Wand,
}

/// <summary>
/// A toy by S&amp;G's numbers (toy metres, along +Z). Tip: a one-sided one's tip, each end of the double, the sleeve's
/// length. Joints: along it (the double: each way). HandAt: where the hand's little-finger edge holds a one-sided one.
/// Radius: as thick as it is in the hand. Flop: how much it sags. RigidTo: hard up to there (the wand's handle). Curl:
/// bent as it rests (radians, end to end). HeadAt, HeadRadius: the wand's head. Thick: its thickness at size 1. Cup:
/// held by its base, cupped (the base's radius). Bottom: how far its base sits below 0.
/// </summary>
public sealed record ToyDef(string Name, string Blurb, ToyForm Form, float Tip, int Joints, float HandAt, float Radius, float Flop, float RigidTo, float Curl,
    float HeadAt, float HeadRadius, Vector3 Colour, Vector3 Accent, string AccentName, float Thick = 1f, float Cup = 0f, float Bottom = 0f);

/// <summary>The Toybox's toys and rules (pure).</summary>
/// <remarks>Adapted from Slappy &amp; Grabby's ToyBox.cs (GPL-3.0, see THIRD-PARTY-NOTICES.md), numbers kept.</remarks>
public static class ToyDefs
{
    public static readonly ToyDef[] All =
    [
        new("Dildo", "one-sided", ToyForm.Single, 0.200f, 15, 0.005f, 0.0185f, 1f, 0f, 0f, 0f, 0f, new(1f, 0.30f, 0.62f), new(1f, 0.30f, 0.62f), "Base", Cup: 0.030f, Bottom: 0.018f),
        new("Double", "double-sided", ToyForm.Double, 0.180f, 7, 0f, 0.0175f, 1f, 0f, 0f, 0f, 0f, new(0.62f, 0.45f, 0.95f), new(0.62f, 0.45f, 0.95f), "Heads"),
        new("Tentacle", "one-sided, suckers", ToyForm.Single, 0.300f, 15, 0.005f, 0.026f, 1.6f, 0f, 0.75f, 0f, 0f, new(0.10f, 0.72f, 0.58f), new(0.80f, 0.95f, 0.35f), "Suckers", Cup: 0.040f, Bottom: 0.022f),
        new("Flared", "one-sided, sheath", ToyForm.Single, 0.270f, 15, 0.02f, 0.024f, 0.8f, 0f, 0f, 0f, 0f, new(0.70f, 0.22f, 0.25f), new(0.06f, 0.06f, 0.07f), "Sheath", Cup: 0.036f),
        new("Sleeve", "goes over a shaft", ToyForm.Sleeve, 0.130f, 15, 0f, 0.032f, 0f, 0f, 0f, 0f, 0f, new(0.55f, 0.78f, 0.98f), new(1f, 0.55f, 0.72f), "Inside", Thick: 0.65f),
        new("Wand", "vibrates", ToyForm.Wand, 0.277f, 15, 0.05f, 0.016f, 0f, 0.277f, 0f, 0.253f, 0.0226f, new(0.86f, 0.60f, 0.53f), new(0.95f, 0.76f, 0.74f), "Head"),
    ];

    public static readonly string[] HandNames = ["Left hand", "Right hand"];
    public static readonly string[] PatternNames = ["Smooth", "Thrust", "Pound", "Tease", "Grind", "Build up", "Random"];
    public static readonly string[] PatternTips =
    [
        "Even strokes, in and out.", "In quick, out slow.", "In hard, held deep a beat, out.", "Three shallow, then one all the way.",
        "Kept deep, short strokes.", "Faster and deeper over a dozen strokes, then again.", "Each stroke its own depth and pace.",
    ];

    /// A spot that's a shaft (the sleeve's).
    public const int SpotShaft = 9;
    /// A spot this near the tip is gone for; this far, let go of.
    public const float Near = 0.45f, LetGo = 0.9f;
    /// The sleeve's channel at its tightest (toy metres), and where the wand starts to buzz.
    public const float SleeveInner = 0.0132f, WandNeck = 0.216f;
    /// Into a spot: curved at most this much, the hand at most this far round from in front, the toy leaving the hand
    /// at most this far off the way to the spot.
    public const float ArcMost = 110f * MathF.PI / 180f, ApproachMost = 75f * MathF.PI / 180f, LeaveMost = 80f * MathF.PI / 180f;
    /// How floppy they all are.
    public const float Flop = 2f;
    /// The wand: how far past its head's edge each part still feels it (metres, a body's size), and a ball's size.
    public const float WandPussy = 0.12f, WandShaft = 0.03f, WandBreast = 0.05f, WandBalls = 0.035f, WandBall = 0.022f;

    public static bool GoesIn(ToyDef def, int spot) => def.Form switch
    {
        ToyForm.Sleeve => spot == SpotShaft,
        ToyForm.Wand => false,
        _ => spot is >= 0 and <= 2,
    };

    /// Where along a toy the middle of the hand holds it.
    public static float HandZ(ToyDef def, float halfHand, float length) => def.Form switch
    {
        ToyForm.Double => 0f,
        ToyForm.Sleeve => def.Tip / 2,
        _ => def.Cup > 0f ? 0f : def.HandAt + halfHand / length,
    };

    /// A way turned toward another till it's no more than this far off it (radians).
    public static Vector3 TurnWithin(Vector3 way, Vector3 toward, float most)
    {
        var off = MathF.Acos(Math.Clamp(Vector3.Dot(way, toward), -1f, 1f));
        if (off <= most) return way;
        if (most < 1e-3f) return toward;
        var round = Vector3.Cross(toward, way);
        if (round.LengthSquared() < 1e-8f) round = Vector3.Cross(toward, MathF.Abs(toward.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        return Safe(Vector3.Transform(toward, Quaternion.CreateFromAxisAngle(Vector3.Normalize(round), most)), toward);
    }

    /// The curve into a spot: how long it is against the straight line between its ends.
    public static float CurveRatio(Vector3 leave, Vector3 arrive, Vector3 apart)
    {
        Vector3 p1 = leave * 0.4f, p2 = apart - arrive * 0.4f, was = Vector3.Zero;
        var length = 0f;
        for (var k = 1; k <= 24; k++)
        {
            float t = k / 24f, u = 1 - t;
            var at = p1 * (3 * u * u * t) + p2 * (3 * u * t * t) + apart * (t * t * t);
            length += Vector3.Distance(at, was);
            was = at;
        }
        return MathF.Max(length, 1f);
    }

    /// A stroke pattern: how far in now (0 the shallow end, 1 the deep end) and how fast strokes go here. Every stroke
    /// (each whole number of the phase) starts and ends where the one before left off.
    public static float Stroke(int pattern, double phase, out float pace)
    {
        var n = (long)Math.Floor(phase);
        var t = (float)(phase - n);
        static float Ease(float u) => 0.5f - 0.5f * MathF.Cos(Math.Clamp(u, 0f, 1f) * MathF.PI);
        var wave = 0.5f - 0.5f * MathF.Cos(t * MathF.PI * 2);
        pace = 1f;
        switch (pattern)
        {
            case 1: return t < 0.3f ? Ease(t / 0.3f) : 1f - Ease((t - 0.3f) / 0.7f);
            case 2:
                pace = 1.25f;
                return t < 0.22f ? (t / 0.22f) * (t / 0.22f) : t < 0.42f ? 1f : t < 0.78f ? 1f - Ease((t - 0.42f) / 0.36f) : 0f;
            case 3: return n % 4 == 3 ? wave : wave * 0.3f;
            case 4:
                pace = 1.4f;
                return 0.7f + 0.3f * wave;
            case 5:
            {
                var build = ((n % 12 + 12) % 12 + t) / 12f;
                pace = 0.6f + 1.2f * build;
                return wave * (0.35f + 0.65f * build);
            }
            case 6:
            {
                var hash = (uint)(n * 2654435761L) ^ 0x9E3779B9u;
                hash ^= hash >> 15;
                hash *= 0x2C1B3C6Du;
                hash ^= hash >> 12;
                pace = 0.7f + 0.7f * ((hash & 0xFFFF) / 65535f);
                return wave * (0.4f + 0.6f * ((hash >> 16) / 65535f));
            }
            default: return wave;
        }
    }

    /// How thick a toy is drawn at a point along it (toy metres; PoseKit's own drawing of each kind from its numbers).
    public static float Profile(ToyDef def, float z)
    {
        var u = Math.Clamp(z / def.Tip, 0f, 1f);
        float Round(float from) => MathF.Sqrt(MathF.Max(0f, 1f - MathF.Pow(Math.Clamp((u - from) / (1f - from), 0f, 1f), 2.4f)));
        switch (def.Form)
        {
            case ToyForm.Sleeve:
                return def.Radius * (0.94f + 0.06f * MathF.Cos(u * MathF.PI * 10f));
            case ToyForm.Wand:
                if (z >= WandNeck) return Math.Clamp(def.HeadRadius * MathF.Sqrt(MathF.Max(0.08f, 1f - MathF.Pow((z - def.HeadAt) / (def.Tip - WandNeck) * 1.9f, 2f))), 0.006f, def.HeadRadius);
                return z > WandNeck - 0.02f ? 0.009f : def.Radius * (0.92f + 0.08f * MathF.Cos(u * 9f));
            case ToyForm.Double:
                return def.Radius * (0.9f + 0.12f * MathF.Sin(u * MathF.PI * 0.9f)) * Round(0.86f);
        }
        if (def.Name == "Tentacle") return def.Radius * (1f - 0.72f * u) * (1f + 0.07f * MathF.Sin(u * 40f)) * MathF.Max(Round(0.95f), 0.3f);
        if (def.Name == "Flared")
        {
            // A sheath at the base, a medial ring, a flared head.
            var sheath = u < 0.16f ? 1.22f : 1f;
            var ring = 1f + 0.16f * MathF.Exp(-MathF.Pow((u - 0.5f) / 0.03f, 2f));
            var flare = 1f + 0.3f * Bones.SmoothStep(Math.Clamp((u - 0.82f) / 0.14f, 0f, 1f));
            return def.Radius * 0.82f * sheath * ring * flare * Round(0.97f);
        }
        // The dildo: a shaft with a head a little wider, rounded off.
        var head = 1f + 0.14f * MathF.Exp(-MathF.Pow((u - 0.86f) / 0.07f, 2f));
        return def.Radius * 0.92f * head * Round(0.9f);
    }

    internal static Vector3 Safe(Vector3 v, Vector3 fallback) => v.LengthSquared() > 1e-10f ? Vector3.Normalize(v) : fallback;
}

/// <summary>A toy's shape as it goes (pure, world space): sagging out of the hand, curved into a spot, laid on a line.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby's ToyBox.cs (ToyBend, ArcToyInto, LineAt; GPL-3.0).</remarks>
public static class ToyShape
{
    private static Vector3 Safe(Vector3 v, Vector3 fallback) => ToyDefs.Safe(v, fallback);

    /// <summary>
    /// A toy bent as a shaft bends: past where it's held it curves smoothly toward its free end, a weight on a firm
    /// spring that lags as the hand moves, wobbles once or twice and settles, sagging a little (about 1.5 cm at the end of
    /// 20 cm held flat; more the further it sticks out). Each joint keeps its length from the one before.
    /// </summary>
    public static void Bend(Vector3[] rigid, float[] zs, bool[] pinned, Vector3[] bent, ref Vector3 tip, ref Vector3 speed, ref Vector3 targetWas, float flop, float dt)
    {
        var n = rigid.Length;
        Array.Copy(rigid, bent, n);
        var hi = Array.LastIndexOf(pinned, true);
        var target = rigid[n - 1];
        var free = 0f;
        for (var i = Math.Max(hi, 0) + 1; i < n; i++) free += Vector3.Distance(rigid[i], rigid[i - 1]);
        if (hi < 0 || hi >= n - 1 || flop < 0.02f || free < 0.01f)
        {
            tip = target;
            speed = Vector3.Zero;
            targetWas = target;
            return;
        }
        if (!float.IsFinite(tip.X + tip.Y + tip.Z) || dt <= 0f || Vector3.Distance(tip, target) > 0.5f)
        {
            tip = target;
            speed = Vector3.Zero;
            targetWas = target;
        }
        var sag = MathF.Max(0.015f * flop * (free / 0.2f) * (free / 0.2f), 0.0005f);
        var k = MathF.Min(9.81f / sag, 20000f);
        var damp = 2f * 0.6f * MathF.Sqrt(k);
        var targetSpeed = dt > 0f ? (target - targetWas) / dt : Vector3.Zero;
        targetWas = target;
        var gravity = new Vector3(0, -9.81f, 0);
        var steps = Math.Clamp((int)MathF.Ceiling(dt * 240f), 1, 8);
        var h = dt / steps;
        for (var step = 0; step < steps; step++)
        {
            speed += ((target - tip) * k + (targetSpeed - speed) * damp + gravity) * h;
            tip += speed * h;
        }
        // Only across the toy does it bend it, at most a third of what sticks out.
        var axisEnd = Safe(rigid[n - 1] - rigid[hi], Vector3.UnitZ);
        var off = tip - target;
        off -= axisEnd * Vector3.Dot(off, axisEnd);
        if (off.Length() > free * 0.35f) off = Vector3.Normalize(off) * free * 0.35f;
        var zEnd = zs[n - 1] - zs[hi];
        for (var i = hi + 1; i < n; i++)
        {
            var u = Math.Clamp((zs[i] - zs[hi]) / zEnd, 0f, 1f);
            bent[i] = rigid[i] + off * (u * u * (3 - u) * 0.5f);
        }
        for (var i = hi + 1; i < n; i++) bent[i] = bent[i - 1] + Safe(bent[i] - bent[i - 1], rigid[i] - rigid[i - 1]) * Vector3.Distance(rigid[i], rigid[i - 1]);
        for (var i = 0; i < n; i++)
            if (!float.IsFinite(bent[i].X + bent[i].Y + bent[i].Z))
            {
                Array.Copy(rigid, bent, n);
                tip = target;
                speed = Vector3.Zero;
                return;
            }
    }

    /// <summary>
    /// One end of a toy curved into a spot: from joint <paramref name="first"/> (the part in the hand stays as it is),
    /// the way it leaves the hand, an arc to the spot that ends along its way in, then on inside by the point between and
    /// the point inside (rounded, as a body's shaft goes). Blended in as it nears. False if it's nowhere near.
    /// </summary>
    public static bool ArcInto(Vector3[] points, Quaternion[] turns, ref Vector3 tipAt, int first, Vector3 entry, Vector3 way, Vector3 midAt, Vector3 insideAt,
        float wantInside, out float far, out float length, out float weight)
    {
        var count = points.Length;
        var along = new float[count + 1];
        var dirs = new Vector3[count];
        for (var i = first; i < count; i++)
        {
            var next = i < count - 1 ? points[i + 1] : tipAt;
            along[i + 1] = along[i] + Vector3.Distance(next, points[i]);
            dirs[i] = Safe(next - points[i], Vector3.UnitZ);
        }
        length = along[count] - along[first];
        var start = points[first];
        far = Vector3.Distance(entry, start);
        weight = 0f;
        if (length <= 0.01f || far <= 1e-4f || !float.IsFinite(far)) return false;
        weight = Bones.SmoothStep(Math.Clamp((2.2f * length - far) / (0.95f * length), 0f, 1f));
        if (weight <= 0.001f) return true;
        // The arc: a curve leaving along the toy, arriving along the way in, its length measured as it goes.
        way = Safe(way, Safe(entry - start, Vector3.UnitZ));
        var leave = dirs[first];
        var handle = far * 0.4f;
        const int n = 32;
        var curve = new Vector3[n + 1];
        var curveAt = new float[n + 1];
        // Bowed out to one side if the hand is nearer than the depth wants: it can't reach back, so the toy bends out
        // between rather than going in deeper.
        var chordWay = Safe(entry - start, way);
        var bowWay = leave - chordWay * Vector3.Dot(leave, chordWay);
        if (bowWay.LengthSquared() < 0.04f) bowWay = Vector3.Cross(chordWay, MathF.Abs(chordWay.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        bowWay = Safe(bowWay, Vector3.UnitY);
        float Build(float bow)
        {
            Vector3 p1 = start + leave * handle + bowWay * bow, p2 = entry - way * handle + bowWay * bow;
            for (var k = 0; k <= n; k++)
            {
                float t = k / (float)n, u = 1 - t;
                curve[k] = start * (u * u * u) + p1 * (3 * u * u * t) + p2 * (3 * u * t * t) + entry * (t * t * t);
                curveAt[k] = k > 0 ? curveAt[k - 1] + Vector3.Distance(curve[k], curve[k - 1]) : 0f;
            }
            return curveAt[n];
        }
        var arc = Build(0f);
        var wantOutside = float.IsFinite(wantInside) ? length - wantInside : arc;
        if (wantOutside > arc + 0.003f)
        {
            float lo = 0f, hi = far * 1.5f;
            if (Build(hi) <= wantOutside) lo = hi;
            else
                for (var k = 0; k < 10; k++)
                {
                    var mid = 0.5f * (lo + hi);
                    if (Build(mid) < wantOutside) lo = mid;
                    else hi = mid;
                }
            arc = Build(lo);
        }
        far = arc;
        Vector3[] inside = [entry, midAt, insideAt];
        var round = MathF.Max(length * 0.15f, 0.01f);
        Vector3 Path(float s)
        {
            if (s >= arc) return DpsMath.Path(inside, round, s - arc);
            var k = 1;
            while (k < n && curveAt[k] < s) k++;
            var span = curveAt[k] - curveAt[k - 1];
            return Vector3.Lerp(curve[k - 1], curve[k], span > 1e-7f ? (s - curveAt[k - 1]) / span : 0f);
        }
        for (var i = first + 1; i <= count; i++)
        {
            var want = Path(along[i] - along[first]);
            if (i < count) points[i] = Vector3.Lerp(points[i], want, weight);
            else tipAt = Vector3.Lerp(tipAt, want, weight);
        }
        for (var i = first; i < count; i++)
        {
            var s = along[i] - along[first];
            var tangent = Safe(Path(s + 0.004f) - Path(s), dirs[i]);
            var turned = Quaternion.Normalize(Bones.FromTo(dirs[i], tangent) * turns[i]);
            turns[i] = Quaternion.Normalize(Quaternion.Slerp(turns[i], turned, weight));
        }
        return true;
    }

    public static float LineLength(IReadOnlyList<Vector3> line)
    {
        var total = 0f;
        for (var i = 1; i < line.Count; i++) total += Vector3.Distance(line[i], line[i - 1]);
        return total;
    }

    /// The point this far along a line and its way there; before its start or past its end, on along its first or last bit.
    public static void LineAt(IReadOnlyList<Vector3> line, float s, out Vector3 at, out Vector3 way)
    {
        if (s <= 0f)
        {
            way = Safe(line[1] - line[0], Vector3.UnitZ);
            at = line[0] + way * s;
            return;
        }
        for (var i = 1; i < line.Count; i++)
        {
            var piece = Vector3.Distance(line[i], line[i - 1]);
            if (s <= piece || i == line.Count - 1)
            {
                way = Safe(line[i] - line[i - 1], Vector3.UnitZ);
                at = line[i - 1] + way * s;
                return;
            }
            s -= piece;
        }
        way = Vector3.UnitZ;
        at = line[^1];
    }

    public static float ToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var t = ab.LengthSquared() > 1e-12f ? Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f) : 0f;
        return Vector3.Distance(p, a + ab * t);
    }
}
