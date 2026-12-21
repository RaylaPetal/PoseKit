using System;
using System.Numerics;
using PoseKit.Body.Climax;

namespace PoseKit.Body.Fluids;

// Squirt and milk (S&G's FluidTest.cs). Squirting: gushes out of the pussy's opening, a spray of thin jets arcing forward
// and down, and drops thrown off them, splashing on the floor. Milk: both nipples squeezed in a rhythm, fine streams
// fanning out of each, and tiny drops. A stream is several of the model's jets end to end: a jet's five bones lie along
// the arc its fluid flies (the fluid that left 0, 1, 2.. steps ago), so it grows out of the opening when it starts and
// comes away from it when it stops.
public sealed unsafe partial class Fluids
{
    private sealed class Drop
    {
        public bool On, Down;
        public Vector3 At, Speed;
        public float Size, Floor;
        public double Since;
        /// A drip: hanging at the opening, growing, till then; then it falls.
        public double HangUntil;
        public int Source;
    }

    private sealed class Jet
    {
        public double Start = -100, Stop = -100;
        public Vector3 Aim;
        public float Speed, Width;
        public int Source;
    }

    private sealed class Run
    {
        public const int Segments = 4;
        public readonly bool Milk;
        public readonly StandInShape Shape;
        /// The stand-in of drops only that carries what the first has no bones left for.
        public readonly StandInShape More;
        public readonly Drop[] Drops;
        public readonly Jet[] Jets;
        public double Start = -100, Until = -100, LastAt, NextDrop, DripUntil = -100, NextDrip, FloorAt = -100;
        /// Squirting with something in the pussy: bursting out round it in drops, no stream.
        public bool Burst;
        /// Dripping on and on (a titjob, fingered a while): a drop every so often, not slowing.
        public bool Steady;
        public float Strength;
        public readonly float[] Floor = new float[2];

        public Run(bool milk)
        {
            Milk = milk;
            Shape = milk ? StandInShape.Milk : StandInShape.Squirt;
            More = milk ? StandInShape.MilkDrops : StandInShape.SquirtDrops;
            Drops = new Drop[Shape.Blobs + More.Blobs];
            for (var i = 0; i < Drops.Length; i++) Drops[i] = new Drop();
            Jets = new Jet[Shape.Tubes];
            for (var i = 0; i < Jets.Length; i++) Jets[i] = new Jet();
        }

        public int Streams => Jets.Length / Segments;
        public bool Flowing(double now) => now < Until;
        /// Milked by hand right now: the hand's beat, kept going a moment at a time for as long as it's asked.
        public bool ByHand;
        /// By hand: the breasts it comes out of (1 the left, 2 the right).
        public int Sides = 3;

        public bool Busy(double now)
        {
            if (Flowing(now) || now < DripUntil) return true;
            foreach (var d in Drops)
                if (d.On) return true;
            foreach (var j in Jets)
                if (now - j.Stop < 1.0) return true;
            return false;
        }

        public void Begin(double now)
        {
            Start = now;
            Until = now + (Milk ? FluidMath.MilkFor : FluidMath.SquirtFor);
            DripUntil = Until + (Milk ? FluidMath.MilkDripsFor : FluidMath.SquirtDripsFor);
            FloorAt = -100;
        }

        public void Stop()
        {
            Until = Math.Min(Until, -100);
            DripUntil = Math.Min(DripUntil, -100);
            foreach (var d in Drops) d.On = false;
            foreach (var j in Jets) j.Stop = Math.Min(j.Stop, -100);
        }

        public Drop? Free()
        {
            foreach (var d in Drops)
                if (!d.On) return d;
            return null;
        }
    }

    /// Someone else's liquids are shown only this near this player.
    private const float SeenWithin = 8f;
    private static readonly Vector3 SquirtColour = new(0.86f, 0.91f, 0.96f), MilkColour = new(1f, 1f, 0.97f);
    /// The game's fade on each model: the higher the more see-through as it turns out, so milk low and squirt high.
    private const float SquirtFade = 0.55f, MilkFade = 0.15f;

    private bool Taking(nint who, Spot spot)
    {
        foreach (var link in state.Links)
            if (link.Receiver == who && link.Spot == spot) return true;
        return false;
    }

    /// A mouth, anus or pussy of theirs in use, or their penis (S&amp;G's InOwnDps).
    private bool InOwnDps(nint who)
    {
        foreach (var link in state.Links)
            if (link.Giver == who || (link.Receiver == who && link.Spot is Spot.Pussy or Spot.Anus or Spot.Mouth)) return true;
        return false;
    }

    /// Fingers in their pussy.
    private bool PussyFingered(nint who)
    {
        foreach (var link in state.Links)
            if (link.Giver == who && link.Fingers && !link.Anal) return true;
        return false;
    }

    /// Something in their pussy: a shaft, fingers, a mouth on it.
    private bool PussyBusy(nint who)
    {
        foreach (var link in state.Links)
        {
            if (link.Receiver == who && link.Spot == Spot.Pussy) return true;
            if (link.Giver == who && !link.Anal && (link.Fingers || link.Licks)) return true;
        }
        return false;
    }

    /// What a climax asked for, started when it's due; and dripping on and on: milk while the breasts are round a shaft
    /// or after half a minute of their own DPS, a pussy once fingered half a minute, each as its owner has it.
    private void Steady(Person p, double now)
    {
        var who = p.Actor;
        if (p.SquirtAt >= 0 && now >= p.SquirtAt)
        {
            p.SquirtAt = -1;
            if (HasPussy(who)) p.Squirt.Begin(now);
        }
        if (p.MilkAt >= 0 && now >= p.MilkAt)
        {
            p.MilkAt = -1;
            p.Milk.Begin(now);
        }
        // Milked by hand, as S&G's Milk key: one run on the hand's beat, kept going a moment more each frame it's asked.
        if (p.Milking)
        {
            if (!p.Milk.Flowing(now) || !p.Milk.ByHand) p.Milk.Begin(now);
            p.Milk.ByHand = true;
            p.Milk.Sides = p.MilkSides;
            p.Milk.Until = Math.Max(p.Milk.Until, now + 0.3);
            p.Milk.DripUntil = Math.Max(p.Milk.DripUntil, p.Milk.Until + 3);
        }
        else
        {
            p.Milk.ByHand = false;
            p.Milk.Sides = 3;
        }
        var set = SetOf(who);
        var titjob = set.MilkDrips && Taking(who, Spot.Breasts);
        var inDps = set.MilkDripsDps && InOwnDps(who);
        if (!inDps) p.DpsSince = -1;
        else if (p.DpsSince < 0) p.DpsSince = now;
        p.Milk.Steady = titjob || (inDps && now - p.DpsSince >= FluidMath.SteadyAfter);
        if (p.Milk.Steady) p.Milk.DripUntil = Math.Max(p.Milk.DripUntil, now + 0.5);
        var fingered = set.PussyDrips && HasPussy(who) && PussyFingered(who);
        if (!fingered) p.FingeredSince = -1;
        else if (p.FingeredSince < 0) p.FingeredSince = now;
        p.Squirt.Steady = fingered && now - p.FingeredSince >= FluidMath.SteadyAfter;
        if (p.Squirt.Steady) p.Squirt.DripUntil = Math.Max(p.Squirt.DripUntil, now + 0.5);
    }

    /// Where it comes out (world) and which way, by source: the pussy's opening, or a nipple (0 left, 1 right); a spot
    /// its owner picked on the skin instead of either.
    private bool Source(Run run, nint who, FluidSet set, FluidSpots spots, int source, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        if (stage.BodyNow(who) is not { } body) return false;
        var size = body.Size;
        var forward = body.DirToWorld(Vector3.UnitZ);
        var (pitch, yaw) = run.Milk ? (set.MilkAim, set.MilkAimSide) : (set.SquirtAim, set.SquirtAimSide);
        // Squirting: the way the hips face as posed, not the character's (an idle with the hips turned sent it off to a side).
        if (!run.Milk && body.Read("j_asi_a_l", out var thighL, out _) && body.Read("j_asi_a_r", out var thighR, out _))
        {
            var hips = Vector3.Cross(thighL - thighR, Vector3.UnitY);
            hips.Y = 0;
            if (hips.LengthSquared() > 1e-6f) forward = Bones.SafeNormal(body.DirToWorld(Vector3.Normalize(hips)), forward);
        }
        // A spot picked on the skin: out of it, the skin's way out; squirting bent forward, milk a little down.
        if ((run.Milk ? spots.Milk : spots.Squirt) is { } rest && stage.SkinAtRest(who, rest, run.Milk && source == 1, out var spot, out var normal))
        {
            at = spot + normal * 0.003f * size;
            dir = FluidMath.Aim(run.Milk ? Bones.SafeNormal(normal + forward, forward) : forward, pitch, yaw);
            return float.IsFinite(at.X + dir.X);
        }
        if (!run.Milk)
        {
            if (!Hole(who, 0, out var opening, out var way)) return false;
            at = opening + Bones.SafeNormal(-way, -Vector3.UnitY) * 0.004f * size;
            dir = FluidMath.Aim(forward, pitch, yaw);
            return float.IsFinite(at.X + dir.X);
        }
        var side = source == 0 ? "l" : "r";
        if (!body.Read($"j_mune_{side}", out var baseAt, out _)) return false;
        var tipAt = baseAt;
        var w = Vector3.UnitZ;
        if (body.Read($"iv_c_mune_{side}", out var tip, out _))
        {
            tipAt = tip;
            w = Bones.SafeNormal(tip - baseAt, Vector3.UnitZ);
        }
        if (Vector3.Dot(w, Vector3.UnitZ) < 0.2f) w = Bones.SafeNormal(w + Vector3.UnitZ, Vector3.UnitZ);
        at = body.ToWorld(tipAt + w * (tipAt != baseAt ? 0.012f : 0.07f));
        dir = FluidMath.Aim(Bones.SafeNormal(body.DirToWorld(w) + forward, forward), pitch, yaw);
        return float.IsFinite(at.X + dir.X);
    }

    private Vector3 Scatter() => new(Next() - 0.5f, Next() - 0.5f, Next() - 0.5f);

    private void ApplyRun(Person p, Run run, double now)
    {
        var dt = (float)Math.Clamp(run.LastAt > 0 ? now - run.LastAt : 0, 0, 0.05);
        run.LastAt = now;
        if (!run.Busy(now)) return;
        var who = p.Actor;
        // Someone else's: only while they're near this player.
        var tooFar = who != self && (!stage.Root(self, out var viewer, out _, out _) || !stage.Root(who, out var theirs, out _, out _) || Vector3.Distance(theirs, viewer) > SeenWithin);
        if (tooFar || BodyRegistry.DrawnLalafell(who) || (!run.Milk && !HasPussy(who)))
        {
            run.Until = Math.Min(run.Until, now);
            run.DripUntil = Math.Min(run.DripUntil, now);
            foreach (var d in run.Drops) d.On = false;
            foreach (var j in run.Jets) j.Stop = Math.Min(j.Stop, now - 2);
            return;
        }
        var set = SetOf(who);
        var spots = SpotsOf(who);
        var sources = run.Milk ? 2 : 1;
        var standIn = pool.Get($"{run.Shape.Name}|{who:X}", run.Milk ? MilkColour : SquirtColour, run.Shape);
        var more = pool.Get($"{run.More.Name}|{who:X}", run.Milk ? MilkColour : SquirtColour, run.More);
        if (!stage.Root(who, out var standFrom, out _, out var bodySize)) return;
        var size = Math.Clamp(MathF.Max(bodySize, 0.3f), 0.3f, 3f);
        var thick = Math.Clamp(run.Milk ? set.MilkThickness : set.SquirtThickness, FluidSet.ThickLeast, FluidSet.ThickMost);
        var gravity = new Vector3(0, -9.8f, 0);
        Span<Vector3> at = stackalloc Vector3[2];
        Span<Vector3> dir = stackalloc Vector3[2];
        for (var s = 0; s < sources; s++)
            if (!Source(run, who, set, spots, s, out at[s], out dir[s])) return;
        // The floor under it: found as it starts, and again every second, dripping on and on as they move about.
        if (now - run.FloorAt > 1.0)
        {
            run.FloorAt = now;
            for (var s = 0; s < sources; s++) run.Floor[s] = stage.Floor(at[s], who);
        }

        // How hard it's coming now: squirting in gushes, each weaker; milk in squeezes.
        var t = now - run.Start;
        var strength = run.Milk ? FluidMath.MilkStrength(t, run.ByHand) : FluidMath.SquirtStrength(t);
        if (!run.Flowing(now)) strength = 0f;
        if (!run.Milk) run.Burst = PussyBusy(who);
        // Eased: a hose opening and closing, not a switch.
        run.Strength += (strength - run.Strength) * Math.Min(1f, dt * 14f);
        var power = Math.Clamp(run.Milk ? set.MilkPower : set.SquirtPower, FluidSet.PowerLeast, FluidSet.PowerMost);

        // The streams: each on while it's coming hard enough for it, the first always, the others only at its strongest;
        // squirting one gush with a stream or two beside it, milk fanned a little out of each nipple.
        var streams = run.Streams;
        for (var j = 0; j < streams; j++)
        {
            var jet = run.Jets[j];
            var on = jet.Stop > now;
            var want = strength > FluidMath.StreamNeeds(run.Milk, j) && !run.Burst && (!run.Milk || (run.Sides & (1 << (j % 2))) != 0);
            if (want && !on)
            {
                jet.Start = now;
                jet.Stop = now + 30;
                jet.Source = run.Milk ? j % 2 : 0;
                var spread = run.Milk ? 0.12f : j == 0 ? 0.015f : 0.06f;
                jet.Aim = Scatter() * 2f * spread;
                jet.Speed = (run.Milk ? 1.25f : 2.6f) * power * (0.92f + 0.16f * Next()) * (j == 0 ? 1f : 0.85f);
                jet.Width = (run.Milk ? 1.9f : j == 0 ? 1.6f : 1.0f) * size * thick * (0.9f + 0.2f * Next());
            }
            else if (!want && on) jet.Stop = now;
        }

        // The drops: thrown off the streams as they break up, going the way the stream goes, a little apart.
        var rate = run.Milk ? 18f : 45f;
        if (strength > 0.1f && !run.Burst && now >= run.NextDrop)
        {
            run.NextDrop = now + 1.0 / Math.Max(rate * strength, 1f);
            var count = Math.Max(1, (int)(rate * strength * Math.Max(dt, 0.016f)));
            for (var c = 0; c < count; c++)
            {
                if (run.Free() is not { } d) break;
                var stream = run.Jets[random.Next(Math.Max(1, run.Milk ? streams : 1 + (strength > 0.65f ? 2 : 0)))];
                if (stream.Stop <= now) stream = run.Jets[0];
                // Milked by hand with one breast held: only out of that one.
                if (run.Milk && (run.Sides & (1 << stream.Source)) == 0)
                {
                    if (streams < 2 || run.Jets[1 - stream.Source].Stop <= now) break;
                    stream = run.Jets[1 - stream.Source];
                }
                var s = stream.Source;
                var aim = Bones.SafeNormal(dir[s] + stream.Aim, dir[s]);
                var jitter = Scatter() * (run.Milk ? 0.1f : 0.14f);
                var speed = MathF.Max(stream.Speed, 0.5f) * (0.82f + 0.2f * Next()) * (0.55f + 0.45f * run.Strength);
                d.On = true;
                d.Down = false;
                d.Since = now;
                d.HangUntil = 0;
                d.Source = s;
                d.At = at[s];
                d.Speed = Bones.SafeNormal(aim + jitter, aim) * speed;
                d.Size = (run.Milk ? 0.7f + 0.5f * Next() : 0.4f + 0.45f * Next()) * size * thick;
                d.Floor = run.Floor[s];
            }
        }
        // Bursting: each gush a spray of drops out round what's in it, every way out of the opening, fast.
        if (run.Burst && strength > 0.1f)
        {
            var burst = (int)(140f * strength * Math.Max(dt, 0.016f));
            for (var c = 0; c < burst; c++)
            {
                if (run.Free() is not { } d) break;
                var way = Bones.SafeNormal(dir[0] * 0.8f + Scatter() * 2.2f, dir[0]);
                d.On = true;
                d.Down = false;
                d.Since = now;
                d.HangUntil = 0;
                d.Source = 0;
                d.At = at[0];
                d.Speed = way * (0.8f + 1.6f * Next()) * power * (0.5f + 0.5f * run.Strength);
                d.Size = (0.35f + 0.45f * Next()) * size * thick;
                d.Floor = run.Floor[0];
            }
        }
        // After: it drips, from the opening or each nipple, a drop at a time hanging there, growing, then falling.
        if (!run.Flowing(now) && now < run.DripUntil && now >= run.NextDrip)
        {
            var left = run.Steady ? 0.6f : (float)((run.DripUntil - now) / (run.Milk ? FluidMath.MilkDripsFor : FluidMath.SquirtDripsFor));
            run.NextDrip = now + FluidMath.DripGap(left, sources, random.NextDouble());
            if (run.Free() is { } d)
            {
                d.On = true;
                d.Down = false;
                d.Since = now;
                d.Source = random.Next(sources);
                d.HangUntil = now + 0.45 + random.NextDouble() * 0.6;
                d.At = at[d.Source];
                d.Speed = Vector3.Zero;
                d.Size = (run.Milk ? 1.2f : 1.0f) * (0.7f + 0.5f * Next()) * size * thick;
                d.Floor = run.Floor[d.Source];
            }
        }
        foreach (var d in run.Drops)
        {
            if (!d.On) continue;
            if (d.HangUntil > now)
            {
                d.At = at[Math.Min(d.Source, sources - 1)] + Vector3.UnitY * -0.002f * size;
                continue;
            }
            if (!d.Down)
            {
                d.Speed += gravity * dt;
                d.At += d.Speed * dt;
                var ground = stage.Ground(d.At, d.Floor, who);
                if (d.At.Y <= ground + 0.001f)
                {
                    d.Down = true;
                    d.Since = now;
                    d.At.Y = ground + 0.0012f;
                }
                else if (now - d.Since > 4) d.On = false;
            }
            else if (now - d.Since > 0.7) d.On = false;
        }

        // Onto the stand-in.
        if (standIn is not { Ready: true } || !standIn.Begin(pool, standFrom, 2f, run.Milk ? MilkFade : SquirtFade)) return;
        var moreBegun = more is { Ready: true } && more.Begin(pool, standFrom, 2f, run.Milk ? MilkFade : SquirtFade);
        // Squirt's drops are long along z; milk's round.
        var teardrop = !run.Milk;
        for (var k = 0; k < run.Drops.Length; k++)
        {
            var d = run.Drops[k];
            if (!d.On) continue;
            var target = k < run.Shape.Blobs ? standIn : moreBegun ? more! : null;
            if (target == null) continue;
            var index = k < run.Shape.Blobs ? k : k - run.Shape.Blobs;
            if (d.HangUntil > now)
            {
                // A drip hanging: growing, drawn down, long the way it'll fall.
                var grown = (float)Math.Clamp((now - d.Since) / Math.Max(d.HangUntil - d.Since, 0.05), 0.15, 1.0);
                var w = d.Size * grown;
                var hangAt = d.At - Vector3.UnitY * 0.004f * w;
                if (teardrop) target.Blob(index, hangAt, Bones.FromTo(Vector3.UnitZ, -Vector3.UnitY), new Vector3(w, w, w * (1f + 0.8f * grown)));
                else target.Blob(index, hangAt, Quaternion.Identity, new Vector3(w, w * (1f + 0.8f * grown), w));
                continue;
            }
            if (!d.Down)
            {
                var fast = d.Speed.Length();
                var way = Bones.SafeNormal(d.Speed, -Vector3.UnitY);
                var longer = 1f + Math.Clamp(fast / 3f, 0f, 1f) * (teardrop ? 0.5f : 1.2f);
                if (teardrop) target.Blob(index, d.At, Bones.FromTo(Vector3.UnitZ, way), new Vector3(d.Size, d.Size, d.Size * longer));
                else target.Blob(index, d.At, Bones.FromTo(Vector3.UnitY, way), new Vector3(d.Size, d.Size * longer, d.Size));
            }
            else
            {
                // On the floor: a wet streak the way it was going, quick to spread and quick to go (PoseKit's own: S&G's
                // round splash, 2.4 drops wide for over a second, read as a floor of discs once there were this many drops).
                var into = (float)(now - d.Since);
                var grow = Math.Min(1f, 0.5f + into / 0.12f) * (1f - Math.Clamp((into - 0.25f) / 0.45f, 0f, 1f));
                var heading = MathF.Atan2(d.Speed.X, d.Speed.Z);
                var along = 1.2f + Math.Clamp(new Vector2(d.Speed.X, d.Speed.Z).Length() / 2f, 0f, 1.6f);
                target.Blob(index, d.At, Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading), new Vector3(d.Size * 1.1f * grow, d.Size * 0.06f, d.Size * along * grow));
            }
        }
        // The streams: jet n the fluid that left the opening between n and n+1 lengths of time ago.
        var segment = run.Milk ? 0.11 : 0.14;
        Span<Vector3> points = stackalloc Vector3[StandIns.TubePoints];
        for (var j = 0; j < run.Jets.Length; j++)
        {
            var stream = run.Jets[j % streams];
            var part = j / streams;
            var s = stream.Source;
            if (now - stream.Stop >= 1.2 || stream.Start <= 0) continue;
            var aim = Bones.SafeNormal(dir[s] + stream.Aim, dir[s]);
            var v0 = aim * stream.Speed * (0.55f + 0.45f * MathF.Max(run.Strength, 0.25f));
            var lo = Math.Max(0, now - stream.Stop);
            var hi = now - stream.Start;
            for (var k = 0; k < 5; k++) points[k] = FluidMath.JetPoint(at[s], v0, segment, part, k, lo, hi, run.Floor[s]);
            if (Vector3.Distance(points[0], points[4]) <= 0.003f) continue;
            for (var k = 0; k < 5; k++)
            {
                var along = Bones.SafeNormal(points[Math.Min(k + 1, 4)] - points[Math.Max(k - 1, 0)], aim);
                // Thinner the further it's flown (stretched out, breaking up) and with how hard it's coming.
                var far = (part + k / 4f) / Run.Segments;
                var grow = stream.Width * (1f - 0.45f * far) * (0.65f + 0.35f * MathF.Max(run.Strength, 0.2f));
                standIn.Tube(j, k, points[k], FluidMath.TubeTurn(along, Vector3.UnitY), MathF.Max(grow, 0.0001f));
            }
        }
        standIn.End();
        if (moreBegun) more!.End();
    }
}
