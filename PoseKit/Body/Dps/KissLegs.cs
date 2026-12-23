using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// One way of standing or kneeling to reach a spot (S&amp;G's KissLegs), worked out flat, side on, at the body's size 1.
/// Lengths are of the body's unit; <see cref="Drop"/> below 0 is up on tiptoes by that much.
/// </summary>
public struct KissLegs
{
    public bool Ok, Kneel;
    public float Step, Lean, Drop, Sit, KneeZ, Hinge, Miss;
    /// Licking: each knee this far out to its side (size 1); 0 as ever.
    public float Spread;
    /// Down by hand past sat on the heels: folded forward over the knees (radians at the hips).
    public float Bow;
    /// Down by hand: the hips straight down over where they stand (squatting, not moved back as a kiss's bent knees have
    /// them); on the knees, the knees put forward of them as far as that takes.
    public bool Straight;
    /// Down by hand, on the knees: how far from as low as the deepest squat had them to sat on the heels, 0..1.
    public float KneelT;
    /// Down by hand, on the knees, risen: the hips as high as a squat at this level of the wheel (0: not).
    public float Rise;
    /// How hard it is on the body: the least of the ways tried.
    public float Cost;
    /// What it was worked out for.
    public Vector2 Spot;
    /// Which way the body's turned for it.
    public float Yaw;
}

/// <summary>The body side on at rest, size 1 (x forward, y up): the hips, a leg, and up the back to the lips.</summary>
public struct KissSide
{
    public Vector2 Hara, Hip, Knee, Ankle;
    /// Up the back: hips' joint, lower back, upper back, neck, head, lips.
    public Vector2 S0, S1, S2, S3, S4;
    public float Thigh, Shin;
    /// How far to its side the hip's joint is.
    public float Aside;
}

/// <summary>
/// Slappy &amp; Grabby's "kneeling to kiss" simulation (KissLegs.cs), the pure part: how the body gets its lips (or, for a
/// hand, its shoulder) to a spot too low or too far for a lean. Standing (knees bent, up on tiptoes) or on both knees
/// (slid forward, from leant a little forward to sat back on the heels), the cheaper that reaches taken. Licking has its
/// own shape (the back bowed, the neck and head bent back) and spreads the knees.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md), constants unchanged.</remarks>
public static class KissSolve
{
    /// A knee and an ankle joint above the floor they rest on (body unit).
    public const float KneeUp = 0.055f, AnkleUp = 0.045f;

    /// How far each of the lean chain's joints may bend standing, kneeling and back (degrees; S&amp;G's KissStandMost,
    /// KissKneelMost, KissBackMost).
    public static readonly float[] StandMost = [38f, 26f, 26f, 34f, 30f], KneelMost = [95f, 30f, 30f, 38f, 34f], BackMost = [12f, 6f, 6f, 20f, 25f];

    /// The sits tried on the knees (degrees), and licking's finer ones low on the heels.
    public static readonly float[] Sits = [-12f, 0f, 12f, 24f, 36f, 48f, 58f, 68f];
    public static readonly float[] LickSits = [50f, 52f, 54f, 56f];

    /// Licking: each knee this far out (57 cm apart on a Midlander woman), slid in at most this far past the lips and this
    /// far from where they stand.
    public const float LickSpread = 0.27f, LickKneePast = 0.11f, LickKneeFar = 0.7f;

    /// The lick's shape (degrees, each joint against the one below): the back's three joints, the neck and the head bent
    /// back; and how far the reach may move each joint of the back off that shape.
    public static readonly float[] LickBow = [14f, -16f, 19f];
    public const float LickNeck = 16f, LickHead = 46f;
    public static readonly float[] LickSlack = [25f, 5f, 5f];

    /// Heels off the floor: the body that much higher at size 1.
    public const float Tiptoe = 0.055f;

    /// How far apart the sits first tried are (degrees).
    public const float SitStep = 12f;

    /// Past 1: folded forward, sat on the heels (S&amp;G's CrouchMost).
    public const float CrouchMost = 1.6f;

    /// Folded forward by hand at most this far at the hips (S&amp;G's CrouchBowMost).
    public const float CrouchBowMost = 80f * MathF.PI / 180f;

    /// A positive angle: forward and down.
    public static Vector2 Pitch(float angle, Vector2 v)
    {
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return new Vector2(c * v.X + s * v.Y, -s * v.X + c * v.Y);
    }

    public static float Wrap(float a) => a - MathF.Tau * MathF.Floor((a + MathF.PI) / MathF.Tau);

    public static void SideBody(in KissSide b, Vector2 hips, ReadOnlySpan<float> ang, Span<Vector2> p, out float total)
    {
        p[0] = hips;
        total = ang[0]; p[1] = p[0] + Pitch(total, b.S0);
        total += ang[1]; p[2] = p[1] + Pitch(total, b.S1);
        total += ang[2]; p[3] = p[2] + Pitch(total, b.S2);
        total += ang[3]; p[4] = p[3] + Pitch(total, b.S3);
        total += ang[4]; p[5] = p[4] + Pitch(total, b.S4);
    }

    /// The lean side on (as KissLean does it in the round): each joint a share of the way, the head turned to face the
    /// skin, the rest putting the lips back. Returns how far short the lips end up.
    public static float SideReach(in KissSide b, Vector2 hips, Vector2 target, Vector2 facing, float[] most, Span<float> ang, out Vector2 headAt, out Vector2 lipsAt)
    {
        Span<Vector2> p = stackalloc Vector2[6];
        const float deg = MathF.PI / 180f;
        for (var j = 0; j < 5; j++) ang[j] = 0f;
        float total;
        for (var pass = 0; pass < 8; pass++)
            for (var j = 0; j < 5; j++)
            {
                SideBody(b, hips, ang, p, out total);
                Vector2 a = p[5] - p[j], c = target - p[j];
                if (a.LengthSquared() < 1e-10f || c.LengthSquared() < 1e-10f) continue;
                var d = Wrap(MathF.Atan2(a.Y, a.X) - MathF.Atan2(c.Y, c.X));
                ang[j] = Math.Clamp(ang[j] + d * (pass < 7 ? 0.4f : 1f), -BackMost[j] * deg, most[j] * deg);
            }
        if (facing != Vector2.Zero)
        {
            SideBody(b, hips, ang, p, out total);
            var looks = Pitch(total, Vector2.UnitX);
            var turn = Wrap(MathF.Atan2(looks.Y, looks.X) - MathF.Atan2(-facing.Y, -facing.X));
            ang[4] = Math.Clamp(ang[4] + Math.Clamp(turn, -40f * deg, 40f * deg), -BackMost[4] * deg, (most[4] + 25f) * deg);
            for (var pass = 0; pass < 6; pass++)
                for (var j = 0; j < 4; j++)
                {
                    SideBody(b, hips, ang, p, out total);
                    Vector2 a = p[5] - p[j], c = target - p[j];
                    if (a.LengthSquared() < 1e-10f || c.LengthSquared() < 1e-10f) continue;
                    var d = Wrap(MathF.Atan2(a.Y, a.X) - MathF.Atan2(c.Y, c.X));
                    ang[j] = Math.Clamp(ang[j] + d * (pass < 5 ? 0.5f : 1f), -BackMost[j] * deg, (most[j] + 8f) * deg);
                }
        }
        SideBody(b, hips, ang, p, out total);
        headAt = p[4];
        lipsAt = p[5];
        return Vector2.Distance(p[5], target);
    }

    /// For a hand: the back bent only as far as brings the shoulder (the chain's end here) within reach of the spot - the
    /// hips' hinge and the back's two joints; within reach already: not at all. Returns how far out of reach it's left.
    public static float SideReachHand(in KissSide b, Vector2 hips, Vector2 target, float within, float[] most, Span<float> ang)
    {
        Span<Vector2> p = stackalloc Vector2[6];
        const float deg = MathF.PI / 180f;
        for (var j = 0; j < 5; j++) ang[j] = 0f;
        for (var pass = 0; pass < 10; pass++)
            for (var j = 0; j < 3; j++)
            {
                SideBody(b, hips, ang, p, out _);
                var far = Vector2.Distance(p[5], target);
                if (far <= within)
                {
                    pass = 10;
                    break;
                }
                var want = target + (p[5] - target) / far * within;
                Vector2 a = p[5] - p[j], c = want - p[j];
                if (a.LengthSquared() < 1e-10f || c.LengthSquared() < 1e-10f) continue;
                var d = Wrap(MathF.Atan2(a.Y, a.X) - MathF.Atan2(c.Y, c.X));
                ang[j] = Math.Clamp(ang[j] + d * (pass < 9 ? 0.4f : 1f), -BackMost[j] * deg, most[j] * deg);
            }
        SideBody(b, hips, ang, p, out _);
        return MathF.Max(0f, Vector2.Distance(p[5], target) - within);
    }

    public static float SideBowed(ReadOnlySpan<float> ang, float[] most, out float sum)
    {
        const float deg = MathF.PI / 180f;
        var cost = 0f;
        sum = 0f;
        for (var j = 0; j < 3; j++)
        {
            var part = MathF.Max(ang[j], 0f) / (most[j] * deg);
            cost += part * part;
            sum += ang[j];
        }
        return cost;
    }

    /// The lick's shape side on (positive: forward and down; the neck and the head back).
    public static float SideLickShape(int j) => j < 3 ? LickBow[j] : j == 3 ? -LickNeck : -LickHead;

    /// Licking: the body in the lick's shape, the back alone reaching (each joint at most the slack off its shape, the
    /// bottom first, the face kept up). Returns how far short the lips end up.
    public static float SideReachLick(in KissSide b, Vector2 hips, Vector2 target, Span<float> ang, out Vector2 headAt, out Vector2 lipsAt)
    {
        Span<Vector2> p = stackalloc Vector2[6];
        const float deg = MathF.PI / 180f;
        for (var j = 0; j < 5; j++) ang[j] = SideLickShape(j) * deg;
        for (var pass = 0; pass < 8; pass++)
            for (var j = 0; j < (pass < 4 ? 1 : 3); j++)
            {
                SideBody(b, hips, ang, p, out _);
                Vector2 a = p[5] - p[j], c = target - p[j];
                if (a.LengthSquared() < 1e-10f || c.LengthSquared() < 1e-10f) continue;
                var d = Wrap(MathF.Atan2(a.Y, a.X) - MathF.Atan2(c.Y, c.X));
                var shape = SideLickShape(j) * deg;
                ang[j] = Math.Clamp(ang[j] + d * (pass is 3 or 7 ? 1f : 0.5f), shape - LickSlack[j] * deg, shape + LickSlack[j] * deg);
            }
        SideBody(b, hips, ang, p, out _);
        headAt = p[4];
        lipsAt = p[5];
        return Vector2.Distance(p[5], target);
    }

    /// Licking: how far the back's been moved off the lick's shape.
    public static float SideLickStrain(ReadOnlySpan<float> ang)
    {
        const float deg = MathF.PI / 180f;
        var sum = 0f;
        for (var j = 0; j < 3; j++)
        {
            var part = (ang[j] - SideLickShape(j) * deg) / (LickSlack[j] * deg);
            sum += part * part;
        }
        return sum;
    }

    public static float SideStrain(ReadOnlySpan<float> ang, float[] most)
    {
        const float deg = MathF.PI / 180f;
        var sum = 0f;
        for (var j = 0; j < 5; j++)
        {
            var part = ang[j] >= 0 ? ang[j] / (most[j] * deg) : -ang[j] / (BackMost[j] * deg);
            sum += part * part;
        }
        return sum;
    }

    /// Standing: where the hips' joint goes (and the knee, for what's in its way).
    public static Vector2 SideStanding(in KissSide b, float drop, float lean, float step, out Vector2 knee, bool straight = false)
    {
        var ankle = b.Ankle + new Vector2(step, 0f);
        var hip = ankle + Pitch(lean, b.Hip - b.Ankle) - new Vector2(straight ? 0f : 0.3f * drop, drop);
        // Squatting straight down, deep: the feet flat, the shins tipped forward no further than an ankle bends; past that
        // the hips go back as far as it takes. Straight down all the way, the shins ended up flat and the heels came up.
        if (straight && b.Thigh > 0.05f && b.Shin > 0.05f)
        {
            var kneeMost = ankle + b.Shin * new Vector2(MathF.Sin(SquatShinMost), MathF.Cos(SquatShinMost));
            var dy = hip.Y - kneeMost.Y;
            if (MathF.Abs(dy) < b.Thigh) hip.X = MathF.Min(hip.X, kneeMost.X - MathF.Sqrt(b.Thigh * b.Thigh - dy * dy));
        }
        var far = MathF.Min(Vector2.Distance(hip, ankle), b.Thigh + b.Shin - 1e-4f);
        var bend = MathF.Acos(Math.Clamp((b.Thigh * b.Thigh + far * far - b.Shin * b.Shin) / (2 * b.Thigh * far), -1f, 1f));
        knee = hip + b.Thigh * Pitch(-bend, (ankle - hip) / MathF.Max(far, 1e-4f));
        return hip - (b.Hip - b.Hara);
    }

    /// The knees spread wide: side on, the thigh's that much shorter.
    public static float SideThigh(in KissSide b, float spread) =>
        spread > b.Aside ? MathF.Sqrt(MathF.Max(b.Thigh * b.Thigh - (spread - b.Aside) * (spread - b.Aside), 0.0001f)) : b.Thigh;

    public static Vector2 SideKneeling(in KissSide b, float kneeZ, float sit, float spread = 0f) =>
        new Vector2(kneeZ, KneeUp) + SideThigh(b, spread) * new Vector2(-MathF.Sin(sit), MathF.Cos(sit)) - (b.Hip - b.Hara);

    /// The legs for a spot (side on, size 1): standing if that's the easier, else on the knees. <paramref name="stop"/>:
    /// how far forward bent knees may come; <paramref name="within"/> over 0: for a hand, the shoulder within that far.
    public static KissLegs SideSolve(in KissSide b, Vector2 target, Vector2 facing, float stop, float within = 0f, bool tiptoe = false, bool bend = true, bool lick = false)
    {
        var hand = within > 0f;
        const float deg = MathF.PI / 180f;
        Span<float> ang = stackalloc float[5];
        var best = new KissLegs { Spot = target };
        var least = float.MaxValue;
        lick &= !hand;
        // Up and down only: nobody's slid forward or back to a spot (not stepped in, not leant from the ankles).
        for (var step = 0f; step <= 0.001f; step += 0.1f)
        {
            for (var lean = 0f; lean <= 0.01f; lean += 5f)
                for (var d = bend && tiptoe && !hand ? -2 : 0; d < (bend ? 5 : 1); d++)
                {
                    // Below 0: up on tiptoes, dearer than a bent knee by the height.
                    var drop = d switch { -2 => -Tiptoe, -1 => -Tiptoe * 0.5f, 0 => 0f, 1 => 0.06f, 2 => 0.12f, 3 => 0.2f, _ => 0.28f };
                    var hips = SideStanding(b, drop, lean * deg, step, out var knee);
                    var over = Vector2.Zero;
                    var miss = hand ? SideReachHand(b, hips, target, within, StandMost, ang)
                        : lick ? SideReachLick(b, hips, target, ang, out over, out _)
                        : SideReach(b, hips, target, facing, StandMost, ang, out _, out _);
                    var cost = (hand ? SideBowed(ang, StandMost, out _) : lick ? SideLickStrain(ang) : SideStrain(ang, StandMost))
                               + (drop < 0f ? -6f * drop : 3.5f * drop) + 0.5f * (lean / 10f) * (lean / 10f) + 0.5f * (step / 0.3f) * (step / 0.3f) + 40f * miss
                               + 30f * MathF.Max(0f, knee.X - (stop - 0.10f))
                               + (lick && over.Y > target.Y ? 5f : 0f);
                    if (cost < least)
                    {
                        least = cost;
                        best = new KissLegs { Ok = true, Kneel = false, Step = step, Lean = lean * deg, Drop = drop, Hinge = ang[0], Miss = miss, Spot = target };
                    }
                }
        }
        // Licking: the knees spread wide and slid in too, as far as puts the lick's own shape on the spot.
        var baseKneeZ = MathF.Min(0.12f, MathF.Max(stop, 0f));
        Span<Vector2> shaped = stackalloc Vector2[6];
        if (lick)
        {
            for (var j = 0; j < 5; j++) ang[j] = SideLickShape(j) * deg;
            SideBody(b, Vector2.Zero, ang, shaped, out _);
        }
        var spread = lick ? LickSpread : 0f;
        var thighSide = SideThigh(b, spread);
        // Licking: sat back as far as puts the lick's shape at the spot's height too, tried along with the rest.
        var heights = (target.Y - shaped[5].Y - KneeUp + (b.Hip - b.Hara).Y) / thighSide;
        var exactSit = lick && heights > -1f && heights < 1f ? MathF.Acos(heights) / deg : float.NaN;
        var lickSits = lick ? LickSits.Length : 0;
        for (var si = 0; si <= Sits.Length + lickSits; si++)
            for (var k = 0; k < (!bend ? 0 : lick ? 2 : 1); k++)
            {
                var sitDeg = si < Sits.Length ? Sits[si] : si < Sits.Length + lickSits ? LickSits[si - Sits.Length] : exactSit;
                if (!(sitDeg >= Sits[0] && sitDeg <= Sits[^1])) break;
                var sit = sitDeg * deg;
                var kneeZ = k == 0 ? baseKneeZ
                    : Math.Clamp(target.X - shaped[5].X + thighSide * MathF.Sin(sit) + (b.Hip - b.Hara).X, 0f, MathF.Max(MathF.Min(LickKneeFar, target.X + LickKneePast), 0f));
                if (k > 0 && MathF.Abs(kneeZ - baseKneeZ) < 0.01f) continue;
                if (hand)
                {
                    // Getting down on the knees for a grab: a bow's the easier, till it's a deep one.
                    var short_ = SideReachHand(b, SideKneeling(b, kneeZ, sit, spread), target, within, KneelMost, ang);
                    var price = 1.6f + SideBowed(ang, KneelMost, out var bowed) + 0.5f * (sitDeg / 68f) * (sitDeg / 68f) + 0.6f * MathF.Max(0f, kneeZ - 0.15f) + 40f * short_
                                + 1.5f * MathF.Max(0f, bowed - 55f * deg) / (30f * deg);
                    if (price < least)
                    {
                        least = price;
                        best = new KissLegs { Ok = true, Kneel = true, Sit = sit, KneeZ = kneeZ, Hinge = ang[0], Miss = short_, Spot = target };
                    }
                    continue;
                }
                var cost = SideKneelCost(b, target, facing, sitDeg, kneeZ, spread, lick, ang, out var miss);
                // A lick's hips aren't tipped by the legs: its shape has the bottom of the back's bow.
                if (cost < least)
                {
                    least = cost;
                    best = new KissLegs { Ok = true, Kneel = true, Sit = sit, KneeZ = kneeZ, Hinge = lick ? 0f : ang[0], Miss = miss, Spot = target, Spread = spread };
                }
            }
        // On the knees: sat back as far as is least dear to a fraction of a degree (golden-section search either side of
        // the best tried), so near-equal sits don't flip the hips 2-3 cm from one go to the next.
        if (best.Ok && best.Kneel && !hand && !lick && bend)
        {
            var kneeZ = best.KneeZ;
            var bestDeg = best.Sit / deg;
            float low = MathF.Max(bestDeg - SitStep, Sits[0]), high = MathF.Min(bestDeg + SitStep, Sits[^1]);
            const float golden = 0.618034f;
            float x1 = high - golden * (high - low), x2 = low + golden * (high - low);
            float Try(float sitDeg, Span<float> angles, ref float least, ref KissLegs best, in KissSide body)
            {
                var cost = SideKneelCost(body, target, facing, sitDeg, kneeZ, 0f, false, angles, out var miss);
                if (cost < least)
                {
                    least = cost;
                    best = new KissLegs { Ok = true, Kneel = true, Sit = sitDeg * deg, KneeZ = kneeZ, Hinge = angles[0], Miss = miss, Spot = target };
                }
                return cost;
            }
            float f1 = Try(x1, ang, ref least, ref best, b), f2 = Try(x2, ang, ref least, ref best, b);
            for (var pass = 0; pass < 10; pass++)
            {
                if (f1 <= f2)
                {
                    high = x2; x2 = x1; f2 = f1; x1 = high - golden * (high - low);
                    f1 = Try(x1, ang, ref least, ref best, b);
                }
                else
                {
                    low = x1; x1 = x2; f1 = f2; x2 = low + golden * (high - low);
                    f2 = Try(x2, ang, ref least, ref best, b);
                }
            }
        }
        best.Cost = least;
        return best;
    }

    /// On the knees, sat back so far (degrees) with the knees so far forward: what reaching the spot costs, and how far
    /// short the lips stay.
    public static float SideKneelCost(in KissSide b, Vector2 target, Vector2 facing, float sitDeg, float kneeZ, float spread, bool lick, Span<float> ang, out float miss)
    {
        var hips = SideKneeling(b, kneeZ, sitDeg * MathF.PI / 180f, spread);
        Vector2 headAt, lipsAt;
        miss = lick ? SideReachLick(b, hips, target, ang, out headAt, out lipsAt) : SideReach(b, hips, target, facing, KneelMost, ang, out headAt, out lipsAt);
        // Getting down at all; sat back, the knees far forward: a little each; the face through the floor: no. Licking:
        // sat low on the heels is how it's done, the knees slid in next to free, licked from above: no.
        var sitCost = lick ? 0.5f * ((sitDeg - 58f) / 30f) * ((sitDeg - 58f) / 30f) : 0.5f * (sitDeg / 68f) * (sitDeg / 68f);
        var cost = 0.8f + (lick ? SideLickStrain(ang) : SideStrain(ang, KneelMost)) + sitCost + (lick ? 0.1f : 0.6f) * MathF.Max(0f, kneeZ - 0.15f) + 40f * miss;
        if (headAt.Y < 0.07f || lipsAt.Y < 0.015f) cost += 5f;
        if (lick && headAt.Y > target.Y) cost += 5f;
        return cost;
    }

    // ---------------------------------------------------------------- down by hand (S&G's Crouch.cs, 0.1.17xx)

    /// Squatting: the shins tipped forward at most this far (radians).
    public const float SquatShinMost = 50f * MathF.PI / 180f;

    /// The wheel's levels: to <see cref="HandSquat"/> squatting, the feet flat, right down into a deep squat; to
    /// <see cref="HandSat"/> on the knees, from as low as the squat left them to sat back on the heels; to
    /// <see cref="HandMost"/> folded forward over the knees. Past that: on the knees, risen (come back up from kneeling
    /// they straighten up on their knees first), <see cref="HandRisen"/> + how far above the deepest squat.
    public const float HandSquat = 1f, HandSat = 1.4f, HandMost = 2f, HandKneelUp = 0.25f, HandRisen = HandMost + 0.01f, HandTop = HandRisen + HandKneelUp;

    /// A notch of the wheel (40 from standing to right down, 20 of them squatting); the hips' drop at the deepest squat
    /// (size 1); sat on the heels: this far back (degrees).
    public const float HandStep = 0.05f, HandSquatDrop = 0.55f, HandSitMost = 68f;

    /// The wheel turned: down by this much (up: below 0) from a level (S&amp;G's CrouchWheel).
    public static float HandWheel(float level, float down)
    {
        if (level > HandMost)
        {
            var high = HandSquat - (level - HandRisen) + down;
            if (high > HandSquat + 1e-4f) return MathF.Min(high, HandMost);
            if (high < HandSquat - HandKneelUp - 1e-4f) return MathF.Max(high, 0f);
            return HandRisen + (HandSquat - high);
        }
        // Kept on the wheel's own notches: added up notch by notch, the deepest squat came out a hair past it.
        var next = MathF.Round((level + down) / HandStep) * HandStep;
        level = MathF.Round(level / HandStep) * HandStep;
        if (down < 0f && level > HandSquat + 1e-4f && next < HandSquat + 1e-4f) return HandRisen + Math.Clamp(HandSquat - next, 0f, HandKneelUp);
        return Math.Clamp(next, 0f, HandMost);
    }

    /// How far down by hand, as legs (S&amp;G's CrouchLegs now).
    public static KissLegs HandLegs(float level)
    {
        level = Math.Clamp(level, 0f, HandTop);
        if (level > HandMost)
            return new KissLegs { Ok = true, Kneel = true, KneeZ = 0.12f, Straight = true, Rise = Math.Clamp(HandSquat - (level - HandRisen), HandSquat - HandKneelUp, HandSquat) };
        if (level <= HandSquat + 0.001f)
            return new KissLegs { Ok = true, Drop = HandSquatDrop * MathF.Min(level, HandSquat) / HandSquat, Straight = true };
        var along = (MathF.Min(level, HandSat) - HandSquat) / (HandSat - HandSquat);
        return new KissLegs
        {
            Ok = true, Kneel = true, KneeZ = 0.12f, Straight = true, KneelT = along, Sit = (50f + along * (HandSitMost - 50f)) * MathF.PI / 180f,
            Bow = MathF.Max(level - HandSat, 0f) / (HandMost - HandSat) * CrouchBowMost,
        };
    }

    /// Down by hand, on the knees: how far sat back and how far forward the knees, so the hips are where the deepest squat
    /// had them (this body's own legs), on to the heels, or risen as high as the squat at that level. <paramref name="lower"/>:
    /// how much lower the knees are put than the squat's feet were (a heels lift taken off, what's put right for how it's
    /// drawn), of the body's unit.
    public static void HandKneel(in KissSide b, in KissLegs to, float lower, out float sit, out float kneeZ)
    {
        const float most = HandSitMost * MathF.PI / 180f;
        var thigh = SideThigh(b, to.Spread);
        var squatHip = SideStanding(b, HandSquatDrop, 0f, 0f, out _, true) + (b.Hip - b.Hara);
        var level = (squatHip.Y - KneeUp + lower) / MathF.Max(thigh, 0.05f);
        var from = Math.Clamp(MathF.Acos(Math.Clamp(level, -1f, 1f)), 0f, most);
        sit = from + (most - from) * Math.Clamp(to.KneelT, 0f, 1f);
        if (to.Rise > 0f)
        {
            var riseHip = SideStanding(b, HandSquatDrop * to.Rise / HandSquat, 0f, 0f, out _, true) + (b.Hip - b.Hara);
            sit = MathF.Acos(Math.Clamp((riseHip.Y - KneeUp + lower) / MathF.Max(thigh, 0.05f), -1f, 1f));
        }
        kneeZ = squatHip.X + thigh * MathF.Sin(sit);
    }

    /// Legs got down by something else (a kiss, a mouth, a hand's kneel), as a level of the wheel: the wheel takes it on
    /// from there, not from standing. <paramref name="sit"/>: how far sat back they are now.
    public static float HandLevelOf(in KissSide b, in KissLegs to, float sit)
    {
        float level;
        if (!to.Kneel) level = MathF.Max(to.Drop, 0f) / HandSquatDrop * HandSquat;
        else
        {
            var thigh = SideThigh(b, to.Spread);
            level = (b.Hip.Y - (KneeUp + thigh * MathF.Cos(sit))) / HandSquatDrop * HandSquat;
            if (level <= HandSquat) level = HandRisen + Math.Clamp(HandSquat - level, 0f, HandKneelUp);
            else
            {
                const float most = HandSitMost * MathF.PI / 180f;
                var squatHip = SideStanding(b, HandSquatDrop, 0f, 0f, out _, true) + (b.Hip - b.Hara);
                var from = MathF.Acos(Math.Clamp((squatHip.Y - KneeUp) / MathF.Max(thigh, 0.05f), -1f, 1f));
                level = HandSquat + Math.Clamp((sit - from) / MathF.Max(most - from, 0.01f), 0f, 1f) * (HandSat - HandSquat);
            }
        }
        return float.IsFinite(level) ? Math.Clamp(level, 0f, HandTop) : 0f;
    }

    /// How far down (S&amp;G's CrouchLegs as it was): the knees bent more and more to 0.4, then on both knees, upright, sat back to
    /// the heels at 1, folded forward past that to <see cref="CrouchMost"/>.
    public static KissLegs CrouchLegs(float level)
    {
        level = Math.Clamp(level, 0f, CrouchMost);
        if (level <= 0.4f) return new KissLegs { Ok = true, Drop = 0.28f * level / 0.4f };
        var sat = MathF.Min(level, 1f);
        return new KissLegs
        {
            Ok = true, Kneel = true, KneeZ = 0.12f, Sit = (sat - 0.4f) / 0.6f * 68f * MathF.PI / 180f,
            Bow = MathF.Max(level - 1f, 0f) / (CrouchMost - 1f) * CrouchBowMost,
        };
    }
}
