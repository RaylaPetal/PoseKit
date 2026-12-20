using System;
using System.Numerics;
using PoseKit.Body.Climax;

namespace PoseKit.Body.Fluids;

// The stringy drip (S&G's StringDrip.cs) and the pull-out rope (CumPullOut.cs). The string: something thick hanging out
// of a hole, or off a tip after it came: a bead that grows heavy, sags and draws out into a string, thinning in the
// middle, the blob at its end swinging as the body moves; long enough, it snaps, the end falls to a puddle and what's
// left springs back up to start again. A rope of nine points, the first held, drawn as two of the cum model's tubes end
// to end; the falling piece a third. The rope: a hole used long enough is full; pulled out of, a thick rope stretches
// from the opening to the tip, sagging, thinning, until it snaps a little way off, each half hanging from its end a
// moment; what's at the opening drips on as a stringy drip, and there's a mess round the opening.
public sealed unsafe partial class Fluids
{
    private const int StringPoints = FluidMath.StringPoints;

    private int stringSpot = -1;
    private int stringAsk = -1;
    private nint stringActor, stringAskActor;
    private double stringLastAt, stringUntil, stringFloorAt;
    private float stringSeg, stringSnapAt, stringFloor = float.NaN, stringMass, stringFallFloor = float.NaN, stringFallSeg, stringFallMass;
    private bool stringFalling;
    private readonly FluidMath.Bit[] stringRope = FluidMath.Bits(StringPoints);
    private readonly FluidMath.Bit[] stringFall = FluidMath.Bits(5);

    private bool StringOn => stringSpot >= 0 || stringAsk >= 0;

    /// A string out of someone's pussy (0), anus (1) or off their tip (2); nothing while one is going.
    private bool StartString(nint actor, int spot)
    {
        if (actor == 0 || StringOn) return false;
        stringAskActor = actor;
        stringAsk = Math.Clamp(spot, 0, 2);
        return true;
    }

    private void StepString(double now)
    {
        var dt = (float)Math.Clamp(stringLastAt > 0 ? now - stringLastAt : 0, 0, 0.033);
        stringLastAt = now;
        // After coming, not inside: the tip drips stringy from then.
        foreach (var p in people.Values)
        {
            if (p.TipDripAt <= 0 || now < p.TipDripAt) continue;
            p.TipDripAt = -1;
            StartString(p.Actor, 2);
        }
        if (stringAsk >= 0)
        {
            stringSpot = stringAsk;
            stringAsk = -1;
            stringActor = stringAskActor;
            stringUntil = now + (stringSpot == 2 ? 30 + random.NextDouble() * 30 : 14);
            stringFloor = float.NaN;
            stringFalling = false;
            NewString(Vector3.Zero, true);
        }
        if (stringSpot < 0) return;
        if (now > stringUntil && !stringFalling)
        {
            stringSpot = -1;
            return;
        }
        var who = stringActor;
        if (!stage.Alive(who) || BodyRegistry.DrawnLalafell(who))
        {
            stringSpot = -1;
            return;
        }
        Vector3 mouth;
        if (stringSpot == 2)
        {
            // The tip: hanging off it where its owner has cum come out.
            if (!stage.Tip(who, out mouth, out _)) return;
        }
        else
        {
            if (!Hole(who, stringSpot, out var opening, out var way)) return;
            mouth = opening + Bones.SafeNormal(-way, -Vector3.UnitY) * 0.003f;
        }
        // What it lands on, under the opening: looked at again every half second (they move, they get on the bed).
        if (float.IsNaN(stringFloor))
        {
            stringFloor = stage.Floor(mouth, who);
            stringFloorAt = now;
            NewString(mouth, true);
        }
        else if (now - stringFloorAt > 0.5)
        {
            stringFloor = stage.Floor(mouth, who);
            stringFloorAt = now;
        }
        // Its owner walked, knelt or was moved: the string goes with them, or it would trail behind as a long line.
        Carry(stringRope, mouth);
        if (dt > 0)
        {
            // Held at the opening, the rest hanging and swinging, drawing out as its weight pulls on it: the further
            // it's drawn, the faster, till it's long enough to snap.
            var stretch = stringSeg * (StringPoints - 1);
            stringSeg += dt * FluidMath.StringDraws(stringMass, stretch);
            FluidMath.Verlet(stringRope, dt, 0.985f);
            stringRope[0].At = stringRope[0].Was = mouth;
            for (var pass = 0; pass < 8; pass++)
            {
                stringRope[0].At = mouth;
                for (var i = 0; i + 1 < StringPoints; i++) FluidMath.Tie(stringRope[i], stringRope[i + 1], stringSeg, i == 0);
            }
            // Hanging down to the bed or floor: it lies on it, not through it.
            for (var i = 1; i < StringPoints; i++)
                if (stringRope[i].At.Y < stringFloor + 0.001f)
                {
                    stringRope[i].At.Y = stringFloor + 0.001f;
                    stringRope[i].Was.Y = stringRope[i].At.Y;
                }
            // Heavy at its end: grown at the bead a little while it hangs.
            stringMass = MathF.Min(1.4f, stringMass + dt * 0.12f);
            Leash(stringRope, MathF.Max(stringSeg * 2f, 0.01f));
            if (stretch >= stringSnapAt) SnapString(mouth, now);
            // No floor under it, or left far behind: the falling end is just gone.
            if (stringFalling && (Vector3.Distance(stringFall[0].At, mouth) > 2.5f || !float.IsFinite(stringFall[0].At.Y))) stringFalling = false;
            if (stringFalling)
            {
                if (float.IsNaN(stringFallFloor)) stringFallFloor = stage.Floor(stringFall[^1].At, who);
                FluidMath.Verlet(stringFall, dt, 0.995f);
                for (var pass = 0; pass < 4; pass++)
                    for (var i = 0; i + 1 < stringFall.Length; i++) FluidMath.Tie(stringFall[i], stringFall[i + 1], stringFallSeg, false);
                var lowest = float.MaxValue;
                foreach (var b in stringFall) lowest = MathF.Min(lowest, b.At.Y);
                if (!float.IsNaN(stringFallFloor) && lowest <= stringFallFloor + 0.002f)
                {
                    var at = stringFall[^1].At;
                    DripIntoPool(who, stringSpot, new Vector3(at.X, stringFallFloor + 0.0012f, at.Z), 0.45f + 0.5f * stringFallMass, now);
                    stringFalling = false;
                }
            }
        }
        DrawString(who, mouth);
    }

    /// The first point is held at <paramref name="mouth"/>: when that moved more than a hanging string follows by itself,
    /// every point moves with it.
    private static void Carry(FluidMath.Bit[] rope, Vector3 mouth)
    {
        var moved = mouth - rope[0].At;
        if (moved.LengthSquared() < 0.02f * 0.02f) return;
        foreach (var b in rope)
        {
            b.At += moved;
            b.Was += moved;
        }
    }

    /// No point further from the one before than <paramref name="most"/>: a string never draws as a line across the screen.
    private static void Leash(FluidMath.Bit[] rope, float most)
    {
        for (var i = 1; i < rope.Length; i++)
        {
            var gap = rope[i].At - rope[i - 1].At;
            var far = gap.Length();
            if (far <= most && float.IsFinite(far)) continue;
            rope[i].At = float.IsFinite(far) && far > 1e-6f ? rope[i - 1].At + gap / far * most : rope[i - 1].At;
            rope[i].Was = rope[i].At;
        }
    }

    private static void Near(FluidMath.Bit b, FluidMath.Bit held, float most)
    {
        var gap = b.At - held.At;
        var far = gap.Length();
        if (far <= most && float.IsFinite(far)) return;
        b.At = float.IsFinite(far) && far > 1e-6f ? held.At + gap / far * most : held.At;
        b.Was = b.At;
    }

    /// A new bead at the opening: all the points there, the string yet to draw out.
    private void NewString(Vector3 mouth, bool first)
    {
        stringSeg = 0.0012f;
        stringMass = first ? 0.35f : 0.15f;
        stringSnapAt = 0.035f + Next() * 0.06f;
        foreach (var b in stringRope) b.At = b.Was = mouth;
    }

    /// Long enough: it snaps two thirds of the way down; the end falls on its own, the rest springs back up.
    private void SnapString(Vector3 mouth, double now)
    {
        const int from = StringPoints - 5;
        for (var i = 0; i < 5; i++)
        {
            stringFall[i].At = stringRope[from + i].At;
            stringFall[i].Was = stringRope[from + i].Was;
        }
        stringFallSeg = stringSeg;
        stringFallMass = stringMass;
        stringFalling = true;
        stringFallFloor = float.NaN;
        var keep = stringRope[from].At;
        for (var i = from; i < StringPoints; i++)
        {
            stringRope[i].At = keep;
            stringRope[i].Was = keep + (mouth - keep) * 0.35f;
        }
        stringSeg *= 0.35f;
        stringMass = 0.15f;
        stringSnapAt = 0.035f + Next() * 0.06f;
        if (now > stringUntil - 5) stringUntil = now + 2;
    }

    /// The string as two tubes end to end (thick at the bead and the opening, thin where it's drawn out), the falling
    /// piece as a third, in its owner's colour and thickness.
    private void DrawString(nint who, Vector3 mouth)
    {
        var style = stage.StyleOf(who);
        if (pool.Get($"string|{style.Look}", style.Colour) is not { Ready: true } standIn || !standIn.Begin(pool, mouth, 3f, ThinFade)) return;
        if (!stage.Camera(out var camera)) camera = mouth + Vector3.UnitZ;
        var thick = Math.Clamp(style.Thickness, 0.4f, 2.5f);
        var thin = FluidMath.StringThin(stringSeg * (StringPoints - 1));
        for (var tube = 0; tube < (stringFalling ? 3 : 2); tube++)
            for (var k = 0; k < StandIns.TubePoints; k++)
            {
                var bits = tube == 2 ? stringFall : stringRope;
                var first = tube == 1 ? 4 : 0;
                var p = bits[first + k].At;
                var along = Bones.SafeNormal(bits[first + Math.Min(k + 1, 4)].At - bits[first + Math.Max(k - 1, 0)].At, -Vector3.UnitY);
                var width = tube == 2 ? 0.5f + (0.9f + 0.9f * stringFallMass - 0.5f) * (k / 4f) : FluidMath.StringWidth(first + k, thin, stringMass);
                standIn.Tube(tube, k, p, FluidMath.TubeTurn(along, camera - p), MathF.Max(width * thick * ThinWider, 0.0001f));
            }
        standIn.End();
    }

    // ---------------------------------------------------------------- hole use, the full hole's drips, the rope

    private Person? pullOwner;
    private int pullHole = -1;
    private nint pullGiver;
    private readonly FluidMath.Bit[] pullRope = FluidMath.Bits(StringPoints);
    private float pullSeg, pullTipSeg, pullBreakAt;
    private bool pullMessDone, pullBroken;
    private double pullStart, pullBrokeAt, pullLastAt;

    private static bool Full(Person p, int hole) => p.Used[hole] >= FluidMath.FullAfter;

    /// One body's holes: how long each has been used, a full one dripping while in use and a while after, the rope when
    /// it's pulled out of, and a hole just come in dripping out for a minute.
    private void HoleUse(Person p, double now, float dt)
    {
        var who = p.Actor;
        // Which hole something's in now, and whose: paired in a DPS, and its tip past the opening (paired isn't in: it's
        // pulled out while the pair carries on).
        Span<nint> inNow = stackalloc nint[2];
        foreach (var link in state.Links)
        {
            if (link.Receiver != who || link.Giver == who || link.Giver == 0 || link.Spot is not (Spot.Pussy or Spot.Anus)) continue;
            var h = HoleOf(link.Spot);
            if (!Hole(who, h, out var opening, out var way) || !stage.BareTip(link.Giver, out var tip, out _)) continue;
            var depth = Vector3.Dot(tip - opening, Bones.SafeNormal(way, Vector3.UnitY));
            if (depth > -0.01f && Vector3.Distance(tip, opening) < 0.3f) inNow[h] = link.Giver;
            else if (p.WasIn[h]) p.Giver[h] = link.Giver;
        }
        for (var h = 0; h < 2; h++)
        {
            var mine = pullOwner == p && pullHole == h;
            if (inNow[h] != 0)
            {
                p.Used[h] += dt;
                p.Giver[h] = inNow[h];
                p.LastIn[h] = now;
                p.WasIn[h] = true;
                // Back in before the rope snapped: it was a stroke coming out; gone again.
                if (mine && !pullBroken) pullHole = -1;
                // Full: the rope's stand-in made ahead of time, so it shows the moment it's pulled out.
                if (Full(p, h) && pullHole < 0) pool.Get(RopeKey(who, out var colour), colour);
            }
            else if (p.WasIn[h])
            {
                p.WasIn[h] = false;
                if (Full(p, h) && pullHole < 0) StartPullRope(p, h, p.Giver[h], now);
            }
            mine = pullOwner == p && pullHole == h;
            // Full: dripping, in use and a while after.
            if (FluidMath.FullDrips(p.Used[h], now - p.LastIn[h]) && now >= p.NextDrip[h] && !DripBusy && !StringOn && !mine && StartDrip(who, h, now))
                p.NextDrip[h] = now + FluidMath.DripsAgain(random.NextDouble());
            // Just come in: it drips out, now and every few seconds for a minute, till it's pushed out.
            if (now < p.FillUntil[h] && now >= p.FillNext[h] && !DripBusy && !StringOn && floodHole < 0 && !mine && StartDrip(who, h, now))
                p.FillNext[h] = now + FluidMath.DripsAgain(random.NextDouble());
        }
    }

    private string RopeKey(nint who, out Vector3 colour)
    {
        var style = stage.StyleOf(who);
        colour = style.Colour;
        return $"rope|{style.Look}";
    }

    private void StartPullRope(Person p, int hole, nint giver, double now)
    {
        if (!Hole(p.Actor, hole, out var opening, out var way)) return;
        if (!stage.BareTip(giver, out var tip, out _)) tip = opening;
        var mouth = opening + Bones.SafeNormal(-way, -Vector3.UnitY) * 0.003f;
        pullOwner = p;
        pullHole = hole;
        pullGiver = giver;
        pullBroken = false;
        pullStart = now;
        pullLastAt = now;
        pullBreakAt = 0.06f + Next() * 0.08f;
        for (var i = 0; i < StringPoints; i++) pullRope[i].At = pullRope[i].Was = Vector3.Lerp(mouth, tip, i / (float)(StringPoints - 1));
        pullSeg = MathF.Max(Vector3.Distance(mouth, tip) / (StringPoints - 1), 0.002f);
        pullTipSeg = pullSeg;
        pullMessDone = false;
    }

    /// The mess round the opening, once it's really out (not a stroke coming out and going back in): three bits thrown
    /// at the skin from just off it.
    private void PullMess(nint who, Vector3 mouth, Vector3 outward, double now)
    {
        var thick = Math.Clamp(stage.StyleOf(who).Thickness, 0.4f, 2.5f);
        var floor = stage.Floor(mouth, who);
        var side = Bones.SafeNormal(Vector3.Cross(outward, Vector3.UnitY), Vector3.UnitX);
        var up = Bones.SafeNormal(Vector3.Cross(side, outward), Vector3.UnitY);
        for (var k = 0; k < 3; k++)
        {
            var a = Next() * MathF.PI * 2;
            var round = side * MathF.Cos(a) + up * MathF.Sin(a);
            stage.Cum.Throw(stage, who, mouth + outward * 0.014f + round * (0.006f + 0.01f * Next()), -outward * 0.9f, thick * (0.45f + 0.35f * Next()), floor, now);
        }
    }

    private void BreakRope(double now)
    {
        pullBroken = true;
        pullBrokeAt = now;
        // The middle point given to neither half: each half's end where it snapped.
        pullRope[4].At = pullRope[4].Was = Vector3.Lerp(pullRope[3].At, pullRope[4].At, 0.5f);
    }

    private void StepPullRope(double now)
    {
        var dt = (float)Math.Clamp(now - pullLastAt, 0, 0.05);
        pullLastAt = now;
        if (pullOwner is not { } p || !stage.Alive(p.Actor) || !Hole(p.Actor, pullHole, out var opening, out var way))
        {
            pullHole = -1;
            return;
        }
        var who = p.Actor;
        var outward = Bones.SafeNormal(-way, -Vector3.UnitY);
        var mouth = opening + outward * 0.003f;
        var tip = pullRope[^1].At;
        var tipKnown = stage.Alive(pullGiver) && stage.BareTip(pullGiver, out tip, out _);
        if (!tipKnown)
        {
            tip = pullRope[^1].At;
            if (!pullBroken) BreakRope(now);
        }
        if (!pullMessDone && now - pullStart > 0.3)
        {
            pullMessDone = true;
            PullMess(who, mouth, outward, now);
        }
        if (dt > 0)
        {
            if (!pullBroken)
            {
                var far = Vector3.Distance(mouth, tip);
                // Drawn out as they part, a little slack so it sags; held a moment however fast it's pulled out, and
                // never past a long way.
                pullSeg = MathF.Max(pullSeg, far * 1.06f / (StringPoints - 1));
                pullTipSeg = pullSeg;
                if ((far > pullBreakAt && now - pullStart > 0.6) || far > 0.35f || now - pullStart > 6) BreakRope(now);
            }
            else
            {
                // The opening's half drawn back up; the tip's hangs and drips down a little, heavy at its end.
                pullSeg = MathF.Max(0.0008f, pullSeg * MathF.Exp(-dt * 1.6f));
                pullTipSeg = MathF.Min(0.011f, pullTipSeg + dt * 0.004f);
            }
            FluidMath.Verlet(pullRope, dt, 0.97f);
            for (var pass = 0; pass < 10; pass++)
            {
                pullRope[0].At = mouth;
                if (tipKnown) pullRope[^1].At = tip;
                if (!pullBroken)
                    for (var i = 0; i + 1 < StringPoints; i++) FluidMath.Tie(pullRope[i], pullRope[i + 1], pullSeg, false);
                else
                {
                    // Two halves: one from the opening, one from the tip, nothing between them.
                    for (var i = 0; i < 4; i++) FluidMath.Tie(pullRope[i], pullRope[i + 1], pullSeg, i == 0);
                    for (var i = StringPoints - 1; i > 5; i--) FluidMath.Tie(pullRope[i], pullRope[i - 1], pullTipSeg, i == StringPoints - 1);
                }
            }
            pullRope[0].At = pullRope[0].Was = mouth;
            if (tipKnown) pullRope[^1].At = pullRope[^1].Was = tip;
            // Whole: never longer than it breaks at. Broken: each half within reach of its own end.
            var most = MathF.Max(MathF.Max(pullSeg, pullTipSeg) * 2f, 0.01f);
            for (var i = 1; i < (pullBroken ? 5 : StringPoints - 1); i++) Near(pullRope[i], pullRope[i - 1], most);
            if (pullBroken)
                for (var i = StringPoints - 2; i >= 5; i--) Near(pullRope[i], pullRope[i + 1], most);
        }
        // Each half fading: the opening's quickly (it drips on as a stringy drip), the tip's after hanging a while.
        var holeFade = pullBroken ? 1f - (float)Math.Clamp((now - pullBrokeAt) / 1.4, 0, 1) : 1f;
        var tipFade = pullBroken ? 1f - (float)Math.Clamp((now - pullBrokeAt - 2.5) / 1.5, 0, 1) : 1f;
        if (pullBroken && holeFade <= 0f && !StringOn) StartString(who, pullHole);
        if (pullBroken && holeFade <= 0f && tipFade <= 0f)
        {
            pullHole = -1;
            return;
        }
        // On its stand-in: two of the cum model's tubes end to end (after it snaps, one each half), thick at the ends,
        // thin where it's drawn out.
        if (pool.Get(RopeKey(who, out var colour), colour) is not { Ready: true } standIn || !standIn.Begin(pool, mouth, 3f, ThinFade)) return;
        if (!stage.Camera(out var camera)) camera = mouth + Vector3.UnitZ;
        var thick = Math.Clamp(stage.StyleOf(who).Thickness, 0.4f, 2.5f);
        var thin = FluidMath.RopeThin(pullSeg * (StringPoints - 1));
        for (var tube = 0; tube < 2; tube++)
        {
            var (first, step, count) = tube == 0 ? (0, 1, 5) : (StringPoints - 1, -1, pullBroken ? 4 : 5);
            for (var k = 0; k < StandIns.TubePoints; k++)
            {
                var i = first + Math.Min(k, count - 1) * step;
                var at = pullRope[i].At;
                var next = pullRope[Math.Clamp(i + step, 0, StringPoints - 1)].At;
                var back = pullRope[Math.Clamp(i - step, 0, StringPoints - 1)].At;
                var along = Bones.SafeNormal(k == StandIns.TubePoints - 1 ? at - back : next - back, -Vector3.UnitY);
                var width = FluidMath.RopeWidth(i, thin) * thick * (i <= 4 ? holeFade : tipFade);
                standIn.Tube(tube, k, at, FluidMath.TubeTurn(along, camera - at), MathF.Max(width * 1.3f, 0.0001f));
            }
        }
        standIn.End();
    }
}
