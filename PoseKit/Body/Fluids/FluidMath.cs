using System;
using System.Numerics;

namespace PoseKit.Body.Fluids;

/// <summary>The fluids' pure rules, S&amp;G's numbers: how hard squirt and milk come over time, a jet's arc, the flood's
/// flow, a pool's and a puddle's size, the belly filling, and the nine-point rope of the stringy drip and the pull-out.</summary>
/// <remarks>Ported from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): FluidTest.cs, CumFlood.cs,
/// DripPuddle.cs, BellyFill.cs, StringDrip.cs, CumPullOut.cs.</remarks>
public static class FluidMath
{
    // ---------------------------------------------------------------- squirt and milk

    public const double SquirtFor = 3.4, MilkFor = 4.6, SquirtDripsFor = 5, MilkDripsFor = 7;
    public static readonly double[] Gush = [0.0, 0.75, 1.4, 2.0, 2.55, 3.05];
    public static readonly float[] GushPower = [1f, 0.9f, 0.75f, 0.6f, 0.45f, 0.3f];
    public const double GushFor = 0.45, SqueezeEvery = 1.15, SqueezeFor = 0.55;

    /// How hard squirt comes <paramref name="t"/> seconds in (0..1): six gushes, each weaker.
    public static float SquirtStrength(double t)
    {
        var strength = 0f;
        for (var g = 0; g < Gush.Length; g++)
        {
            var into = t - Gush[g];
            if (into is >= 0 and < GushFor)
                strength = MathF.Max(strength, GushPower[g] * (float)Math.Sin(Math.PI * Math.Min(into / GushFor, 1.0)) * 0.6f + GushPower[g] * 0.4f);
        }
        return strength;
    }

    /// Milked by hand (S&amp;G's Milk key): a squeeze every 0.95 s, flowing for 0.7 of it.
    public const double HandSqueezeEvery = 0.95, HandSqueezeFor = 0.7;

    /// How hard milk comes: a squeeze every 1.15 s, flowing for 0.55 of it; <paramref name="byHand"/>: the hand's beat.
    public static float MilkStrength(double t, bool byHand = false)
    {
        if (t < 0) return 0f;
        double every = byHand ? HandSqueezeEvery : SqueezeEvery, flow = byHand ? HandSqueezeFor : SqueezeFor;
        var phase = t % every;
        return phase < flow ? (float)Math.Sin(Math.PI * phase / flow) : 0f;
    }

    /// What a climax brings: squirt for a pussy whose owner has it on; milk for an owner who has it on, unless the climax
    /// is the heart's Cum or Squirt (there milk is its own button).
    public static (bool Squirt, bool Milk) OnClimax(FluidSet set, bool hasPussy, bool fromHeart) => (set.SquirtOnClimax && hasPussy, set.LactateOnClimax && !fromHeart);

    /// Dripping on and on begins once its cause has lasted this long.
    public const double SteadyAfter = 30;

    /// How long till the next drip after a run: slower as the dripping runs out (<paramref name="left"/> 1..0 of its
    /// time; steady, 0.6), shared between the sources; <paramref name="roll"/> 0..1.
    public static double DripGap(float left, int sources, double roll) => (0.35 + roll * 0.7) / Math.Max(left, 0.25f) / sources;

    /// How hard a stream's fluid must come for stream <paramref name="j"/> to flow.
    public static float StreamNeeds(bool milk, int j) => milk ? j < 2 ? 0.15f : 0.5f : j == 0 ? 0.12f : 0.45f + 0.2f * j;

    private static Vector3 SafeNormal(Vector3 v, Vector3 otherwise) => v.LengthSquared() > 1e-10f && float.IsFinite(v.X + v.Y + v.Z) ? Vector3.Normalize(v) : otherwise;

    /// The way it shoots: the way given, tipped up (+) or down by <paramref name="pitch"/> and turned to its right (+) by
    /// <paramref name="yaw"/>, degrees.
    public static Vector3 Aim(Vector3 way, float pitch, float yaw)
    {
        var flat = SafeNormal(new Vector3(way.X, 0, way.Z), Vector3.UnitZ);
        flat = Vector3.Transform(flat, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw * MathF.PI / 180f));
        var tilt = Math.Clamp(MathF.Asin(Math.Clamp(way.Y, -1f, 1f)) + pitch * MathF.PI / 180f, -1.4f, 1.4f);
        return SafeNormal(flat * MathF.Cos(tilt) + Vector3.UnitY * MathF.Sin(tilt), way);
    }

    /// One of a jet's five points: the fluid that left the opening so long ago, along its arc, lying on the floor once
    /// it's down. What left before the stream started (<paramref name="hi"/>) or after it stopped (<paramref name="lo"/>)
    /// isn't there: the point stays at the nearest that is.
    public static Vector3 JetPoint(Vector3 from, Vector3 v0, double segment, int part, int k, double lo, double hi, float floor)
    {
        var a = (float)Math.Clamp(segment * (part + k / 4.0), lo, Math.Max(lo, hi));
        var p = from + v0 * a + 0.5f * new Vector3(0, -9.8f, 0) * a * a;
        if (p.Y < floor + 0.002f) p.Y = floor + 0.002f;
        return p;
    }

    /// A tube ring's turn: z along it, y its "up" (S&amp;G's matrix of across, up, along).
    public static Quaternion TubeTurn(Vector3 along, Vector3 up)
    {
        up -= along * Vector3.Dot(up, along);
        up = SafeNormal(up, Vector3.Cross(along, Vector3.UnitX));
        up = SafeNormal(up, Vector3.UnitY);
        var across = Vector3.Cross(up, along);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(across.X, across.Y, across.Z, 0, up.X, up.Y, up.Z, 0, along.X, along.Y, along.Z, 0, 0, 0, 0, 1));
    }

    // ---------------------------------------------------------------- the flood

    public const double FloodOpenFor = 0.6;
    public const float FloodEvery = 0.03f;

    /// How long it pours, by its owner's amount (a real amount, let out gently: S&amp;G's flood that isn't the extreme one).
    public static double FloodLength(float amount) => 1.4 + 0.8 * Math.Sqrt(Math.Clamp(amount, 0.25f, 3f));

    /// How hard it pours <paramref name="t"/> seconds after the hole began to open (0..1): a push or two, then it seeps.
    public static float FloodFlow(double t, double length)
    {
        var pour = t - FloodOpenFor;
        if (pour < 0 || pour > length) return 0f;
        var rise = (float)Math.Clamp(pour / 0.35, 0, 1);
        var fall = (float)Math.Clamp((length - pour) / (length * 0.45), 0, 1);
        var push = 0.55f + 0.45f * MathF.Pow(MathF.Max(0f, MathF.Sin((float)pour * 2.4f)), 3);
        return rise * fall * push * 0.45f;
    }

    /// How open the hole is held (0..1): opening first, then by how hard it pours, parting only a little.
    public static float FloodOpen(double t, double length, float flow)
    {
        var open = t < FloodOpenFor ? (float)(t / FloodOpenFor) : MathF.Max(flow, t - FloodOpenFor < length ? 0.55f : 0f);
        return MathF.Min(open, 0.2f + flow);
    }

    /// A pool's size, the blob model's radius (half a centimetre) times this.
    public static float PoolRadius(float volume) => Math.Clamp(1.5f + 2.2f * MathF.Sqrt(MathF.Max(volume, 0f)), 1.5f, 34f);

    // ---------------------------------------------------------------- puddles

    /// The puddle's biggest, and how long it must be dripped into to get there.
    public const float PuddleMost = 120f, PuddleFullAfter = 3600f;

    /// How wide a puddle grows to, by how long it's been dripped into.
    public static float PuddleWants(float drippedFor) => MathF.Max(2.4f, MathF.Min(PuddleMost, PuddleMost * drippedFor / PuddleFullAfter));

    /// A puddle's blob, by its width.
    public static Vector3 PuddleStretch(float width)
    {
        var w = MathF.Max(width, 0.0001f);
        return new Vector3(w, MathF.Min(0.25f + w * 0.03f, 0.9f), w * 1.12f);
    }

    // ---------------------------------------------------------------- the belly

    public const float BellyEach = 0.45f, BellyDrains = 900f;

    /// A filled belly's wanted fill after <paramref name="dt"/> more seconds: it drains by itself, full to empty in 900 s.
    public static float BellyDrain(float want, float dt) => want > 0f ? MathF.Max(0f, want - dt / BellyDrains) : 0f;

    /// How full it looks, eased to how full it is: swelling over a couple of seconds, going down slower.
    public static float BellyEase(float shown, float want, float dt) => shown + (want - shown) * (1 - MathF.Exp(-dt * (want > shown ? 1.2f : 0.35f)));

    // ---------------------------------------------------------------- hole use

    /// A hole used this long is full: it drips in strings, and pulled out of, draws a rope.
    public const float FullAfter = 120f;
    public const double FillDripsFor = 60, FullDripsFor = 20;

    /// A full hole in use, or used within the last 20 s, drips; then every 4 to 8 s.
    public static bool FullDrips(double used, double sinceLastIn) => used >= FullAfter && sinceLastIn < FullDripsFor;

    public static double DripsAgain(double roll) => 4 + roll * 4;

    // ---------------------------------------------------------------- the rope of strings

    public sealed class Bit
    {
        public Vector3 At, Was;
    }

    public static Bit[] Bits(int n)
    {
        var a = new Bit[n];
        for (var i = 0; i < n; i++) a[i] = new Bit();
        return a;
    }

    public static void Verlet(Bit[] bits, float dt, float keep)
    {
        var g = new Vector3(0, -9.8f * dt * dt, 0);
        foreach (var b in bits)
        {
            var moved = (b.At - b.Was) * keep;
            b.Was = b.At;
            b.At += moved + g;
        }
    }

    /// Two points never further apart than <paramref name="length"/>; a held one doesn't give.
    public static void Tie(Bit a, Bit b, float length, bool aHeld)
    {
        var gap = b.At - a.At;
        var far = gap.Length();
        if (far < 1e-6f || far <= length) return;
        var fix = gap / far * (far - length);
        if (aHeld) b.At -= fix;
        else
        {
            a.At += fix * 0.5f;
            b.At -= fix * 0.5f;
        }
    }

    public const int StringPoints = 9;

    /// How thin a string's middle is drawn: the longer it is, the thinner, never to nothing.
    public static float StringThin(float drawn) => Math.Clamp(MathF.Sqrt(0.02f / (MathF.Max(drawn, 0.001f) + 0.02f)), 0.18f, 1f);

    /// A string's width at point <paramref name="i"/>: 0.9 at the opening, thin in the middle, the bead at its end.
    public static float StringWidth(int i, float thin, float mass)
    {
        var t = i / (float)(StringPoints - 1);
        var bead = 0.9f + 0.9f * mass;
        const float top = 0.9f;
        return t < 0.5f ? top + (thin - top) * (t / 0.5f) : thin + (bead - thin) * MathF.Pow((t - 0.5f) / 0.5f, 2.2f);
    }

    /// How fast a string's piece between two points draws out (m/s), by its weight and how far it's drawn already.
    public static float StringDraws(float mass, float stretch) => (0.0018f + 0.012f * mass * MathF.Min(1f, stretch / 0.03f + 0.25f)) / (StringPoints - 1);

    public static float RopeThin(float drawn) => Math.Clamp(MathF.Sqrt(0.025f / (MathF.Max(drawn, 0.001f) + 0.025f)), 0.22f, 1f);

    /// The pull-out rope's width at point <paramref name="i"/>: thick at both ends, thin in the middle.
    public static float RopeWidth(int i, float thin)
    {
        var t = MathF.Abs(i / (float)(StringPoints - 1) - 0.5f) * 2f;
        return thin + (1.05f - thin) * t * t;
    }
}
