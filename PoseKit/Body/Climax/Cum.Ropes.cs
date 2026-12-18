using System;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// The climax's ropes (S&amp;G's CumStrands): each five points that come out of the tip one right after another and fly on
/// their own, tied to the ones each side at a set spacing. The first to touch skin is pinned there, the rest swing on
/// round it and lay themselves down one by one where they touch, as a wet string thrown at someone would; what's past an
/// edge hangs from the last one pinned. On the floor they lie where they fall.
public sealed partial class Cum
{
    public const int RopePoints = 5;

    /// The rope model: a bone every 2 cm, 3.5 mm thick (what the stand-in's tubes are built as).
    public const float RopeModelSpacing = 0.02f, RopeModelRadius = 0.0035f;

    public sealed class RopePoint
    {
        /// 0 not out yet, 1 flying, 2 on skin, 3 on the floor.
        public int State;
        public double OutAt;
        public Vector3 At, Speed, Normal = Vector3.UnitY;
        public float Width;
        public nint Actor;
        public int Vertex = -1;
        public int[] Around = [];
    }

    public sealed class Rope
    {
        public bool On;
        public double Born;
        public int Count;
        public float Spacing, Floor, Strength;
        public nint From;
        /// Its own aim off the tip's way, and which way it snakes as it comes out.
        public Vector3 Aim, Wiggle;
        public float WigglePhase;
        public readonly RopePoint[] P = [new(), new(), new(), new(), new()];
    }

    private Rope[] ropes = [];

    public System.Collections.Generic.IReadOnlyList<Rope> Ropes => ropes;

    /// How many ropes at once, by the amount.
    private int RopesUsed(ICumWorld world) => Math.Clamp((int)MathF.Round(6f * AmountMost(world)), 3, ropes.Length);

    /// A rope out of the tip: its points one after another, the first fastest, each a little slower, so it draws out as it
    /// flies, thicker and thinner along it.
    private void StartRope(ICumWorld world, int points, float speed, float strength, double now, Vector3 aim, nint from)
    {
        Rope? rope = null;
        var used = RopesUsed(world);
        for (var i = 0; i < used; i++)
            if (!ropes[i].On)
            {
                rope = ropes[i];
                break;
            }
        if (rope == null)
        {
            rope = ropes[0];
            for (var i = 0; i < used; i++)
                if (ropes[i].Born < rope.Born) rope = ropes[i];
        }
        var style = world.StyleOf(from);
        var thick = style.Thickness * (0.85f + 0.15f * style.Amount) * RopeThickness(-1, style);
        rope.On = true;
        rope.From = from;
        rope.Born = now;
        rope.Count = Math.Clamp(points, 2, RopePoints);
        rope.Strength = strength;
        rope.Spacing = Math.Clamp(speed * 0.022f * 1.15f, 0.018f, 0.07f);
        rope.Floor = float.NaN;
        rope.Aim = aim;
        rope.Wiggle = RandomUnit() * (0.06f + 0.16f * style.Spread);
        rope.WigglePhase = (float)(random.NextDouble() * Math.PI * 2);
        for (var i = 0; i < RopePoints; i++)
        {
            var p = rope.P[i];
            p.State = 0;
            p.OutAt = now + i * 0.022;
            // Its speed; the way is set as it comes out.
            p.Speed = new Vector3(speed * (1f - 0.07f * i) * (0.97f + 0.06f * (float)random.NextDouble()), 0, 0);
            var middle = 1f - MathF.Abs(i - (rope.Count - 1) * 0.35f) / rope.Count;
            p.Width = (0.75f + 0.55f * middle) * (0.8f + 0.4f * (float)random.NextDouble()) * thick * (0.65f + 0.35f * strength);
            p.Actor = 0;
            p.Vertex = -1;
            p.Around = [];
            p.Normal = Vector3.UnitY;
        }
    }

    /// Every rope a frame on: out of the tip, flying, tied together, pinned where it touches.
    private void StepRopes(ICumWorld world, double now, float dt)
    {
        if (dt <= 0) return;
        var gravity = new Vector3(0, -9.8f, 0);
        var targets = world.Targets;
        Span<Vector3> before = stackalloc Vector3[RopePoints];
        foreach (var s in ropes)
        {
            if (!s.On) continue;
            var age = now - s.Born;
            if (age > 11)
            {
                s.On = false;
                continue;
            }
            // Kept once it's all down, or, still hanging somewhere, after a while.
            if (age > 3.5)
            {
                var settled = true;
                for (var i = 0; i < s.Count; i++)
                    if (s.P[i].State is 0 or 1) settled = false;
                if (settled || age > 7)
                {
                    KeepRope(world, s, now);
                    s.On = false;
                    continue;
                }
            }
            // Out of the tip, each at its moment; the way it comes out is set then.
            var tipKnown = ShooterTip(world, s.From, out var tip, out var tipDir);
            for (var i = 0; i < s.Count; i++)
            {
                var p = s.P[i];
                if (p.State != 0 || !tipKnown) continue;
                p.At = tip;
                if (now < p.OutAt) continue;
                var jitter = RandomUnit();
                var spreadNow = world.StyleOf(s.From).Spread;
                var snake = s.Wiggle * MathF.Sin(s.WigglePhase + i * 1.3f);
                var ropeSpeed = p.Speed.X;
                p.Speed = world.AimWay(s.From, tip, ref ropeSpeed, out var aimedWay)
                    ? SafeNormal(aimedWay + (s.Aim + snake + jitter * (0.02f + 0.05f * spreadNow)) * AimSpread, aimedWay) * ropeSpeed
                    : SafeNormal(tipDir + s.Aim + snake + jitter * (0.02f + 0.05f * spreadNow) + Vector3.UnitY * 0.12f, tipDir) * ropeSpeed;
                p.State = 1;
                if (float.IsNaN(s.Floor)) s.Floor = world.Floor(tip, s.From);
            }
            // The pinned ones go with the skin they're on.
            for (var i = 0; i < s.Count; i++)
            {
                var p = s.P[i];
                if (p.State != 2 || !world.SkinSpot(p.Actor, p.Vertex, p.Around, out var at, out var normal, out _)) continue;
                p.Normal = normal;
                p.At = at + normal * (RopeModelRadius * p.Width * 0.36f + 0.001f);
            }
            // One lying on the floor tied to one that's moved off: lifted to hang, and on along the rope, so it never lies
            // stretched between where it landed and something it's caught on.
            for (var round = 0; round < s.Count; round++)
            {
                var any = false;
                for (var i = 0; i < s.Count; i++)
                {
                    var p = s.P[i];
                    if (p.State != 3) continue;
                    if (!Far(s, i - 1, p) && !Far(s, i + 1, p)) continue;
                    p.State = 1;
                    p.Speed = Vector3.Zero;
                    any = true;
                }
                if (!any) break;
            }
            // The flying ones: gravity, tied to their neighbours, and onto skin or the floor where they touch it.
            for (var i = 0; i < s.Count; i++)
            {
                var p = s.P[i];
                before[i] = p.At;
                if (p.State != 1) continue;
                p.Speed += gravity * dt;
                p.At += p.Speed * dt;
            }
            for (var pass = 0; pass < 4; pass++)
                for (var i = 0; i + 1 < s.Count; i++)
                {
                    RopePoint a = s.P[i], b = s.P[i + 1];
                    if (a.State == 0 || b.State == 0) continue;
                    var gap = b.At - a.At;
                    var far = gap.Length();
                    if (far <= s.Spacing || far < 1e-6f) continue;
                    var fix = gap / far * (far - s.Spacing);
                    var aFree = a.State == 1;
                    var bFree = b.State == 1;
                    if (aFree && bFree)
                    {
                        a.At += fix * 0.5f;
                        b.At -= fix * 0.5f;
                    }
                    else if (aFree) a.At += fix;
                    else if (bFree) b.At -= fix;
                }
            for (var i = 0; i < s.Count; i++)
            {
                var p = s.P[i];
                if (p.State != 1) continue;
                var stuck = false;
                foreach (var target in targets)
                {
                    if (target == s.From && tipKnown && Vector3.Distance(p.At, tip) < 0.035f) continue;
                    if (!world.HitSkin(target, before[i], p.At, RopeModelRadius * p.Width + 0.006f, out var vertex, out var hitAt, out var hitNormal)) continue;
                    p.State = 2;
                    p.Actor = target;
                    world.EyeHit(target, hitAt);
                    p.Vertex = vertex;
                    p.Around = world.SkinAround(target, vertex);
                    p.Normal = hitNormal;
                    p.At = hitAt + hitNormal * (RopeModelRadius * p.Width * 0.36f + 0.001f);
                    p.Speed = Vector3.Zero;
                    stuck = true;
                    break;
                }
                if (stuck) continue;
                var ground = float.IsNaN(s.Floor) ? float.NaN : world.Ground(p.At, s.Floor, s.From);
                if (!float.IsNaN(ground) && p.At.Y <= ground + RopeModelRadius * p.Width)
                {
                    p.State = 3;
                    p.At = new Vector3(p.At.X, ground + RopeModelRadius * p.Width * 0.38f, p.At.Z);
                    p.Normal = Vector3.UnitY;
                    p.Speed = Vector3.Zero;
                    continue;
                }
                // How fast it went after being pulled by its neighbours, a little damped, so a hanging end settles.
                p.Speed = (p.At - before[i]) / dt * 0.985f;
                if (now - p.OutAt > 5) p.Speed *= 0.9f;
            }
        }
    }

    private static bool Far(Rope s, int j, RopePoint p) =>
        j >= 0 && j < s.Count && s.P[j].State is 1 or 2 && Vector3.Distance(s.P[j].At, p.At) > s.Spacing * 1.6f;

    /// A rope bone's turn: z along the rope, y as near <paramref name="up"/> as that allows.
    public static Quaternion RopeTurn(Vector3 along, Vector3 up)
    {
        up -= along * Vector3.Dot(up, along);
        if (up.LengthSquared() < 1e-6f) up = Vector3.Cross(along, Vector3.UnitX);
        up = Vector3.Normalize(up);
        var across = Vector3.Cross(up, along);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(across.X, across.Y, across.Z, 0, up.X, up.Y, up.Z, 0, along.X, along.Y, along.Z, 0, 0, 0, 0, 1));
    }
}
