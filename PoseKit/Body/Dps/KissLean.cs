using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;
using PoseKit.Body.Reactions;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body.Dps;

/// <summary>What one lean is for, besides where it goes (S&amp;G hands these over in fields around its KissLean call).</summary>
public struct LeanAsk
{
    /// A lick: leant in a shape of its own, the knees spread and slid in.
    public bool Lick;
    /// No further on than the knees are down (a lick, a bob knelt down to).
    public bool Paced;
    /// Where the legs go by, when not the lips' spot (world).
    public Vector3? LegsAt;
    /// A bob: how far this moment of it takes the lips off its middle (world).
    public Vector3 BobStroke;
    /// A lick's nod: how far it moves the lips off the spot (world), how far the body rocks (degrees).
    public Vector3 Nod;
    public float Sway;
    /// Eased in again from nothing: the reach for the spot too.
    public bool Fresh;
    /// A kiss: the head rolled side to side and nodded on the spot (degrees; S&amp;G's tilt).
    public Vector2 Tilt;
    /// How much of what each joint may bend this lean may use; 0 is all of it (S&amp;G's amount).
    public float Amount;
    /// The legs may go up on tiptoes: the shorter of two, mouth to mouth.
    public bool Tiptoe;
}

/// <summary>
/// Slappy &amp; Grabby's kiss lean, as its oral and crouch use it: one body leant until its mouth is on a spot, the back,
/// the neck and the head each bent a share; the legs knelt or bent first when the spot is too low (<see cref="KissSolve"/>),
/// glided to and kept down after until the character walks off. Everything is written on the pipeline's body, which
/// restores frozen poses and carries the face and hair along, so S&amp;G's own bookkeeping for that isn't needed.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Kiss.cs and KissLegs.cs. Left out,
/// because nothing in PoseKit feeds them: lips picked by a click, and carrying (S&amp;G keeps a
/// hand that holds something in place while the body leans away).</remarks>
public sealed unsafe partial class KissLean
{
    private const float Deg = MathF.PI / 180f;

    private static readonly string[] Chain = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao"];
    private static readonly float[] Most = [32f, 32f, 32f, 40f, 36f];

    /// The lips' joints on the face's skeleton, whichever of these a face has: their middle is the mouth; none found:
    /// this far up and out from the head's joint (body unit).
    private static readonly string[] LipJoints =
        ["j_f_ulip_01_l", "j_f_ulip_01_r", "j_f_dlip_01_l", "j_f_dlip_01_r", "j_f_ulip_a", "j_f_dlip_a", "j_f_ulip_b", "j_f_dlip_b"];
    private const float MouthUp = 0.022f, MouthOut = 0.098f;

    /// How much of the bend a straight stroke needs the top of the back takes, at most how far either way (degrees), and
    /// how near all the way straight (m) it starts easing instead.
    private const float BobBendShare = 0.5f, BobBendMost = 12f, BobKnee = 0.04f;

    /// How long the back's reach takes to ease in, getting down to lick (s).
    private const float LickReachTime = 0.8f;

    /// <summary>How someone's legs are, kept from one use to the next: down on the knees they stay down after it, and the
    /// next takes them from there.</summary>
    public sealed class Stance
    {
        public KissLegs To;
        /// How far into it (0: as the game has the legs).
        public float W;
        /// Nothing asks for it any more, still down on the knees; and where they were then.
        public bool Held;
        public Vector3 At;
        public long AskedFrame = -100, DoneFrame = -1;
        // Where the legs are drawn: gliding after where they're wanted.
        public bool Shown;
        public float BowShown, YawShown, HingeShown, KneelShown;
        /// How far the hips were tipped forward this frame (radians); a lick's lean takes it off its own.
        public float HingeDone;
        /// How far a lick's reach has eased in (before smoothing), and the last frame it was.
        public float LickReach;
        public long LickReachFrame = -1;
        public Vector3 HaraShown, HaraTo, HaraToShown;
        /// How far the hips have still to go this frame.
        public Vector3 HipsToGo;
        /// The frame a lick began anew on these legs: where the hips go is taken as it is that frame and the next.
        public long LickPlanFrom = -10;
        public readonly Vector3[] KneeShown = new Vector3[2], AnkleShown = new Vector3[2], FootShown = new Vector3[2];
        /// Put right for how the legs are really drawn (Customize+ and the like after us): the body this much lower
        /// (model, m) as shown, eased; as measured squatting (kept once on the knees) and on the knees; frames waited,
        /// standing, to measure.
        public float CompShown, CompSquat, CompKneel;
        public int Waited;
        /// How far down these legs are as a level of the crouch wheel (<see cref="KissSolve.HandLevelOf"/>); 0 until
        /// half way into it.
        public float WheelLevel;

        /// How far down on the knees they are drawn, 0 to 1.
        public float Down => KneelShown * Bones.SmoothStep(Math.Clamp(W, 0f, 1f));
    }

    private readonly BodyCrouch crouch;
    private readonly Dictionary<nint, Stance> stances = [];
    private readonly Dictionary<nint, (Vector3 At, long Frame, long Moved)> moves = [];
    private readonly Dictionary<nint, int[]> lipBones = [];
    private readonly int[] joint = new int[5];
    private readonly float[] used = new float[5];
    private readonly Vector3[] legKnee = new Vector3[2], legAnkle = new Vector3[2], legFoot = new Vector3[2];
    private readonly Quaternion[] armsWere = new Quaternion[2];
    private readonly bool[] armsHad = new bool[2];
    private float armsHang = 1f, firstMost = 32f, amount = 1f;
    // This frame's legs as drawn against as left, for Place: measured at all, the knees' and the feet's, and how far down
    // the feet are drawn standing (per character, kept).
    private bool measured, standKnown;
    private float kneesHigher, feetHigher, standHigher;
    private readonly Dictionary<nint, float> standDrawn = [];

    /// How far down a character's legs are as a level of the crouch wheel, whatever put them there; 0 when they aren't.
    public float WheelLevelOf(nint actor) =>
        stances.TryGetValue(actor, out var stance) && stance.DoneFrame >= frame - 2 ? stance.WheelLevel : 0f;

    /// For the log: a crouch by hand as wanted against as drawn (S&amp;G's CrouchLog).
    public string Describe(Body body, float level, KissLegs legs)
    {
        var text = FormattableString.Invariant($"level {level:0.00} {(legs.Kneel ? "on the knees" : "squatting")} (drop {legs.Drop:0.000}), heels lift {(HeelsLift?.Invoke(body) ?? 0f) * 1000f:0} mm");
        if (stances.TryGetValue(body.Actor, out var st))
            text += FormattableString.Invariant($", put right for how it's drawn: down {st.CompShown * 1000f:0.0} mm (squat {st.CompSquat * 1000f:0.0}, knees {st.CompKneel * 1000f:0.0}; standing the feet are drawn {(standDrawn.TryGetValue(body.Actor, out var sd) ? sd * 1000f : float.NaN):0.0})");
        return text + (measured ? FormattableString.Invariant($" | last frame, drawn against left: feet {feetHigher * 1000f:0.0} mm, knees {kneesHigher * 1000f:0.0} mm") : " | as drawn: not measured yet");
    }

    /// A heels plugin's lift for the shoes (model, m), taken off a body on its knees; 0 when unknown.
    public Func<Body, float>? HeelsLift;

    /// Down by hand with the key held: kept down while moving.
    public Func<nint, bool>? HeldDown;
    private long frame;
    private float dt = 1f / 60;

    public KissLean(BodyCrouch crouch) => this.crouch = crouch;

    /// Whose legs a bob or lick has: the frame and how far into it. Hands that bring the legs to a grab leave those be.
    public readonly Dictionary<nint, (long Frame, float W)> OralLegs = [];

    /// Whether a character's hand (0 left, 1 right) is held somewhere: its arm isn't put back after the legs moved.
    public Func<nint, int, bool>? Holding;

    /// Why the last lean didn't happen (empty: it did).
    public string Miss { get; private set; } = "";

    public IReadOnlyDictionary<nint, Stance> Stances => stances;

    /// Every writer using this calls it first: once-a-frame rules and easing go by it.
    public void Begin(BodyFrame now)
    {
        frame = now.Number;
        dt = Math.Clamp(now.Dt, 0.001f, 0.1f);
    }

    // ---------------------------------------------------------------- the mouth

    private static int CountOf(Body body) => Math.Min(Math.Min(body.Pose->Skeleton->Bones.Length, body.Pose->ModelPose.Length),
        Math.Min(body.Pose->LocalPose.Length, body.Pose->Skeleton->ReferencePose.Length));

    private static void Turn(Body body, int index, Vector3 pivot, Quaternion turn)
    {
        if (float.IsFinite(turn.W) && float.IsFinite(turn.X)) Bones.RotateSubtree(body.Pose, body.Subtree(index), pivot, turn);
    }

    /// The lips against the head's joint, in the head's own turned axes: where the face's lip joints are as it's drawn.
    private Vector3 LipsOf(Body body, int head, Quaternion restHead, float unit)
    {
        var lips = new Vector3(0f, MouthUp, MouthOut) * unit;
        var face = FaceBones.Find(body);
        if (face == null) return lips;
        if (!lipBones.TryGetValue((nint)face->Skeleton, out var indices))
        {
            if (lipBones.Count > 64) lipBones.Clear();
            lipBones[(nint)face->Skeleton] = indices = Array.FindAll(Array.ConvertAll(LipJoints, name => FaceBones.Bone(face, name)), i => i >= 0);
        }
        var sum = Vector3.Zero;
        var found = 0;
        foreach (var index in indices)
            if (Bones.Read(face, index, out var lipAt, out _))
            {
                sum += lipAt;
                found++;
            }
        if (found == 0) return lips;
        // The face follows the head only once every writer is done, so it's read against the head the animation posed.
        var posed = body.AnimationOf(head);
        var local = Vector3.Transform(sum / found - Bones.Translation(posed), Quaternion.Inverse(Quaternion.Normalize(Bones.Rotation(posed) * Quaternion.Inverse(restHead))));
        // Only if it's where a mouth could be.
        return float.IsFinite(local.X) && local.Z > 0.03f * unit && local.Length() < 0.25f * unit ? local + new Vector3(0f, 0f, 0.004f * unit) : lips;
    }

    /// The lips against the head, eased (S&amp;G's KissLipsSteady): they're read off the face, which can still have some of
    /// what the mouth and the face did to it last frame on it. As read, they went back and forth with that each frame, and
    /// the head with them, bobbing on a shaft. Read once a frame; a jump (another face) is taken at once.
    private Vector3 LipsSteady(Body body, Vector3 read, float unit)
    {
        var had = lipsSteady.TryGetValue(body.Actor, out var was);
        if (had && was.Frame == frame) return was.Local;
        var local = had && frame - was.Frame <= 5 && Vector3.Distance(was.Local, read) < 0.1f * unit
            ? was.Local + (read - was.Local) * MathF.Min(1f, dt / LipsEase) : read;
        if (lipsSteady.Count > 64) lipsSteady.Clear();
        lipsSteady[body.Actor] = (frame, local);
        return local;
    }

    /// Seconds to make up most of a change of the lips' read spot.
    private const float LipsEase = 0.25f;
    private readonly Dictionary<nint, (long Frame, Vector3 Local)> lipsSteady = [];

    /// Where the lips are as the head is now, and which way the face looks (model).
    private static bool Mouth(Body body, int head, Quaternion restHead, Vector3 lips, out Vector3 at, out Vector3 looks)
    {
        at = looks = default;
        if (!body.Read(head, out var headAt, out var headTurn)) return false;
        var turned = Quaternion.Normalize(headTurn * Quaternion.Inverse(restHead));
        at = headAt + Vector3.Transform(lips, turned);
        looks = Vector3.Transform(Vector3.UnitZ, turned);
        return float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z);
    }

    /// Where someone's mouth is as they stand right now (world; S&amp;G's KissMouthWorld).
    public bool MouthWorld(Body body, out Vector3 world)
    {
        world = default;
        var head = body.Index("j_kao");
        if (head < 0 || head >= CountOf(body)) return false;
        var unit = BodyCrouch.Unit(body);
        if (unit <= 0f || !Bones.ReferenceModelTurn(body.Pose, head, out var restHead)) return false;
        if (!Mouth(body, head, restHead, LipsOf(body, head, restHead, unit), out var mouth, out _)) return false;
        world = body.RootAt + Vector3.Transform(mouth * body.RootScale, body.RootTurn);
        return float.IsFinite(world.X) && float.IsFinite(world.Y) && float.IsFinite(world.Z);
    }

    // ---------------------------------------------------------------- the lean

    /// One pass up the back to the head: each joint turned a share of what would put the lips on the spot, as far as it
    /// still has room to bend.
    private void Reach(Body body, int head, Quaternion restHead, Vector3 lips, Vector3 aim, float w, int joints, float share, float extra, float[]? most = null)
    {
        for (var j = 0; j < joints; j++)
        {
            if (!body.Read(joint[j], out var pivot, out _) || !Mouth(body, head, restHead, lips, out var mouth, out _)) return;
            Vector3 a = mouth - pivot, b = aim - pivot;
            if (a.LengthSquared() < 1e-8f || b.LengthSquared() < 1e-8f) continue;
            var angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f));
            var room = ((most != null ? most[j] : j == 0 ? firstMost : Most[j]) + extra) * amount * w * Deg - used[j];
            var step = MathF.Min(angle * share, room);
            if (!(step > 0.0005f) || !float.IsFinite(angle) || angle < 1e-5f) continue;
            var turn = Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(a, b), step / angle);
            if (!float.IsFinite(turn.W) || !float.IsFinite(turn.X)) continue;
            Turn(body, joint[j], pivot, turn);
            used[j] += step;
        }
    }

    /// A bob's stroke, after the lips are on its middle: the body rocked from the bottom of the back and the top of the
    /// back bent a little with it until the lips have moved <paramref name="by"/> (model) in a straight line, the head
    /// turned back each time as it was: slid along the shaft, not nodded.
    private void BobRock(Body body, int head, Vector3 by)
    {
        if (by.LengthSquared() < 1e-8f) return;
        int bottom = joint[0], top = joint[2];
        if (!body.Read(bottom, out var low, out _) || !body.Read(top, out var high, out _) || !body.Read(head, out var headAt, out var headWas)) return;
        // The head is turned back after, so the lips go as its pivot does: it's the pivot that's moved.
        var target = headAt + by;
        if (!Left(body, out var left)) return;
        // Bent about the body's own left: forward and back only, the bend as an angle all the way round it (under 180
        // curled forward, over it arched back).
        var axis = -left;
        Vector3 down = low - high, up = headAt - high;
        down -= axis * Vector3.Dot(down, axis);
        up -= axis * Vector3.Dot(up, axis);
        float lower = down.Length(), upper = up.Length();
        if (lower < 1e-3f || upper < 1e-3f) return;
        var now = MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(down, up)), Vector3.Dot(down, up));
        if (now < 0f) now += 2f * MathF.PI;
        var toTarget = target - low;
        toTarget -= axis * Vector3.Dot(toTarget, axis);
        var toHead = headAt - low;
        toHead -= axis * Vector3.Dot(toHead, axis);
        // How far open the back is for a reach; near all the way straight, eased toward it and never quite.
        float longest = lower + upper, shortest = MathF.Abs(lower - upper), knee = MathF.Min(BobKnee, 0.25f * longest);
        float OpenFor(float reach)
        {
            if (reach > longest - knee) reach = longest - knee * MathF.Exp(-(reach - (longest - knee)) / knee);
            reach = MathF.Max(reach, shortest);
            return MathF.Acos(Math.Clamp((lower * lower + upper * upper - reach * reach) / (2f * lower * upper), -1f, 1f));
        }
        var want = OpenFor(toTarget.Length()) - OpenFor(toHead.Length());
        if (now > MathF.PI) want = -want;
        // Only a share of it: what's left, the shaft bends to.
        var change = Math.Clamp(want * BobBendShare, -BobBendMost * Deg, BobBendMost * Deg);
        if (MathF.Abs(change) > 1e-5f && float.IsFinite(change)) Turn(body, top, high, Quaternion.CreateFromAxisAngle(axis, change));
        if (!body.Read(head, out headAt, out _)) return;
        Vector3 from = headAt - low, to = target - low;
        if (from.LengthSquared() > 1e-6f && to.LengthSquared() > 1e-6f) Turn(body, bottom, low, Bones.FromTo(from, to));
        if (!body.Read(head, out headAt, out var headNow)) return;
        Turn(body, head, headAt, Quaternion.Normalize(headWas * Quaternion.Inverse(headNow)));
    }

    /// The body's own left, hip to hip (model).
    private static bool Left(Body body, out Vector3 left)
    {
        left = Vector3.UnitX;
        if (!body.Read("j_asi_a_l", out var hipLeft, out _) || !body.Read("j_asi_a_r", out var hipRight, out _)) return false;
        left = Bones.SafeNormal(hipLeft - hipRight, Vector3.UnitX);
        return true;
    }

    /// How far a turn is pitched about an axis (radians, the twist part of it).
    private static float PitchAbout(Quaternion q, Vector3 axis)
    {
        if (q.W < 0f) q = Quaternion.Negate(q);
        return 2f * MathF.Atan2(q.X * axis.X + q.Y * axis.Y + q.Z * axis.Z, q.W);
    }

    /// A lick's lean: the body put in the lick's shape (the back bowed forward, the neck and head bent back), then the
    /// back alone, a little either way of that, puts the lips on the spot; last the lick itself, the neck and head nodded
    /// so the lips slide by <paramref name="nod"/> (model) along the skin, the body rocked a little under it.
    /// <paramref name="reach"/>: how far the back's reach has eased in (none until they're nearly down on their knees).
    private void LickLean(Body body, int head, Quaternion restHead, Vector3 lips, Vector3 aim, float w, Vector3 nod, float sway, float reach)
    {
        if (!Left(body, out var left)) return;
        // The shape: each joint pitched to it against its rest under its parent as that is now; its roll and turn left as
        // they are. The hips' share less what the legs' hinge has tipped them already.
        var hinged = stances.TryGetValue(body.Actor, out var down) && down.DoneFrame == frame ? down.HingeDone / Deg : 0f;
        var parents = body.Pose->Skeleton->ParentIndices;
        var reference = body.Pose->Skeleton->ReferencePose;
        for (var j = 0; j < Chain.Length; j++)
        {
            var index = joint[j];
            if (index < 0 || index >= parents.Length || index >= reference.Length || parents[index] < 0) continue;
            if (!body.Read(index, out var pivot, out var jointTurn) || !body.Read(parents[index], out _, out var parentTurn)) continue;
            var off = Quaternion.Normalize(jointTurn * Quaternion.Inverse(Bones.Rotation(reference[index])) * Quaternion.Inverse(parentTurn));
            var now = PitchAbout(off, left) / Deg;
            if (!float.IsFinite(now)) now = 0f;
            var by = (KissSolve.SideLickShape(j) - now) * w;
            // The hinge counts toward a forward bow; never bent back past the animation's for it.
            if (j == 0 && by > 0f) by = MathF.Max(by - hinged, 0f);
            if (MathF.Abs(by) < 0.01f) continue;
            Turn(body, index, pivot, Quaternion.CreateFromAxisAngle(left, by * Deg));
        }
        // The lips onto the spot: the back alone, the bottom of it first, taken there by how far the reach has eased in.
        var to = Mouth(body, head, restHead, lips, out var shaped, out _) ? Vector3.Lerp(shaped, aim, Math.Clamp(reach, 0f, 1f)) : aim;
        for (var pass = 0; pass < 4; pass++) Reach(body, head, restHead, lips, to, w, 1, pass < 3 ? 0.5f : 1f, 0f, KissSolve.LickSlack);
        for (var pass = 0; pass < 3; pass++) Reach(body, head, restHead, lips, to, w, 3, pass < 2 ? 0.5f : 1f, 0f, KissSolve.LickSlack);
        // A little of the lick in the body: the bottom of the back tipped back toward the top of each lick, the rest half
        // that each the other way, so the chest is moved and not tipped.
        var rock = sway * w * Math.Clamp(reach, 0f, 1f);
        if (MathF.Abs(rock) > 0.001f)
            for (var j = 0; j < 3; j++)
                if (joint[j] >= 0 && body.Read(joint[j], out var rockAt, out _))
                    Turn(body, joint[j], rockAt, Quaternion.CreateFromAxisAngle(left, (j == 0 ? -rock : 0.5f * rock) * Deg));
        if (nod == Vector3.Zero || !body.Read(head, out _, out var headTurn) || !Mouth(body, head, restHead, lips, out var start, out _)) return;
        var axis = Bones.SafeNormal(Vector3.Transform(Vector3.UnitX, Quaternion.Normalize(headTurn * Quaternion.Inverse(restHead))), Vector3.UnitX);
        var wanted = nod * w;
        float neckDone = 0f, headDone = 0f;
        for (var pass = 0; pass < 2; pass++)
        {
            if (!body.Read(joint[3], out var neckAt, out _) || !body.Read(head, out var headAt, out _) || !Mouth(body, head, restHead, lips, out var mouth, out _)) return;
            if (!OralMath.NodTurns(Vector3.Cross(axis, mouth - neckAt), Vector3.Cross(axis, mouth - headAt), wanted - (mouth - start),
                    ref neckDone, ref headDone, out var neck, out var turnHead)) return;
            if (MathF.Abs(neck) > 1e-6f) Turn(body, joint[3], neckAt, Quaternion.CreateFromAxisAngle(axis, neck));
            if (MathF.Abs(turnHead) > 1e-6f && body.Read(head, out var headNow, out _)) Turn(body, head, headNow, Quaternion.CreateFromAxisAngle(axis, turnHead));
        }
    }

    /// Leans a body until its mouth is on a spot (world; <paramref name="worldFacing"/>: the way the skin there faces, zero
    /// when not known), as far as <paramref name="w"/> (0 to 1); <paramref name="legs"/>: the legs take part. False: out of
    /// reach or not posed, see <see cref="Miss"/>.
    public bool Lean(Body body, Vector3 worldSpot, Vector3 worldFacing, float w, bool legs, in LeanAsk ask)
    {
        var actor = body.Actor;
        if (BodyCrouch.Seated(actor)) legs = false; // Sat down: only the upper body leans to it.
        Miss = "";
        var toMine = Quaternion.Inverse(body.RootTurn);
        Vector3 Mine(Vector3 world) => Vector3.Transform(world - body.RootAt, toMine) / body.RootScale;
        var goal = Mine(worldSpot);
        var facing = worldFacing == Vector3.Zero ? Vector3.Zero : Vector3.Transform(worldFacing, toMine);
        if (!float.IsFinite(goal.X + goal.Y + goal.Z)) return Missed("the spot isn't finite");
        amount = ask.Amount > 0f ? Math.Clamp(ask.Amount, 0f, 1f) : 1f;
        for (var j = 0; j < Chain.Length; j++)
        {
            joint[j] = body.Index(Chain[j]);
            if (joint[j] < 0) return Missed("no " + Chain[j]);
            used[j] = 0f;
        }
        var head = joint[^1];
        var count = CountOf(body);
        if (count <= 0 || count > 4096 || head >= count) return Missed("bad bone count");
        var unit = BodyCrouch.Unit(body);
        if (unit <= 0f) return Missed("no body size");
        if (!Bones.ReferenceModelTurn(body.Pose, head, out var restHead)) return Missed("no rest pose");
        var lips = LipsSteady(body, LipsOf(body, head, restHead, unit), unit);

        // The arms as they were held before any of it: turned back to that after, not swung along with the back.
        int armLeft = body.Index("j_ude_a_l"), armRight = body.Index("j_ude_a_r");
        var hasLeft = body.Read(armLeft, out _, out var armLeftWas);
        var hasRight = body.Read(armRight, out _, out var armRightWas);

        firstMost = Most[0];
        var onLegs = false;
        var leanHang = 1f;
        var lickReach = 1f;
        var hipsToGo = Vector3.Zero;
        // Down by hand: those legs, whatever the spot.
        var byHand = crouch.LevelOf(actor);
        if (legs || byHand > 0.001f)
        {
            onLegs = Legs(body, unit, lips, ask.LegsAt is { } legsAt ? Mine(legsAt) : goal, facing, w, true,
                byHand > 0.001f ? KissSolve.CrouchLegs(byHand) : null, lick: ask.Lick, tiptoe: ask.Tiptoe);
            leanHang = armsHang;
            armsHang = 1f;
            stances.TryGetValue(actor, out var down);
            // Down on the knees the bottom of the back may bend further, that much more as they get down.
            if (down != null) firstMost = Most[0] + 13f * down.Down;
            if ((ask.Lick || ask.Paced) && down != null && down.To.Kneel)
            {
                // No further on than the knees are down; a lick's reach none of it till 70% of the way.
                var gotDown = down.Down;
                w = MathF.Min(w, gotDown);
                if (ask.Lick) lickReach = Math.Clamp((gotDown - 0.7f) / 0.3f, 0f, 1f);
            }
            if (ask.Lick && down != null)
            {
                // Never more of the reach than it's had time to ease into: not lunged as the knees land.
                if (ask.Fresh)
                {
                    if (down.DoneFrame == frame)
                    {
                        down.HipsToGo += down.HaraTo - down.HaraToShown;
                        down.HaraToShown = down.HaraTo;
                    }
                    down.LickPlanFrom = frame;
                }
                var had = down.LickReachFrame >= 0 && !ask.Fresh ? down.LickReach : 0f;
                if (down.LickReachFrame != frame)
                {
                    lickReach = MathF.Min(lickReach, had + dt / LickReachTime);
                    down.LickReach = lickReach;
                    down.LickReachFrame = frame;
                }
                else lickReach = MathF.Min(lickReach, had);
                lickReach = Bones.SmoothStep(lickReach);
                // Reached for from where the hips will be once they're down.
                if (down.DoneFrame == frame) hipsToGo = down.HipsToGo;
            }
            else if (ask.Paced && down != null && down.DoneFrame == frame) hipsToGo = down.HipsToGo;
        }
        if (!Mouth(body, head, restHead, lips, out var from, out _)) return Missed("no mouth");
        // Too far to lean to: left alone, unless the legs were worked out to reach.
        if (!onLegs && Vector3.Distance(from, goal) > 0.75f * unit)
            return Missed($"too far: {Vector3.Distance(from, goal) / unit:0.00} of a body away (0.75 at most)");
        var aim = Vector3.Lerp(from, goal - hipsToGo - facing * (0.003f * unit), w);

        if (ask.Lick) LickLean(body, head, restHead, lips, aim, w, Vector3.Transform(ask.Nod, toMine) / body.RootScale, ask.Sway, lickReach);
        else
        {
            for (var pass = 0; pass < 4; pass++) Reach(body, head, restHead, lips, aim, w, Chain.Length, pass < 3 ? 0.4f : 1f, 0f);
            // The head turned so the mouth faces the skin, never by more than 35 degrees; then the back and the neck take
            // the lips back onto the spot.
            if (facing != Vector3.Zero && Mouth(body, head, restHead, lips, out _, out var looks) && body.Read(head, out var headPivot, out _))
            {
                var onto = -Vector3.Normalize(facing);
                var angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(looks), onto), -1f, 1f));
                var turn = angle > 0.02f && float.IsFinite(angle)
                    ? Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(looks, onto), w * MathF.Min(1f, 35f * Deg / angle))
                    : Quaternion.Identity;
                // The kissing itself: the head rolled side to side (and turned a little with it), nodded up and down, on
                // the spot: the lips are put back on it after.
                if (ask.Tilt != Vector2.Zero)
                {
                    var forward = Bones.SafeNormal(Vector3.Transform(looks, turn), Vector3.UnitZ);
                    var right = Bones.SafeNormal(Vector3.Cross(Vector3.UnitY, forward), Vector3.UnitX);
                    var about = Quaternion.CreateFromAxisAngle(forward, ask.Tilt.X * w * Deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, ask.Tilt.X * 0.35f * w * Deg) *
                        Quaternion.CreateFromAxisAngle(right, ask.Tilt.Y * w * Deg);
                    turn = Quaternion.Normalize(about * turn);
                }
                if (turn != Quaternion.Identity && float.IsFinite(turn.W) && float.IsFinite(turn.X))
                {
                    Turn(body, head, headPivot, turn);
                    for (var pass = 0; pass < 3; pass++) Reach(body, head, restHead, lips, aim, w, Chain.Length - 1, pass < 2 ? 0.5f : 1f, 10f);
                }
            }
            // A bob: all of the above for the middle of it, then the body rocked for where it is now.
            if (ask.BobStroke != Vector3.Zero) BobRock(body, head, Vector3.Transform(ask.BobStroke, toMine) / body.RootScale * w);
        }

        if (hasLeft) ArmBack(body, armLeft, armLeftWas, leanHang);
        if (hasRight) ArmBack(body, armRight, armRightWas, leanHang);
        return true;
    }

    private bool Missed(string why)
    {
        Miss = why;
        return false;
    }

    private static void ArmBack(Body body, int arm, Quaternion was, float hang)
    {
        if (!body.Read(arm, out var at, out var now)) return;
        Turn(body, arm, at, Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(was * Quaternion.Inverse(now)), hang));
    }

    // ---------------------------------------------------------------- the legs

    private static Vector2 Flat(Body body, float unit, int index)
    {
        var at = Bones.Translation(Bones.ReferenceModel(body.Pose, index));
        return new Vector2(at.Z, at.Y) / unit;
    }

    /// The arms as they hang, noted before the legs tip the body under them, for <see cref="ArmsPutBack"/>.
    public void ArmsNote(Body body)
    {
        for (var side = 0; side < 2; side++)
            armsHad[side] = body.Read("j_ude_a_" + BodyIk.SideName[side], out _, out armsWere[side]);
    }

    /// The arms turned back to how they hung, less so when folded forward (they'd be through the floor); a hand held
    /// somewhere (<see cref="Holding"/>) is left be.
    public void ArmsPutBack(Body body)
    {
        for (var side = 0; side < 2; side++)
        {
            if (!armsHad[side] || Holding?.Invoke(body.Actor, side) == true) continue;
            var upper = body.Index("j_ude_a_" + BodyIk.SideName[side]);
            if (!body.Read(upper, out var at, out var now)) continue;
            var back = Quaternion.Normalize(armsWere[side] * Quaternion.Inverse(now));
            if (armsHang < 0.999f) back = Quaternion.Slerp(Quaternion.Identity, back.W < 0 ? Quaternion.Negate(back) : back, MathF.Max(armsHang, 0f));
            if (MathF.Abs(back.W) < 0.999999f) Turn(body, upper, at, back);
        }
        armsHang = 1f;
    }

    /// <summary>
    /// The legs put where a spot (model space) wants them: the body turned to it and lowered, or down on the knees, eased
    /// from how they were; once a frame per character. S&amp;G's KissLegsApply.
    /// </summary>
    /// <param name="unit"><see cref="BodyCrouch.Unit"/>.</param>
    /// <param name="lips">The lips against the head's joint; not used with <paramref name="armsWithin"/> or <paramref name="manual"/>.</param>
    /// <param name="goal">The spot; NaN to carry the legs on as they are (asked early in the frame for the arms' sake).</param>
    /// <param name="facing">The way the skin there faces, or zero.</param>
    /// <param name="w">How far into it, for the hips' tip.</param>
    /// <param name="asking">False: nothing asks for them, held as they were left (down on the knees until they walk).</param>
    /// <param name="manual">Just these legs, nothing worked out (a crouch).</param>
    /// <param name="armsWithin">Over 0, for a hand: the shoulder brought within this far (model) of the spot.</param>
    /// <returns>False: out of reach whatever they do, and nothing of the legs to keep up (nothing touched).</returns>
    public bool Legs(Body body, float unit, Vector3 lips, Vector3 goal, Vector3 facing, float w, bool asking, KissLegs? manual = null,
        float armsWithin = 0f, bool lick = false, bool tiptoe = false)
    {
        var actor = body.Actor;
        stances.TryGetValue(actor, out var stance);
        if (!asking && stance == null) return false;
        // Walking: no crouching, no kneeling; they get up as they go. By where the game has them, as a draw offset isn't
        // walking.
        {
            var rootNow = (Vector3)((GameObject*)actor)->Position;
            if (moves.Count > 64) moves.Clear();
            moves.TryGetValue(actor, out var move);
            if (move.Frame == frame - 1 && Vector3.Distance(rootNow, move.At) > 0.004f) move.Moved = frame;
            if (move.Frame != frame)
            {
                move.At = rootNow;
                move.Frame = frame;
            }
            moves[actor] = move;
            // A mouth's own DPS (a bob knelt to, a lick) is never walked off: moved about while it's going, the knees eased
            // out and the lean snapped back once they were gone; too far off, the DPS lets go of it itself. Nor down by
            // hand with the key held (S&G 0.1.17xx).
            var oralHere = OralLegs.TryGetValue(actor, out var oralNow) && oralNow.Frame >= frame - 2;
            var heldHere = manual != null && HeldDown?.Invoke(actor) == true;
            if (move.Moved > 0 && move.Moved >= frame - 20 && !oralHere && !heldHere)
            {
                if (stance == null) return asking;
                asking = false;
                stance.Held = false;
                stance.AskedFrame = -100;
            }
        }
        int hara = body.Index("n_hara"), back1 = body.Index("j_sebo_b"), back2 = body.Index("j_sebo_c"), neck = body.Index("j_kubi"), head = body.Index("j_kao");
        Span<int> thigh = stackalloc int[2], knee = stackalloc int[2], ankle = stackalloc int[2], toe = stackalloc int[2];
        var count = CountOf(body);
        for (var side = 0; side < 2; side++)
        {
            var n = BodyIk.SideName[side];
            thigh[side] = body.Index("j_asi_a_" + n);
            knee[side] = body.Index("j_asi_b_" + n);
            ankle[side] = body.Index("j_asi_d_" + n);
            toe[side] = body.Index("j_asi_e_" + n);
            // No legs to move: the lean alone.
            if (thigh[side] < 0 || knee[side] < 0 || ankle[side] < 0 || toe[side] < 0 || thigh[side] >= count || knee[side] >= count || ankle[side] >= count || toe[side] >= count) return asking;
        }
        if (hara < 0 || back1 < 0 || back2 < 0 || neck < 0 || head < 0 || hara >= count) return asking;

        // The body at rest, side on, at size 1.
        var b = new KissSide { Hara = Flat(body, unit, hara), Hip = Flat(body, unit, thigh[0]), Knee = Flat(body, unit, knee[0]), Ankle = Flat(body, unit, ankle[0]) };
        Vector2 lower1 = Flat(body, unit, back1), lower2 = Flat(body, unit, back2), neckFlat = Flat(body, unit, neck);
        b.S0 = lower1 - b.Hara;
        b.S1 = lower2 - lower1;
        b.S2 = neckFlat - lower2;
        b.S3 = Flat(body, unit, head) - neckFlat;
        b.S4 = new Vector2(lips.Z, lips.Y) / unit;
        if (armsWithin > 0f)
        {
            var shoulder = body.Index("j_ude_a_l");
            if (shoulder < 0 || shoulder >= count) return asking;
            b.S2 = Flat(body, unit, shoulder) - lower2;
            b.S3 = b.S4 = Vector2.Zero;
        }
        b.Thigh = Vector2.Distance(b.Hip, b.Knee);
        b.Shin = Vector2.Distance(b.Knee, b.Ankle);
        b.Aside = MathF.Abs(Bones.Translation(Bones.ReferenceModel(body.Pose, thigh[0])).X) / unit;
        if (b.Thigh < 0.05f || b.Shin < 0.05f || !float.IsFinite(b.Thigh) || !float.IsFinite(b.Shin)) return asking;

        if (asking && float.IsNaN(goal.X) && manual == null)
        {
            if (stance == null) return false;
            stance.AskedFrame = frame;
            stance.Held = false;
        }
        else if (asking && manual is { } just)
        {
            if (stance == null) stances[actor] = stance = new Stance();
            stance.To = just;
            stance.AskedFrame = frame;
            stance.Held = false;
        }
        else if (asking)
        {
            // Which way the spot is (never turned further round than 70 degrees to it); worked out once for a spot, again
            // if it's moved a good way.
            var yawTo = new Vector2(goal.X, goal.Z).LengthSquared() > 0.0025f * unit * unit ? Math.Clamp(MathF.Atan2(goal.X, goal.Z), -1.22f, 1.22f) : 0f;
            var ahead = new Vector3(MathF.Sin(yawTo), 0f, MathF.Cos(yawTo));
            var target = new Vector2(Vector3.Dot(goal, ahead), goal.Y) / unit;
            if (stance == null || !stance.To.Ok || stance.AskedFrame < frame - 2 || Vector2.Distance(stance.To.Spot, target) > 0.06f)
            {
                var faces = new Vector2(Vector3.Dot(facing, ahead), facing.Y);
                faces = faces.LengthSquared() > 0.04f ? Vector2.Normalize(faces) : Vector2.Zero;
                var found = KissSolve.SideSolve(b, target, faces, MathF.Min(target.X - 0.02f, 0.6f), armsWithin / unit, tiptoe && armsWithin <= 0f, lick: lick && armsWithin <= 0f);
                found.Yaw = yawTo;
                if (!found.Ok || found.Miss > 0.25f)
                {
                    if (stance == null) return false;
                }
                else
                {
                    if (stance == null) stances[actor] = stance = new Stance();
                    stance.To = found;
                }
            }
            stance.AskedFrame = frame;
            stance.Held = false;
        }
        else
        {
            // Down on the knees, they stay down till they've walked off.
            if (stance!.AskedFrame >= frame - 1 && stance.To.Kneel && stance.W > 0.5f)
            {
                stance.Held = true;
                stance.At = body.RootAt;
            }
            else if (stance.Held && Vector3.Distance(body.RootAt, stance.At) > 0.05f) stance.Held = false;
        }
        if (stance.DoneFrame == frame) return true;
        stance.DoneFrame = frame;
        // Where the legs were drawn last frame against where we left them. Standing still, as the game has them: how far
        // off the feet are drawn so, which a squat keeps them at; not known yet, a few frames waited before anything moves.
        var wasUp = stance.W <= 0f;
        measured = body.DrawnHigher(ankle[0], out var a0) & body.DrawnHigher(ankle[1], out var a1) & body.DrawnHigher(knee[0], out var k0) & body.DrawnHigher(knee[1], out var k1);
        feetHigher = 0.5f * (a0 + a1);
        kneesHigher = 0.5f * (k0 + k1);
        standKnown = standDrawn.TryGetValue(actor, out standHigher);
        if (wasUp && measured && MathF.Abs(feetHigher) < 0.3f)
        {
            if (standDrawn.Count > 64) standDrawn.Clear();
            standDrawn[actor] = standHigher = feetHigher;
            standKnown = true;
        }
        if (wasUp && !standKnown && stance.Waited < 8 && (asking || stance.Held))
        {
            stance.Waited++;
            return true;
        }
        stance.W = Math.Clamp(stance.W + (asking || stance.Held || crouch.LevelOf(actor) > 0.001f ? dt : -dt) / (stance.To.Kneel ? 0.9f : 0.5f), 0f, 1f);
        if (stance.W <= 0f && !asking)
        {
            stances.Remove(actor);
            return false;
        }
        Place(body, b, unit, stance, w, hara, back1, back2, neck, thigh, knee, ankle, toe);
        return true;
    }

    /// The real legs put where the stance has them, gliding there.
    private void Place(Body body, in KissSide b, float unit, Stance stance, float w, int hara, int back1, int back2, int neck,
        ReadOnlySpan<int> thigh, ReadOnlySpan<int> knee, ReadOnlySpan<int> ankle, ReadOnlySpan<int> toe)
    {
        var pose = body.Pose;
        var to = stance.To;
        var all = Bones.SmoothStep(stance.W);
        var glide = 1f - MathF.Exp(-dt * 3f);
        w = Math.Clamp(w, 0f, 1f);
        if (!body.Read(hara, out var haraAt, out _))
        {
            stance.HipsToGo = Vector3.Zero;
            return;
        }
        if (!stance.Shown)
        {
            stance.YawShown = stance.HingeShown = stance.KneelShown = stance.BowShown = 0f;
            stance.HaraShown = haraAt;
        }
        stance.BowShown += ((to.Kneel ? to.Bow : 0f) - stance.BowShown) * glide;
        stance.YawShown += (to.Yaw - stance.YawShown) * glide;
        stance.HingeShown += ((to.Kneel ? MathF.Max(to.Hinge, 0f) : 0f) - stance.HingeShown) * glide;
        stance.KneelShown += ((to.Kneel ? 1f : 0f) - stance.KneelShown) * glide;
        var yaw = stance.YawShown;
        var forward = new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw));
        var left = new Vector3(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        // Turned to the spot; down on the knees the hips tipped forward with the bow (it comes back up with the lean).
        Turn(body, hara, haraAt, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * all));
        stance.HingeDone = stance.HingeShown > 0.02f && w > 0f ? 0.6f * stance.HingeShown * w * all : 0f;
        if (stance.HingeDone > 0f) Turn(body, hara, haraAt, Quaternion.CreateFromAxisAngle(left, stance.HingeDone));
        // Folded forward: over at the hips, the back and the neck curled on a little more; the arms go with it.
        armsHang = 1f;
        if (stance.BowShown > 0.005f)
        {
            var folded = stance.BowShown * all;
            Turn(body, hara, haraAt, Quaternion.CreateFromAxisAngle(left, folded));
            for (var curl = 0; curl < 3; curl++)
            {
                var curled = curl == 0 ? back1 : curl == 1 ? back2 : neck;
                if (body.Read(curled, out var curlAt, out _)) Turn(body, curled, curlAt, Quaternion.CreateFromAxisAngle(left, folded * (curl == 2 ? 0.12f : 0.15f)));
            }
            armsHang = 1f - Math.Clamp(folded / KissSolve.CrouchBowMost, 0f, 1f);
        }

        // Down on the knees: a heels plugin's lift for the shoes taken back off, the knees on the floor, not as high off it
        // as the heels had them.
        var heelsDrop = to.Kneel ? HeelsLift?.Invoke(body) ?? 0f : 0f;
        if (!float.IsFinite(heelsDrop)) heelsDrop = 0f;
        // Down by hand, on the knees: from as low as the deepest squat has the hips (this body's own legs, its heels taken
        // off) sat back on to the heels, the knees as far forward as keeps the hips where the squat had them.
        float sitNow = to.Sit, kneeZ = to.KneeZ;
        if (to.Kneel && to.Straight) KissSolve.HandKneel(b, to, (heelsDrop + stance.CompKneel - stance.CompSquat) / unit, out sitNow, out kneeZ);
        var hipsTo = to.Kneel ? KissSolve.SideKneeling(b, kneeZ, sitNow, to.Spread) : KissSolve.SideStanding(b, to.Drop, to.Lean, to.Step, out _, to.Straight);
        stance.WheelLevel = stance.W >= 0.5f ? KissSolve.HandLevelOf(b, to, sitNow) : 0f;
        var haraTo = forward * (hipsTo.X * unit) + Vector3.UnitY * (hipsTo.Y * unit - heelsDrop);
        stance.HaraShown += (haraTo - stance.HaraShown) * glide;
        // Where they're going: taken as it is till a lick's reach has begun, then glided to as the hips are.
        stance.HaraTo = haraTo;
        var glideTo = stance.Shown && stance.LickReachFrame >= 0 && stance.LickReach > 0f && stance.LickPlanFrom < frame - 1;
        stance.HaraToShown = glideTo ? stance.HaraToShown + (haraTo - stance.HaraToShown) * glide : haraTo;

        for (var side = 0; side < 2; side++)
        {
            if (!body.Read(thigh[side], out var hipNow, out _) || !body.Read(knee[side], out var kneeNow, out _) ||
                !body.Read(ankle[side], out var ankleNow, out _) || !body.Read(toe[side], out var toeNow, out _)) continue;
            var aside = Bones.Translation(Bones.ReferenceModel(pose, thigh[side])).X;
            float upper = Vector3.Distance(hipNow, kneeNow), lower = Vector3.Distance(kneeNow, ankleNow);
            var footNow = Bones.SafeNormal(toeNow - ankleNow, forward);
            if (!stance.Shown)
            {
                stance.KneeShown[side] = kneeNow;
                stance.AnkleShown[side] = ankleNow;
                stance.FootShown[side] = footNow;
            }
            Vector3 kneeAt, ankleAt, footAt;
            if (to.Kneel)
            {
                // Sat back: the knees a little apart; licking: spread wide, the feet a little in behind them.
                var apart = to.Spread > 0f ? MathF.CopySign(to.Spread * unit, aside) : aside * (1f + 0.5f * Math.Clamp(sitNow / (68f * Deg), 0f, 1f));
                var inward = to.Spread > 0f ? 0.2f * apart / unit : 0f;
                const float rise = KissSolve.KneeUp - KissSolve.AnkleUp;
                kneeAt = left * apart + forward * (kneeZ * unit) + Vector3.UnitY * (KissSolve.KneeUp * unit - heelsDrop);
                var flat = MathF.Sqrt(MathF.Max(b.Shin * b.Shin - rise * rise - inward * inward, 0f)) * unit;
                ankleAt = kneeAt - forward * flat - left * (inward * unit) - Vector3.UnitY * (rise * unit);
                footAt = Bones.SafeNormal(-forward * 0.11f - Vector3.UnitY * 0.03f, -forward);
            }
            else
            {
                // The foot stays where it stands; on tiptoes the heel up and a little forward over the ball of the foot.
                ankleAt = ankleNow + forward * (to.Step * unit);
                var heel = to.Drop < 0f ? -to.Drop * unit : 0f;
                if (heel > 0f) ankleAt += Vector3.UnitY * heel + forward * (0.3f * heel);
                var hipAt = haraTo + (hipNow - haraAt);
                var toAnkle = ankleAt - hipAt;
                var far = Math.Clamp(toAnkle.Length(), MathF.Abs(upper - lower) + 0.005f, (upper + lower) * 0.999f);
                var bend = MathF.Acos(Math.Clamp((upper * upper + far * far - lower * lower) / (2 * upper * far), -1f, 1f));
                var along = Bones.SafeNormal(toAnkle, -Vector3.UnitY);
                var outward = Bones.SafeNormal(forward - along * Vector3.Dot(forward, along), forward);
                kneeAt = hipAt + (along * MathF.Cos(bend) + outward * MathF.Sin(bend)) * upper;
                footAt = heel > 0f ? Bones.SafeNormal(toeNow - ankleAt, footNow) : footNow;
            }
            stance.KneeShown[side] += (kneeAt - stance.KneeShown[side]) * glide;
            stance.AnkleShown[side] += (ankleAt - stance.AnkleShown[side]) * glide;
            stance.FootShown[side] = Bones.SafeNormal(stance.FootShown[side] + (footAt - stance.FootShown[side]) * glide, footAt);
            legKnee[side] = Vector3.Lerp(kneeNow, stance.KneeShown[side], all);
            legAnkle[side] = Vector3.Lerp(ankleNow, stance.AnkleShown[side], all);
            legFoot[side] = Bones.SafeNormal(Vector3.Lerp(footNow, stance.FootShown[side], all), footNow);
        }
        stance.Shown = true;
        Bones.MoveSubtree(pose, body.Subtree(hara), (stance.HaraShown - haraAt) * all);
        stance.HipsToGo = stance.HaraToShown - (haraAt + (stance.HaraShown - haraAt) * all);
        for (var side = 0; side < 2; side++)
        {
            if (!body.Read(thigh[side], out var hipNow, out _) || !body.Read(knee[side], out var kneeNow, out _)) continue;
            Turn(body, thigh[side], hipNow, Bones.FromTo(kneeNow - hipNow, legKnee[side] - hipNow));
            if (!body.Read(knee[side], out var kneeAfter, out _) || !body.Read(ankle[side], out var ankleAfter, out _)) continue;
            Turn(body, knee[side], kneeAfter, Bones.FromTo(ankleAfter - kneeAfter, legAnkle[side] - kneeAfter));
            if (!body.Read(ankle[side], out var ankleLast, out _) || !body.Read(toe[side], out var toeLast, out _)) continue;
            Turn(body, ankle[side], ankleLast, Bones.FromTo(toeLast - ankleLast, legFoot[side]));
        }
        // Put right for how it's drawn: the whole body down (or up) so that, drawn, the feet of a squat are as high as
        // they're drawn standing, and the knees of a kneel on the floor (S&G 0.1.17xx).
        static float Within(float v) => Math.Clamp(v, -0.12f, 0.12f);
        if (measured && float.IsFinite(kneesHigher) && float.IsFinite(feetHigher))
        {
            if (!to.Kneel && stance.KneelShown < 0.05f) stance.CompSquat = standKnown ? Within(feetHigher - standHigher) : 0f;
            stance.CompKneel = Within(kneesHigher);
        }
        var squatNow = measured && standKnown && !to.Kneel ? Within(feetHigher - standHigher) : stance.CompSquat;
        var comp = squatNow + (stance.CompKneel * all - squatNow) * Math.Clamp(stance.KneelShown, 0f, 1f);
        if (!float.IsFinite(comp)) comp = 0f;
        stance.CompShown += (comp - stance.CompShown) * MathF.Min(1f, dt / 0.08f);
        if (MathF.Abs(stance.CompShown) > 0.0002f) Bones.MoveSubtree(pose, body.Subtree(hara), new Vector3(0f, -stance.CompShown, 0f));
    }

    /// Whether the legs of this character were placed this frame already.
    public bool DoneThisFrame(nint actor) => stances.TryGetValue(actor, out var s) && s.DoneFrame == frame;

    /// Legs placed already this frame: these from the next one on.
    public void Retarget(nint actor, KissLegs legs)
    {
        if (!stances.TryGetValue(actor, out var stance)) return;
        stance.To = legs;
        stance.AskedFrame = frame;
        stance.Held = false;
    }

    /// Everyone's legs back to the game at once (the DPS turned off).
    public void Forget()
    {
        stances.Clear();
        OralLegs.Clear();
    }

    /// Walked within the last few frames (by the game's position).
    public bool Moved(nint actor, int within = 2) => moves.TryGetValue(actor, out var move) && move.Moved > 0 && move.Moved >= frame - within;

    /// Everyone still down on their knees from something, kept there and got up once they walk off (S&amp;G's KissStancesHold).
    public void HoldAll(BodyFrame now)
    {
        Begin(now);
        if (stances.Count == 0) return;
        foreach (var who in new List<nint>(stances.Keys))
            if (now.BodyOf(who) is { } body) HoldOne(body);
            else if (!DpsState.Alive(who)) stances.Remove(who);
    }

    /// One's legs kept where they were knelt, once a frame (also early, before someone's mouth measures its way to them).
    public void HoldOne(Body body)
    {
        if (!stances.TryGetValue(body.Actor, out var stance) || stance.DoneFrame == frame) return;
        var unit = BodyCrouch.Unit(body);
        if (unit <= 0f) return;
        ArmsNote(body);
        Legs(body, unit, Vector3.Zero, default, Vector3.Zero, 0f, false);
        ArmsPutBack(body);
    }
}
