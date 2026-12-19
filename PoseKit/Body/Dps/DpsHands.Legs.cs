using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// Someone's hands on what they hold: if that's out of the arms' reach as they stand (low down, too far off), their legs
/// take them to it and their back bends the rest, before the arms are posed. Down on the knees, they stay down after, as
/// after a kiss.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): KissLegs.cs (HandsLegs, HandsBack,
/// HandsBowOut), numbers unchanged. S&amp;G's "Crouch and kneel to reach" is off unless ticked; here it's on unless
/// unticked, and only with no animation playing (an animation's own legs are never taken over). The parts for a kiss going
/// on at the same time are left out: PoseKit has one DPS at a time.</remarks>
public sealed unsafe partial class DpsHands
{
    private static readonly string[] HandsLegsBack = ["j_sebo_a", "j_sebo_b", "j_sebo_c"];
    private readonly Dictionary<nint, (Vector3 Goal, float Within, int Shoulder, float All, float Bow)> handsBow = [];
    private bool partnerCrouches = true;

    /// Whether a character crouches and kneels to reach: each one's own setting, the partner's as they sent it (key <c>gc</c>).
    private bool CrouchesToReach(nint actor) => whoseOf(actor) == BodyWhose.Partner ? partnerCrouches : config.HandsCrouch;

    private void HandsLegs(Body body, Hold?[] set, float dt)
    {
        var actor = body.Actor;
        var crouches = CrouchesToReach(actor) && NoAnimation(actor) && crouch.LevelOf(actor) <= 0.001f && !BodyCrouch.Seated(actor);
        var unit = BodyCrouch.Unit(body);
        if (unit <= 0f) return;
        var sum = Vector3.Zero;
        var held = 0;
        var need = false;
        var armLong = 0f;
        int reachSide = -1, firstSide = -1;
        for (var side = 0; side < 2; side++)
        {
            if (set[side] is not { Releasing: false, Help: 0 } hold || hold.Giver == actor) continue;
            var world = hold.Finger ? hold.FingerReachFrame >= number - 2 ? hold.FingerReachWorld : Vector3.Zero : hold.GripPointWorld;
            if (world == Vector3.Zero) continue;
            var s = BodyIk.SideName[side];
            var upper = body.Index($"j_ude_a_{s}");
            if (!body.Read(upper, out var shoulder, out _) || !body.Read($"j_ude_b_{s}", out var elbow, out _) || !body.Read($"j_te_{s}", out var wrist, out _)) continue;
            var spot = body.ToModel(world);
            if (!float.IsFinite(spot.X + spot.Y + spot.Z)) continue;
            // To the middle of the palm.
            var armLength = Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist) + 0.07f * unit;
            if (Vector3.Distance(shoulder, spot) > 0.9f * armLength)
            {
                need = true;
                if (reachSide < 0) reachSide = upper;
            }
            if (firstSide < 0) firstSide = upper;
            armLong = MathF.Max(armLong, armLength);
            sum += spot;
            held++;
        }
        crouch.Legs.Stances.TryGetValue(actor, out var stance);
        if (!crouches) need = false;
        var head = body.Index("j_kao");
        if (held == 0)
        {
            BowOut(body, head, unit, dt);
            return;
        }
        if (!need && stance == null)
        {
            handsBow.Remove(actor);
            return;
        }
        if (!crouches)
        {
            // Off: nothing's asked of the legs. Down on the knees still, they're put there as they are, before the arms.
            if (stance == null) return;
            crouch.Legs.ArmsNote(body);
            crouch.Legs.Legs(body, unit, Vector3.Zero, default, Vector3.Zero, 0f, false);
            crouch.Legs.ArmsPutBack(body);
            return;
        }
        // The shoulder brought to within nine tenths of an arm of it, and no nearer.
        var goal = sum / held;
        var within = 0.9f * armLong;
        var shoulderOf = reachSide >= 0 ? reachSide : firstSide;
        var headWas = Quaternion.Identity;
        var hasHead = head >= 0 && body.Read(head, out _, out headWas);
        var asked = need || (stance != null && stance.To.Kneel);
        crouch.Legs.ArmsNote(body);
        // Out of reach up high, above the shoulder: not a crouch or a bow, up on the toes as far as that goes.
        var high = body.Read(shoulderOf, out var shoulderNow, out _) && goal.Y > shoulderNow.Y;
        KissLegs? manual = high && need
            ? new KissLegs { Ok = true, Drop = -Math.Clamp((Vector3.Distance(shoulderNow, goal) - within) / unit, 0f, KissSolve.Tiptoe) }
            : null;
        var legsOn = crouch.Legs.Legs(body, unit, Vector3.Zero, goal, Vector3.Zero, 1f, asked, manual, within);
        if (legsOn && asked && !high && crouch.Legs.Stances.TryGetValue(actor, out stance))
        {
            var bent = Bones.SmoothStep(Math.Clamp(stance.W, 0f, 1f));
            HandsBack(body, goal, within, shoulderOf, bent, head, hasHead ? headWas : null, 1f);
            if (handsBow.Count > 64) handsBow.Clear();
            handsBow[actor] = (goal, within, shoulderOf, bent, 1f);
        }
        else handsBow.Remove(actor);
        crouch.Legs.ArmsPutBack(body);
    }

    /// The hands gone: the bow to them let out over a moment, the head let down with it.
    private void BowOut(Body body, int head, float unit, float dt)
    {
        var actor = body.Actor;
        if (!handsBow.TryGetValue(actor, out var last)) return;
        var bow = last.Bow - Math.Clamp(dt, 0.001f, 0.1f) / 0.45f;
        if (bow <= 0f)
        {
            handsBow.Remove(actor);
            return;
        }
        handsBow[actor] = last with { Bow = bow };
        crouch.Legs.ArmsNote(body);
        Quaternion? headWas = head >= 0 && body.Read(head, out _, out var headTurn) ? headTurn : null;
        if (crouch.Legs.Stances.ContainsKey(actor)) crouch.Legs.Legs(body, unit, Vector3.Zero, default, Vector3.Zero, 0f, false);
        HandsBack(body, last.Goal, last.Within, last.Shoulder, last.All * Bones.SmoothStep(bow), head, headWas, Bones.SmoothStep(bow));
        crouch.Legs.ArmsPutBack(body);
    }

    /// The back bent only as far as it takes to get the shoulder within reach of what the hands hold (each joint a share,
    /// none past 30 degrees, <paramref name="all"/> of that), and the head held most of the way up.
    private static void HandsBack(Body body, Vector3 goal, float within, int shoulderOf, float all, int head, Quaternion? headBefore, float headUp)
    {
        var moved = false;
        if (all > 0.001f && shoulderOf >= 0)
        {
            Span<float> used = stackalloc float[3];
            for (var pass = 0; pass < 4; pass++)
                for (var j = 0; j < HandsLegsBack.Length; j++)
                {
                    var joint = body.Index(HandsLegsBack[j]);
                    if (joint < 0 || !body.Read(joint, out var pivot, out _) || !body.Read(shoulderOf, out var shoulderNow, out _)) continue;
                    var far = Vector3.Distance(shoulderNow, goal);
                    if (far <= within)
                    {
                        pass = 4;
                        break;
                    }
                    Vector3 a = shoulderNow - pivot, c = goal + (shoulderNow - goal) / far * within - pivot;
                    if (a.LengthSquared() < 1e-8f || c.LengthSquared() < 1e-8f) continue;
                    var angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(c)), -1f, 1f));
                    var step = MathF.Min(angle * (pass < 3 ? 0.4f : 1f), 30f * MathF.PI / 180f * all - used[j]);
                    if (!(step > 0.0005f) || !float.IsFinite(angle) || angle < 1e-5f) continue;
                    var turn = Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(a, c), step / angle);
                    if (!float.IsFinite(turn.W) || !float.IsFinite(turn.X)) continue;
                    Bones.RotateSubtree(body.Pose, body.Subtree(joint), pivot, turn);
                    used[j] += step;
                    moved = true;
                }
        }
        if (!moved || head < 0 || headBefore is not { } headWas || !body.Read(head, out var headAt, out var headNow)) return;
        var back = Quaternion.Normalize(headWas * Quaternion.Inverse(headNow));
        var off = 2f * MathF.Acos(Math.Clamp(MathF.Abs(back.W), 0f, 1f));
        if (!(off > 0.02f) || !float.IsFinite(off)) return;
        // Three quarters of the way back up, never by more than 55 degrees: a neck only goes so far.
        var up = Quaternion.Slerp(Quaternion.Identity, back.W < 0 ? Quaternion.Negate(back) : back, MathF.Min(0.75f, 55f * MathF.PI / 180f / off) * Math.Clamp(headUp, 0f, 1f));
        if (float.IsFinite(up.W) && float.IsFinite(up.X)) Bones.RotateSubtree(body.Pose, body.Subtree(head), headAt, up);
    }
}
