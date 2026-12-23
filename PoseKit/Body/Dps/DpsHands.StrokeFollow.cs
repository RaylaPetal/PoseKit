using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Climax;

namespace PoseKit.Body.Dps;

/// <summary>
/// A stroking hand and its shaft kept together through what moves a body after the hands were posed (a climax's waves and
/// throbs, the build-up's rocking): the owner's own grip leans the shaft after the hand, then every grip's wrist is put
/// back on the same point of the shaft as it ended up, the elbow taking up the difference.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): StrokeFollow.cs.</remarks>
public sealed unsafe partial class DpsHands
{
    // The wrist as the hand solver left it, with the point of the shaft it holds (all world).
    private readonly record struct StrokeLink(Hold Hold, nint Holder, int Side, nint Shaft, float T, Vector3 Point, Vector3 Direction,
        Vector3 Wrist, Quaternion Turn, float Weight)
    {
        public Vector3 CarriedPoint(Vector3 wrist, Quaternion turn) => wrist + Vector3.Transform(Point - Wrist, turn * Quaternion.Inverse(Turn));

        public (Vector3 At, Quaternion Turn) WristTarget(Vector3 point, Vector3 direction)
        {
            var swing = Bones.FromTo(Direction, direction);
            return (point + Vector3.Transform(Wrist - Point, swing), Quaternion.Normalize(swing * Turn));
        }
    }

    private readonly List<StrokeLink> strokeLinks = [];
    private readonly HashSet<nint> moved = [];
    private readonly HashSet<nint> lifted = [];
    private long movedFrame = -1;

    /// A writer after the hands moved this body this frame (a climax, the build-up): its grips are put right at the end.
    public void NoteMoved(nint actor)
    {
        lock (moved)
        {
            if (movedFrame != number)
            {
                moved.Clear();
                movedFrame = number;
            }
            moved.Add(actor);
        }
    }

    private bool Moved(nint actor)
    {
        lock (moved) return movedFrame == number && moved.Contains(actor);
    }

    /// The sides of a character's own hands that finger themselves now.
    public IEnumerable<int> SelfFingering(nint actor)
    {
        for (var side = 0; side < 2; side++)
            if (holds.TryGetValue((actor, side), out var hold) && hold is { Finger: true, Releasing: false, Help: 0 } && hold.Giver == actor)
                yield return side;
    }

    /// A shaft that is being aimed, or is in something, keeps that target (set by whoever knows about aims).
    public Func<nint, bool>? Aiming { get; set; }

    /// Registered in the Climax slot between the body's waves and the shaft's throbs: the shaft leant after its owner's
    /// own hand. Then <see cref="Grips"/> last of the bone writers there.
    public IBodyWriter Lift { get; }
    public IBodyWriter Grips { get; }

    private sealed class StepWriter(Action<BodyFrame> write, string name) : IBodyWriter
    {
        public void Write(BodyFrame frame)
        {
            try
            {
                write(frame);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] {name}: {ex.Message}");
            }
        }
    }

    private void NoteStrokeLink(Body body, Hold hold, int hand, float w)
    {
        if (!hold.LinkKnown || hold.Releasing || hold.Away || w <= .01f || !body.Read(hand, out var wristAt, out var wristTurn)) return;
        if (strokeLinks.Count > 16) return;
        strokeLinks.Add(new StrokeLink(hold, body.Actor, hold.Side, hold.Giver, hold.GripT, hold.LinkAt, hold.LinkDir,
            body.ToWorld(wristAt), Quaternion.Normalize(body.RootTurn * wristTurn), w));
    }

    private bool CanLift(nint actor)
    {
        if (Aiming?.Invoke(actor) == true) return false;
        foreach (var link in dps.Links)
            if (link.Giver == actor && !BodySpots.IsHand(link.Spot) && !(link.Spot == Spot.Mouth && link.Licks)) return false;
        return true;
    }

    /// Only the owner's own grip leads the lean. A partner's arm follows the result, and a shaft already held by a target
    /// keeps that target.
    private void LiftHeldShafts(BodyFrame frame)
    {
        if (strokeLinks.Count == 0) return;
        lifted.Clear();
        foreach (var link in strokeLinks)
        {
            var actor = link.Shaft;
            if (actor != link.Holder || !Moved(actor) || !lifted.Add(actor) || !DpsState.Alive(actor) || !CanLift(actor)) continue;
            if (frame.BodyOf(actor) is not { } body || !DpsState.Chain(body, out var chain, out _) || chain.Length < 2) continue;
            if (!body.Read(chain[0], out var pivot, out _) || !body.Read(chain[^1], out var tip, out _)) continue;
            var length = Vector3.Distance(pivot, tip);
            if (!(length > .01f)) continue;
            var along = (tip - pivot) / length;
            var axis = Vector3.Cross(along, Vector3.UnitY);
            if (axis.LengthSquared() < 1e-6f) continue;
            axis = Vector3.Normalize(axis);
            var fit = new StrokeLift();
            foreach (var grip in strokeLinks)
            {
                if (grip.Holder != actor || grip.Shaft != actor) continue;
                if (!body.Read($"j_te_{BodyIk.SideName[grip.Side]}", out var wrist, out var handTurn) || !ShaftAt(body, grip.T, out var point, out var direction)) continue;
                var turnWorld = Quaternion.Normalize(body.RootTurn * handTurn);
                var carried = grip.CarriedPoint(body.ToWorld(wrist), turnWorld);
                var radius = body.ToModel(point) - pivot;
                var pull = body.ToModel(carried) - body.ToModel(point);
                fit.Add(axis, radius, pull, grip.Weight);
                // Near the base a rotation of the palm can matter more than its translation: the change against the
                // moving hips.
                var carriedDir = Vector3.Transform(grip.Direction, turnWorld * Quaternion.Inverse(grip.Turn));
                var lever = .35f * length;
                fit.Add(axis, body.DirToModel(direction) * lever, body.DirToModel(carriedDir - direction) * lever, grip.Weight);
            }
            var angle = fit.Angle(length, MathF.Acos(Math.Clamp(along.Y, -1, 1)));
            if (!(angle > .0001f)) continue;
            Bones.RotateSubtree(body.Pose, body.Subtree(chain[0]), pivot, Quaternion.CreateFromAxisAngle(axis, angle));
        }
    }

    /// The same point on the live curve read after both the lean and the throb, and what's left taken up by the elbow, the
    /// hand's curl kept.
    private void FollowStrokeGrips(BodyFrame frame)
    {
        if (strokeLinks.Count == 0) return;
        foreach (var link in strokeLinks)
        {
            var actor = link.Holder;
            if (!Moved(actor) && !Moved(link.Shaft)) continue;
            if (!DpsState.Alive(actor) || !DpsState.Alive(link.Shaft)) continue;
            if (frame.BodyOf(actor) is not { } body || frame.BodyOf(link.Shaft) is not { } shaft || !ShaftAt(shaft, link.T, out var point, out var dir)) continue;
            var s = BodyIk.SideName[link.Side];
            if (!body.Read($"j_te_{s}", out var wrist, out var current)) continue;
            var (wanted, rotation) = link.WristTarget(point, dir);
            var back = Quaternion.Inverse(body.RootTurn);
            var target = body.ToModel(wanted);
            var targetTurn = Quaternion.Normalize(back * rotation);
            var off = Vector3.DistanceSquared(wrist, target);
            if (!float.IsFinite(off) || off > .45f * .45f || !float.IsFinite(targetTurn.W)) continue;
            if (off < 1e-8f && MathF.Abs(Quaternion.Dot(current, targetTurn)) > .999999f) continue;
            BodyClimax.ReachLimb(body, $"j_ude_a_{s}", $"j_ude_b_{s}", $"j_te_{s}", Vector3.Lerp(wrist, target, link.Weight),
                Quaternion.Slerp(current, targetTurn, link.Weight), new Vector3(link.Side == 0 ? 1f : -1f, -.4f, -.35f));
            // Customize+'s turns are undone against the hand as it was asked for: that goes along too.
            if (link.Hold.HasWantedHand && body.Read($"j_te_{s}", out var final, out var finalTurn))
            {
                var start = body.ToModel(link.Wrist);
                var delta = Quaternion.Normalize(finalTurn * Quaternion.Inverse(back * link.Turn));
                link.Hold.WantedHand *= Matrix4x4.CreateTranslation(-start) * Matrix4x4.CreateFromQuaternion(delta) * Matrix4x4.CreateTranslation(final);
            }
        }
    }

    /// A point of a body's shaft as it is posed right now (world): where along it (0 the base, 1 the tip) and which way it
    /// runs there.
    private static bool ShaftAt(Body giver, float t, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        if (!DpsState.Chain(giver, out var chain, out _)) return false;
        var points = new Vector3[chain.Length];
        for (var i = 0; i < chain.Length; i++)
        {
            if (!giver.Read(chain[i], out var p, out _)) return false;
            points[i] = giver.ToWorld(p);
        }
        return BodyIk.CurveAt(points, t, out at, out dir);
    }
}
