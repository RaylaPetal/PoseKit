using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Ape;
using Ape.Game;
using SolvedArm = Ape.ArmPose;
using PoseKit.Body.ApeBridge;

namespace PoseKit.Body.Dps;

/// <summary>
/// Free hands resting on the one a DPS is with (dps-rest-hands; S&amp;G's DpsRestHands.cs): on their hips, thighs, butt or
/// breasts as APE measures them, each hand on the side nearer its shoulder. The arm is APE's: one a person could make
/// that stays out of both bodies, or none, and then the arm is left as the animation has it. Nothing of the body is
/// ever moved for it: PoseKit's own receiver hands (3.5.0.24) bent the back and legs to reach and never looked right.
/// </summary>
/// <remarks>
/// Each screen works out every body's arms itself from the setting that body's owner sent (profile key <c>rh</c>), so
/// members' and watched players' hands are seen too and no arm travels. Not in a hand DPS, with a titjob between the
/// body's own breasts, in GPose, or with a Lalafell. A hand anything else has is never taken; one taken away while it
/// rested is left for the rest of that DPS, but one off to slap, which rests again three seconds later (S&amp;G's rule).
/// The arm gets there and back round the body (APE's ArmWay), and is worked out on the bodies as drawn: Customize+'s
/// changes put on first and taken off again for what is written, as S&amp;G does.
/// A writer at the end of the MouthHoles slot: after everything that moves either body, so the hand is solved on the
/// bodies as they will be drawn (but for Customize+, which comes after the bone stage).
/// </remarks>
public sealed unsafe class DpsRest : IBodyWriter
{
    private const long GraceMs = 2000, RetryMs = 3000;
    /// Pairs worked out at once: this player's first, then members', then watched ones.
    private const int PairsMost = 8;
    /// Calls a way may be looked for before the best so far is taken, and how long others' hands are given up when
    /// frames run long.
    private const int SeekMost = 30;
    private const long OwnOnlyMs = 30000;
    private const double SlowMs = 4.0;
    private const int FailuresMost = 3;

    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly DpsHands hands;
    private readonly ApeBodies ape;
    private readonly PerBody<int> theirs;
    private readonly Dictionary<nint, Pair> pairs = [];
    private readonly List<nint> gone = [];
    private int failures, slow, turn, searching, searchers;
    private long ownOnlyUntil;
    private float dt;
    private readonly Dictionary<int, (Matrix4x4 Was, Matrix4x4 Now)> moved = [];

    private sealed class Made
    {
        public required BodyData Mine;
        public required ClearanceFrame Frame;
        public required PointSurface Surface;
        public required ArmRig[] Rigs;
        public required ArmSolver[] Solvers;
        public required ArmWay[] Ways;
        // Which of this body's bones are an arm's (APE's regions).
        public required bool[] OfArm;
        public required Matrix4x4[] MineModel, TheirModel, Scratch;
        public required int Chest;
        public required string[] MineNames, TheirNames;
        public PoseInput[] Input = new PoseInput[2];
    }

    private sealed class Pair
    {
        public nint On;
        public int Where;
        public long SeenAt;
        public CharacterBody? MineBody, TheirBody;
        public Task<Made?>? Making;
        public Made? Made;
        // The bone stage's own index of each of APE's bones (-1: a face or hair bone, taken from APE's pose), and the
        // stage's bones under the arm that APE doesn't know, each with the known one it goes with.
        public nint MineSkeleton, TheirSkeleton;
        public int[] MineMap = [], TheirMap = [];
        public (int Bone, int With)[] Follow = [];
        public bool? Straight;
        public readonly ArmState[] State = new ArmState[2];
        // How far along its way each hand is (0 the animation's arm, 1 held), the arm it goes to or comes back from,
        // and how long its way has been looked for.
        public readonly float[] Share = new float[2];
        public readonly SolvedArm[] To = new SolvedArm[2];
        public readonly bool[] HasTo = new bool[2];
        public readonly int[] Seeking = new int[2];
        public readonly long[] FreeAt = new long[2];
        // Taken off by something else while it rested: not again in this DPS.
        public readonly bool[] Left = new bool[2];
        public string? Why;
    }

    public DpsRest(Configuration config, DpsState dps, DpsHands hands, BodySync sync, ApeBodies ape)
    {
        this.config = config;
        this.dps = dps;
        this.hands = hands;
        this.ape = ape;
        theirs = sync.AddProfileKey("rh", () => config.DpsRestHands > 0 ? config.DpsRestHands.ToString() : null,
            value => int.TryParse(value, out var where) ? Math.Clamp(where, 0, ApeBodies.RestNames.Length - 1) : 0);
        hands.Resting = Holds;
    }

    /// Whether this arm rests on someone right now (the limp limbs and the like leave it alone).
    public bool Holds(nint actor, int side) => pairs.TryGetValue(actor, out var pair) && pair.Share[side] > 0f;

    /// Why this player's hands aren't resting though the setting asks for it; null when they are or nothing asks.
    public string? Why => Plugin.ObjectTable.LocalPlayer?.Address is { } me && pairs.TryGetValue(me, out var pair) ? pair.Why : null;

    private int WhereOf(nint actor) =>
        actor == (Plugin.ObjectTable.LocalPlayer?.Address ?? 0) ? Math.Clamp(config.DpsRestHands, 0, ApeBodies.RestNames.Length - 1) : theirs[actor];

    /// Framework thread, before <see cref="ApeBodies.Tick"/>: who rests their hands on whom, and their bodies asked for.
    public void Tick()
    {
        var now = Environment.TickCount64;
        if (failures < FailuresMost && !ape.Broken && !Bodies.InGpose)
        {
            var ownOnly = now < ownOnlyUntil;
            var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
            // This player's own first, so the cap never leaves them out.
            for (var pass = 0; pass < 2; pass++)
                foreach (var link in dps.Links)
                {
                    if (BodySpots.IsHand(link.Spot) || link.Giver == 0 || link.Receiver == 0 || link.Giver == link.Receiver) continue;
                    if (BodyRegistry.DrawnLalafell(link.Giver) || BodyRegistry.DrawnLalafell(link.Receiver)) continue;
                    Ask(link.Giver, link.Receiver, pass, me, now, ownOnly);
                    // Between their own breasts the hands are the titjob's.
                    if (link.Spot != Spot.Breasts) Ask(link.Receiver, link.Giver, pass, me, now, ownOnly);
                }
        }
        foreach (var (actor, pair) in pairs)
        {
            if (now - pair.SeenAt > GraceMs || !DpsState.Alive(actor)) gone.Add(actor);
            else
            {
                ape.Want(actor);
                ape.Want(pair.On);
            }
        }
        foreach (var actor in gone) pairs.Remove(actor);
        gone.Clear();
    }

    private void Ask(nint actor, nint on, int pass, nint me, long now, bool ownOnly)
    {
        if ((actor == me) != (pass == 0) || (ownOnly && actor != me)) return;
        var where = WhereOf(actor);
        if (where <= 0 || !DpsState.Alive(actor) || !DpsState.Alive(on)) return;
        if (!pairs.TryGetValue(actor, out var pair))
        {
            if (pairs.Count >= PairsMost) return;
            pairs[actor] = pair = new Pair { On = on, Where = where };
        }
        // The first they're in a DPS with, as S&G has it; another place or another body starts over.
        if (pair.SeenAt == now && pair.On != on) return;
        if (pair.On != on || pair.Where != where)
        {
            (pair.On, pair.Where, pair.Straight, pair.Made, pair.Making, pair.MineBody, pair.TheirBody) = (on, where, null, null, null, null, null);
            for (var side = 0; side < 2; side++) Drop(pair, null, side);
            pair.Left[0] = pair.Left[1] = false;
        }
        pair.SeenAt = now;
    }

    public void Write(BodyFrame frame)
    {
        if (pairs.Count == 0 || failures >= FailuresMost) return;
        dt = Math.Clamp(frame.Dt, 0.001f, 0.1f);
        var began = Stopwatch.GetTimestamp();
        turn++;
        // One search a frame among other players' hands, each in its turn; this player's own search every frame.
        (searchers, searching) = (searching, 0);
        try
        {
            var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
            foreach (var (actor, pair) in pairs) One(frame, actor, pair, actor == me);
        }
        catch (Exception e)
        {
            failures++;
            Plugin.Log.Warning(e, $"[body] resting hands failed ({failures} of {FailuresMost}{(failures >= FailuresMost ? "; off until the plugin reloads" : "")})");
            pairs.Clear();
            return;
        }
        // A frame that runs long, often: other players' hands are given up, this player's kept.
        if (Stopwatch.GetElapsedTime(began).TotalMilliseconds > SlowMs) slow += 4;
        else if (slow > 0) slow--;
        if (slow > 240)
        {
            // For a while, not for good: a crowd that has gone, or bodies that have finished reading, cost nothing.
            slow = 0;
            ownOnlyUntil = Environment.TickCount64 + OwnOnlyMs;
            Plugin.Log.Warning("[body] resting hands took too long a frame: only your own are worked out for the next half minute");
        }
    }

    private void One(BodyFrame frame, nint actor, Pair pair, bool own)
    {
        if (frame.BodyOf(actor) is not { } mine || frame.BodyOf(pair.On) is not { } on) return;
        if (ape.Of(actor) is not { Body: { } mineBody, Surface: { } mineSurface } mineLive ||
            ape.Of(pair.On) is not { Body: { } theirBody, Surface: { } theirSurface } theirLive || ape.ShapeOf(pair.On) is not { } shape)
        {
            pair.Why = "reading the bodies";
            LetGo(mine, pair, null);
            return;
        }
        if (!ReferenceEquals(pair.MineBody, mineBody) || !ReferenceEquals(pair.TheirBody, theirBody))
        {
            // Dressed anew, or first seen: the scene of the two made in the background, nothing held meanwhile.
            (pair.MineBody, pair.TheirBody, pair.Made, pair.Straight) = (mineBody, theirBody, null, null);
            pair.Making = Task.Run(() => Make(mineBody, mineSurface, theirBody, theirSurface));
        }
        if (pair.Making is { IsCompleted: true } making)
        {
            pair.Making = null;
            pair.Made = making.IsCompletedSuccessfully ? making.Result : null;
            (pair.MineSkeleton, pair.TheirSkeleton) = (0, 0);
            for (var side = 0; side < 2; side++) Drop(pair, null, side);
            if (making.IsFaulted) Plugin.Log.Warning($"[body] resting hands: the bodies couldn't be made ready: {making.Exception?.GetBaseException().Message}");
        }
        if (pair.Made is not { } made)
        {
            pair.Why = pair.Making != null ? "reading the bodies" : "a body couldn't be read";
            LetGo(mine, pair, null);
            return;
        }
        Maps(mine, on, pair, made);
        Fill(mine, pair.MineMap, mineLive.Pose.Bones, made.MineModel, made.OfArm, mine.Index("j_sebo_c"));
        Fill(on, pair.TheirMap, theirLive.Pose.Bones, made.TheirModel, null, -1);

        // Everything in metres round this body's root, turned as the world is.
        var mineRoot = Matrix4x4.CreateFromQuaternion(mine.RootTurn);
        var theirRoot = Matrix4x4.CreateFromQuaternion(on.RootTurn) * Matrix4x4.CreateTranslation(on.RootAt - mine.RootAt);
        var mineToWorld = Matrix4x4.CreateScale(mine.RootScale) * mineRoot;
        var theirToWorld = Matrix4x4.CreateScale(on.RootScale) * theirRoot;
        made.Input[0] = new PoseInput(0, made.MineModel, mine.RootScale, mineRoot);
        made.Input[1] = new PoseInput(1, made.TheirModel, on.RootScale, theirRoot);
        if (!made.Frame.Bind(made.Input, frame.Number))
        {
            LetGo(mine, pair, made);
            return;
        }

        // Their left and right place, as posed now.
        Span<Vector3> at = stackalloc Vector3[2], facing = stackalloc Vector3[2];
        Span<bool> there = stackalloc bool[2];
        for (var k = 0; k < 2; k++)
        {
            if (ApeBodies.RestSpot(shape, pair.Where, k == 0) is not { } spot) continue;
            var (model, way) = spot.At(made.TheirModel);
            at[k] = Vector3.Transform(model, theirToWorld);
            facing[k] = Bones.SafeNormal(Vector3.TransformNormal(way, theirRoot), Vector3.UnitY);
            there[k] = float.IsFinite(at[k].X + at[k].Y + at[k].Z);
        }
        if (!there[0] && !there[1])
        {
            pair.Why = $"their {ApeBodies.RestNames[pair.Where].ToLowerInvariant()} couldn't be measured";
            LetGo(mine, pair, made);
            return;
        }
        if (pair.Straight == null)
        {
            // Each hand to the one nearer its shoulder, chosen once: as posed, since in a paired animation the body's
            // turn says nothing.
            Span<Vector3> shoulder = stackalloc Vector3[2];
            for (var side = 0; side < 2; side++)
                shoulder[side] = mine.Read($"j_ude_a_{BodyIk.SideName[side]}", out var joint, out _) ? Vector3.Transform(joint, mineToWorld) : default;
            pair.Straight = !there[0] || !there[1] ||
                Vector3.Distance(shoulder[0], at[0]) + Vector3.Distance(shoulder[1], at[1]) <= Vector3.Distance(shoulder[0], at[1]) + Vector3.Distance(shoulder[1], at[0]);
        }

        var now = Environment.TickCount64;
        string? why = null;
        var resting = false;
        Span<Part> part = stackalloc Part[1];
        for (var side = 0; side < 2; side++)
        {
            var k = pair.Straight.Value ? side : 1 - side;
            if (!hands.HandFree(actor, side))
            {
                // Something else has it. Taken while it rested: off to slap, it rests again in a moment; anything
                // else, it is left for the rest of this DPS. The arm is the other's from here: no way back.
                if (pair.Share[side] > 0f || pair.State[side] != ArmState.None)
                {
                    if (hands.QuickHand(actor, side)) pair.FreeAt[side] = now + RetryMs;
                    else pair.Left[side] = true;
                }
                else if (hands.QuickHand(actor, side)) pair.FreeAt[side] = now + RetryMs;
                Drop(pair, made, side);
                why ??= "your hands are busy";
                continue;
            }
            var wanted = there[k] && !pair.Left[side] && now >= pair.FreeAt[side];
            part[0] = new Part(0, 0, side == 0 ? BodyData.LeftArm : BodyData.RightArm);
            made.Surface.Rebind(part);
            var rig = made.Rigs[side];
            var arm = rig.Read(made.MineModel, mineToWorld);
            var state = ArmState.None;
            if (wanted)
            {
                var held = pair.State[side] == ArmState.Held;
                // A held arm is cheap and kept up every frame; a search is a millisecond a call and takes its turn.
                if (held || own || searching++ == (searchers > 0 ? turn % searchers : 0))
                {
                    state = made.Solvers[side].Update(arm, new ArmAsk(at[k], facing[k]), made.Surface, part, dt);
                    if (state == ArmState.Held && !made.Solvers[side].Pose.Reaches) state = ArmState.Refused;
                    if (state == ArmState.Lost) made.Solvers[side].Release();
                    pair.State[side] = state;
                }
                else state = pair.State[side];
            }
            else if (pair.State[side] != ArmState.None)
            {
                made.Solvers[side].Release();
                pair.State[side] = ArmState.None;
            }
            if (state == ArmState.Held)
            {
                (pair.To[side], pair.HasTo[side]) = (made.Solvers[side].Pose, true);
                resting = true;
            }
            else if (pair.Left[side]) why ??= "that hand was taken for something else";
            else if (!there[k]) why ??= "that part couldn't be measured";
            else if (state == ArmState.Refused) why ??= "out of reach";
            Go(mine, pair, made, side, arm, mineToWorld, part, state == ArmState.Held);
        }
        pair.Why = resting ? null : why;
    }

    /// One hand a frame further along its way: to the arm it holds, or back from the one it held to the animation's,
    /// round the body both ways (APE's ArmWay). Once there the held arm is written as it is.
    private void Go(Body mine, Pair pair, Made made, int side, in ArmFrame arm, in Matrix4x4 toWorld, ReadOnlySpan<Part> part, bool holds)
    {
        if (!pair.HasTo[side]) return;
        var way = made.Ways[side];
        var to = pair.To[side];
        if (holds && pair.Share[side] >= 1f)
        {
            Array.Copy(made.MineModel, made.Scratch, made.MineModel.Length);
            to.Write(made.Rigs[side], arm, made.MineModel, toWorld);
            Put(mine, pair, made, side);
            return;
        }
        if (!holds && pair.Share[side] <= 0f)
        {
            way.Release();
            (pair.HasTo[side], pair.Seeking[side]) = (false, 0);
            return;
        }
        // The way is looked for over a few calls; too long, the best so far is taken. Nothing sets out before there
        // is one, but a hand on its way back goes at once: it has to get back somehow.
        if (!way.Found && !way.Find(arm, made.MineModel, toWorld, to, made.Surface, part) && ++pair.Seeking[side] > SeekMost)
            way.Take(arm, made.MineModel, toWorld, to);
        if (way.Found || !holds)
            pair.Share[side] = Math.Clamp(way.Go(pair.Share[side], holds ? 1 : -1, dt, arm, made.MineModel, toWorld, to), 0f, 1f);
        if (pair.Share[side] > 0f)
        {
            Array.Copy(made.MineModel, made.Scratch, made.MineModel.Length);
            way.Write(pair.Share[side], arm, to, made.MineModel, toWorld);
            Put(mine, pair, made, side);
        }
        // There, or back: the next way is another one, looked for from where the arm is then.
        if (pair.Share[side] >= 1f || pair.Share[side] <= 0f)
        {
            way.Release();
            pair.Seeking[side] = 0;
            if (pair.Share[side] <= 0f) pair.HasTo[side] = false;
        }
    }

    /// A hand given up at once, with no way back: something else has the arm, or the bodies are being read anew.
    private static void Drop(Pair pair, Made? made, int side)
    {
        if (made != null)
        {
            if (pair.State[side] != ArmState.None) made.Solvers[side].Release();
            made.Ways[side].Release();
        }
        (pair.State[side], pair.Share[side], pair.HasTo[side], pair.Seeking[side]) = (ArmState.None, 0f, false, 0);
    }

    /// Both hands back to the animation's arms: on their way while the scene is there, at once without it.
    private void LetGo(Body mine, Pair pair, Made? made)
    {
        for (var side = 0; side < 2; side++) Drop(pair, made, side);
    }

    /// <summary>
    /// What APE wrote into its matrices (against <see cref="Made.Scratch"/>, the pose before) put on the bone stage's
    /// bones, with the stage's bones APE doesn't know carried along.
    /// </summary>
    /// <remarks>APE worked on the body as drawn, Customize+'s changes on it. What is written is the pose before
    /// Customize+: the chest's change taken off the whole arm, then each arm bone's own turn undone down the chain
    /// (<see cref="DpsHands.CancelAfterUs"/>), so that once Customize+ has run the arm is drawn where APE put it.</remarks>
    private void Put(Body mine, Pair pair, Made made, int side)
    {
        var pose = mine.Pose;
        var count = Math.Min(pose->ModelPose.Length, pose->Skeleton->Bones.Length);
        var chest = mine.Index("j_sebo_c");
        if (!Matrix4x4.Invert(Bones.Rigid(mine.ChangeOf(chest)), out var chestUndo)) chestUndo = Matrix4x4.Identity;
        moved.Clear();
        for (var b = 0; b < made.MineModel.Length; b++)
        {
            if (made.MineModel[b] == made.Scratch[b]) continue;
            var index = pair.MineMap[b];
            if (index < 0 || index >= count) continue;
            var t = Bones.At(pose, index);
            if (t == null) continue;
            var to = Bones.Rigid(made.MineModel[b]) * chestUndo;
            moved[index] = (Bones.Rigid(Bones.Matrix(*t)), to);
            *t = Bones.Make(to.Translation, Bones.RigidTurn(to), Bones.Scale(*t));
        }
        foreach (var (bone, with) in pair.Follow)
        {
            if (bone >= count || !moved.TryGetValue(pair.MineMap[with], out var by) || !Matrix4x4.Invert(by.Was, out var undo)) continue;
            var t = Bones.At(pose, bone);
            if (t == null) continue;
            var carried = Bones.Rigid(Bones.Matrix(*t)) * undo * by.Now;
            *t = Bones.Make(carried.Translation, Bones.RigidTurn(carried), Bones.Scale(*t));
        }
        if (moved.Count > 0 && mine.LocalChange != null) DpsHands.CancelAfterUs(mine, mine.Index("j_sako_" + BodyIk.SideName[side]), -1, out _);
    }

    /// APE's bones laid over the bone stage's by name, once per skeleton.
    private static void Maps(Body mine, Body on, Pair pair, Made made)
    {
        if (pair.TheirSkeleton != (nint)on.Pose->Skeleton || pair.TheirMap.Length != made.TheirNames.Length)
        {
            pair.TheirSkeleton = (nint)on.Pose->Skeleton;
            pair.TheirMap = Array.ConvertAll(made.TheirNames, on.Index);
        }
        if (pair.MineSkeleton == (nint)mine.Pose->Skeleton && pair.MineMap.Length == made.MineNames.Length) return;
        pair.MineSkeleton = (nint)mine.Pose->Skeleton;
        pair.MineMap = Array.ConvertAll(made.MineNames, mine.Index);
        // The stage's bones under an arm that APE has no bone for (a weapon's, an accessory's): each goes with the
        // nearest bone above it that APE does have.
        var known = new Dictionary<int, int>();
        for (var b = 0; b < pair.MineMap.Length; b++)
            if (pair.MineMap[b] >= 0) known.TryAdd(pair.MineMap[b], b);
        var parents = mine.Pose->Skeleton->ParentIndices;
        var follow = new List<(int, int)>();
        foreach (var s in BodyIk.SideName)
        {
            var collar = mine.Index("j_sako_" + s);
            if (collar < 0) continue;
            foreach (var bone in mine.Subtree(collar))
            {
                if (known.ContainsKey(bone)) continue;
                for (int up = bone < parents.Length ? parents[bone] : -1, depth = 0; up >= 0 && depth < 64; up = up < parents.Length ? parents[up] : -1, depth++)
                    if (known.TryGetValue(up, out var with))
                    {
                        follow.Add((bone, with));
                        break;
                    }
            }
        }
        pair.Follow = [.. follow];
    }

    /// <summary>
    /// A body's bones for APE this frame: as the bone stage has them now with what other plugins put on after it
    /// (Customize+, measured from the last frame drawn: <see cref="Body.ChangeOf"/>), and APE's own (a frame old) for
    /// the face and hair bones the stage's main skeleton doesn't hold.
    /// </summary>
    /// <param name="ofArm">This body's own arm bones: only the chest's change is put on those. Their own measured
    /// change is that of the arm as it was written last frame, which says nothing of the animation's arm now.</param>
    private static void Fill(Body body, int[] map, Matrix4x4[] late, Matrix4x4[] into, bool[]? ofArm, int chest)
    {
        var pose = body.Pose;
        var count = Math.Min(pose->ModelPose.Length, pose->Skeleton->Bones.Length);
        var withChest = ofArm != null ? Bones.Rigid(body.ChangeOf(chest)) : Matrix4x4.Identity;
        for (var b = 0; b < into.Length; b++)
        {
            var index = b < map.Length ? map[b] : -1;
            if (index >= 0 && index < count)
            {
                var m = Bones.Matrix(pose->ModelPose[index]) * (ofArm != null && b < ofArm.Length && ofArm[b] ? withChest : body.ChangeOf(index));
                into[b] = float.IsFinite(m.M11 + m.M41 + m.M42 + m.M43) ? m : Bones.Matrix(pose->ModelPose[index]);
            }
            else if (b < late.Length) into[b] = late[b];
        }
    }

    /// Background: the two bodies as APE's clearance wants them, the scene of both, and this body's arms.
    private static Made? Make(CharacterBody mineBody, SurfaceMesh mineSurface, CharacterBody theirBody, SurfaceMesh theirSurface)
    {
        if (mineBody.Clearance(mineSurface) is not { } mine || theirBody.Clearance(theirSurface) is not { } theirs) return null;
        var mineRest = Array.ConvertAll(mineBody.Bones, b => b.Reference);
        var theirRest = Array.ConvertAll(theirBody.Bones, b => b.Reference);
        var frame = new ClearanceFrame(new BodySnapshot(new BodyPose(0, mine, mineRest, Vector3.One, Matrix4x4.Identity),
            new BodyPose(1, theirs, theirRest, Vector3.One, Matrix4x4.Identity)));
        ArmRig[] rigs = [new(mine, true), new(mine, false)];
        return new Made
        {
            Mine = mine,
            Frame = frame,
            Surface = new PointSurface(frame.Snapshot),
            Rigs = rigs,
            Solvers = [new ArmSolver(rigs[0]), new ArmSolver(rigs[1])],
            Ways = [new ArmWay(rigs[0]), new ArmWay(rigs[1])],
            OfArm = Array.ConvertAll(mine.BoneRegions.ToArray(), region => region is BodyData.LeftArm or BodyData.RightArm),
            MineModel = (Matrix4x4[])mineRest.Clone(),
            TheirModel = (Matrix4x4[])theirRest.Clone(),
            Scratch = new Matrix4x4[mineRest.Length],
            Chest = mineBody.BoneNamed("j_sebo_c"),
            MineNames = Array.ConvertAll(mineBody.Bones, b => b.Name),
            TheirNames = Array.ConvertAll(theirBody.Bones, b => b.Name),
        };
    }
}
