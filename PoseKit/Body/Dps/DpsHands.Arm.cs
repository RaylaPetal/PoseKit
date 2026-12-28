using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;

namespace PoseKit.Body.Dps;

// The arm and the fingers: S&G's natural arm on the pose, the grip's fingers and their wrap onto the shaft, the blend.
public sealed unsafe partial class DpsHands
{
    private const float CurlA = 45f, CurlB = 55f, CurlMin = -0.35f, CurlMax = 1f;
    private const float ThumbBaseBend = 20f, ThumbOntoShaftBend = 45f, SkinTouch = 0.002f;
    private const float FingerDetailDistance = 3.5f;
    private static readonly Vector2 ThumbTipHinge = new(0.79f, 0.61f);
    private static readonly string[] Fingers = ["hito", "naka", "kusu", "ko"];

    // Each joint's direction in the hand frame (F wrist to middle knuckle, N out of the palm, S = N x F), a right hand's.
    private static readonly (string Joint, string Next, Vector3 Way)[] GripJoints =
    [
        ("j_hito_a", "j_hito_b", new(0.734f, 0.628f, 0.256f)), ("j_hito_b", "iv_hito_c", new(-0.257f, 0.965f, 0.047f)),
        ("j_naka_a", "j_naka_b", new(0.76f, 0.631f, 0.154f)), ("j_naka_b", "iv_naka_c", new(-0.153f, 0.987f, 0.052f)),
        ("j_kusu_a", "j_kusu_b", new(0.732f, 0.681f, 0.019f)), ("j_kusu_b", "iv_kusu_c", new(-0.042f, 0.999f, -0.003f)),
        ("j_ko_a", "j_ko_b", new(0.748f, 0.656f, -0.102f)), ("j_ko_b", "iv_ko_c", new(0.123f, 0.989f, -0.081f)),
        ("j_oya_a", "j_oya_b", new(0.717f, 0.697f, -0.007f)),
    ];

    // The thumb's two joints' turns from rest, against the hand, in the game's model frame: S&G's example grip.
    private static readonly Quaternion[] ThumbPenisRight = [new(0.2265f, -0.0035f, 0.0935f, 0.9695f), new(0.4295f, 0.3481f, -0.1083f, 0.8262f)];
    private static readonly Quaternion[] ThumbPenisLeft = Array.ConvertAll(ThumbPenisRight, q => new Quaternion(q.X, -q.Y, -q.Z, q.W));

    // The tube the hand wraps (this body's model space), set for the hand being posed.
    private bool tubeOn;
    private Vector3 tubeAt, tubeDir;
    private float tubeRadius, fingerThickness;
    /// The drawn hand against ours (Customize+), model space.
    private Matrix4x4 fingerDelta = Matrix4x4.Identity;

    private readonly Dictionary<(nint Skeleton, int Upper), ArmRest?> armRests = [];
    private readonly HashSet<int> singleBone = [];
    private readonly List<Vector3> handPoints = [];
    private readonly List<int> fingerSkinBones = [];

    private float TubeDistance(Vector3 point)
    {
        var off = point - tubeAt;
        return (off - tubeDir * Vector3.Dot(off, tubeDir)).Length();
    }

    /// Turns a bone and everything hanging off it round <paramref name="pivot"/>, noted as posed by the hands.
    private void Turn(Body body, int index, Vector3 pivot, Quaternion turn)
    {
        if (index < 0 || turn == Quaternion.Identity || !float.IsFinite(turn.W)) return;
        var tree = body.Subtree(index);
        Bones.RotateSubtree(body.Pose, tree, pivot, turn);
        foreach (var i in tree) touched.Add(i);
    }

    private static Quaternion ReferenceTurn(in hkQsTransformf t) => Quaternion.Normalize(Bones.Rotation(t));

    /// The palm's facing (model space), from the knuckles: out of the palm, the way the fingers curl.
    internal static bool PalmNormal(Body body, int side, out Vector3 normal, out Vector3 fingers, out Vector3 palmCentre)
    {
        normal = fingers = palmCentre = default;
        var s = BodyIk.SideName[side];
        if (!body.Read($"j_te_{s}", out var wrist, out _) || !body.Read($"j_naka_a_{s}", out var middle, out _) ||
            !body.Read($"j_hito_a_{s}", out var index, out _) || !body.Read($"j_ko_a_{s}", out var little, out _)) return false;
        fingers = middle - wrist;
        var n = Vector3.Cross(fingers, index - little);
        if (n.LengthSquared() < 1e-10f) return false;
        normal = Vector3.Normalize(n) * (side == 0 ? 1 : -1);
        palmCentre = Vector3.Lerp(wrist, middle, 0.6f);
        return true;
    }

    private static Vector3 PalmCentre(Body body, int side, Vector3 wrist) =>
        body.Read($"j_naka_a_{BodyIk.SideName[side]}", out var middle, out _) ? Vector3.Lerp(wrist, middle, 0.6f) : wrist;

    /// The hand's length: wrist to the middle finger's knuckle.
    private static float GripHandLength(Body body, int side) =>
        PalmNormal(body, side, out _, out var fingers, out _) && float.IsFinite(fingers.X) ? Math.Clamp(fingers.Length(), 0.03f, 0.2f) : 0.08f;

    /// The hand's frame now: fingers, palm facing, side.
    private static bool HandFrame(Body body, int side, out Vector3 f, out Vector3 n, out Vector3 sAxis)
    {
        f = n = sAxis = default;
        if (!PalmNormal(body, side, out n, out var fingers, out _)) return false;
        f = Vector3.Normalize(fingers);
        sAxis = Vector3.Cross(n, f);
        return true;
    }

    /// How far (degrees) a bone is turned past its measured range and <paramref name="room"/> (S&amp;G's JointOver).
    private static float JointOver(Body body, string bone, float room)
    {
        var pose = body.Pose;
        var index = body.Index(bone);
        if (index < 0 || index >= pose->Skeleton->ReferencePose.Length || index >= pose->Skeleton->ParentIndices.Length) return 0f;
        int parent = pose->Skeleton->ParentIndices[index];
        if (!body.Read(index, out _, out var turn) || !body.Read(parent, out _, out var parentTurn)) return 0f;
        return JointLimits.Over(bone, ReferenceTurn(pose->Skeleton->ReferencePose[index]), parentTurn, turn, room);
    }

    // ---------------------------------------------------------------- the natural arm on the pose

    /// An arm's rest for the natural arm, from the skeleton (kept); null if its bones don't hang as an arm's do.
    private ArmRest? NaturalArmRest(Body body, int side, int upper, int fore, int hand)
    {
        var pose = body.Pose;
        var key = ((nint)pose->Skeleton, upper);
        var parents = pose->Skeleton->ParentIndices;
        var reference = pose->Skeleton->ReferencePose;
        var armBones = upper >= 0 && fore >= 0 && hand >= 0 && Math.Max(upper, Math.Max(fore, hand)) < Math.Min(reference.Length, parents.Length) &&
                       parents[fore] == upper && parents[hand] == fore;
        // Kept per skeleton's address, checked still to be that skeleton's: another can come at the same address.
        if (armRests.TryGetValue(key, out var cached) && (cached == null
                ? !armBones
                : cached.ForeBone == fore && cached.HandBone == hand && armBones &&
                  MathF.Abs(Quaternion.Dot(cached.Fore, ReferenceTurn(reference[fore]))) > 1 - 1e-6f &&
                  Vector3.DistanceSquared(cached.ForeOffset, Bones.Translation(reference[hand])) < 1e-10f &&
                  (cached.WristHelperBone < 0 || (cached.WristHelperBone < parents.Length && parents[cached.WristHelperBone] == fore)) &&
                  (cached.ElbowHelperBone < 0 || (cached.ElbowHelperBone < parents.Length && parents[cached.ElbowHelperBone] == fore)))) return cached;
        ArmRest? rest = null;
        var s = BodyIk.SideName[side];
        // The shoulder's range as the let-go check has it, so the two agree.
        if (armBones && JointLimits.Of($"j_ude_a_{s}", out var twistMin, out var twistMax, out var bendMin, out var bendMax))
        {
            const float room = JointLimits.Room;
            var foreRest = ReferenceTurn(reference[fore]);
            var foreOffset = Bones.Translation(reference[hand]);
            var hinge = NaturalArm.Hinge(Bones.Translation(reference[fore]), foreRest, foreOffset);
            rest = new ArmRest
            {
                UpperBone = upper, ForeBone = fore, HandBone = hand,
                Upper = ReferenceTurn(reference[upper]), Fore = foreRest, Hand = ReferenceTurn(reference[hand]),
                ForeOffset = foreOffset, UpperHinge = hinge, ForeHinge = Vector3.Transform(hinge, Quaternion.Inverse(foreRest)),
                UpperLimit = new JointLimit(new JointRange(twistMin - room, twistMax + room), new JointRange(bendMin.X - room, bendMax.X + room),
                    new JointRange(bendMin.Y - room, bendMax.Y + room)),
                Wrist = NaturalArm.Wrist(side), ForeTwist = NaturalArm.ForeTwist(side),
            };
            // The helpers, where they hang from the forearm.
            var wristHelper = body.Index($"n_hte_{s}");
            if (wristHelper >= 0 && wristHelper < reference.Length && wristHelper < parents.Length && parents[wristHelper] == fore)
            {
                rest.WristHelperBone = wristHelper;
                rest.WristHelper = ReferenceTurn(reference[wristHelper]);
            }
            var elbowHelper = body.Index($"n_hhiji_{s}");
            if (elbowHelper >= 0 && elbowHelper < reference.Length && elbowHelper < parents.Length && parents[elbowHelper] == fore)
            {
                rest.ElbowHelperBone = elbowHelper;
                rest.ElbowHelper = ReferenceTurn(reference[elbowHelper]);
            }
        }
        if (armRests.Count > 64) armRests.Clear();
        armRests[key] = rest;
        return rest;
    }

    /// The arm as it is now: the shoulder, the upper arm's parent's turn, and the elbow's and wrist's offsets in the upper
    /// arm's and forearm's own frames.
    private static bool NaturalArmNow(Body body, ArmRest rest, out Vector3 shoulder, out Quaternion parent, out Quaternion upperNow,
        out Vector3 upperOffset, out Vector3 foreOffset)
    {
        upperOffset = foreOffset = default;
        parent = Quaternion.Identity;
        if (!body.Read(rest.UpperBone, out shoulder, out upperNow) || !body.Read(rest.ForeBone, out var elbow, out var foreNow) ||
            !body.Read(rest.HandBone, out var wrist, out _) || !body.Read(body.Pose->Skeleton->ParentIndices[rest.UpperBone], out _, out parent)) return false;
        upperOffset = Vector3.Transform(elbow - shoulder, Quaternion.Inverse(upperNow));
        foreOffset = Vector3.Transform(wrist - elbow, Quaternion.Inverse(foreNow));
        return true;
    }

    /// Once a frame: the elbow's swing round the shoulder-to-wrist line that lets the wrist turn the hand to
    /// <paramref name="handGoal"/> inside its range. All round on a hold's first frame, after it only as far from last
    /// frame's as the elbow moves in a frame (40 degrees a second for each of the elbow speed), or crossing over.
    private void PickArmSwing(Body body, int side, ArmRest rest, Vector3 dir, float d, float upperLength, float foreLength, Vector3 pole,
        Quaternion handGoal, Hold hold, float dt)
    {
        if (!NaturalArmNow(body, rest, out var shoulder, out var parent, out _, out var upperOffset, out var foreOffset)) return;
        float? twistNear = hold.HasNaturalTwist ? hold.NaturalTwist : null;
        hold.ArmSwing = !hold.HasArmSwing
            ? NaturalArm.Search(rest, side, parent, shoulder, dir, d, upperLength, foreLength, pole, handGoal, twistNear, 0, null, upperOffset, foreOffset, out _)
            : NaturalArm.Follow(rest, side, parent, shoulder, dir, d, upperLength, foreLength, pole, handGoal, twistNear, hold.ArmSwing,
                MathF.Max(2, 40 * arm.ElbowEase * dt), ref hold.ArmGoal, ref hold.ArmWay, upperOffset, foreOffset, out _);
        hold.HasArmSwing = true;
    }

    /// The arm posed by <see cref="NaturalArm.Pose"/>: the upper arm and the forearm on the elbow's hinge, the forearm rolled
    /// by what the wrist can't twist, the hand turned inside the wrist's range, and the wrist's and elbow's helper bones
    /// turned as the game's animations turn them. <paramref name="keepTwist"/>: noted for the next frame.
    private bool PoseNaturalArm(Body body, int side, ArmRest rest, Vector3 dir, float d, float upperLength, float foreLength,
        Vector3 pole, Quaternion handGoal, Hold hold, bool keepTwist, float dt)
    {
        if (!NaturalArmNow(body, rest, out var shoulder, out var parent, out var upperNow, out var upperOffset, out var foreOffset)) return false;
        var posed = NaturalArm.Pose(rest, side, parent, shoulder, dir, d, upperLength, foreLength, pole, handGoal, hold.HasNaturalTwist ? hold.NaturalTwist : null,
            upperOffset, foreOffset, hold.NaturalRoll, hold.NaturalAngles, 720 * dt);
        if (keepTwist)
        {
            hold.NaturalTwist = posed.Twist;
            hold.HasNaturalTwist = true;
            hold.NaturalRoll = posed.ForeRoll;
            hold.NaturalAngles = posed.HandAngles;
            // "The top" and "Underneath": turned toward it only as far as the wrist bends easily. Slowly: a stroke bends
            // it more at one end than the other, and followed quickly the hand slid round the shaft with every stroke.
            if (hold.GripFrom is 1 or 2)
            {
                float bend = MathF.Abs(posed.HandAngles.Y), sideways = MathF.Abs(posed.HandAngles.Z);
                if (posed.WristExcess > 1 || bend > WristEasyBend || sideways > WristEasySide) hold.GripTopRoom = MathF.Max(0, hold.GripTopRoom - 20 * dt);
                else if (bend < WristEasyBend - 6 && sideways < WristEasySide - 6) hold.GripTopRoom = MathF.Min(180, hold.GripTopRoom + 10 * dt);
            }
        }
        Turn(body, rest.UpperBone, shoulder, Quaternion.Normalize(posed.Upper * Quaternion.Inverse(upperNow)));
        if (!body.Read(rest.ForeBone, out var elbowNow, out var foreNow)) return false;
        Turn(body, rest.ForeBone, elbowNow, Quaternion.Normalize(posed.Fore * Quaternion.Inverse(foreNow)));
        // The hand and fingers: the skeleton's rest (none of the animation's), then turned as far as the wrist goes.
        ResetToReference(body, rest.HandBone);
        if (body.Read(rest.HandBone, out var wristNow, out var handNow))
            Turn(body, rest.HandBone, wristNow, Quaternion.Normalize(posed.Hand * Quaternion.Inverse(handNow)));
        // The wrist's helper half the hand's twist about the forearm, the elbow's halfway between the upper arm and the forearm.
        var foreInverse = Quaternion.Inverse(posed.Fore);
        if (rest.WristHelperBone >= 0 && body.Read(rest.WristHelperBone, out var wristHelperAt, out var wristHelperNow))
        {
            var want = posed.Fore * NaturalArm.WristHelper(rest, foreInverse * posed.Hand);
            Turn(body, rest.WristHelperBone, wristHelperAt, Quaternion.Normalize(want * Quaternion.Inverse(wristHelperNow)));
        }
        if (rest.ElbowHelperBone >= 0 && body.Read(rest.ElbowHelperBone, out var elbowHelperAt, out var elbowHelperNow))
        {
            var want = posed.Fore * NaturalArm.ElbowHelper(rest, Quaternion.Inverse(posed.Upper) * posed.Fore);
            Turn(body, rest.ElbowHelperBone, elbowHelperAt, Quaternion.Normalize(want * Quaternion.Inverse(elbowHelperNow)));
        }
        return true;
    }

    /// A bone and everything under it back in the skeleton's own rest turns, hanging off its parent as it is now, so the
    /// hand and fingers ignore whatever the animation does with them. Only the turns: each bone's place against its parent
    /// (its length) and its size stay as they are.
    private void ResetToReference(Body body, int root)
    {
        var pose = body.Pose;
        var parents = pose->Skeleton->ParentIndices;
        var reference = pose->Skeleton->ReferencePose;
        var tree = body.Subtree(root);
        // Each bone against its parent as they are now, read all before any is moved.
        var kept = new Dictionary<int, (Vector3 At, Vector3 Scale)>(tree.Length);
        foreach (var index in tree)
        {
            if (index >= parents.Length || index >= reference.Length) continue;
            int parentIndex = parents[index];
            if (parentIndex < 0) continue;
            var parent = Bones.At(pose, parentIndex);
            var bone = Bones.At(pose, index);
            if (parent == null || bone == null) continue;
            var parentScale = Vector3.Max(Bones.Scale(*parent), new Vector3(1e-4f));
            var at = Vector3.Transform(Bones.Translation(*bone) - Bones.Translation(*parent), Quaternion.Inverse(Bones.Rotation(*parent))) / parentScale;
            kept[index] = (at, Bones.Scale(*bone) / parentScale);
        }
        foreach (var index in tree)
        {
            if (!kept.TryGetValue(index, out var own)) continue;
            var parent = Bones.At(pose, parents[index]);
            var bone = Bones.At(pose, index);
            if (parent == null || bone == null) continue;
            var parentTurn = Bones.Rotation(*parent);
            var parentScale = Bones.Scale(*parent);
            var at = Bones.Translation(*parent) + Vector3.Transform(own.At * parentScale, parentTurn);
            var turn = Quaternion.Normalize(parentTurn * Bones.Rotation(reference[index]));
            var scale = parentScale * own.Scale;
            if (!float.IsFinite(at.X) || !float.IsFinite(scale.X) || !float.IsFinite(turn.W)) continue;
            *bone = Bones.Make(at, turn, scale);
            touched.Add(index);
        }
    }

    // ---------------------------------------------------------------- the grip's fingers

    /// The fingers like the grip: each joint aimed the way it pointed in S&amp;G's example, the thumb exactly as in it (its
    /// roll too, which no aiming gets right), then each finger curled as one until it just touches the shaft.
    private void GripFingersPose(Body body, int side, Hold hold, float dt)
    {
        if (!HandFrame(body, side, out var f, out var n, out var sAxis)) return;
        var s = BodyIk.SideName[side];
        var mirror = side == 0 ? -1f : 1f;
        foreach (var (joint, next, way) in GripJoints)
        {
            var index = body.Index($"{joint}_{s}");
            if (!body.Read(index, out var at, out _) || !body.Read($"{next}_{s}", out var nextAt, out _)) continue;
            Turn(body, index, at, Bones.FromTo(nextAt - at, Vector3.Normalize(f * way.X + n * way.Y + sAxis * way.Z * mirror)));
        }
        ExactThumb(body, side, side == 1 ? ThumbPenisRight : ThumbPenisLeft);
        if (tubeOn && arm.WrapFingers) WrapFingers(body, side, hold, dt);
    }

    /// A resting hand's fingers: nearly open, curled a little the way a grip curls them, the thumb as it lies.
    private void RestFingers(Body body, int side, float cup = 0f)
    {
        if (!HandFrame(body, side, out var f, out var n, out var sAxis)) return;
        var s = BodyIk.SideName[side];
        var mirror = side == 0 ? -1f : 1f;
        foreach (var (joint, next, way) in GripJoints)
        {
            var index = body.Index($"{joint}_{s}");
            if (!body.Read(index, out var at, out _) || !body.Read($"{next}_{s}", out var nextAt, out _)) continue;
            var open = Bones.SafeNormal(nextAt - at, f);
            var gripped = Vector3.Normalize(f * way.X + n * way.Y + sAxis * way.Z * mirror);
            Turn(body, index, at, Bones.FromTo(nextAt - at, Bones.SafeNormal(Vector3.Lerp(open, gripped, MathF.Max(0.22f, cup)), open)));
        }
    }

    /// The thumb's two joints exactly as in an example pose, against the hand as it is now.
    private void ExactThumb(Body body, int side, Quaternion[] example)
    {
        var s = BodyIk.SideName[side];
        var hand = body.Index($"j_te_{s}");
        if (!body.Read(hand, out _, out var handNow) || !Bones.ReferenceModelTurn(body.Pose, hand, out var handRest)) return;
        var carry = handNow * Quaternion.Inverse(handRest);
        string[] joints = [$"j_oya_a_{s}", $"j_oya_b_{s}"];
        for (var j = 0; j < joints.Length; j++)
        {
            var bone = body.Index(joints[j]);
            if (!body.Read(bone, out var at, out var turnNow) || !Bones.ReferenceModelTurn(body.Pose, bone, out var boneRest)) continue;
            var wanted = Quaternion.Normalize(carry * example[j] * boneRest);
            Turn(body, bone, at, Quaternion.Normalize(wanted * Quaternion.Inverse(turnNow)));
        }
    }

    /// Whether anyone can see the fingers touch: the camera near the hand, and the hand on the screen.
    private static bool FingersSeen(Body body, int side)
    {
        if (!body.Read($"j_te_{BodyIk.SideName[side]}", out var wrist, out _)) return true;
        var world = body.ToWorld(wrist);
        if (DpsState.CameraPosition(out var camera) && Vector3.Distance(camera, world) > FingerDetailDistance * MathF.Max(body.Size, 0.5f)) return false;
        return Plugin.GameGui.WorldToScreen(world, out _);
    }

    private static float TipCurl(float t) => t >= 0 ? t : t * 0.25f;

    /// The curls tried for one digit and how far off the shaft each leaves it (13: WrapFingers' samples + 1).
    private readonly float[] wrapTries = new float[13], wrapGaps = new float[13];

    /// Curls each finger (knuckle and middle joint together, like a real finger closing) until its skin, or its bones if
    /// the hand's skin isn't known, just touches the shaft, then eases there.
    private void WrapFingers(Body body, int side, Hold hold, float dt)
    {
        if (!HandFrame(body, side, out var f, out var n, out _)) return;
        // Turning round it takes the fingers toward the palm side.
        var hinge = Bones.SafeNormal(Vector3.Cross(f, n), Vector3.UnitX);
        var s = BodyIk.SideName[side];
        var useSkin = skin.Has(body.Actor, side);
        // The camera far from the hand, or the hand off screen: nobody can see the fingers touch, each keeps its last curl.
        var seen = FingersSeen(body, side);
        var points = new List<Vector3>();
        var onB = new List<bool>();
        // The four fingers, then the thumb (it bends across the palm: round its own line, toward the palm side).
        for (var i = 0; i <= Fingers.Length; i++)
        {
            var thumb = i == Fingers.Length;
            var digit = thumb ? "oya" : Fingers[i];
            int a = body.Index($"j_{digit}_a_{s}"), b = body.Index($"j_{digit}_b_{s}");
            if (!body.Read(a, out var pivotA, out _) || !body.Read(b, out var pivotB, out _)) continue;
            var digitHinge = hinge;
            // The middle or tip joint's hinge, as the digit is now, before its own curl.
            var tipHinge = hinge;
            float bendA = thumb ? ThumbBaseBend : CurlA, bendB = thumb ? 0 : CurlB;
            if (thumb)
            {
                var thumbDir = Bones.SafeNormal(pivotB - pivotA, f);
                var liftAxis = Bones.SafeNormal(Vector3.Cross(thumbDir, n), hinge);
                digitHinge = liftAxis;
                // The tip joint: a plain hinge fixed to the thumb (it only bends toward its pad, never sideways), its axis
                // measured from the example poses, against the thumb's line and the palm's facing.
                var towardPalm = Bones.SafeNormal(n - thumbDir * Vector3.Dot(n, thumbDir), liftAxis);
                var across = Vector3.Cross(thumbDir, towardPalm);
                tipHinge = Bones.SafeNormal(-(towardPalm * ThumbTipHinge.X + across * ThumbTipHinge.Y * (side == 0 ? 1 : -1)), digitHinge);
                // Curling it must take the tip toward the palm side, never back toward the nail.
                var tipDir = thumbDir;
                if (body.Read($"iv_oya_c_{s}", out var tipTo, out _)) tipDir = Bones.SafeNormal(tipTo - pivotB, thumbDir);
                var bent = Vector3.Transform(tipDir, Quaternion.CreateFromAxisAngle(tipHinge, 0.3f));
                if (Vector3.Dot(bent - tipDir, n) < 0) tipHinge = -tipHinge;
                // The grip made for the arm: the thumb closes straight onto the shaft, round the line that takes it there,
                // and far enough to, whatever its thickness.
                var nearTip = pivotB + (pivotB - pivotA) * 0.9f;
                var off = nearTip - tubeAt;
                var toAxis = -(off - tubeDir * Vector3.Dot(off, tubeDir));
                var ontoShaft = Vector3.Cross(thumbDir, toAxis);
                if (ontoShaft.LengthSquared() > 1e-10f) digitHinge = Vector3.Normalize(ontoShaft);
                bendA = ThumbOntoShaftBend;
            }
            // The finger's points: its skin (a few dozen), else its joints and an estimated tip.
            points.Clear();
            onB.Clear();
            var subB = body.Subtree(b);
            var thickness = SkinTouch;
            // Where it touches is worked out every other frame, the two hands taking turns; the finger eases there every
            // frame regardless.
            var fresh = seen && (float.IsNaN(hold.CurlGoal[i]) || (number + side) % 2 == 0);
            if (useSkin && fresh)
            {
                singleBone.Clear();
                foreach (var k in body.Subtree(a)) singleBone.Add(k);
                skin.On(body, side, singleBone, handPoints, fingerSkinBones);
                var setB = new HashSet<int>(subB);
                var step = Math.Max(1, handPoints.Count / 16);
                for (var k = 0; k < handPoints.Count; k += step)
                {
                    points.Add(handPoints[k]);
                    onB.Add(setB.Contains(fingerSkinBones[k]));
                }
            }
            if (points.Count == 0 && fresh)
            {
                thickness = fingerThickness;
                var end = !thumb && body.Read($"iv_{digit}_c_{s}", out var cAt, out _) ? cAt : pivotB + (pivotB - pivotA) * 0.8f;
                points.Add(pivotB);
                onB.Add(true);
                points.Add(end);
                onB.Add(true);
                points.Add(end + Bones.SafeNormal(end - pivotB, f) * Vector3.Distance(pivotB, end) * 0.9f);
                onB.Add(true);
            }
            float target;
            if (!fresh) target = float.IsNaN(hold.CurlGoal[i]) ? 0 : hold.CurlGoal[i];
            else
            {
                // Only the part of the digit that curling moves counts: the skin right at its knuckle sits where the palm
                // is whatever the curl; counting it, every curl looks "in" and the finger flew wide open.
                var digitLength = 0f;
                foreach (var q in points) digitLength = MathF.Max(digitLength, Vector3.Distance(q, pivotA));
                for (var k = points.Count - 1; k >= 0 && points.Count > 2; k--)
                    if (Vector3.Distance(points[k], pivotA) < digitLength * 0.35f)
                    {
                        points.RemoveAt(k);
                        onB.RemoveAt(k);
                    }
                var drawn = fingerDelta;
                // How far the digit is off the shaft (its nearest point; negative: in it) at a curl.
                float Closest(float t)
                {
                    var ra = Quaternion.CreateFromAxisAngle(digitHinge, t * bendA * MathF.PI / 180);
                    var rb = Quaternion.CreateFromAxisAngle(Bones.SafeNormal(Vector3.Transform(tipHinge, ra), tipHinge), TipCurl(t) * bendB * MathF.PI / 180);
                    var pivotBNow = pivotA + Vector3.Transform(pivotB - pivotA, ra);
                    var closest = float.MaxValue;
                    for (var k = 0; k < points.Count; k++)
                    {
                        var q = pivotA + Vector3.Transform(points[k] - pivotA, ra);
                        if (onB[k]) q = pivotBNow + Vector3.Transform(q - pivotBNow, rb);
                        // Where that point of the finger is drawn.
                        q = Vector3.Transform(q, drawn);
                        closest = MathF.Min(closest, TubeDistance(q) - tubeRadius - thickness);
                    }
                    return closest;
                }
                // Onto the shaft: the curl where it just touches. Where it is now (no extra curl) is out of it: curl in
                // toward the palm until it touches; in it: open until it's out. Never the other way.
                const int samples = 12;
                Span<float> tries = wrapTries;
                Span<float> gaps = wrapGaps;
                for (var k = 0; k <= samples; k++)
                {
                    tries[k] = CurlMin + (CurlMax - CurlMin) * k / samples;
                    gaps[k] = Closest(tries[k]);
                }
                var startAt = Math.Clamp((int)MathF.Round(samples * (0 - CurlMin) / (CurlMax - CurlMin)), 0, samples);
                target = tries[startAt];
                if (gaps[startAt] >= 0)
                {
                    var reachedSkin = false;
                    for (var k = startAt; k < samples; k++)
                    {
                        if (gaps[k + 1] >= 0) continue;
                        float clear = tries[k], blocked = tries[k + 1];
                        for (var r = 0; r < 6; r++)
                        {
                            var mid = (clear + blocked) / 2;
                            if (Closest(mid) >= 0) clear = mid;
                            else blocked = mid;
                        }
                        target = clear;
                        reachedSkin = true;
                        break;
                    }
                    if (!reachedSkin)
                    {
                        // Nothing within its bend: as close as it gets curling in.
                        var best = startAt;
                        for (var k = startAt + 1; k <= samples; k++)
                            if (gaps[k] < gaps[best]) best = k;
                        target = tries[best];
                    }
                }
                else
                {
                    var outAt = -1;
                    for (var k = startAt - 1; k >= 0; k--)
                        if (gaps[k] >= 0)
                        {
                            outAt = k;
                            break;
                        }
                    if (outAt >= 0)
                    {
                        float clear = tries[outAt], blocked = tries[outAt + 1];
                        for (var r = 0; r < 6; r++)
                        {
                            var mid = (clear + blocked) / 2;
                            if (Closest(mid) >= 0) clear = mid;
                            else blocked = mid;
                        }
                        target = clear;
                    }
                    else
                    {
                        // In even fully open: the least in, opening only as far as it helps (a mm or more each step).
                        var best = startAt;
                        for (var k = startAt - 1; k >= 0; k--)
                            if (gaps[k] > gaps[best] + 0.001f) best = k;
                        target = tries[best];
                    }
                }
                hold.CurlGoal[i] = target;
            }
            // Eased: opening (getting out of the skin) quicker than closing.
            var rate = target < hold.Curl[i] ? 22f : 10f;
            hold.Curl[i] += (target - hold.Curl[i]) * (1 - MathF.Exp(-dt * rate));
            var curl = hold.Curl[i];
            if (MathF.Abs(curl) < 1e-4f) continue;
            var baseTurn = Quaternion.CreateFromAxisAngle(digitHinge, curl * bendA * MathF.PI / 180);
            Turn(body, a, pivotA, baseTurn);
            if (body.Read(b, out var bNow, out _))
                Turn(body, b, bNow, Quaternion.CreateFromAxisAngle(Bones.SafeNormal(Vector3.Transform(tipHinge, baseTurn), tipHinge), TipCurl(curl) * bendB * MathF.PI / 180));
        }
    }

    // ---------------------------------------------------------------- the blend

    private static hkQsTransformf Mix(in hkQsTransformf a, in hkQsTransformf b, float t) =>
        Bones.Make(Vector3.Lerp(Bones.Translation(a), Bones.Translation(b), t), Quaternion.Slerp(Bones.Rotation(a), Bones.Rotation(b), t),
            Vector3.Lerp(Bones.Scale(a), Bones.Scale(b), t));

    /// Undoes Customize+'s turns on an arm (each bone's own, carried down the chain); its sizes and shifts stay. Each
    /// bone under <paramref name="root"/> is set so that, once Customize+ is applied on top, it's drawn turned just as
    /// posed. The hand as wanted (before this) comes back, to measure where it's drawn. False: not measured yet.
    internal static bool CancelAfterUs(Body body, int root, int handRoot, out Matrix4x4 wantedHand)
    {
        wantedHand = Matrix4x4.Identity;
        var local = body.LocalChange;
        var pose = body.Pose;
        if (local == null || root < 0) return false;
        var parents = pose->Skeleton->ParentIndices;
        var tree = body.Subtree(root);
        var wanted = new Dictionary<int, Matrix4x4>(tree.Length);
        foreach (var index in tree)
        {
            if (index >= local.Length || index >= parents.Length) return false;
            var bone = Bones.At(pose, index);
            if (bone == null) return false;
            wanted[index] = Bones.Matrix(*bone);
        }
        if (handRoot >= 0 && wanted.TryGetValue(handRoot, out var hand)) wantedHand = hand;
        // Customize+ works on the bones as they're left: its turns and shifts on a bone, carried down to its children; its
        // sizes on each bone itself. Measured per bone against its parent,
        //   drawn (against its parent as drawn) = (its change) x (ours against our parent)
        // and each bone should be drawn turned and placed just as posed against its posed parent, so it's set to
        //   (its change undone) x (as posed) x (posed parent undone) x (parent as set)
        // with its size left as posed (Customize+ then puts its own sizes on top).
        var written = new Dictionary<int, Matrix4x4>(tree.Length);
        var sets = new List<(int Index, Vector3 At, Quaternion Turn, Vector3 Scale)>(tree.Length);
        foreach (var index in tree)
        {
            int parent = parents[index];
            Matrix4x4 parentWanted, parentSet;
            if (wanted.TryGetValue(parent, out var pw))
            {
                parentWanted = Bones.Rigid(pw);
                if (!written.TryGetValue(parent, out parentSet)) return false;
            }
            else
            {
                var p = Bones.At(pose, parent);
                if (p == null) return false;
                parentSet = parentWanted = Bones.Matrix(Bones.Translation(*p), Quaternion.Normalize(Bones.Rotation(*p)), Vector3.One);
            }
            if (!Matrix4x4.Invert(local[index], out var undo) || !Matrix4x4.Invert(parentWanted, out var parentUndo)) return false;
            var set = undo * Bones.Rigid(wanted[index]) * parentUndo * parentSet;
            var turn = Bones.RigidTurn(set);
            var at = set.Translation;
            if (!float.IsFinite(at.X) || !float.IsFinite(turn.W)) return false;
            written[index] = Bones.Matrix(at, turn, Vector3.One);
            var w = wanted[index];
            sets.Add((index, at, turn, new Vector3(new Vector3(w.M11, w.M12, w.M13).Length(), new Vector3(w.M21, w.M22, w.M23).Length(),
                new Vector3(w.M31, w.M32, w.M33).Length())));
        }
        foreach (var (index, at, turn, scale) in sets)
        {
            var target = Bones.At(pose, index);
            if (target != null) *target = Bones.Make(at, turn, scale);
        }
        return true;
    }

    /// An arm (its bones parent first) blended between the animation's and ours, joint by joint: each bone's turn and offset
    /// against its parent blended, then carried down the blended parent. Bone by bone in model space every bone took its own
    /// straight line, and the arm coming back from a reach fell out of joint on the way.
    private void BlendArm(Body body, int[] tree, float w)
    {
        var pose = body.Pose;
        var parents = pose->Skeleton->ParentIndices;
        var ours = new Dictionary<int, hkQsTransformf>(tree.Length);
        foreach (var index in tree)
        {
            var bone = Bones.At(pose, index);
            if (bone != null) ours[index] = *bone;
        }
        var done = new Dictionary<int, hkQsTransformf>(tree.Length);
        static (Vector3 At, Quaternion Turn) Against(in hkQsTransformf p, in hkQsTransformf c)
        {
            var undo = Quaternion.Inverse(Quaternion.Normalize(Bones.Rotation(p)));
            return (Vector3.Transform(Bones.Translation(c) - Bones.Translation(p), undo), Quaternion.Normalize(undo * Bones.Rotation(c)));
        }
        foreach (var index in tree)
        {
            if (!ours.TryGetValue(index, out var to)) continue;
            var bone = Bones.At(pose, index);
            if (bone == null) continue;
            var from = blendFrom.TryGetValue(index, out var f) ? f : to;
            var parent = index < parents.Length ? parents[index] : -1;
            hkQsTransformf result;
            if (parent >= 0 && done.TryGetValue(parent, out var parentNow) && ours.TryGetValue(parent, out var parentOurs))
            {
                var parentFrom = blendFrom.TryGetValue(parent, out var pf) ? pf : parentOurs;
                // Its place and turn against its parent: in the animation's arm, and in ours.
                var (fromAt, fromTurn) = Against(parentFrom, from);
                var (toAt, toTurn) = Against(parentOurs, to);
                // Not ours: it just rides along.
                if (!touched.Contains(index))
                {
                    fromAt = toAt;
                    fromTurn = toTurn;
                }
                var parentTurn = Quaternion.Normalize(Bones.Rotation(parentNow));
                result = Bones.Make(Bones.Translation(parentNow) + Vector3.Transform(Vector3.Lerp(fromAt, toAt, w), parentTurn),
                    Quaternion.Normalize(parentTurn * Quaternion.Slerp(fromTurn, toTurn, w)), Vector3.Lerp(Bones.Scale(from), Bones.Scale(to), w));
            }
            else result = touched.Contains(index) ? Mix(from, to, w) : to;
            if (!float.IsFinite(result.Translation.X) || !float.IsFinite(result.Rotation.W)) result = Mix(from, to, w);
            *bone = result;
            done[index] = result;
        }
    }
}
