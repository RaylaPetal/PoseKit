using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// A hand resting on skin, as S&amp;G shapes it: the hand shape of the area it lies on (<see cref="TouchShapes"/>), its
/// fingers the area's way (mixed across a border), along the leg on a leg; then every finger and the thumb curled until it
/// lies on the skin.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): TouchPresets.cs and the resting hand in
/// Hands.cs. PoseKit's resting hands lie on a measured round (a thigh, the waist, a tube under a spot), so the fingers
/// curl onto that round and not onto read skin.</remarks>
public sealed unsafe partial class DpsHands
{
    // The round the resting hand lies on this frame (its owner's model space), for the fingers' curl.
    private bool roundOn;
    private Vector3 roundAt, roundDir;
    private float roundRadius;

    private static TouchShapes.Frame? ShapeFrame(Body giver)
    {
        if (!giver.Read("j_kosi", out var kosi, out _) || !giver.Read("j_kubi", out var kubi, out _) ||
            !giver.Read("j_ude_a_l", out var shoulderL, out _) || !giver.Read("j_ude_a_r", out var shoulderR, out _)) return null;
        Vector3? At(string bone) => giver.Read(bone, out var at, out _) ? at : null;
        return new TouchShapes.Frame(kosi, kubi, shoulderL, shoulderR, At("j_kao"), At("j_sako_l"), At("j_sebo_b"),
            At("j_asi_a_l"), At("j_asi_a_r"), At("j_asi_b_l"), At("j_asi_b_r"));
    }

    /// What a point of a body is on, for the area lookup (0 the trunk, 1 the head, 5 a leg): by where it is against the
    /// head's and the hips' joints, as the bones are posed.
    private static int PartAt(in TouchShapes.Frame b, Vector3 p)
    {
        var spine = MathF.Max(b.Spine, 1e-3f);
        if (b.Kao is { } kao && Vector3.Dot(p - kao, b.Up) / spine > -0.02f) return 1;
        var hip = Vector3.Dot(p - (b.ShoulderL + b.ShoulderR) / 2, b.Left) >= 0 ? b.HipL : b.HipR;
        if (hip is { } hipAt && Vector3.Dot(p - hipAt, b.Up) / spine < -0.12f) return 5;
        return 0;
    }

    /// The area's shape and its fingers' way (the hand owner's model space) for a hand resting on a spot of the giver's
    /// skin; the share: how much of the skin round the spot has a shape (0: none, the hand just lies there).
    private bool AreaShape(Body body, Body giver, Hold hold, Vector3 spotWorld, Vector3 outMine, Vector3 reachOn, out TouchShape? shape, out Vector3 way, out float share)
    {
        shape = null;
        way = default;
        share = 0;
        if (ShapeFrame(giver) is not { } b || !BodyAxes(giver, out var left, out var up, out var forward)) return false;
        var other = giver.Actor != body.Actor;
        var approach = other ? TouchShapes.Approach(body.RootAt, giver.RootAt, giver.RootTurn) : 0;
        var p = giver.ToModel(spotWorld);
        // On breasts: the fitted hand for someone else's, or across oneself.
        if (hold.Help == 4 && hold.OnBreast)
        {
            var side = Vector3.Dot(p - (b.ShoulderL + b.ShoulderR) / 2, b.Left) >= 0 ? 0 : 1;
            shape = TouchShapes.ForPart(true, other, approach, !other && side != hold.Side);
            return false;
        }
        shape = TouchShapes.ForArea(b, p, PartAt(b, p), approach, out var areaSide, other, hold.Side);
        // The skin round it: a ring near and a ring far, in the skin's own plane there.
        var facing = Bones.SafeNormal(giver.DirToModel(body.DirToWorld(outMine)), b.Forward);
        var a1 = Bones.SafeNormal(Vector3.Cross(facing, b.Up), b.Left);
        var a2 = Vector3.Cross(facing, a1);
        var radius = b.Spine * 0.2f;
        var around = new List<(Vector3, int)>(17) { (p, PartAt(b, p)) };
        for (var k = 0; k < 16; k++)
        {
            var angle = MathF.Tau * (k % 8) / 8f;
            var at = p + (a1 * MathF.Cos(angle) + a2 * MathF.Sin(angle)) * radius * (k < 8 ? 0.45f : 0.85f);
            around.Add((at, PartAt(b, at)));
        }
        Vector3 d;
        if (TouchShapes.WayAround(b, p, around, approach, other, hold.Side, out var mixed, out var mixedShare))
        {
            d = mixed;
            share = mixedShare;
        }
        else if (shape != null)
        {
            d = TouchShapes.WayOf(shape, areaSide);
            share = 1;
        }
        else return false;
        way = Bones.SafeNormal(body.DirToModel(giver.DirToWorld(left * d.X + up * d.Y + forward * d.Z)), reachOn);
        way = Bones.SafeNormal(way - outMine * Vector3.Dot(way, outMine), way);
        // On oneself as posed; on someone else, unless it'd twist the wrist right round. Given up and taken back at
        // different angles: a rubbing hand or a nodding body crossed one line every beat, and the hand turned over each time.
        if (other)
        {
            var against = Vector3.Dot(way, reachOn);
            hold.ShapedOff = hold.ShapedOff ? against < -0.1f : against <= -0.45f;
            if (hold.ShapedOff) share = 0;
        }
        return share > 0;
    }

    /// The fingers' way for a resting hand (S&amp;G's): the area's, turned to from the arm's reach by how much of the skin
    /// round it has a shape; on a leg with none, along the leg whichever way the arm comes, the reach only leaning it.
    private Vector3 RestWay(Body body, Body giver, Hold hold, Vector3 spot, Vector3 outMine, Vector3 shoulder, Vector3 fallback, float dt)
    {
        var reachOn = Bones.SafeNormal(spot - shoulder, fallback);
        var has = AreaShape(body, giver, hold, body.ToWorld(spot), outMine, reachOn, out var shape, out var shaped, out var share);
        // The fingers' own pose: the area's where the hand rests, not changed under it at every step across a border.
        if (hold.Shape != shape)
        {
            if (hold.ShapeFor != shape)
            {
                hold.ShapeFor = shape;
                hold.ShapeSince = now;
            }
            if (!hold.ShapeSet || now - hold.ShapeSince > 0.35)
            {
                hold.Shape = shape;
                hold.ShapeSet = true;
            }
        }
        if (hold.Help == 2 && share < 0.999f && hold.Thigh >= 0)
        {
            var s = BodyIk.SideName[hold.Thigh];
            if (giver.Read($"j_asi_a_{s}", out var hipAt, out _) && giver.Read($"j_asi_c_{s}", out var kneeAt, out _))
            {
                var alongLeg = Bones.SafeNormal(body.DirToModel(giver.DirToWorld(kneeAt - hipAt)), reachOn);
                alongLeg = Bones.SafeNormal(alongLeg - outMine * Vector3.Dot(alongLeg, outMine), alongLeg);
                var flatReach = reachOn - outMine * Vector3.Dot(reachOn, outMine);
                // Whichever way along the leg the arm comes (toward the knee reaching down, the hip reaching up), and kept:
                // square to the leg it flipped by a hair.
                var sign = hold.LegWay != 0 ? hold.LegWay : Vector3.Dot(alongLeg, flatReach) < 0 ? -1 : 1;
                hold.LegWay = sign;
                alongLeg *= sign;
                var byReach = Math.Clamp((flatReach.Length() - 0.25f) / 0.35f, 0f, 1f);
                // Mostly along the leg, the reach only leans it.
                reachOn = Bones.SafeNormal(Vector3.Lerp(alongLeg, Bones.SafeNormal(flatReach, alongLeg), byReach * 0.35f), alongLeg);
            }
        }
        // The arm's way along the skin. A reach straight at the skin (a chest in front, a waist held from the side) has next
        // to none: what is left of it points anywhere and turns right round as the shoulder or the spot moves a little. So
        // by how much there is of it, from the way a hand is laid flat on a wall (the fingers up as its owner stands); and
        // kept on what it lies on, turning only slowly to a new way.
        var flat = reachOn - outMine * Vector3.Dot(reachOn, outMine);
        var sure = Math.Clamp((flat.Length() - 0.2f) / 0.35f, 0f, 1f);
        var laid = Bones.SafeNormal(Vector3.UnitY - outMine * outMine.Y, Bones.SafeNormal(Vector3.UnitZ - outMine * outMine.Z, fallback));
        var wanted = sure <= 0f ? laid : TouchShapes.TurnToward(laid, Bones.SafeNormal(flat, laid), sure, outMine);
        Vector3 plainWay;
        if (hold.RestWayKept == Vector3.Zero) plainWay = wanted;
        else
        {
            var kept = body.DirToModel(giver.DirToWorld(hold.RestWayKept));
            kept = Bones.SafeNormal(kept - outMine * Vector3.Dot(kept, outMine), wanted);
            // A way that is sure turns the hand in about a second; one that isn't hardly moves it.
            plainWay = TouchShapes.TurnToward(kept, wanted, (1f - MathF.Exp(-dt * (0.4f + 2.6f * sure))), outMine);
            plainWay = Bones.SafeNormal(plainWay - outMine * Vector3.Dot(plainWay, outMine), kept);
        }
        hold.RestWayKept = giver.DirToModel(body.DirToWorld(plainWay));
        if (!has) return plainWay;
        if (share >= 0.999f) return shaped;
        // Part of the skin round the spot has no hand shape (the edge of one): turned from the arm's way by its share.
        var eased = share * share * (3 - 2 * share);
        var mixedWay = TouchShapes.TurnToward(plainWay, shaped, eased, outMine);
        return Bones.SafeNormal(mixedWay - outMine * Vector3.Dot(mixedWay, outMine), shaped);
    }

    /// A resting hand's fingers: the area's shape set exactly (else the open hand, cupped as asked), then each finger and
    /// the thumb curled until it lies on what the hand rests on.
    private void RestHand(Body body, int side, Hold hold, float dt)
    {
        if (hold.Shape is { } shape && hold.Cup <= 0f) ExactHand(body, side, side == 0 ? shape.Left : shape.Right);
        else RestFingers(body, side, hold.Cup);
        // A cupping hand (milking) closes by its own beat.
        if (!roundOn || hold.Cup > 0f || !HandFrame(body, side, out var f, out var n, out _)) return;
        var hinge = Bones.SafeNormal(Vector3.Cross(f, n), Vector3.UnitX);
        var s = BodyIk.SideName[side];
        var thick = 0.008f * hold.Size / MathF.Max(body.Size, 0.01f);
        var seen = FingersSeen(body, side);
        for (var i = 0; i <= Fingers.Length; i++)
        {
            var thumb = i == Fingers.Length;
            var digit = thumb ? "oya" : Fingers[i];
            int a = body.Index($"j_{digit}_a_{s}"), b = body.Index($"j_{digit}_b_{s}");
            if (!body.Read(a, out var pivot, out _) || !body.Read(b, out var mid, out _)) continue;
            // The tip: past the last joint by most of that joint's length.
            var end = body.Read($"iv_{digit}_c_{s}", out var last, out _) ? last + (last - mid) * 0.8f : mid + (mid - pivot) * 0.9f;
            var axis = hinge;
            if (thumb)
            {
                // The thumb bends across the palm: round its own line, toward the palm side.
                axis = Bones.SafeNormal(Vector3.Cross(Bones.SafeNormal(mid - pivot, f), n), hinge);
            }
            // Turning round the hinge must take the tip toward the palm side.
            if (Vector3.Dot(Vector3.Transform(end - pivot, Quaternion.CreateFromAxisAngle(axis, 0.3f)) - (end - pivot), n) < 0) axis = -axis;
            float Gap(float angle)
            {
                var tip = pivot + Vector3.Transform(end - pivot, Quaternion.CreateFromAxisAngle(axis, angle));
                var off = tip - roundAt;
                return (off - roundDir * Vector3.Dot(off, roundDir)).Length() - roundRadius - thick;
            }
            if (seen || float.IsNaN(hold.CurlGoal[i]))
            {
                // As far as lays the tip on it: down onto it from above, or back out of it, within what a finger does.
                float lo = -0.35f, hi = thumb ? 0.6f : 0.95f;
                var goal = 0f;
                if (Gap(0f) > 0f)
                {
                    if (Gap(hi) > 0f) goal = Gap(hi) < Gap(0f) ? hi * 0.6f : 0f;
                    else
                    {
                        float from = 0f, to = hi;
                        for (var k = 0; k < 7; k++)
                        {
                            var half = (from + to) / 2;
                            if (Gap(half) > 0f) from = half;
                            else to = half;
                        }
                        goal = to;
                    }
                }
                else if (Gap(lo) < 0f) goal = lo;
                else
                {
                    float from = lo, to = 0f;
                    for (var k = 0; k < 7; k++)
                    {
                        var half = (from + to) / 2;
                        if (Gap(half) > 0f) from = half;
                        else to = half;
                    }
                    goal = from;
                }
                // Not posed last frame: there at once; else eased, so a spot that moves never snaps a finger.
                if (float.IsNaN(hold.CurlGoal[i])) hold.Curl[i] = goal;
                hold.CurlGoal[i] = goal;
            }
            hold.Curl[i] += (hold.CurlGoal[i] - hold.Curl[i]) * (1f - MathF.Exp(-dt * 14f));
            if (MathF.Abs(hold.Curl[i]) > 1e-4f) Turn(body, a, pivot, Quaternion.CreateFromAxisAngle(axis, hold.Curl[i]));
        }
    }
}
