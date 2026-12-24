using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// <summary>
/// Cum as Slappy &amp; Grabby does it: a shaft that comes throbs six times, each throb outside a hole shooting a rope and
/// loose drops from its tip; the pieces fly, land on the nearest skin or the floor, spread, and stay (<c>Cum.Keep.cs</c>).
/// This file holds the climaxes, the throbs' shots and the loose pieces; <c>Cum.Ropes.cs</c> the ropes;
/// <c>Cum.Draw.cs</c> puts them on the stand-ins. Stepped once a frame on the bone stage, after the bodies are posed.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Climax.cs, CumStrands.cs, CumKeep.cs,
/// numbers unchanged. Where PoseKit differs: every shooter is named (S&amp;G's "0 is you" is gone), a stand-in carries 62
/// blobs and 8 ropes against S&amp;G's 128 and 24, and only the pair's cum is shown, so nothing of strangers' expires.</remarks>
public sealed partial class Cum
{
    public const double ClimaxLength = 4.2;
    public static readonly double[] Pulses = [0.3, 1.0, 1.68, 2.32, 2.95, 3.55];
    public static readonly float[] PulseStrength = [1f, 0.85f, 0.62f, 0.42f, 0.28f, 0.16f];

    /// Each throb: the rope's length in points (0 none) and the loose drops with it.
    public static readonly int[] PulseRope = [6, 5, 4, 3, 0, 0];
    public static readonly int[] PulseDrops = [2, 2, 1, 1, 2, 1];

    /// Pairs this near the shooter get cum on them (m).
    public const float PairsWithin = 4f;

    /// Aimed: how much of the spread's scatter the shots keep.
    public const float AimSpread = 0.5f;

    public sealed class Piece
    {
        /// 0 free, 1 flying, 2 on the floor, 3 soaking away, 4 on someone's skin, 5 fading off it, 6 kept.
        public int Stage;
        /// Kept: where it was (2 the floor, 4 skin), for the one ahead of it to line up to.
        public int WasStage;
        public nint OnActor;
        public int OnVertex = -1;
        public int[] OnAround = [];
        /// On skin: which way it lies, in the body's own turn.
        public Vector3 OnLay;
        public Vector3 At, Speed, Lay;
        public float Size, Stretch, Floor, Streak;
        /// Its shooter's floor, as found when it was thrown; <see cref="Floor"/> is the ground under it now.
        public float Stand;
        public double Since;
        /// Part of a rope of drops: its id, and the piece behind it.
        public int Strand = -1, Next = -1;
        public nint From;
        /// Pee, not cum (PoseKit's own): its own look, and it washes off what it lands on.
        public bool Pee;
        /// Where it was thrown from.
        public Vector3 Start;
        /// A drop that fell off a run of kept cum: when that cum landed (-1: a shot of its own) and how many runs down.
        public double Born = -1;
        public int Depth;
    }

    public sealed class Climax
    {
        public nint Actor;
        public double At;
        public int PulseNext;
        public bool Inside;
    }

    private readonly Random random;
    private readonly ConcurrentQueue<(nint Actor, bool Inside)> asked = new();
    private readonly List<Climax> climaxes = [];
    private readonly List<(double At, int Strand, float Speed, float Size, float Stretch, float Strength, nint From, Vector3 Aim)> due = [];
    private readonly Dictionary<int, int> strandLast = [];
    private readonly Dictionary<nint, (bool Known, Vector3 At, Vector3 Dir)> tips = [];
    private Piece[] pieces = [];
    private double shotUntil;
    private int blobsPer = 62, tubesPer = 8;

    public Cum(Random? random = null) => this.random = random ?? new Random();

    /// Raised on the stepping thread as each throb of a climax happens: who, which throb, how strong, inside a hole.
    public event Action<nint, int, float, bool>? Throb;

    public IReadOnlyList<Piece> Pieces => pieces;
    public IReadOnlyList<Climax> Climaxes => climaxes;
    public bool Shooting(double now) => now < shotUntil;

    /// Someone comes: six throbs; outside a hole each one shoots. Any thread.
    public void Start(nint actor, bool inside)
    {
        if (actor != 0) asked.Enqueue((actor, inside));
    }

    /// Whether that one's climax is going (the stepping thread's view; a start just asked for counts).
    public bool Coming(nint actor, double now)
    {
        foreach (var (who, _) in asked)
            if (who == actor) return true;
        foreach (var c in climaxes)
            if (c.Actor == actor && now - c.At < ClimaxLength) return true;
        return false;
    }

    /// How far into its climax a shaft is (seconds), or -1.
    public double ClimaxTime(nint actor, double now)
    {
        foreach (var c in climaxes)
            if (c.Actor == actor && now - c.At < ClimaxLength) return now - c.At;
        return -1;
    }

    /// How much a shaft is lifted by its throbs at a time into its climax: tipped up and swollen by this (S&amp;G's ThrobShaft).
    public static float ThrobLift(double t)
    {
        var lift = 0f;
        for (var i = 0; i < Pulses.Length; i++)
        {
            var x = (float)(t - Pulses[i] + 0.05);
            if (x is > 0f and < 0.32f) lift += MathF.Sin(MathF.PI * x / 0.32f) * PulseStrength[i];
        }
        return lift;
    }

    private Vector3 RandomUnit() =>
        Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f) + new Vector3(1e-4f));

    private static Vector3 SafeNormal(Vector3 v, Vector3 otherwise) => v.LengthSquared() > 1e-12f && float.IsFinite(v.X + v.Y + v.Z) ? Vector3.Normalize(v) : otherwise;

    private static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        var d = Vector3.Dot(from, to);
        if (d > 0.99999f) return Quaternion.Identity;
        if (d < -0.99999f)
        {
            var axis = Vector3.Cross(from, MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1f + d));
    }

    /// How thick a rope is: somewhere between the two set; one rope's pieces all alike (by its number), a loose drop its own.
    private float RopeThickness(int rope, CumStyle style)
    {
        var r = rope < 0 ? (float)random.NextDouble() : MathF.Sin(rope * 12.9898f + 4.1f) * 43758.547f % 1f;
        return style.RopeMin + (style.RopeMax - style.RopeMin) * MathF.Abs(r);
    }

    /// How far this throb goes: somewhere between the two set.
    private float ShotDistance(CumStyle style) => style.DistanceMin + (style.DistanceMax - style.DistanceMin) * (float)random.NextDouble();

    /// The most anyone coming now wants: how many of the stand-ins' pieces may be used.
    private float AmountMost(ICumWorld world)
    {
        var most = 0.25f;
        foreach (var c in climaxes) most = MathF.Max(most, world.StyleOf(c.Actor).Amount);
        return most;
    }

    // A stream of pee needs many at once, whoever is or isn't coming.
    private int PiecesUsed(ICumWorld world) => Math.Clamp((int)MathF.Round(32f * MathF.Max(AmountMost(world), stepNow < wideUntil ? 3f : 0f)), 12, pieces.Length);

    private bool ShooterTip(ICumWorld world, nint from, out Vector3 at, out Vector3 dir)
    {
        if (tips.TryGetValue(from, out var known))
        {
            at = known.At;
            dir = known.Dir;
            return known.Known;
        }
        at = default;
        dir = Vector3.UnitZ;
        var ok = world.Alive(from) && world.Tip(from, out at, out dir);
        if (!ok)
        {
            at = default;
            dir = Vector3.UnitZ;
        }
        tips[from] = (ok, at, dir);
        return ok;
    }

    /// One throb's shots (a rope, a few drops) out of a shooter's tip, its own aim (S&amp;G's EmitPulse).
    private void EmitPulse(ICumWorld world, nint from, int pulse, double now)
    {
        if (!world.CumOn) return;
        var style = world.StyleOf(from);
        var strength = PulseStrength[pulse];
        var ropeLength = PulseRope[pulse];
        var baseSpeed = (1.5f + 2.5f * strength) * ShotDistance(style);
        // Spread: each throb aimed a little off the tip's way, its own way each time, the weaker ones more.
        var aim = RandomUnit() * (0.05f + 0.35f * style.Spread) * (1.2f - 0.4f * strength);
        // How much: a rope on the weak throbs too, a second rope on the strong ones.
        var amount = style.Amount;
        if (ropeLength == 0 && amount >= 1.4f && strength > 0.2f)
            ropeLength = 3;
        // Ropes only: every throb a rope, the weak ones short.
        if (!style.Droplets && ropeLength == 0)
            ropeLength = strength > 0.2f ? 3 : 2;
        if (amount < 0.6f && strength < 0.7f) ropeLength = 0;
        if (ropeLength > 0) StartRope(world, Math.Min(ropeLength, RopePoints), baseSpeed, strength, now, aim, from);
        if (ropeLength > 0 && amount >= 1.8f && strength >= 0.6f)
            StartRope(world, Math.Min(ropeLength, RopePoints), baseSpeed * 0.9f, strength * 0.85f, now + 0.05, aim + RandomUnit() * 0.08f, from);
        var drops = !style.Droplets ? 0 : (int)MathF.Floor(PulseDrops[pulse] * amount + (float)random.NextDouble());
        for (var d = 0; d < drops; d++)
            due.Add((now + 0.03 + random.NextDouble() * 0.12, -1, baseSpeed * (0.55f + 0.35f * (float)random.NextDouble()),
                0.7f + 0.6f * (float)random.NextDouble(), 1.2f + 0.8f * (float)random.NextDouble(), strength, from, aim));
    }

    /// Fluids: a bit of mess thrown from just off the skin; it flies and lands as a shot's loose drop does (S&amp;G's
    /// MessPiece). The stepping thread.
    /// <paramref name="pee"/>: pee, in its own look, washing off what it lands on; <paramref name="strand"/>: pieces of
    /// one strand (<see cref="NewStrand"/>) are drawn joined, as one stream.
    public Piece? Throw(ICumWorld world, nint from, Vector3 at, Vector3 speed, float size, float floor, double now, bool pee = false, int strand = -1)
    {
        if (pieces.Length == 0 || !world.CumOn) return null;
        if (pee) wideUntil = now + 2;
        var index = FreePiece(world);
        var p = pieces[index];
        p.Pee = pee;
        p.Born = -1;
        p.Depth = 0;
        p.Start = at;
        p.Stage = 1;
        p.At = at;
        p.Speed = speed;
        p.Size = size;
        p.Stretch = 1f;
        p.Floor = p.Stand = floor;
        p.From = from;
        p.Since = now;
        p.Strand = strand;
        p.Next = -1;
        p.OnActor = 0;
        p.OnVertex = -1;
        p.OnAround = [];
        p.Streak = 1.1f + 0.5f * (float)random.NextDouble();
        if (strand >= 0)
        {
            if (strandLast.TryGetValue(strand, out var ahead) && pieces[ahead].Strand == strand && pieces[ahead].Stage == 1) pieces[ahead].Next = index;
            strandLast[strand] = index;
            if (strandLast.Count > 256) strandLast.Clear();
        }
        shotUntil = Math.Max(shotUntil, now + 12);
        return p;
    }

    private int strandsGiven = 1_000_000;
    private double wideUntil, stepNow;

    /// A strand of its own for <see cref="Throw"/>, clear of the ropes' numbers.
    public int NewStrand() => ++strandsGiven;

    /// The look a piece is drawn and kept with: its shooter's, or pee's.
    private static CumStyle StyleOf(ICumWorld world, Piece p) => p.Pee ? CumStyle.Pee : world.StyleOf(p.From);

    /// A piece free for the next shot; none free, the one kept longest, else the one that's lain longest.
    private int FreePiece(ICumWorld world)
    {
        var oldest = -1;
        var kept = -1;
        var limit = PiecesUsed(world);
        for (var i = 0; i < limit; i++)
        {
            var p = pieces[i];
            if (p.Stage == 0) return i;
            if (p.Stage == 6)
            {
                if (kept < 0 || p.Since < pieces[kept].Since) kept = i;
                continue;
            }
            if (p.Stage >= 2 && (oldest < 0 || p.Since < pieces[oldest].Since)) oldest = i;
        }
        var pick = kept >= 0 ? kept : oldest >= 0 ? oldest : random.Next(limit);
        foreach (var p in pieces)
            if (p.Next == pick) p.Next = -1;
        return pick;
    }

    /// A frame on: climaxes asked for begin, throbs shoot, pieces and ropes fly, land and are kept; then everything is
    /// drawn. <paramref name="canvas"/> null steps without drawing (the console checks).
    public void Step(ICumWorld world, ICumCanvas? canvas, double now, float dt)
    {
        stepNow = now;
        if (canvas != null) (blobsPer, tubesPer) = (canvas.BlobsPer, canvas.TubesPer);
        if (pieces.Length != blobsPer * 2)
        {
            pieces = new Piece[blobsPer * 2];
            for (var i = 0; i < pieces.Length; i++) pieces[i] = new Piece();
            ropes = new Rope[tubesPer * 2];
            for (var i = 0; i < ropes.Length; i++) ropes[i] = new Rope();
        }
        while (asked.TryDequeue(out var a))
        {
            if (!world.Alive(a.Actor)) continue;
            // That shooter's last ropes still settling: kept as they are, not dropped for the new ones.
            foreach (var rope in ropes)
                if (rope.On && rope.From == a.Actor)
                {
                    KeepRope(world, rope, now);
                    rope.On = false;
                }
            due.RemoveAll(x => x.From == a.Actor);
            climaxes.RemoveAll(c => c.Actor == a.Actor);
            climaxes.Add(new Climax { Actor = a.Actor, At = now, Inside = a.Inside });
            shotUntil = Math.Max(shotUntil, now + ClimaxLength + 12);
        }
        Cleaning(world);
        StepTime(world, now);
        if (now <= shotUntil)
        {
            StepLive(world, now, dt);
            if (canvas != null) DrawLive(world, canvas, now);
        }
        StepKept(world, canvas, now);
    }

    private void StepLive(ICumWorld world, double now, float dt)
    {
        tips.Clear();
        // The throbs: at each, a rope and a few loose drops; in a hole nothing comes out.
        foreach (var c in climaxes)
        {
            var t = now - c.At;
            if (t >= ClimaxLength || c.PulseNext >= Pulses.Length || t < Pulses[c.PulseNext] || !world.Alive(c.Actor)) continue;
            Throb?.Invoke(c.Actor, c.PulseNext, PulseStrength[c.PulseNext], c.Inside);
            if (!c.Inside) EmitPulse(world, c.Actor, c.PulseNext, now);
            c.PulseNext++;
        }
        climaxes.RemoveAll(c => now - c.At > ClimaxLength + 1);
        for (var i = 0; i < due.Count;)
        {
            var d = due[i];
            if (now < d.At)
            {
                i++;
                continue;
            }
            if (!ShooterTip(world, d.From, out var tip, out var tipDir))
            {
                if (!world.Alive(d.From)) due.RemoveAt(i);
                else i++;
                continue;
            }
            due.RemoveAt(i);
            var style = world.StyleOf(d.From);
            var thick = style.Thickness * (0.85f + 0.15f * style.Amount);
            var index = FreePiece(world);
            var piece = pieces[index];
            // A loose drop is more scattered than a rope's pieces.
            var jitter = RandomUnit();
            var way = SafeNormal(tipDir + d.Aim + jitter * (0.1f + 0.3f * style.Spread) + Vector3.UnitY * 0.12f, tipDir);
            var speedNow = d.Speed;
            if (world.AimWay(d.From, tip, ref speedNow, out var aimedWay))
                way = SafeNormal(aimedWay + (d.Aim + jitter * (0.1f + 0.3f * style.Spread)) * AimSpread, aimedWay);
            piece.Stage = 1;
            piece.Pee = false;
            piece.Born = -1;
            piece.Depth = 0;
            piece.At = tip;
            piece.Speed = way * speedNow;
            piece.Size = d.Size * thick * RopeThickness(d.Strand, style) * (0.6f + 0.4f * d.Strength);
            piece.Stretch = d.Stretch;
            piece.Floor = piece.Stand = world.Floor(tip, d.From);
            piece.From = d.From;
            piece.Since = now;
            piece.Strand = d.Strand;
            piece.Next = -1;
            piece.OnActor = 0;
            piece.OnVertex = -1;
            piece.OnAround = [];
            piece.Streak = d.Strand >= 0 ? 1.5f + 0.6f * (float)random.NextDouble() : 1.1f + 0.5f * (float)random.NextDouble();
            if (d.Strand >= 0)
            {
                if (strandLast.TryGetValue(d.Strand, out var ahead) && pieces[ahead].Strand == d.Strand) pieces[ahead].Next = index;
                strandLast[d.Strand] = index;
            }
        }
        StepRopes(world, now, dt);
        var targets = world.Targets;
        foreach (var p in pieces)
        {
            switch (p.Stage)
            {
                case 1:
                {
                    p.Speed += new Vector3(0, -9.8f, 0) * dt;
                    var was = p.At;
                    p.At += p.Speed * dt;
                    // Onto someone's skin on the way: it sticks there; the shooter's own only once it's clear of the tip
                    // (by distance, not time: pressed against them, it lands at once).
                    var stuck = false;
                    foreach (var target in targets)
                    {
                        if (target == p.From && ShooterTip(world, target, out var ownTip, out _) && Vector3.Distance(p.At, ownTip) < 0.035f) continue;
                        // Pee starts at the skin itself (a pussy has no tip to be clear of): its owner's body can't catch
                        // it until it's well out, or every drop would stick where it came from.
                        if (target == p.From && p.Pee && Vector3.Distance(p.At, p.Start) < 0.14f) continue;
                        if (!world.HitSkin(target, was, p.At, 0.012f + 0.004f * p.Size, out var vertex, out var hitAt, out var hitNormal)) continue;
                        p.Stage = 4;
                        p.Since = now;
                        p.OnActor = target;
                        world.EyeHit(target, hitAt);
                        p.OnVertex = vertex;
                        p.OnAround = world.SkinAround(target, vertex);
                        p.At = hitAt;
                        // Which way it lies: along the way it was going, flat to the skin, kept in their own turn.
                        var slide = p.Speed - hitNormal * Vector3.Dot(p.Speed, hitNormal);
                        var lay = SafeNormal(slide, Vector3.Cross(hitNormal, Vector3.UnitX));
                        p.OnLay = world.Root(target, out _, out var targetTurn, out _) ? Vector3.Transform(lay, Quaternion.Inverse(targetTurn)) : lay;
                        stuck = true;
                        break;
                    }
                    if (stuck) break;
                    p.Floor = world.Ground(p.At, p.Stand, p.From);
                    if (p.At.Y <= p.Floor + 0.001f || now - p.Since > 4)
                    {
                        p.Lay = SafeNormal(new Vector3(p.Speed.X, 0, p.Speed.Z), Vector3.UnitZ);
                        p.At = new Vector3(p.At.X, p.Floor + 0.0012f, p.At.Z);
                        p.Stage = 2;
                        p.Since = now;
                    }
                    break;
                }
                case 4:
                {
                    // On skin: going with it; kept once the one behind it is down too.
                    if (world.SkinSpot(p.OnActor, p.OnVertex, p.OnAround, out var skinAt, out _, out _)) p.At = skinAt;
                    var behind = p.Next >= 0 ? pieces[p.Next] : null;
                    if (now - p.Since > 0.3 && (behind is not { Stage: 1 } || now - p.Since > 1.5) && KeepSkinBlob(world, p, behind, now))
                    {
                        p.WasStage = 4;
                        p.Stage = 6;
                        break;
                    }
                    if (now - p.Since > 7)
                    {
                        p.Stage = 5;
                        p.Since = now;
                    }
                    break;
                }
                case 5:
                    if (world.SkinSpot(p.OnActor, p.OnVertex, p.OnAround, out var fadingAt, out _, out _)) p.At = fadingAt;
                    if (now - p.Since > 2) Free(p);
                    break;
                case 2:
                {
                    var behind = p.Next >= 0 ? pieces[p.Next] : null;
                    if (now - p.Since > 0.4 && (behind is not { Stage: 1 } || now - p.Since > 2))
                    {
                        KeepFloorBlob(world, p, behind is { Stage: 2 or 3 } || behind is { Stage: 6, WasStage: 2 } ? behind : null, now);
                        p.WasStage = 2;
                        p.Stage = 6;
                    }
                    break;
                }
                case 3:
                    if (now - p.Since > 2.2) Free(p);
                    break;
            }
        }
        var busy = climaxes.Count > 0 || due.Count > 0 || Array.Exists(pieces, p => p.Stage is not (0 or 6)) || Array.Exists(ropes, r => r.On);
        if (!busy) shotUntil = 0;
    }

    private static void Free(Piece p)
    {
        p.Stage = 0;
        p.Pee = false;
        p.Strand = -1;
        p.Next = -1;
        p.OnActor = 0;
        p.OnVertex = -1;
        p.OnAround = [];
    }
}
