using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

// Fingering: where the hand's shape puts it on the giver's hips, the fingers, the bend forward to reach and the hand put
// back on the hips once everything else has moved the bodies.
public sealed unsafe partial class DpsHands
{
    private const float BendMost = 45f * MathF.PI / 180f, BendSpeed = 60f * MathF.PI / 180f, BendKeep = 3f * MathF.PI / 180f;
    private const float BendNeckBack = 0.3f, BendReachShare = 0.85f, BendLetUpShare = 0.80f;
    private const float FingerBehindTilt = 25f * MathF.PI / 180f;
    private static readonly string[] SpineJoints = ["j_sebo_a", "j_sebo_b", "j_sebo_c"];

    // The fingering hand's fingers as S&G's were posed: each joint's local turn, the left hand's then the right's. The index
    // and middle are aimed after; the rest stay so, ring and little lying along, the thumb in. A joint not listed is left.
    private static readonly (string Joint, Quaternion Local)[][] FingerHandLocals =
    [
        [
            ("j_oya_a", new(0.9716f, -0.1628f, 0.1350f, 0.1067f)), ("j_oya_b", new(0f, 0f, -0.2121f, 0.9773f)),
            ("j_hito_a", new(0.6655f, 0.2636f, -0.1202f, 0.6878f)), ("j_hito_b", new(0.0196f, 0.0646f, -0.2723f, 0.9598f)),
            ("j_naka_a", new(0.6364f, 0.1835f, -0.0702f, 0.7459f)), ("j_naka_b", new(0.0395f, 0.0252f, -0.6098f, 0.7911f)),
            ("j_kusu_a", new(0.6862f, 0.1767f, -0.2489f, 0.6603f)), ("j_kusu_b", new(0.0167f, 0.0108f, -0.2827f, 0.9590f)),
            ("j_ko_a", new(0.6473f, 0.1069f, -0.1603f, 0.7375f)), ("j_ko_b", new(0.0297f, 0.0354f, -0.3930f, 0.9184f)),
        ],
        [
            ("j_oya_a", new(-0.9207f, 0.3444f, -0.0850f, 0.1631f)), ("j_oya_b", new(-0.0338f, -0.1040f, 0.1627f, 0.9806f)),
            ("j_hito_a", new(-0.6984f, 0.0271f, 0.1440f, 0.7006f)), ("j_hito_b", new(0.0156f, -0.0017f, -0.0063f, 0.9999f)), ("iv_hito_c", new(-0.0014f, 0.0435f, 0.1059f, 0.9934f)),
            ("j_naka_a", new(-0.6322f, -0.2342f, -0.1609f, 0.7208f)), ("j_naka_b", new(0.0125f, -0.0450f, -0.2143f, 0.9757f)), ("iv_naka_c", new(-0.0002f, 0.0112f, -0.0099f, 0.9999f)),
            ("j_kusu_a", new(-0.6764f, -0.1769f, -0.1886f, 0.6897f)), ("j_kusu_b", new(-0.0051f, 0.0296f, -0.2564f, 0.9661f)), ("iv_kusu_c", new(0.0002f, 0.0017f, -0.0257f, 0.9997f)),
            ("j_ko_a", new(-0.6889f, -0.0480f, -0.1151f, 0.7141f)), ("j_ko_b", new(-0.0140f, 0.0012f, -0.0057f, 0.9999f)), ("iv_ko_c", new(0.0031f, -0.0259f, 0.1358f, 0.9904f)),
        ],
    ];

    /// Where a fingering hand goes this frame (the hand owner's model space): the middle knuckle (what the arm reaches
    /// for), the middle finger's joints and tip, the index's offset beside it, the hand's line and the palm's facing, and
    /// how deep the fingers count as once in (m).
    private struct FingerTarget
    {
        public Vector3 Knuckle, Middle, Last, Tip, IndexBeside, FingerWay, PalmFace;
        public float Depth;
    }

    // Forward (radians): wanted, changed only past BendKeep, and as eased.
    private readonly Dictionary<nint, (float Kept, float Eased)> fingerBend = [];

    /// Down over her mound, the palm to her, the fingers along her slit (rubbing her), blended through the stroke to the
    /// middle finger in her; placed in her hips' own frame (j_kosi) as S&amp;G's shapes were posed. The anus: the same hand
    /// turned half round her spine and moved from her pussy to it, from behind, tilted toward the side its arm comes from.
    private bool FingerTargetOf(Body body, Body giver, Hold hold, Vector3 shoulder, out FingerTarget target)
    {
        target = default;
        var side = hold.Side;
        if (!giver.Read("j_kosi", out var kosiAt, out var kosiTurn)) return false;
        // Her size against the body the shapes were taken on.
        var herUnit = BodyCrouch.Unit(giver);
        var raceScale = herUnit > 0 ? herUnit / HandMath.FingerShapeUnit : 1f;
        var mirrorZ = side == 0 ? 1f : -1f;
        Vector3 KosiTurned(Vector3 v) => body.DirToModel(giver.DirToWorld(Vector3.Transform(v, kosiTurn)));
        Vector3 KosiAt(Vector3 cm) => body.ToModel(giver.ToWorld(kosiAt + Vector3.Transform(HandMath.InKosi(cm, side, raceScale), kosiTurn)));
        var analTurn = Quaternion.Identity;
        var analTilt = Quaternion.Identity;
        Vector3 analPivot = Vector3.Zero, analShift = Vector3.Zero, analTip = Vector3.Zero;
        var anal = hold.FingerWhich == 1;
        if (anal)
        {
            if (!BodySpots.World(giver, Spot.Pussy, holeOf(hold.Giver, Spot.Pussy), out var frontWorld, out _, out _, out _) ||
                !BodySpots.World(giver, Spot.Anus, holeOf(hold.Giver, Spot.Anus), out var backWorld, out _, out _, out _)) return false;
            var spine = giver.Read("j_sebo_c", out var herChest, out _) ? herChest - kosiAt : Vector3.UnitY;
            var upMine = Bones.SafeNormal(body.DirToModel(giver.DirToWorld(spine)), Vector3.UnitY);
            analTurn = Quaternion.CreateFromAxisAngle(upMine, MathF.PI);
            analPivot = body.ToModel(frontWorld);
            analShift = body.ToModel(backWorld) - analPivot;
            // Toward the side its arm comes from, round her front-to-back line, about the fingertip: the wrist in line with
            // the forearm, not bent hard across.
            if (giver.Read("j_asi_a_l", out var herHipLeft, out _) && giver.Read("j_asi_a_r", out var herHipRight, out _))
            {
                var leftMine = Bones.SafeNormal(body.DirToModel(giver.DirToWorld(herHipLeft - herHipRight)), Vector3.UnitX);
                var frontMine = Bones.SafeNormal(Vector3.Cross(leftMine, upMine), Vector3.UnitZ);
                var aside = Vector3.Dot(shoulder - body.ToModel(backWorld), leftMine);
                analTilt = Quaternion.CreateFromAxisAngle(frontMine, -FingerBehindTilt * Math.Clamp(aside / 0.08f, -1f, 1f));
            }
        }
        Vector3 AnalTurned(Vector3 at) => analPivot + analShift + Vector3.Transform(at - analPivot, analTurn);
        Vector3 Anal(Vector3 at) => anal ? analTip + Vector3.Transform(AnalTurned(at) - analTip, analTilt) : at;
        Vector3 KosiWay(Vector3 v) =>
            Vector3.Transform(Vector3.Transform(Bones.SafeNormal(KosiTurned(new Vector3(v.X, v.Y, v.Z * mirrorZ)), Vector3.UnitY), analTurn), analTilt);
        // Moved by the fingering's own left, up and forward (m, her height's): her left, up her, her front.
        var size = giver.Size / body.Size;
        var moved = KosiTurned(new Vector3(-hold.FingerHigh, -hold.StrokeNudge.Y, hold.StrokeNudge.X)) * size;
        // Through the stroke: rubbing her (out) to in her (in), as far in as the amount takes it.
        var shapeT = HandMath.ShapeT(hold.GripT, hold.Amount);
        var rub = HandMath.FingerRubbing;
        var inside = HandMath.FingerInside;
        if (anal) analTip = AnalTurned(KosiAt(Vector3.Lerp(rub.Tip, inside.Tip, shapeT)) + moved);
        var knuckleAt = Anal(KosiAt(Vector3.Lerp(rub.Knuckle, inside.Knuckle, shapeT)) + moved);
        var middleAt = Anal(KosiAt(Vector3.Lerp(rub.Middle, inside.Middle, shapeT)) + moved);
        var lastAt = Anal(KosiAt(Vector3.Lerp(rub.Last, inside.Last, shapeT)) + moved);
        var tipAt = Anal(KosiAt(Vector3.Lerp(rub.Tip, inside.Tip, shapeT)) + moved);
        if (!float.IsFinite(knuckleAt.X + knuckleAt.Y + knuckleAt.Z + tipAt.X + tipAt.Y + tipAt.Z)) return false;
        // The joints and tip off the knuckle as far as this hand's own middle finger is long against the shape's: a longer
        // or shorter hand's tip lands too.
        var s = BodyIk.SideName[side];
        float myLength = 0;
        if (body.Read($"j_naka_a_{s}", out var myKnuckle, out _) && body.Read($"j_naka_b_{s}", out var myMiddle, out _))
        {
            var myFirst = Vector3.Distance(myKnuckle, myMiddle);
            myLength = body.Read($"iv_naka_c_{s}", out var myLast, out _) ? myFirst + Vector3.Distance(myMiddle, myLast) * 1.8f : myFirst * 2.1f;
        }
        var poseLength = Vector3.Distance(knuckleAt, middleAt) + Vector3.Distance(middleAt, lastAt) + Vector3.Distance(lastAt, tipAt);
        var fingerScale = poseLength > 1e-5f && myLength > 1e-5f ? Math.Clamp(myLength / poseLength, 0.5f, 2f) : 1f;
        target.Knuckle = knuckleAt;
        target.Middle = knuckleAt + (middleAt - knuckleAt) * fingerScale;
        target.Last = knuckleAt + (lastAt - knuckleAt) * fingerScale;
        target.Tip = knuckleAt + (tipAt - knuckleAt) * fingerScale;
        var beside = HandMath.FingerIndexBeside;
        target.IndexBeside = Vector3.Transform(Vector3.Transform(
            KosiTurned(new Vector3(beside.X, beside.Y, beside.Z * mirrorZ)) * (raceScale / 100f * size), analTurn), analTilt);
        // The hand's line and the palm's way, the palm squared to it.
        target.FingerWay = KosiWay(Vector3.Lerp(rub.Forward, inside.Forward, shapeT));
        var palmWay = KosiWay(Vector3.Lerp(rub.Palm, inside.Palm, shapeT));
        target.PalmFace = Bones.SafeNormal(palmWay - target.FingerWay * Vector3.Dot(palmWay, target.FingerWay), palmWay);
        // How deep, once in: half a centimetre rubbing her, one and a half in her.
        target.Depth = (0.005f + 0.01f * shapeT) * raceScale;
        // What the body bends forward to reach, if it has to: the further of the two knuckles, the same all through the
        // stroke, so the arm does the in and out, not the body.
        var reachRub = Anal(KosiAt(rub.Knuckle) + moved);
        var reachInside = Anal(KosiAt(inside.Knuckle) + moved);
        hold.FingerReachWorld = body.ToWorld(Vector3.Distance(shoulder, reachRub) >= Vector3.Distance(shoulder, reachInside) ? reachRub : reachInside);
        hold.FingerReachFrame = number;
        return true;
    }

    /// The middle fingertip as posed: past the last joint 0.8 of the bone before it, or past the middle joint 1.1 of the
    /// first bone, the way that last joint's turned.
    private static bool FingerTip(Body body, int side, out Vector3 tip)
    {
        tip = default;
        var s = BodyIk.SideName[side];
        if (!body.Read($"j_naka_a_{s}", out var knuckle, out var knuckleTurn) || !body.Read($"j_naka_b_{s}", out var middle, out var middleTurn)) return false;
        if (body.Read($"iv_naka_c_{s}", out var last, out var lastTurn)) tip = last + HandMath.TipWay(middle, middleTurn, last, lastTurn) * 0.8f;
        else tip = middle + HandMath.TipWay(knuckle, knuckleTurn, middle, middleTurn) * 1.1f;
        return true;
    }

    /// Every finger as S&amp;G's own were posed, then index and middle together, their joints aimed at the shape's spots for
    /// them (the index's moved beside); a hand without the last joints' bones bent at its knuckles and middle joints instead.
    private void FingeringHand(Body body, int side, in FingerTarget target)
    {
        var pose = body.Pose;
        var s = BodyIk.SideName[side];
        // Each joint's own turn set, in the order listed: a finger's from its knuckle out, each one under the one before.
        foreach (var (joint, local) in FingerHandLocals[side])
        {
            var bone = body.Index($"{joint}_{s}");
            if (bone < 0 || bone >= pose->Skeleton->ParentIndices.Length || !body.Read(bone, out var jointAt, out var jointTurn) ||
                !body.Read(pose->Skeleton->ParentIndices[bone], out _, out var parentTurn)) continue;
            var wanted = Quaternion.Normalize(parentTurn * local);
            Turn(body, bone, jointAt, Quaternion.Normalize(wanted * Quaternion.Inverse(jointTurn)));
        }
        if (!HandFrame(body, side, out var f, out var n, out var sAxis)) return;
        var mirror = side == 0 ? -1f : 1f;
        // The fingers' joints all bend round this, toward the palm.
        var hinge = Bones.SafeNormal(Vector3.Cross(f, n), sAxis);
        const float rad = MathF.PI / 180;
        // The index alongside the middle one, leaning in a little against it.
        foreach (var (finger, lean, beside) in new[] { ("hito", 0.04f, target.IndexBeside), ("naka", 0f, Vector3.Zero) })
        {
            var knuckle = body.Index($"j_{finger}_a_{s}");
            var middle = body.Index($"j_{finger}_b_{s}");
            var last = body.Index($"iv_{finger}_c_{s}");
            if (!body.Read(knuckle, out var at, out _) || !body.Read(middle, out var next, out _)) continue;
            // Each joint at its spot, one after another, from its own knuckle: the hand's where the arm put it.
            if (body.Read(last, out _, out _))
            {
                Turn(body, knuckle, at, Bones.FromTo(next - at, target.Middle + beside - at));
                if (!body.Read(middle, out var bAt, out _) || !body.Read(last, out var cAt, out _)) continue;
                Turn(body, middle, bAt, Bones.FromTo(cAt - bAt, target.Last + beside - bAt));
                if (!body.Read(middle, out bAt, out var bTurn) || !body.Read(last, out cAt, out var cTurn)) continue;
                Turn(body, last, cAt, Bones.FromTo(HandMath.TipWay(bAt, bTurn, cAt, cTurn), target.Tip + beside - cAt));
                continue;
            }
            // No last joint's bone: bent by the shape's angles, the knuckle aimed, the middle joint turned (it holds the rest).
            var first = f * MathF.Cos(HandMath.FingerKnuckleBend * rad) + n * MathF.Sin(HandMath.FingerKnuckleBend * rad);
            Turn(body, knuckle, at, Bones.FromTo(next - at, Bones.SafeNormal(first + sAxis * lean * mirror, first)));
            if (body.Read(middle, out var bendAt, out _))
                Turn(body, middle, bendAt, Quaternion.CreateFromAxisAngle(hinge, (HandMath.FingerMiddleBend + HandMath.FingerLastBend) * rad));
        }
    }

    // ---------------------------------------------------------------- the hand kept on the hips it's in

    /// Where the fingering wrist is against the giver's hips (their frame), as posed now.
    private void FollowNote(Body body, Body giver, Hold hold, int side)
    {
        if (!body.Read($"j_te_{BodyIk.SideName[side]}", out var wrist, out var handTurn) || !giver.Read("j_kosi", out var hips, out var hipsModelTurn)) return;
        var hipsBack = Quaternion.Inverse(Quaternion.Normalize(giver.RootTurn * hipsModelTurn));
        hold.FollowLocal = Vector3.Transform(body.ToWorld(wrist) - giver.ToWorld(hips), hipsBack);
        hold.FollowRel = Quaternion.Normalize(hipsBack * Quaternion.Normalize(body.RootTurn * handTurn));
        hold.FollowFrame = number;
    }

    private sealed class FollowWriter(DpsHands hands) : IBodyWriter
    {
        public void Write(BodyFrame frame)
        {
            try
            {
                hands.FollowAll(frame);
            }
            catch (Exception ex)
            {
                if (hands.now - hands.warnedAt > 5)
                {
                    hands.warnedAt = hands.now;
                    Plugin.Log.Warning($"[body] hands, follow: {ex.Message}");
                }
            }
        }
    }

    /// The hands fingering someone were posed with the rest of the hands, but the body they're in may have moved since (a
    /// crouch, the jiggle's hips): each put back where it was posed against those hips, the arm bending to it.
    private void FollowAll(BodyFrame frame)
    {
        foreach (var hold in holds.Values)
        {
            if (!hold.Finger || hold.Releasing || hold.Away || hold.FollowFrame != frame.Number || hold.Weight < 0.99f) continue;
            var body = frame.BodyOf(hold.Owner);
            var giver = frame.BodyOf(hold.Giver);
            if (body == null || giver == null || !giver.Read("j_kosi", out var hips, out var hipsModelTurn)) continue;
            var hipsTurn = Quaternion.Normalize(giver.RootTurn * hipsModelTurn);
            var want = body.ToModel(giver.ToWorld(hips) + Vector3.Transform(hold.FollowLocal, hipsTurn));
            var wantTurn = Quaternion.Normalize(Quaternion.Inverse(body.RootTurn) * hipsTurn * hold.FollowRel);
            var s = BodyIk.SideName[hold.Side];
            if (body.Index($"j_ude_a_{s}") < 0 || !body.Read($"j_te_{s}", out var wristNow, out _)) continue;
            // Where it is already, or so far off something else is wrong: left.
            var off = Vector3.Distance(wristNow, want);
            // A crouch or a kneel (theirs, or the owner's to a mouth) can take the hips half a metre or more: still followed.
            if (!(off > 0.0003f) || off > 1.2f || !float.IsFinite(wantTurn.W)) continue;
            ReachLimb(body, $"j_ude_a_{s}", $"j_ude_b_{s}", $"j_te_{s}", want, wantTurn);
        }
    }

    /// A limb bent to reach back to where its end was, and turned as it was: the middle joint bent to the length that's
    /// needed, in the plane it already bends in, then the whole limb swung onto it (S&amp;G's ReachLimb).
    private static void ReachLimb(Body body, string upperName, string lowerName, string endName, Vector3 target, Quaternion endTurn)
    {
        int a = body.Index(upperName), b = body.Index(lowerName), c = body.Index(endName);
        if (!body.Read(a, out var pa, out _) || !body.Read(b, out var pb, out _) || !body.Read(c, out var pc, out _)) return;
        var l1 = Vector3.Distance(pa, pb);
        var l2 = Vector3.Distance(pb, pc);
        if (l1 < 1e-4f || l2 < 1e-4f) return;
        var want = Math.Clamp(Vector3.Distance(pa, target), MathF.Abs(l1 - l2) + 1e-3f, l1 + l2 - 1e-3f);
        // The bend at the middle joint: to the angle that makes the limb that long.
        var normal = Vector3.Cross(pb - pa, pc - pb);
        if (normal.LengthSquared() > 1e-10f)
        {
            normal = Vector3.Normalize(normal);
            float Angle(Vector3 end) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(pa - pb), Vector3.Normalize(end - pb)), -1f, 1f));
            var wanted = MathF.Acos(Math.Clamp((l1 * l1 + l2 * l2 - want * want) / (2f * l1 * l2), -1f, 1f));
            var q = Quaternion.CreateFromAxisAngle(normal, wanted - Angle(pc));
            if (MathF.Abs(Angle(pb + Vector3.Transform(pc - pb, q)) - wanted) > MathF.Abs(Angle(pb + Vector3.Transform(pc - pb, Quaternion.Inverse(q))) - wanted))
                q = Quaternion.Inverse(q);
            Bones.RotateSubtree(body.Pose, body.Subtree(b), pb, q);
        }
        // The whole limb swung so its end's on the spot, and the hand turned as it was.
        if (!body.Read(c, out pc, out _)) return;
        Bones.RotateSubtree(body.Pose, body.Subtree(a), pa, Bones.FromTo(Bones.SafeNormal(pc - pa, Vector3.UnitY), Bones.SafeNormal(target - pa, Vector3.UnitY)));
        if (!body.Read(c, out pc, out var turnNow)) return;
        Bones.RotateSubtree(body.Pose, body.Subtree(c), pc, Quaternion.Normalize(endTurn * Quaternion.Inverse(turnNow)));
    }

    // ---------------------------------------------------------------- bending forward to reach

    /// Someone fingering out of their arm's reach: bent forward at the lower back, round their hips' left, just so far that
    /// the shoulder's within 0.85 of the arm of where the knuckles go at the deepest (never the stroke's spot now: the body
    /// doesn't go in and out with it), 45 degrees at most. Kept till it's clearly different, let up only once well in reach;
    /// eased, and on only as much as the fingering hand is. Not sat down, nor with their mouth on someone (the body's where
    /// the mouth needs it).
    private void ReachBend(Body body, Hold?[] set, float dt)
    {
        var actor = body.Actor;
        var on = !BodyCrouch.Seated(actor);
        foreach (var link in dps.Links)
            if (link.Spot == Spot.Mouth && link.Receiver == actor) on = false;
        var spine = new int[3];
        for (var j = 0; j < 3; j++)
        {
            spine[j] = body.Index(SpineJoints[j]);
            if (spine[j] < 0) on = false;
        }
        float most = 0;
        foreach (var hold in set)
            if (hold is { Finger: true }) most = MathF.Max(most, Bones.SmoothStep(hold.Weight));
        var had = fingerBend.TryGetValue(actor, out var state);
        if (!had && most <= 0.001f) return;
        Span<Vector3> spineAt = stackalloc Vector3[3];
        for (var j = 0; j < 3 && on; j++)
            if (!body.Read(spine[j], out spineAt[j], out _)) on = false;
        // Model: left x up = front; turned round it, up goes to the front.
        var left = Vector3.UnitX;
        if (body.Read("j_asi_a_l", out var hipLeft, out _) && body.Read("j_asi_a_r", out var hipRight, out _)) left = Bones.SafeNormal(hipLeft - hipRight, Vector3.UnitX);
        // How far it wants: each fingering hand still reaching, to where its knuckles go at the deepest.
        float solved = 0;
        bool reaching = false, wellIn = true;
        for (var side = 0; side < 2 && on; side++)
        {
            // Out of reach for now still counts: unbending then would only keep it out of reach.
            if (set[side] is not { Finger: true, Releasing: false } hold || hold.FingerReachFrame < number - 2 || hold.FingerReachWorld == Vector3.Zero) continue;
            var s = BodyIk.SideName[side];
            if (!body.Read($"j_ude_a_{s}", out var shoulder, out _) || !body.Read($"j_ude_b_{s}", out var elbow, out _) ||
                !body.Read($"j_te_{s}", out var wrist, out _) || !body.Read($"j_naka_a_{s}", out var knuckle, out _)) continue;
            var target = body.ToModel(hold.FingerReachWorld);
            if (!float.IsFinite(target.X + target.Y + target.Z)) continue;
            reaching = true;
            var armLength = Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist) + Vector3.Distance(wrist, knuckle);
            var reach = armLength * BendReachShare;
            var unbent = Vector3.Distance(shoulder, target);
            if (unbent > armLength * BendLetUpShare) wellIn = false;
            if (unbent <= reach) continue;
            var angle = BendMost;
            if (Vector3.Distance(HandMath.BendPoint(spineAt, left, shoulder, BendMost), target) <= reach)
            {
                float lo = 0f, hi = BendMost;
                for (var step = 0; step < 10; step++)
                {
                    var mid = (lo + hi) * 0.5f;
                    if (Vector3.Distance(HandMath.BendPoint(spineAt, left, shoulder, mid), target) > reach) lo = mid;
                    else hi = mid;
                }
                angle = hi;
            }
            solved = MathF.Max(solved, angle);
        }
        // Kept: a new one only once it's clearly different, and none only once well in reach unbent; nothing reaching: none.
        var kept = had ? state.Kept : 0f;
        if (!on || !reaching) kept = 0f;
        else if (solved > 0f)
        {
            if (MathF.Abs(solved - kept) > BendKeep) kept = solved;
        }
        else if (wellIn) kept = 0f;
        // Eased toward it, as much as the hand is on, and back: letting go, it comes up after the arm.
        var eased = had ? state.Eased : 0f;
        var goal = on ? kept * most : 0f;
        eased += Math.Clamp((goal - eased) * (1 - MathF.Exp(-dt * 4f)), -BendSpeed * dt, BendSpeed * dt);
        if (most <= 0.001f && eased < 0.002f) fingerBend.Remove(actor);
        else
        {
            if (!had && fingerBend.Count > 64) fingerBend.Clear();
            fingerBend[actor] = (kept, eased);
        }
        if (eased < 0.002f || spine[0] < 0) return;
        for (var j = 0; j < 3; j++)
        {
            if (!body.Read(spine[j], out var pivot, out _)) continue;
            Turn(body, spine[j], pivot, Quaternion.CreateFromAxisAngle(left, eased * HandMath.BendShare[j]));
        }
        // The neck gives some back: the head kept up a little, looking at her, not the floor.
        if (body.Read("j_kubi", out var neckAt, out _)) Turn(body, body.Index("j_kubi"), neckAt, Quaternion.CreateFromAxisAngle(left, -eased * BendNeckBack));
    }
}
