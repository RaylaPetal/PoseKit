using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Climax;

namespace PoseKit.Body.Fluids;

/// <summary>
/// Cum at the mouth and smeared by a hand (PoseKit's own; S&amp;G has neither): what <see cref="Climax.MouthCum"/> and
/// <see cref="Climax.RubClean"/> ask of the kept cum. Everything here waits in the queue for the stepping thread.
/// </summary>
public sealed unsafe partial class Fluids
{
    private readonly List<(nint On, nint From, double At, bool Pee)> lipsDue = [];

    private bool Mouth(nint who, out Vector3 opening, out Vector3 outward, out float size)
    {
        opening = outward = default;
        size = 1f;
        if (stage.BodyNow(who) is not { } body || !BodySpots.World(body, Spot.Mouth, dps.HoleOf(who, Spot.Mouth), out opening, out var way, out _, out _)) return false;
        outward = Bones.SafeNormal(-way, Vector3.UnitZ);
        size = Math.Clamp(body.Size, 0.3f, 3f);
        return true;
    }

    /// A shaft came in this mouth: a little shows on the lips, a bit more with each of the later throbs.
    public void MouthTakes(nint on, nint from, bool pee = false) => asked.Enqueue(now =>
    {
        if (lipsDue.Count > 16) lipsDue.Clear();
        foreach (var after in new[] { 1.1, 2.4, 3.6 }) lipsDue.Add((on, from, now + after, pee));
    });

    /// Swallowed: what was on the lips goes.
    public void MouthSwallows(nint on) => asked.Enqueue(now =>
    {
        lipsDue.RemoveAll(l => l.On == on);
        if (Mouth(on, out var opening, out _, out var size)) stage.Cum.CleanNear(on, opening, 0.03f * size);
    });

    /// Spat out: a few pieces out of the mouth and down, and a run down the chin.
    public void MouthSpits(nint on, nint from, bool pee = false) => asked.Enqueue(now =>
    {
        lipsDue.RemoveAll(l => l.On == on);
        if (!stage.Alive(on) || !Mouth(on, out var opening, out var outward, out var size)) return;
        var shooter = stage.Alive(from) ? from : on;
        var floor = stage.Floor(opening, on);
        for (var k = 0; k < 3; k++)
        {
            var speed = outward * (0.35f + 0.3f * Next()) - Vector3.UnitY * (0.3f + 0.3f * Next()) + new Vector3(Next() - 0.5f, 0f, Next() - 0.5f) * 0.15f;
            stage.Cum.Throw(stage, shooter, opening + outward * 0.015f * size, speed, 0.35f + 0.25f * Next(), floor, now, pee: pee);
        }
        var below = opening - Vector3.UnitY * 0.014f * size;
        if (stage.HitSkin(on, below + outward * 0.04f, below - outward * 0.03f, 0.03f, out var vertex, out _, out _))
            stage.Cum.KeepRunOnSkin(stage, shooter, on, vertex, 4 + random.Next(3), 0.55f + 0.25f * Next(), now, style: pee ? CumStyle.Pee : null);
    });

    /// A hand rubbing over cum on the skin: a few thin streaks laid outward from the spot, <paramref name="reach"/> metres
    /// out. Only where there's cum to smear.
    public void Smear(nint on, nint from, Vector3 local, Vector3 normal, float reach) => asked.Enqueue(now =>
    {
        if (!stage.Alive(on) || stage.BodyNow(on) is not { } body) return;
        var spot = body.ToWorld(local);
        if (!stage.Cum.KeptNear(stage, on, spot, 0.07f * body.Size)) return;
        var facing = Bones.SafeNormal(body.DirToWorld(normal), Vector3.UnitZ);
        var across = Bones.SafeNormal(Vector3.Cross(facing, Vector3.UnitY), Vector3.UnitX);
        var along = Vector3.Cross(across, facing);
        for (var k = 0; k < 3; k++)
        {
            var round = Next() * MathF.PI * 2;
            var out_ = across * MathF.Cos(round) + along * MathF.Sin(round);
            var at = spot + out_ * reach * (0.6f + 0.4f * Next());
            if (!stage.HitSkin(on, at + facing * 0.05f, at - facing * 0.04f, 0.03f, out var vertex, out _, out _)) continue;
            stage.Cum.KeepOnSkin(stage, stage.Alive(from) ? from : on, on, vertex, 0.22f + 0.2f * Next(), body.DirToModel(out_), now);
        }
    });

    /// A hand wiped it off: everything round the spot gone.
    public void WipeOff(nint on, Vector3 local, float within) => asked.Enqueue(_ =>
    {
        if (stage.BodyNow(on) is { } body) stage.Cum.CleanNear(on, body.ToWorld(local), within * body.Size);
    });

    private void StepMouth(double now)
    {
        for (var i = lipsDue.Count - 1; i >= 0; i--)
        {
            var (on, from, at, pee) = lipsDue[i];
            if (now < at) continue;
            lipsDue.RemoveAt(i);
            if (!stage.Alive(on) || !Mouth(on, out var opening, out var outward, out var size)) continue;
            // On the lower lip and the corners, never the same place twice.
            var beside = Bones.SafeNormal(Vector3.Cross(outward, Vector3.UnitY), Vector3.UnitX) * ((Next() - 0.5f) * 0.026f * size) - Vector3.UnitY * (0.004f + 0.008f * Next()) * size;
            if (!stage.HitSkin(on, opening + beside + outward * 0.04f, opening + beside - outward * 0.03f, 0.03f, out var vertex, out _, out _)) continue;
            stage.Cum.KeepOnSkin(stage, stage.Alive(from) ? from : on, on, vertex, 0.3f + 0.2f * Next(), new Vector3(0f, -1f, 0f), now, style: pee ? CumStyle.Pee : null);
        }
    }
}
