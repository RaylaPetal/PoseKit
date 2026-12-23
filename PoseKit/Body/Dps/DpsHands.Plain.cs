using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

// The arm of a hand laid on skin (a thigh, the waist, a breast, a wiped spot): S&G's plain arm. The elbow stays where the
// animation has it, turned only as far as the example poses, the palm and the body ask, and the hand's turn is shared out
// along the forearm with the wrist held to what a wrist bends. The natural arm (DpsHands.Arm.cs) is for the grip and
// fingering only: run on a resting hand it searched all the way round for an elbow and lifted and twisted it.
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ArmPoses.cs (the example poses and
/// their blend) and Hands.cs (PalmFriendlyPole, SplitWristTurn, LimitedHandTurn, WristLimited, AlignElbow), numbers
/// unchanged.</remarks>
public sealed unsafe partial class DpsHands
{
    // Where the elbow goes, from S&G's example poses of two characters: the way from the shoulder to the wrist and the
    // elbow's way round that line (model space, the left arm; the right one mirrored). Self: reaching across oneself.
    private static readonly (bool Self, Vector3 Reach, Vector3 Pole)[] ArmExamples =
    [
        // Posed: from behind and face to face, hands on the breasts, the waist, the butt, the back, the shoulders, a cheek.
        (false, new(0.038f, -0.261f, 0.755f), new(0.821f, -0.525f, -0.224f)),
        (false, new(-0.032f, -0.571f, 0.667f), new(0.635f, -0.601f, -0.485f)),
        (false, new(0.034f, -0.735f, 0.641f), new(0.630f, -0.494f, -0.600f)),
        (false, new(-0.010f, -0.728f, 0.655f), new(0.787f, -0.419f, -0.454f)),
        (false, new(-0.033f, -0.696f, 0.639f), new(0.747f, -0.468f, -0.472f)),
        (false, new(-0.046f, -0.176f, 0.751f), new(0.764f, -0.637f, -0.102f)),
        (false, new(-0.027f, -0.084f, 0.765f), new(0.826f, -0.563f, -0.033f)),
        (false, new(-0.046f, -0.556f, 0.645f), new(0.587f, -0.634f, -0.505f)),
        (false, new(-0.027f, -0.577f, 0.637f), new(0.594f, -0.609f, -0.526f)),
        (true, new(-0.306f, -0.286f, 0.453f), new(0.865f, -0.338f, 0.371f)),
        (true, new(-0.342f, -0.768f, -0.253f), new(0.584f, 0.008f, -0.812f)),
        (true, new(-0.380f, -0.559f, 0.257f), new(0.835f, -0.388f, 0.390f)),
        (false, new(-0.010f, 0.110f, 0.655f), new(0.866f, -0.491f, 0.096f)),
        (false, new(-0.047f, -0.759f, 0.649f), new(0.765f, -0.445f, -0.465f)),
        (false, new(-0.019f, -0.100f, 0.995f), new(0.766f, -0.641f, -0.050f)),
        (false, new(-0.098f, -0.404f, 0.546f), new(0.495f, -0.739f, -0.458f)),
        (false, new(-0.170f, 0.220f, 0.822f), new(0.170f, -0.942f, 0.288f)),
        (false, new(-0.028f, -0.070f, 0.916f), new(0.866f, -0.501f, -0.012f)),
        (false, new(-0.013f, 0.053f, 0.998f), new(0.766f, -0.641f, 0.044f)),
        (true, new(-0.515f, 0.058f, 0.142f), new(0.247f, -0.149f, 0.957f)),
        (false, new(0.917f, 0.130f, -0.116f), new(-0.120f, -0.038f, -0.992f)),
        (false, new(0.879f, -0.457f, -0.027f), new(-0.231f, -0.392f, -0.890f)),
        // Worked out, for reaches none of the posed ones is near.
        (false, new(0.304f, -0.294f, 0.468f), new(0.086f, -0.817f, -0.570f)),
        (false, new(0.439f, -0.119f, 0.301f), new(-0.179f, -0.976f, -0.123f)),
        (false, new(-0.273f, -0.211f, 0.306f), new(0.775f, -0.547f, 0.315f)),
        (false, new(0.227f, 0.473f, 0.395f), new(0.906f, -0.423f, -0.015f)),
        (false, new(0.434f, -0.708f, 0.102f), new(-0.514f, -0.423f, -0.746f)),
        (false, new(0.311f, 0.102f, 0.655f), new(0.888f, 0.129f, -0.441f)),
        (false, new(0.522f, -0.673f, 0.391f), new(-0.191f, -0.600f, -0.777f)),
        (false, new(-0.672f, -0.525f, -0.143f), new(0.208f, -0.000f, -0.978f)),
        (false, new(-0.505f, 0.400f, 0.434f), new(0.592f, -0.119f, 0.797f)),
        (false, new(-0.654f, -0.328f, 0.292f), new(0.492f, -0.235f, 0.839f)),
        (false, new(0.126f, -0.866f, 0.163f), new(-0.362f, -0.224f, -0.905f)),
        (false, new(0.477f, 0.431f, 0.567f), new(0.723f, -0.686f, -0.087f)),
        (false, new(0.059f, 0.588f, 0.582f), new(0.669f, -0.556f, 0.494f)),
        (true, new(0.044f, -0.681f, -0.001f), new(-0.622f, -0.040f, -0.782f)),
        (true, new(0.030f, -0.358f, 0.348f), new(0.446f, -0.605f, -0.659f)),
    ];

    // The palm must face where it goes: the roll is shared out along the forearm, only a near half turn is held back (so
    // it never flips over); the wrist bends up to 90 degrees.
    private const float MaxForearmRoll = 175f * MathF.PI / 180, MaxWristBend = 90f * MathF.PI / 180;

    private readonly Dictionary<(nint Skeleton, int Bone), Vector3> elbowFront = new();

    /// The elbow's way (round the shoulder-to-wrist line, model space) the examples give for this
    /// <paramref name="reach"/> (shoulder to wrist): the three nearest by angle, blended, and how sure (0: none near;
    /// sure within about 20 degrees, none past about 40). <paramref name="self"/>: on oneself.
    private static Vector3 ArmExamplePole(Vector3 reach, int side, bool self, out float sure)
    {
        sure = 0;
        if (reach.LengthSquared() < 1e-8f) return Vector3.Zero;
        var mirror = side == 0 ? new Vector3(1, 1, 1) : new Vector3(-1, 1, 1);
        var way = Vector3.Normalize(reach * mirror);
        Span<float> near = stackalloc float[3];
        Span<int> which = stackalloc int[3];
        for (var k = 0; k < 3; k++)
        {
            near[k] = -2;
            which[k] = -1;
        }
        for (var i = 0; i < ArmExamples.Length; i++)
        {
            if (ArmExamples[i].Self != self) continue;
            var c = Vector3.Dot(way, Vector3.Normalize(ArmExamples[i].Reach));
            for (var k = 0; k < 3; k++)
            {
                if (c <= near[k]) continue;
                for (var m = 2; m > k; m--)
                {
                    near[m] = near[m - 1];
                    which[m] = which[m - 1];
                }
                near[k] = c;
                which[k] = i;
                break;
            }
        }
        if (which[0] < 0) return Vector3.Zero;
        var pole = Vector3.Zero;
        for (var k = 0; k < 3; k++)
        {
            if (which[k] < 0) continue;
            pole += ArmExamples[which[k]].Pole * MathF.Pow(MathF.Max(1e-3f, near[k] - 0.5f), 4);
        }
        if (pole.LengthSquared() < 1e-8f) return Vector3.Zero;
        sure = Math.Clamp((near[0] - 0.75f) / 0.2f, 0, 1);
        return Vector3.Normalize(pole) * mirror;
    }

    /// The elbow's way that lets the forearm lie along the palm, so the wrist needn't bend right back to make the palm
    /// face the skin. Left as it is if it's fine already; else the nearest way round that's fine (a little turn is
    /// preferred to a big one), and never in toward the body's middle.
    private static Vector3 PalmFriendlyPole(Vector3 shoulder, Vector3 dir, float d, float upperLength, float foreLength, Vector3 wristTarget, Vector3 palmFace, Vector3 pole)
    {
        palmFace = Bones.SafeNormal(palmFace, -Vector3.UnitZ);
        var cos = Math.Clamp((upperLength * upperLength + d * d - foreLength * foreLength) / (2 * upperLength * MathF.Max(d, 1e-4f)), -1, 1);

        float Cost(Vector3 p, float turned)
        {
            var elbow = shoulder + dir * upperLength * cos + p * upperLength * MathF.Sqrt(MathF.Max(0, 1 - cos * cos));
            var fore = Bones.SafeNormal(wristTarget - elbow, dir);
            // How far off lying along the palm the forearm is; past about 40 degrees it starts to count.
            var off = MathF.Max(0, MathF.Abs(Vector3.Dot(fore, palmFace)) - 0.64f);
            var outward = MathF.Sign(shoulder.X);
            var inside = MathF.Max(0, MathF.Abs(shoulder.X) * 0.6f - elbow.X * outward);
            return off * 4 + turned * turned * 0.15f + inside * 40;
        }

        var bestPole = pole;
        var best = Cost(pole, 0);
        if (best <= 0) return pole;
        for (var step = -10; step <= 10; step++)
        {
            if (step == 0) continue;
            var turned = step / 10f * MathF.PI * 0.8f;
            var p = Vector3.Transform(pole, Quaternion.CreateFromAxisAngle(dir, turned));
            var cost = Cost(p, MathF.Abs(turned));
            if (cost < best)
            {
                best = cost;
                bestPole = p;
            }
        }
        return bestPole;
    }

    /// The hand's <paramref name="turn"/> split as an arm does it: its roll round the forearm (kept on the side it went
    /// last frame, held to what a forearm turns) and the bend left at the wrist (held to what a wrist bends).
    /// <paramref name="store"/>: noted on the hold as this frame's.
    private static void SplitWristTurn(Vector3 axis, Quaternion turn, Hold hold, bool store, out float roll, out Quaternion bend)
    {
        var along = Vector3.Dot(new Vector3(turn.X, turn.Y, turn.Z), axis);
        var rollQ = new Quaternion(axis * along, turn.W);
        if (rollQ.LengthSquared() < 1e-8f) rollQ = Quaternion.Identity;
        rollQ = Quaternion.Normalize(rollQ);
        roll = 2 * MathF.Atan2(along, rollQ.W);
        if (roll > MathF.PI) roll -= 2 * MathF.PI;
        if (roll < -MathF.PI) roll += 2 * MathF.PI;
        // Round the back (near a half turn either way): the way it went last frame, not flipping sides each frame. Only
        // there (S&G 0.1.17xx): kept on last frame's side from anywhere, a forearm once taken round the back stayed wrung
        // the long way, the wrist turned right round on itself, till the hand came all the way back past where it began.
        const float roundBack = 150f * MathF.PI / 180f;
        if (hold.HasRoll && MathF.Abs(roll) > roundBack && MathF.Abs(hold.Roll) > roundBack && MathF.Sign(roll) != MathF.Sign(hold.Roll))
            roll += MathF.Sign(hold.Roll) * 2 * MathF.PI;
        roll = Math.Clamp(roll, -MaxForearmRoll, MaxForearmRoll);
        bend = Quaternion.Normalize(turn * Quaternion.Inverse(Quaternion.CreateFromAxisAngle(axis, roll)));
        var bendAngle = 2 * MathF.Acos(Math.Clamp(MathF.Abs(bend.W), 0, 1));
        if (store)
        {
            hold.Roll = roll;
            hold.HasRoll = true;
        }
        if (bendAngle > MaxWristBend) bend = Quaternion.Slerp(Quaternion.Identity, bend, MaxWristBend / bendAngle);
    }

    /// The hand's whole turn as <see cref="WristLimited"/> will leave it (the forearm's roll included), for turning the
    /// hand alone in the rounds before the last.
    private static Quaternion LimitedHandTurn(Vector3 elbow, Vector3 wrist, Quaternion turn, Hold hold)
    {
        var axis = Bones.SafeNormal(wrist - elbow, Vector3.UnitY);
        SplitWristTurn(axis, turn, hold, false, out var roll, out var bend);
        return Quaternion.Normalize(bend * Quaternion.CreateFromAxisAngle(axis, roll));
    }

    /// Turns the hand by <paramref name="turn"/> the way an arm does: its roll shared out (half by the forearm, more at
    /// the wrist's helper bone, all of it in the hand) and the rest a bend at the wrist.
    private void WristLimited(Body body, int side, int fore, int hand, Vector3 elbow, Vector3 wrist, Quaternion turn, Hold hold)
    {
        var axis = Bones.SafeNormal(wrist - elbow, Vector3.UnitY);
        SplitWristTurn(axis, turn, hold, true, out var roll, out var bend);
        Quaternion Roll(float share) => Quaternion.CreateFromAxisAngle(axis, roll * share);
        var s = BodyIk.SideName[side];
        // The helpers start from the skeleton's rest, not the animation's twist.
        int wristHelper = body.Index($"n_hte_{s}"), elbowHelper = body.Index($"n_hhiji_{s}");
        if (wristHelper >= 0) ResetToReference(body, wristHelper);
        if (elbowHelper >= 0) ResetToReference(body, elbowHelper);
        Turn(body, fore, elbow, Roll(0.5f));
        // The skin at the elbow barely turns; the wrist's goes on further.
        if (elbowHelper >= 0 && body.Read(elbowHelper, out var elbowHelperAt, out _)) Turn(body, elbowHelper, elbowHelperAt, Roll(-0.25f));
        if (wristHelper >= 0 && body.Read(wristHelper, out var wristHelperAt, out _)) Turn(body, wristHelper, wristHelperAt, Roll(0.3f));
        if (body.Read(hand, out var wristNow, out _)) Turn(body, hand, wristNow, Quaternion.Normalize(bend * Roll(0.5f)));
    }

    /// Rolls the upper arm round its own length so the inside of the elbow (the side facing forward in the skeleton's
    /// rest) faces the way the forearm goes: a real elbow only bends one way.
    private void AlignElbow(Body body, int upper, int fore, Vector3 shoulder, Vector3 elbow, Vector3 reached)
    {
        var axis = elbow - shoulder;
        if (axis.LengthSquared() < 1e-8f) return;
        axis = Vector3.Normalize(axis);
        var bendTo = reached - elbow;
        bendTo -= axis * Vector3.Dot(bendTo, axis);
        if (bendTo.LengthSquared() < 1e-6f) return;
        if (!body.Read(upper, out _, out var turnNow)) return;
        var frontNow = Vector3.Transform(ElbowFront(body, upper, fore), turnNow);
        frontNow -= axis * Vector3.Dot(frontNow, axis);
        if (frontNow.LengthSquared() < 1e-8f) return;
        Vector3 a = Vector3.Normalize(frontNow), b = Vector3.Normalize(bendTo);
        Turn(body, upper, shoulder, Quaternion.CreateFromAxisAngle(axis, MathF.Atan2(Vector3.Dot(Vector3.Cross(a, b), axis), Vector3.Dot(a, b))));
    }

    /// The elbow's inside in the upper arm's own space (rest pose: forward, across the arm).
    private Vector3 ElbowFront(Body body, int upper, int fore)
    {
        var key = ((nint)body.Pose->Skeleton, upper);
        if (elbowFront.TryGetValue(key, out var front)) return front;
        var restUpper = Bones.ReferenceModel(body.Pose, upper);
        var restFore = Bones.ReferenceModel(body.Pose, fore);
        var restAxis = Bones.SafeNormal(Bones.Translation(restFore) - Bones.Translation(restUpper), -Vector3.UnitY);
        var forward = Vector3.UnitZ - restAxis * Vector3.Dot(Vector3.UnitZ, restAxis);
        front = Vector3.Transform(Bones.SafeNormal(forward, Vector3.UnitZ), Quaternion.Inverse(Quaternion.Normalize(Bones.Rotation(restUpper))));
        return elbowFront[key] = front;
    }

    /// An arm that jumped between two frames is written to the log with what the solve had, once a second at most: the
    /// elbow's way or the hand's turn against the chest changing faster than an arm moves. Read back after a test, it
    /// says which step did it (the swing search crossing over, the grip turning over, the reach at its end, a hand let
    /// go and taken again).
    private void NoteJerk(Body body, Hold hold, int upper, int fore, int hand, Quaternion chestTurn, float distance, float reach, float dt)
    {
        if (!body.Read(upper, out var shoulder, out _) || !body.Read(fore, out var elbow, out _) || !body.Read(hand, out _, out var handTurn)) return;
        var back = Quaternion.Inverse(chestTurn);
        var elbowWay = Vector3.Transform(Bones.SafeNormal(elbow - shoulder, -Vector3.UnitY), back);
        var handIn = Quaternion.Normalize(back * handTurn);
        if (hold.SeenFrame == number - 1 && dt > 1e-4f && hold.Weight > 0.9f && !hold.Releasing && now - hold.SaidAt > 1)
        {
            var elbowBy = MathF.Acos(Math.Clamp(Vector3.Dot(elbowWay, hold.SeenElbow), -1f, 1f)) * 180 / MathF.PI;
            var handBy = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(handIn, hold.SeenHand)), 0f, 1f)) * 180 / MathF.PI;
            if (elbowBy / dt > 240 || handBy / dt > 420)
            {
                hold.SaidAt = now;
                var what = hold.Help >= 2 ? $"resting {hold.Help}" : hold.Finger ? "fingering" : hold.Help == 1 ? "base grip" : "grip";
                Plugin.Log.Information(FormattableString.Invariant(
                    $"[body] arm jerk: {(hold.Side == 0 ? "left" : "right")} {what}{(hold.Giver == body.Actor ? " on itself" : "")}, elbow {elbowBy:0}° hand {handBy:0}° in {dt * 1000:0} ms; swing {hold.SeenSwing:0}>{hold.ArmSwing:0}{(hold.ArmGoal is { } goal ? $" crossing to {goal:0}" : "")}; reach {(reach > 0 ? distance / reach * 100 : 0):0}%; round {hold.GripAround * 180 / MathF.PI:0}° thumb {hold.GripThumb}{(hold.GripFlipping ? " turning over" : "")} from {hold.GripFrom}; stroke {hold.GripT:0.00}{(hold.Away ? "; away" : "")}"));
            }
        }
        hold.SeenElbow = elbowWay;
        hold.SeenHand = handIn;
        hold.SeenSwing = hold.ArmSwing;
        hold.SeenFrame = number;
    }

    /// The plain arm's last step: the upper arm and forearm aimed, the elbow's inside lined up, the hand from the
    /// skeleton's rest turned onto the spot. Before the last round the hand is turned as far as the last round will turn
    /// it, so where its palm lands is measured right. False: the hand can't be read.
    private bool PosePlainArm(Body body, int side, int upper, int fore, int hand, Vector3 shoulder, Vector3 elbow, Vector3 newElbow, Vector3 reached,
        Vector3 fingerWay, Vector3 palmFace, Hold hold, bool last)
    {
        Turn(body, upper, shoulder, Bones.FromTo(elbow - shoulder, newElbow - shoulder));
        AlignElbow(body, upper, fore, shoulder, newElbow, reached);
        if (!body.Read(fore, out var elbowNow, out _) || !body.Read(hand, out var wristNow, out _)) return false;
        Turn(body, fore, elbowNow, Bones.FromTo(wristNow - elbowNow, reached - elbowNow));
        ResetToReference(body, hand);
        if (!PalmNormal(body, side, out var normal, out var fingers, out _) || !body.Read(hand, out wristNow, out _)) return false;
        // One turn taking the palm and the fingers both where they go: two separate turns flipped about.
        var turnHand = HandMath.TurnFrame(fingers, normal, fingerWay, palmFace);
        if (last) WristLimited(body, side, fore, hand, elbowNow, wristNow, turnHand, hold);
        else Turn(body, hand, wristNow, LimitedHandTurn(elbowNow, wristNow, turnHand, hold));
        return true;
    }
}
