using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

// Hands that rest on someone else's skin (a hug) and the rest of the body: when what they hold is out of the arms' reach
// as the character stands, the legs take them to it and the back bends the rest, before the arms are posed; up high, onto
// the toes. S&G's HandsLegs, HandsBack and HandsBowOut (KissLegs.cs, GPL-3.0, see THIRD-PARTY-NOTICES.md). Not for a hand
// DPS: there S&G uses the arm alone.
public sealed unsafe partial class KissLean
{
    private static readonly string[] HandsBackChain = ["j_sebo_a", "j_sebo_b", "j_sebo_c"];

    // How much of the bow to what the hands hold each one has: let out for a kiss, back after.
    private readonly Dictionary<nint, float> handsBow = [];
    // What each one last bowed to, to let it out by once the hands have let go; and the frame each bow was last seen to.
    private readonly Dictionary<nint, (Vector3 Goal, float Within, int Shoulder, float All)> handsBowLast = [];
    private readonly Dictionary<nint, long> handsBowFrame = [];
    private readonly List<nint> bowScratch = [];

    /// How far into a kiss of their own someone is (0: none): the bow to the hands is let out as the kiss takes the body.
    public Func<nint, float>? Kissing;

    /// <summary>
    /// The body brought to what its hands rest on: the shoulder within nine tenths of an arm of the middle of the spots,
    /// by the legs first and the back for the rest, the head held most of the way up.
    /// </summary>
    /// <param name="spots">Where each hand rests (world; 0 left, 1 right); NaN for a hand that holds nothing.</param>
    /// <param name="crouches">Whether the legs may be taken down for it.</param>
    public void HandsReach(Body body, ReadOnlySpan<Vector3> spots, bool crouches)
    {
        var actor = body.Actor;
        // Down by hand: the legs are where the wheel has them, nothing worked out for the hands.
        if (crouch.LevelOf(actor) > 0.001f || BodyCrouch.Seated(actor)) crouches = false;
        var count = CountOf(body);
        var unit = BodyCrouch.Unit(body);
        if (count <= 0 || count > 4096 || unit <= 0f) return;
        var toMine = Quaternion.Inverse(body.RootTurn);
        var sum = Vector3.Zero;
        var held = 0;
        var need = false;
        var armLong = 0f;
        int reachSide = -1, firstSide = -1;
        for (var side = 0; side < 2 && side < spots.Length; side++)
        {
            if (!float.IsFinite(spots[side].X + spots[side].Y + spots[side].Z)) continue;
            var s = BodyIk.SideName[side];
            var upper = body.Index("j_ude_a_" + s);
            if (!body.Read(upper, out var shoulder, out _) || !body.Read("j_ude_b_" + s, out var elbow, out _) || !body.Read("j_te_" + s, out var wrist, out _)) continue;
            var spot = Vector3.Transform(spots[side] - body.RootAt, toMine) / body.RootScale;
            if (!float.IsFinite(spot.X + spot.Y + spot.Z)) continue;
            // To the middle of the palm.
            var arm = Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist) + 0.07f * unit;
            if (Vector3.Distance(shoulder, spot) > 0.9f * arm)
            {
                need = true;
                if (reachSide < 0) reachSide = upper;
            }
            if (firstSide < 0) firstSide = upper;
            armLong = MathF.Max(armLong, arm);
            sum += spot;
            held++;
        }
        stances.TryGetValue(actor, out var stance);
        if (!crouches) need = false;
        if (held == 0)
        {
            HandsBowOut(body);
            return;
        }
        if (!need && stance == null)
        {
            handsBowLast.Remove(actor);
            return;
        }
        var goal = sum / held;
        var within = 0.9f * armLong;
        var shoulderOf = reachSide >= 0 ? reachSide : firstSide;
        var head = body.Index("j_kao");
        var hasHead = body.Read(head, out _, out var headWas);
        var step = Math.Clamp(dt, 0.001f, 0.1f);

        // Kissing, bobbing or licking too: the legs are that one's, put where it has them, and nothing more asked of them
        // here; the bow to the hands let out as it takes the body over, and back as the lips come away.
        var oralOn = OralLegs.TryGetValue(actor, out var oral) && oral.Frame >= frame - 1;
        var kissW = Math.Clamp(Kissing?.Invoke(actor) ?? 0f, 0f, 1f);
        if (stance != null && stance.AskedFrame >= frame - 1 && (kissW > 0f || oralOn))
        {
            ArmsNote(body);
            if (stance.DoneFrame != frame) Legs(body, unit, Vector3.Zero, new Vector3(float.NaN), Vector3.Zero, kissW > 0f ? Bones.SmoothStep(kissW) : oral.W, true);
            var bowTo = 1f - Math.Clamp(MathF.Max(kissW, oralOn ? oral.W : 0f), 0f, 1f);
            var bowed = handsBow.TryGetValue(actor, out var bowHad) ? bowHad : 1f;
            var bowStep = step / 0.3f;
            if (handsBow.Count > 64) handsBow.Clear();
            var left = handsBow[actor] = bowed + Math.Clamp(bowTo - bowed, -bowStep, bowStep);
            var bowUp = body.Read(shoulderOf, out var bowShoulderAt, out _) && goal.Y > bowShoulderAt.Y;
            if (crouches && left > 0f && !bowUp)
            {
                HandsBack(body, goal, within, shoulderOf, Bones.SmoothStep(left), hasHead ? headWas : null, Bones.SmoothStep(left));
                if (handsBowLast.Count > 64) handsBowLast.Clear();
                handsBowLast[actor] = (goal, within, shoulderOf, 1f);
            }
            ArmsPutBack(body);
            handsBowFrame[actor] = frame;
            return;
        }
        if (!crouches)
        {
            // Off: nothing's asked of the legs; down on the knees still from before, they're kept as they are.
            HoldOne(body);
            return;
        }
        var asked = need || (stance != null && stance.To.Kneel);
        // After a kiss: bowed to the hands again little by little, half a second of it.
        if (handsBow.Count > 64) handsBow.Clear();
        var bowBefore = handsBow.TryGetValue(actor, out var bowSeen) ? bowSeen : 1f;
        var bow = handsBow[actor] = MathF.Min(1f, bowBefore + step / 0.5f);
        ArmsNote(body);
        // Out of reach up high, above the shoulder: not a crouch or a bow, up on the toes as far as that goes.
        var shoulderNow = Vector3.Zero;
        var high = shoulderOf >= 0 && body.Read(shoulderOf, out shoulderNow, out _) && goal.Y > shoulderNow.Y;
        KissLegs? manual = high && need
            ? new KissLegs { Ok = true, Drop = -Math.Clamp((Vector3.Distance(shoulderNow, goal) - within) / unit, 0f, KissSolve.Tiptoe) }
            : null;
        var legsOn = Legs(body, unit, Vector3.Zero, goal, Vector3.Zero, 1f, asked, manual, within);
        if (legsOn && asked && !high && stances.TryGetValue(actor, out stance))
        {
            var bent = Bones.SmoothStep(Math.Clamp(stance.W, 0f, 1f));
            HandsBack(body, goal, within, shoulderOf, bent * Bones.SmoothStep(bow), hasHead ? headWas : null, Bones.SmoothStep(bow));
            if (handsBowLast.Count > 64) handsBowLast.Clear();
            handsBowLast[actor] = (goal, within, shoulderOf, bent);
            handsBowFrame[actor] = frame;
        }
        else if (handsBowLast.TryGetValue(actor, out var letOut) && bowBefore > 0f)
        {
            // No bow asked for now, but some still on from before: let out over a moment.
            var less = bowBefore - step / 0.45f;
            if (less <= 0f)
            {
                handsBowLast.Remove(actor);
                handsBow.Remove(actor);
            }
            else
            {
                handsBow[actor] = less;
                HandsBack(body, letOut.Goal, letOut.Within, letOut.Shoulder, letOut.All * Bones.SmoothStep(less), hasHead ? headWas : null, Bones.SmoothStep(less));
                handsBowFrame[actor] = frame;
            }
        }
        else handsBowLast.Remove(actor);
        ArmsPutBack(body);
    }

    /// Whoever's bow nobody saw to this frame (their hands let go): let out here. Called once a frame, after every
    /// <see cref="HandsReach"/>.
    public void HandsBowsLeft(BodyFrame now)
    {
        if (handsBowLast.Count == 0)
        {
            if (handsBowFrame.Count > 0) handsBowFrame.Clear();
            return;
        }
        bowScratch.Clear();
        foreach (var who in handsBowLast.Keys)
            if (!handsBowFrame.TryGetValue(who, out var seen) || seen != frame) bowScratch.Add(who);
        foreach (var who in bowScratch)
        {
            if (DpsState.Alive(who) && now.BodyOf(who) is { } body) HandsBowOut(body);
            else
            {
                handsBowLast.Remove(who);
                handsBow.Remove(who);
                handsBowFrame.Remove(who);
            }
        }
    }

    /// The hands have let go: the bow to what they held let out over a moment (not gone in a frame, the back and the
    /// arms with it), the legs kept as they are meanwhile.
    private void HandsBowOut(Body body)
    {
        var actor = body.Actor;
        if (!handsBowLast.TryGetValue(actor, out var last)) return;
        if (handsBowFrame.TryGetValue(actor, out var seenIn) && seenIn == frame) return;
        handsBowFrame[actor] = frame;
        var bow = (handsBow.TryGetValue(actor, out var had) ? had : 1f) - Math.Clamp(dt, 0.001f, 0.1f) / 0.45f;
        var unit = BodyCrouch.Unit(body);
        if (bow <= 0f || unit <= 0f || (Kissing?.Invoke(actor) ?? 0f) > 0f)
        {
            handsBowLast.Remove(actor);
            handsBow.Remove(actor);
            return;
        }
        handsBow[actor] = bow;
        ArmsNote(body);
        Quaternion? headWas = body.Read("j_kao", out _, out var headTurn) ? headTurn : null;
        HoldOne(body);
        ArmsNote(body);
        HandsBack(body, last.Goal, last.Within, last.Shoulder, last.All * Bones.SmoothStep(bow), headWas, Bones.SmoothStep(bow));
        ArmsPutBack(body);
    }

    /// The back bent only as far as it takes to get the shoulder within reach of what the hands hold (each joint a
    /// share, none past 30 degrees: <paramref name="all"/> of that), and the head held most of the way up.
    private static void HandsBack(Body body, Vector3 goal, float within, int shoulderOf, float all, Quaternion? headBefore, float headUp = 1f)
    {
        var head = body.Index("j_kao");
        var headWas = Quaternion.Identity;
        var hasHead = head >= 0;
        if (hasHead && headBefore is { } given) headWas = given;
        else if (hasHead) hasHead = body.Read(head, out _, out headWas);
        if (all > 0.001f && shoulderOf >= 0)
        {
            Span<float> spent = stackalloc float[3];
            for (var pass = 0; pass < 4; pass++)
                for (var j = 0; j < HandsBackChain.Length; j++)
                {
                    var at = body.Index(HandsBackChain[j]);
                    if (!body.Read(at, out var pivot, out _) || !body.Read(shoulderOf, out var shoulderNow, out _)) continue;
                    var far = Vector3.Distance(shoulderNow, goal);
                    if (far <= within)
                    {
                        pass = 4;
                        break;
                    }
                    Vector3 a = shoulderNow - pivot, c = goal + (shoulderNow - goal) / far * within - pivot;
                    if (a.LengthSquared() < 1e-8f || c.LengthSquared() < 1e-8f) continue;
                    var angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(c)), -1f, 1f));
                    var step = MathF.Min(angle * (pass < 3 ? 0.4f : 1f), 30f * Deg * all - spent[j]);
                    if (!(step > 0.0005f) || !float.IsFinite(angle) || angle < 1e-5f) continue;
                    var turn = Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(a, c), step / angle);
                    if (!float.IsFinite(turn.W) || !float.IsFinite(turn.X)) continue;
                    Turn(body, at, pivot, turn);
                    spent[j] += step;
                }
        }
        if (hasHead && body.Read(head, out var headAt, out var headNow))
        {
            var back = Quaternion.Normalize(headWas * Quaternion.Inverse(headNow));
            var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(back.W), 0f, 1f));
            // Three quarters of the way back up, never by more than 55 degrees: a neck only goes so far.
            if (angle > 0.02f && float.IsFinite(angle))
                Turn(body, head, headAt, Quaternion.Slerp(Quaternion.Identity, back.W < 0 ? Quaternion.Negate(back) : back, MathF.Min(0.75f, 55f * Deg / angle) * Math.Clamp(headUp, 0f, 1f)));
        }
    }
}
