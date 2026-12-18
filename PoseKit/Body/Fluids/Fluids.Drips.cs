using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Climax;

namespace PoseKit.Body.Fluids;

// Drips out of a hole (S&G's DripTest.cs) and the puddle under it (DripPuddle.cs). One stand-in carries three sets of
// pieces: a drip (its head stays at the opening, its tail hangs and runs down), a drop, a puddle. Each set goes round:
// out at the opening, hangs longer and thinner, lets go of a drop, the drop falls to the floor, a splash there that
// spreads then sinks away, and waits. Every drop that lands adds to the one puddle under that hole.
public sealed unsafe partial class Fluids
{
    private const float DripCapsuleLength = 0.02f;
    // The drop and the puddle on the drip model's one blob (3.2 mm): S&G's drop is 3.2 x 4.2 x 3.1 mm, its puddle a
    // 12 mm disc 2.4 mm high lying on its bone; its drip tapers from 4 mm at the head to 3.4 mm at the tail.
    private static readonly Vector3 DropShape = new(1f, 4.2f / 3.2f, 3.1f / 3.2f), PuddleShape = new(12f / 3.2f, 1.2f / 3.2f, 11.82f / 3.2f);
    private const float DripTailWidth = 0.85f;
    /// PoseKit's own look: at S&G's width and 60% see-through, a drip or a string couldn't be made out against skin.
    private const float ThinFade = 0.25f, ThinWider = 1.6f;

    private enum DripStage { Idle, Out, Hang, Snap, Fall, Puddle, Sink }

    private sealed class DripSet
    {
        public DripStage Stage;
        public double At, Wait;
        public float Length, Width = 1f, Most;
        public Vector3 Tail, TailSpeed;
        public Vector3 Drop, DropSpeed;
        public float Floor;
        public Vector3 Puddle;
        public float PuddleSize, PuddleSink;
        public float Size = 1f;
    }

    private readonly DripSet[] dripSets = [new(), new(), new()];
    private nint dripActor;
    private int dripSpot;
    private int dripStarts;
    private double dripNextStart, dripUntil, dripLastAt;

    private bool DripBusy => dripStarts > 0 || Array.Exists(dripSets, s => s.Stage != DripStage.Idle);

    /// A few drips out of someone's pussy (0) or anus (1), one after another; nothing while others are still going.
    private bool StartDrip(nint actor, int hole, double now)
    {
        if (actor == 0 || DripBusy) return false;
        dripActor = actor;
        dripSpot = Math.Clamp(hole, 0, 1);
        dripStarts = 3;
        dripNextStart = now;
        dripUntil = now + 15;
        return true;
    }

    private void StopDrips()
    {
        dripStarts = 0;
        foreach (var s in dripSets) s.Stage = DripStage.Idle;
        dripUntil = 0;
    }

    private void StepDrips(double now)
    {
        var dt = (float)Math.Clamp(dripLastAt > 0 ? now - dripLastAt : 0, 0, 0.05);
        dripLastAt = now;
        if (now > dripUntil && !DripBusy) return;
        var who = dripActor;
        if (!stage.Alive(who) || BodyRegistry.DrawnLalafell(who))
        {
            StopDrips();
            return;
        }
        var style = stage.StyleOf(who);
        var standIn = pool.Get($"drip|{style.Look}", style.Colour, StandInShape.Drip);
        if (!stage.Root(who, out var rootAt, out var bodyTurn, out var bodySize)) return;
        var size = Math.Clamp(MathF.Max(bodySize, 0.3f), 0.3f, 3f);
        if (!Hole(who, dripSpot, out var opening, out var way)) return;
        var outward = Bones.SafeNormal(-way, -Vector3.UnitY);
        var mouth = opening + outward * 0.004f * size;
        var gravity = new Vector3(0, -9.8f, 0);

        // New drips: started one after another, a little apart.
        foreach (var s in dripSets)
        {
            if (s.Stage != DripStage.Idle || dripStarts <= 0 || now < dripNextStart) continue;
            dripStarts--;
            dripNextStart = now + 0.5 + random.NextDouble() * 0.6;
            s.Stage = DripStage.Out;
            s.At = now;
            s.Size = (0.8f + Next() * 0.5f) * Math.Clamp(style.Thickness, 0.4f, 2.5f);
            s.Most = (0.035f + Next() * 0.035f) * size * s.Size;
            s.Length = 0;
            s.Width = 1f;
            s.Tail = mouth;
            s.TailSpeed = Vector3.Zero;
        }

        foreach (var s in dripSets)
        {
            var t = (float)(now - s.At);
            switch (s.Stage)
            {
                case DripStage.Out:
                    // Out of the opening: grows from nothing, the tail sliding out along the way out.
                    s.Length = DripCapsuleLength * size * Math.Min(t / 0.35f, 1f);
                    s.Tail = mouth + outward * s.Length;
                    if (t >= 0.35f) (s.Stage, s.At) = (DripStage.Hang, now);
                    break;
                case DripStage.Hang:
                {
                    // Hanging from the opening: the tail a weight on a spring, pulled down, longer and thinner as it goes.
                    s.Length = MathF.Min(s.Length + dt * (0.012f + 0.02f * Next()) * size, s.Most);
                    s.Width = MathF.Max(0.45f, 1f - 0.5f * s.Length / MathF.Max(s.Most, 1e-4f));
                    var want = mouth + Bones.SafeNormal(Vector3.Normalize(gravity) * 0.85f + outward * 0.15f, -Vector3.UnitY) * s.Length;
                    var pull = (want - s.Tail) * 120f - s.TailSpeed * 10f;
                    s.TailSpeed += pull * dt;
                    s.Tail += s.TailSpeed * dt;
                    var arm = s.Tail - mouth;
                    if (arm.Length() > s.Length * 1.2f && arm.Length() > 1e-5f) s.Tail = mouth + arm / arm.Length() * s.Length * 1.2f;
                    if (s.Length >= s.Most - 1e-5f && t > 0.4f)
                    {
                        // It lets go: a drop from the tail, falling; the drip snaps back up.
                        (s.Stage, s.At) = (DripStage.Snap, now);
                        s.Drop = s.Tail;
                        s.DropSpeed = s.TailSpeed * 0.5f;
                        s.Floor = stage.Floor(s.Drop, who);
                    }
                    break;
                }
                case DripStage.Snap:
                    s.Length = MathF.Max(0f, s.Length * (1f - dt * 10f));
                    s.Tail = mouth + Bones.SafeNormal(s.Tail - mouth, outward) * s.Length;
                    StepDrop(s, gravity, dt, now);
                    if (t > 0.3f && s.Stage == DripStage.Snap) s.Stage = DripStage.Fall;
                    break;
                case DripStage.Fall:
                    StepDrop(s, gravity, dt, now);
                    break;
                case DripStage.Puddle:
                    // On the floor: a splash, then it's part of the puddle.
                    s.PuddleSize = Math.Min(1f, 0.35f + t / 0.5f) * s.Size;
                    if (t > 0.35f) (s.Stage, s.At) = (DripStage.Sink, now);
                    break;
                case DripStage.Sink:
                    s.PuddleSink = Math.Min(t / 0.5f, 1f);
                    if (t >= 0.5f)
                    {
                        s.Stage = DripStage.Idle;
                        s.Wait = now + 0.3 + random.NextDouble() * 1.5;
                    }
                    break;
            }
        }

        if (standIn is not { Ready: true } || !standIn.Begin(pool, rootAt, 2f, ThinFade)) return;
        for (var k = 0; k < dripSets.Length; k++)
        {
            var s = dripSets[k];
            if (s.Stage is DripStage.Out or DripStage.Hang || (s.Stage == DripStage.Snap && s.Length > 1e-4f))
            {
                // The capsule from head to tail: its first ring at the opening, its last on the tail.
                var along = s.Tail - mouth;
                var turn = Bones.FromTo(Vector3.UnitZ, Bones.SafeNormal(along, outward));
                var widthGrow = size * s.Size * s.Width * ThinWider;
                for (var ring = 0; ring < StandIns.TubePoints; ring++)
                {
                    var f = ring / (float)(StandIns.TubePoints - 1);
                    standIn.Tube(k, ring, mouth + along * f, turn, widthGrow * (1f + (DripTailWidth - 1f) * f));
                }
            }
            if (s.Stage is DripStage.Snap or DripStage.Fall)
                standIn.Blob(2 * k, s.Drop, Bones.FromTo(Vector3.UnitY, Bones.SafeNormal(-s.DropSpeed, Vector3.UnitY)), DropShape * (size * s.Size * ThinWider));
            if (s.Stage is DripStage.Puddle or DripStage.Sink)
            {
                var grow = 1.8f * size * s.PuddleSize * (1f - 0.6f * s.PuddleSink);
                var at = s.Puddle - Vector3.UnitY * (0.003f * size * s.PuddleSink) + Vector3.UnitY * (0.0012f * grow);
                standIn.Blob(2 * k + 1, at, bodyTurn, PuddleShape * grow);
            }
        }
        standIn.End();
    }

    /// A falling drop a frame on: gravity, and the floor under it reached, a splash there.
    private void StepDrop(DripSet s, Vector3 gravity, float dt, double now)
    {
        s.DropSpeed += gravity * dt;
        s.Drop += s.DropSpeed * dt;
        if (s.Drop.Y > s.Floor + 0.001f) return;
        s.Puddle = new Vector3(s.Drop.X, s.Floor + 0.0015f, s.Drop.Z);
        DripIntoPool(dripActor, dripSpot, new Vector3(s.Drop.X, s.Floor + 0.0012f, s.Drop.Z), 0.3f * s.Size, now);
        s.PuddleSize = 0.35f * s.Size;
        s.PuddleSink = 0;
        s.Stage = DripStage.Puddle;
        s.At = now;
    }

    // ---------------------------------------------------------------- the puddle under a hole

    private sealed class Puddle
    {
        public Cum.KeptBlob Blob = null!;
        public Vector3 Centre;
        public float Volume, Width, Wants, DripFor;
        public double LastAt;
    }

    private readonly Dictionary<(nint Owner, int Hole), Puddle> pools = [];
    private double poolsLastAt;

    /// A drop landed here from someone's hole (2: their tip): into the puddle under it, grown by this much; moved away,
    /// a new one starts there and the old one is left where it is.
    private void DripIntoPool(nint owner, int hole, Vector3 at, float amount, double now)
    {
        var key = (owner, hole);
        if (!pools.TryGetValue(key, out var pool) || Vector3.Distance(new Vector3(pool.Centre.X, 0, pool.Centre.Z), new Vector3(at.X, 0, at.Z)) > 0.35f ||
            MathF.Abs(pool.Centre.Y - at.Y) > 0.2f || !stage.Cum.StillKept(pool.Blob))
        {
            if (pools.Count > 16) pools.Clear();
            pool = new Puddle { Centre = at, LastAt = now };
            pool.Blob = stage.Cum.AddFloorBlob(owner, stage.StyleOf(owner), at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Next() * MathF.PI * 2), new Vector3(0.0001f), now);
            pools[key] = pool;
        }
        pool.Volume += amount;
        // The time since the last drop counts: a gap of a few seconds between drops is still dripping.
        pool.DripFor += (float)Math.Min(now - pool.LastAt, 3.0);
        pool.LastAt = now;
        // It creeps a little toward where the drops fall, as a puddle being fed would.
        pool.Centre = Vector3.Lerp(pool.Centre, at, 0.06f);
        pool.Wants = FluidMath.PuddleWants(pool.DripFor);
    }

    /// Each puddle spreading out to its size over a second or so; true while any still is.
    private bool StepPools(double now)
    {
        if (pools.Count == 0) return false;
        var dt = (float)Math.Clamp(now - poolsLastAt, 0, 0.1);
        poolsLastAt = now;
        var growing = false;
        List<(nint, int)>? gone = null;
        foreach (var (key, pool) in pools)
        {
            if (!stage.Cum.StillKept(pool.Blob))
            {
                (gone ??= []).Add(key);
                continue;
            }
            var ease = 1f - MathF.Exp(-dt / 0.6f);
            pool.Width += (pool.Wants - pool.Width) * ease;
            pool.Blob.Centre += (pool.Centre - pool.Blob.Centre) * ease;
            pool.Blob.Stretch = FluidMath.PuddleStretch(pool.Width);
            growing |= MathF.Abs(pool.Wants - pool.Width) > 0.01f;
        }
        if (gone != null)
            foreach (var key in gone) pools.Remove(key);
        return growing;
    }
}
