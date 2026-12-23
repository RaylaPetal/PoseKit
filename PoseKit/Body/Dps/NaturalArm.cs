using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

// Natural arms (the penis grip, fingering): the arm posed the way the game's own arms are. The elbow is a pure hinge (the
// forearm never bends sideways or twists against the upper arm); the elbow swings round the shoulder-to-wrist line until
// the wrist can take the hand's turn inside its range; what the wrist can't twist, the forearm rolls (as far as a forearm
// does); the wrist and elbow helper bones follow as the game's animations turn them. Pure: the bones are read and written
// in DpsHands.
//
// Taken from Slappy & Grabby's NaturalArm.cs (GPL-3.0), unchanged but for the namespace, which ported it from Instant Edit
// (GPL-3.0): Services/Animations/Motion/JointLimits.cs (the ranges, Angles / FromAngles / Clamp / Excess), TurnSolver.cs
// (Limb's swing search, RollForearm), NaturalJoints.cs (the forearm's hinge, Halfway: the elbow helper) and
// Ui/Pose/PoseEdits.cs HelperTurn (the wrist helper). See THIRD-PARTY-NOTICES.md. Kept in S&G's layout so it can be
// compared with the original line for line.

/// <summary>How far a joint turns about one axis, in degrees from its rest turn.</summary>
internal readonly record struct JointRange(float Lo, float Hi) {
    public float Clamp(float value) => Math.Clamp(value, Lo, Hi);

    /// <summary>How many degrees <paramref name="value"/> lies outside the range; 0 inside.</summary>
    public float Outside(float value) => value < Lo ? Lo - value : value > Hi ? value - Hi : 0;

    /// <summary>The other side's range: the left arm's frames are the right's mirrored, its twist and swing Y turning the other way.</summary>
    public JointRange Mirrored => new(-Hi, -Lo);
}

/// <summary>A joint's ranges: its twist about its own X (along the bone) and its swing on Y and Z, from its rest turn.</summary>
internal readonly record struct JointLimit(JointRange Twist, JointRange SwingY, JointRange SwingZ) {
    /// <summary>The other side's limit: twist and swing Y mirrored, swing Z as it is (Knowledge Vault, Arm and Leg Joint Ranges).</summary>
    public JointLimit Mirrored => new(Twist.Mirrored, SwingY.Mirrored, SwingZ);
}

/// <summary>One arm's rest, read off the skeleton once (Hands.cs: NaturalArmRest).</summary>
internal sealed class ArmRest {
    public int UpperBone, ForeBone, HandBone, WristHelperBone = -1, ElbowHelperBone = -1;
    public Quaternion Upper, Fore, Hand, WristHelper, ElbowHelper;   // rest local turns
    public Vector3 ForeOffset;                  // the wrist's rest offset in the forearm's frame (along the forearm)
    public Vector3 UpperHinge, ForeHinge;       // the elbow's hinge in the upper arm's and the forearm's own frames
    public JointLimit UpperLimit, Wrist;
    public JointRange ForeTwist;
}

/// <summary>An arm posed by <see cref="NaturalArm.Pose"/>: model turns and where the elbow goes.</summary>
internal struct ArmPose {
    public Quaternion Upper, Fore, Hand;        // the forearm rolled, the hand held inside its range
    public Vector3 Elbow;
    public Vector3 HandAngles;                  // the hand's turn from rest (twist, swing Y, swing Z), inside its range
    public float Twist;                         // the hand's twist wanted (before the forearm took its share), unwrapped
    public float ForeRoll;                      // the forearm's twist from its rest, as rolled (degrees)
    public float WristExcess, UpperExcess;      // degrees past the wrist's / the upper arm's range
    public float Inside;                        // how far the elbow is in toward the body's middle (metres)

    /// <summary>How far outside its ranges the arm is, as the swing search weighs it (degrees; the upper arm's ten times).</summary>
    public readonly float Bad => WristExcess + 10 * UpperExcess;
}

internal static class NaturalArm {
    // degrees from the rest turn, the right arm's (Instant Edit's table); the left's mirrored
    private static readonly JointLimit WristRight = new(new(-95, 95), new(-90, 90), new(-85, 80));
    private static readonly JointRange ForeTwistRight = new(-45, 70);

    public static JointLimit Wrist(int side) => side == 0 ? WristRight.Mirrored : WristRight;
    public static JointRange ForeTwist(int side) => side == 0 ? ForeTwistRight.Mirrored : ForeTwistRight;

    /// <summary>The (twist, swing Y, swing Z) angles in degrees of <paramref name="local"/> from <paramref name="rest"/>, the short way round.</summary>
    public static Vector3 Angles(Quaternion rest, Quaternion local) {
        var d = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(rest)) * Quaternion.Normalize(local));
        if(d.W < 0) d = -d;
        var length = MathF.Sqrt(d.X * d.X + d.W * d.W);
        var twist = length < 1e-6f ? Quaternion.Identity : new Quaternion(d.X / length, 0, 0, d.W / length);
        var swing = RotationVector(d * Quaternion.Inverse(twist));
        return new Vector3(2 * MathF.Atan2(twist.X, twist.W), swing.Y, swing.Z) * (180 / MathF.PI);
    }

    /// <summary>The local turn with <paramref name="angles"/> (twist, swing Y, swing Z, degrees) from <paramref name="rest"/>: the inverse of <see cref="Angles"/>.</summary>
    public static Quaternion FromAngles(Quaternion rest, Vector3 angles) {
        var radians = angles * (MathF.PI / 180);
        var twist = Quaternion.CreateFromAxisAngle(Vector3.UnitX, radians.X);
        var swingVector = new Vector3(0, radians.Y, radians.Z);
        var angle = swingVector.Length();
        var swing = angle < 1e-9f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(swingVector / angle, angle);
        return Quaternion.Normalize(Quaternion.Normalize(rest) * swing * twist);
    }

    /// <summary><paramref name="angles"/> brought inside <paramref name="limit"/>.</summary>
    public static Vector3 Clamp(JointLimit limit, Vector3 angles) =>
        new(limit.Twist.Clamp(angles.X), limit.SwingY.Clamp(angles.Y), limit.SwingZ.Clamp(angles.Z));

    /// <summary>How many degrees in all <paramref name="angles"/> lie outside <paramref name="limit"/>; 0 inside.</summary>
    public static float Excess(JointLimit limit, Vector3 angles) =>
        limit.Twist.Outside(angles.X) + limit.SwingY.Outside(angles.Y) + limit.SwingZ.Outside(angles.Z);

    /// <summary>A rotation's axis times its angle in radians, the short way round.</summary>
    private static Vector3 RotationVector(Quaternion q) {
        q = Quaternion.Normalize(q);
        if(q.W < 0) q = -q;
        var axis = new Vector3(q.X, q.Y, q.Z);
        var sin = axis.Length();
        if(sin < 1e-7f) return axis * 2;
        return axis / sin * (2 * MathF.Atan2(sin, q.W));
    }

    public static float Wrap180(float degrees) {
        degrees %= 360;
        return degrees >= 180 ? degrees - 360 : degrees < -180 ? degrees + 360 : degrees;
    }

    private static Vector3 Unit(Vector3 v, Vector3 fallback) {
        var length = v.Length();
        return length > 1e-6f && float.IsFinite(length) ? v / length : fallback;
    }

    /// <summary>The elbow's hinge in the upper arm's frame: square to the upper arm (<paramref name="upperOffset"/>, the
    /// elbow's rest offset) and the forearm at rest; -Z (the game's elbow) on an arm straight at rest.</summary>
    public static Vector3 Hinge(Vector3 upperOffset, Quaternion foreRest, Vector3 foreOffset) =>
        Unit(Vector3.Cross(upperOffset, Vector3.Transform(foreOffset, Quaternion.Normalize(foreRest))), -Vector3.UnitZ);

    /// <summary>The turn taking one frame (a bone's length, its hinge) onto another - both at once.</summary>
    public static Quaternion FrameTurn(Vector3 fromAxis, Vector3 fromHinge, Vector3 toAxis, Vector3 toHinge) {
        static Matrix4x4 Basis(Vector3 a, Vector3 h) {
            a = Unit(a, Vector3.UnitX);
            h = Unit(h - a * Vector3.Dot(h, a), Unit(Vector3.Cross(a, Vector3.UnitY), Vector3.UnitZ));
            var c = Vector3.Cross(a, h);
            return new Matrix4x4(a.X, a.Y, a.Z, 0, h.X, h.Y, h.Z, 0, c.X, c.Y, c.Z, 0, 0, 0, 0, 1);
        }
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.Transpose(Basis(fromAxis, fromHinge)) * Basis(toAxis, toHinge)));
    }

    /// <summary><paramref name="pole"/> (square to <paramref name="dir"/>) swung round <paramref name="dir"/> by <paramref name="degrees"/>.</summary>
    public static Vector3 Swung(Vector3 pole, Vector3 dir, float degrees) {
        pole = Unit(pole - dir * Vector3.Dot(pole, dir), Unit(Vector3.Cross(dir, Vector3.UnitX), Vector3.UnitZ));
        return degrees == 0 ? pole : Vector3.Normalize(Vector3.Transform(pole, Quaternion.CreateFromAxisAngle(dir, degrees * MathF.PI / 180)));
    }

    /// <summary>
    /// The arm reaching from <paramref name="shoulder"/> along <paramref name="dir"/> to <paramref name="d"/> off it, its elbow
    /// out along <paramref name="pole"/>, the hand turned toward <paramref name="hand"/> (model turns) as far as the wrist goes:
    /// the upper arm and the forearm from the hinge (their roll fixed by it), the wrist's leftover twist rolled by the forearm
    /// (<c>RollForearm</c>), the rest clamped. <paramref name="parent"/>: the upper arm's parent's model turn.
    /// <paramref name="upperOffset"/> / <paramref name="foreOffset"/>: the elbow in the upper arm's frame, the wrist in the
    /// forearm's, as the bones are now. <paramref name="twistNear"/>: the twist wanted last time (the new one kept within half
    /// a turn of it, so the forearm doesn't roll over to the other side; wound clearly further past what the wrist and the
    /// forearm twist together than the other way round would be, it lets go, unless <paramref name="release"/> is off). <paramref name="rollWas"/> / <paramref name="anglesWas"/>: the forearm's roll and
    /// the hand's angles last frame - neither turns more than <paramref name="most"/> degrees from them (a turn-over, a let-go
    /// blended over a few frames, not snapped in one).
    /// </summary>
    public static ArmPose Pose(ArmRest rest, int side, Quaternion parent, Vector3 shoulder, Vector3 dir, float d, float upperLength, float foreLength,
        Vector3 pole, Quaternion hand, float? twistNear, Vector3 upperOffset, Vector3 foreOffset, float? rollWas = null, Vector3? anglesWas = null,
        float most = float.PositiveInfinity, bool release = true) {
        var result = new ArmPose();
        pole = Swung(pole, dir, 0);
        var cos = Math.Clamp((upperLength * upperLength + d * d - foreLength * foreLength) / (2 * upperLength * MathF.Max(d, 1e-4f)), -1, 1);
        var elbow = shoulder + dir * upperLength * cos + pole * upperLength * MathF.Sqrt(1 - cos * cos);
        result.Elbow = elbow;
        var u = Unit(elbow - shoulder, dir);
        var f = Unit(shoulder + dir * d - elbow, dir);
        // the hinge: the plane through shoulder, elbow and wrist (the elbow out along the pole)
        var h = Unit(Vector3.Cross(pole, dir), Unit(Vector3.Cross(u, f), -Vector3.UnitZ));
        var upper = FrameTurn(upperOffset, rest.UpperHinge, u, h);
        var fore = FrameTurn(foreOffset, rest.ForeHinge, f, h);
        result.Upper = upper;
        result.UpperExcess = Excess(rest.UpperLimit, Angles(rest.Upper, Quaternion.Inverse(parent) * upper));
        // the wrist's twist past its range: the forearm rolls by it, as far as a forearm rolls
        var twist = Angles(rest.Hand, Quaternion.Inverse(fore) * hand).X;
        if(twistNear is { } near) {
            twist += 360 * MathF.Round((near - twist) / 360);
            // (let go of - turned over the other way round - once that's clearly nearer what the wrist and forearm can twist
            // together: a hand wound past them goes back by the short way, the turn-over blended by rollWas / anglesWas)
            if(release && MathF.Abs(twist) > 180) {
                var reach = new JointRange(rest.Wrist.Twist.Lo + rest.ForeTwist.Lo, rest.Wrist.Twist.Hi + rest.ForeTwist.Hi);
                var other = twist - 360 * MathF.Sign(twist);
                if(reach.Outside(other) + 10 < reach.Outside(twist)) twist = other;
            }
        }
        result.Twist = twist;
        var leftover = twist - rest.Wrist.Twist.Clamp(twist);
        var now = Angles(rest.Fore, Quaternion.Inverse(upper) * fore).X;
        var roll = MathF.Abs(leftover) > 1e-4f ? rest.ForeTwist.Clamp(now + leftover) : now;
        if(rollWas is { } rolled) roll = Math.Clamp(roll, rolled - most, rolled + most);
        var by = roll - now;
        if(MathF.Abs(by) > 1e-4f) fore = Quaternion.Normalize(fore * Quaternion.CreateFromAxisAngle(Vector3.UnitX, by * MathF.PI / 180));
        else by = 0;
        result.Fore = fore;
        result.ForeRoll = now + by;
        // what's left the wrist takes, inside its range (read again: the hand's rest needn't twist about the forearm's
        // length - kept on the same side of a half turn as wanted)
        var angles = Angles(rest.Hand, Quaternion.Inverse(fore) * hand);
        angles.X += 360 * MathF.Round((twist - by - angles.X) / 360);
        result.WristExcess = Excess(rest.Wrist, angles);
        var held = Clamp(rest.Wrist, angles);
        if(anglesWas is { } was) held = Vector3.Clamp(held, was - new Vector3(most), was + new Vector3(most));
        result.HandAngles = held;
        result.Hand = Quaternion.Normalize(fore * FromAngles(rest.Hand, result.HandAngles));
        // (in toward the body's middle: model +X is the left)
        var outward = side == 0 ? 1f : -1f;
        result.Inside = MathF.Max(0, MathF.Abs(shoulder.X) * 0.6f - elbow.X * outward);
        return result;
    }

    /// <summary>PoseKit's own: the elbow swung no further than this from where it hangs by itself (degrees). Past it the
    /// elbow was up beside the head to spare the wrist a few degrees, which no arm does: the wrist gives way first, and the
    /// hand stops a little short of its turn.</summary>
    public const float SwingMost = 40f;

    /// <summary>What a swing past <see cref="SwingMost"/> costs: more than any wrist it would spare.</summary>
    private static float Lifted(float swing) => MathF.Max(0, MathF.Abs(swing) - SwingMost) * 200f;

    /// <summary>
    /// The elbow's swing round <paramref name="dir"/> (degrees from <paramref name="pole"/>) that keeps the wrist and the
    /// upper arm inside their ranges: no swing where that fits, else the nearest that does - or leaves least outside. Never
    /// further in toward the body's middle than no swing (an elbow into the chest); between two sides, the one nearer
    /// <paramref name="previous"/>. With a <paramref name="window"/> (degrees): only within that of <paramref name="previous"/>,
    /// every half degree - as Instant Edit's TurnSolver, the elbow never jumps over to another side that fits; it moves at
    /// most the window a frame, and the hand stops short meanwhile. Without (a hold's first frame): all the way round, every
    /// 5 degrees, then to half a degree.
    /// </summary>
    public static float Search(ArmRest rest, int side, Quaternion parent, Vector3 shoulder, Vector3 dir, float d, float upperLength, float foreLength,
        Vector3 pole, Quaternion hand, float? twistNear, float previous, float? window, Vector3 upperOffset, Vector3 foreOffset, out ArmPose picked) {
        var inside = Pose(rest, side, parent, shoulder, dir, d, upperLength, foreLength, pole, hand, twistNear, upperOffset, foreOffset).Inside;
        float Score(float swing, out ArmPose at) {
            at = Pose(rest, side, parent, shoulder, dir, d, upperLength, foreLength, Swung(pole, dir, swing), hand, twistNear, upperOffset, foreOffset);
            var bad = at.WristExcess + 10 * at.UpperExcess;
            var further = MathF.Max(0, at.Inside - inside);
            return bad * 10 + MathF.Abs(swing) * 0.1f + MathF.Abs(Wrap180(swing - previous)) * 0.05f + further * 2000 + Lifted(swing);
        }
        if(window is { } most) {
            previous = Wrap180(previous);
            var (near, nearScore) = (previous, Score(previous, out picked));
            var steps = (int)MathF.Floor(MathF.Max(most, 0) / 0.5f);
            for(var step = -steps; step <= steps; step++) {
                if(step == 0) continue;
                var swing = Wrap180(previous + step * 0.5f);
                var score = Score(swing, out var at);
                if(score < nearScore) (near, nearScore, picked) = (swing, score, at);
            }
            return near;
        }
        var (best, bestScore) = (0f, Score(0, out picked));
        for(var swing = -180f; swing < 180; swing += 5) {
            if(swing == 0) continue;
            var score = Score(swing, out var at);
            if(score < bestScore) (best, bestScore, picked) = (swing, score, at);
        }
        var around = best;
        for(var step = -10; step <= 10; step++) {
            if(step == 0) continue;
            var swing = Wrap180(around + step * 0.5f);
            var score = Score(swing, out var at);
            if(score < bestScore) (best, bestScore, picked) = (swing, score, at);
        }
        return best;
    }

    /// <summary>
    /// The elbow's swing this frame, from last frame's <paramref name="previous"/>: the windowed <see cref="Search"/>, while
    /// that fits (no more than a degree outside). Stuck on a side that doesn't (over 10 degrees out) while one all the way
    /// round fits clearly better (by 10 degrees): <paramref name="goal"/> is set to it, and the elbow crosses over to it, the
    /// window a frame (the hand short of its turn on the way). Each way round is judged as the elbow would go it: every 5
    /// degrees, the hand's twist carried along from here (going round the long way winds it - a goal fine with its twist
    /// read fresh needn't be, got to that way). Of the two ways, the one passing the least broken arm (the shorter on a
    /// tie); none started that would go more than 90 degrees past where it's stuck. Judged again every frame of the
    /// crossing: aimed at the best there is now that way round (<paramref name="way"/>, +1 / -1: kept till it's over - weighed
    /// afresh from each new spot, the two ways took turns and the elbow went to and fro), dropped once it's no longer clearly
    /// better.
    /// </summary>
    public static float Follow(ArmRest rest, int side, Quaternion parent, Vector3 shoulder, Vector3 dir, float d, float upperLength, float foreLength,
        Vector3 pole, Quaternion hand, float? twistNear, float previous, float window, ref float? goal, ref int way, Vector3 upperOffset, Vector3 foreOffset,
        out ArmPose picked) {
        var near = Search(rest, side, parent, shoulder, dir, d, upperLength, foreLength, pole, hand, twistNear, previous, window, upperOffset, foreOffset, out picked);
        if(goal == null) way = 0;
        if(picked.Bad <= 1 || (goal == null && picked.Bad <= 10)) { goal = null; way = 0; return near; }
        previous = Wrap180(previous);
        var inside = Pose(rest, side, parent, shoulder, dir, d, upperLength, foreLength, pole, hand, twistNear, upperOffset, foreOffset).Inside;
        var stuck = picked.Bad;
        (float Swing, float Length, float Worst, float Score)? chosen = null;
        foreach(var round in new[] { 1, -1 }) {
            if(way != 0 && round != way) continue;   // (crossing already: on the way it's going)
            // (every 5 degrees round this way - the first past here - the twist carried on, never let go of)
            var first = round > 0 ? MathF.Floor(previous / 5) * 5 + 5 : MathF.Ceiling(previous / 5) * 5 - 5;
            var twist = twistNear;
            var worst = 0f;
            (float Swing, float Length, float Worst, float Score, float Bad)? best = null;
            for(var k = 0; k < 72; k++) {
                var length = MathF.Abs(first - previous) + 5 * k;
                var swing = Wrap180(first + round * 5 * k);
                var at = Pose(rest, side, parent, shoulder, dir, d, upperLength, foreLength, Swung(pole, dir, swing), hand, twist, upperOffset, foreOffset, release: false);
                twist = at.Twist;
                worst = MathF.Max(worst, at.Bad);
                var score = at.Bad * 10 + MathF.Abs(swing) * 0.1f + MathF.Abs(Wrap180(swing - previous)) * 0.05f + MathF.Max(0, at.Inside - inside) * 2000 + Lifted(swing);
                if(best == null || score < best.Value.Score) best = (swing, length, worst, score, at.Bad);
            }
            if(best is not { } b || b.Bad + 10 >= stuck) continue;   // (not clearly better that way)
            if(goal == null && b.Worst > stuck + 90) continue;        // (not through a broken arm)
            if(chosen is not { } c || b.Worst < c.Worst || (b.Worst == c.Worst && b.Length < MathF.Abs(c.Length)))
                chosen = (b.Swing, round * b.Length, b.Worst, b.Score);
        }
        if(chosen is not { } go) { goal = null; way = 0; return near; }
        goal = go.Swing;
        way = MathF.Sign(go.Length) >= 0 ? 1 : -1;
        var swingNow = Wrap180(previous + MathF.Sign(go.Length) * MathF.Min(window, MathF.Abs(go.Length)));
        if(MathF.Abs(go.Length) - window < 0.5f) { goal = null; way = 0; }
        picked = Pose(rest, side, parent, shoulder, dir, d, upperLength, foreLength, Swung(pole, dir, swingNow), hand, twistNear, upperOffset, foreOffset);
        return swingNow;
    }

    /// <summary>The wrist helper's local turn: half the hand's twist about the forearm (<paramref name="handLocal"/> from
    /// its rest, about the forearm's length), on the helper's rest (Instant Edit's PoseEdits.HelperTurn).</summary>
    public static Quaternion WristHelper(ArmRest rest, Quaternion handLocal) {
        var axis = Unit(rest.ForeOffset, Vector3.UnitX);
        var change = Quaternion.Normalize(Quaternion.Normalize(handLocal) * Quaternion.Inverse(Quaternion.Normalize(rest.Hand)));
        if(change.W < 0) change = -change;
        var along = Vector3.Dot(new Vector3(change.X, change.Y, change.Z), axis);
        var length = MathF.Sqrt(along * along + change.W * change.W);
        if(length < 1e-6f) return rest.WristHelper;
        var roll = new Quaternion(axis * (along / length), change.W / length);
        return Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, roll, 0.5f) * Quaternion.Normalize(rest.WristHelper));
    }

    /// <summary>The elbow helper's local turn halfway between the upper arm and the forearm (<paramref name="foreLocal"/>):
    /// half the forearm's turn from its rest, undone, on the helper's rest (Instant Edit's NaturalJoints.Halfway).</summary>
    public static Quaternion ElbowHelper(ArmRest rest, Quaternion foreLocal) =>
        Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, Quaternion.Inverse(Quaternion.Normalize(foreLocal)) * Quaternion.Normalize(rest.Fore), 0.5f) *
                             Quaternion.Normalize(rest.ElbowHelper));
}
