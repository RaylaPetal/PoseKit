using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace PoseKit.Body;

/// <summary>
/// The body pipeline's slots, in Slappy &amp; Grabby's frame order: each writer runs on the bodies as the slots before it
/// left them. Later stages register into the slots that are empty now.
/// </summary>
public enum BodySlot
{
    LineUp,
    SoftPenis,
    Hands,
    OralTits,
    Bend,
    BellyJiggle,
    Faces,
    MouthHoles,
    Climax,
}

/// <summary>Something the body pipeline runs each frame, before the game draws the characters.</summary>
public interface IBodyWriter
{
    /// Writes its bones. <paramref name="frame"/> gives the bodies, already started from the animation's pose.
    void Write(BodyFrame frame);
}

/// <summary>One character's body for this frame: its pose, root and bone names, valid only during the frame.</summary>
public sealed unsafe class Body
{
    private readonly Dictionary<string, int> names = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int[]> subtrees = [];
    private nint skeletonKey;
    private int boneCount;

    internal Body(nint actor) => Actor = actor;

    /// A body to read from outside the pipeline (the framework thread: markers, line-up readings); never write through it.
    public static Body? ForReading(nint actor)
    {
        if (actor == 0) return null;
        var body = new Body(actor);
        return body.Begin() ? body : null;
    }

    public nint Actor { get; }
    public hkaPose* Pose { get; private set; }
    public Skeleton* Skeleton { get; private set; }
    public Vector3 RootAt { get; private set; }
    public Quaternion RootTurn { get; private set; }
    public Vector3 RootScale { get; private set; }
    public float Size => MathF.Max(RootScale.Y, 0.01f);
    public bool Valid => Pose != null;

    // Frozen-pose memory (see BodyPipeline): what each written bone was before PoseKit, what PoseKit left, what was drawn.
    internal readonly Dictionary<long, (hkQsTransformf Base, hkQsTransformf Result, hkQsTransformf Drawn, bool HasDrawn)> Last = [];
    internal hkQsTransformf[] Before = [];
    internal int BeforeCount;

    // Every bone as PoseKit left it and as it was drawn after other plugins (S&G's Pre, Post, Delta and LocalDelta).
    private Matrix4x4[]? left, drawnAll, change, localChange;
    private const float LocalChangeEase = 0.25f;

    /// Each bone's own change by other plugins against its parent, turns and shifts only (Customize+'s rotation on an
    /// upper arm, say): the same whatever the pose. Null until measured.
    public Matrix4x4[]? LocalChange => localChange;

    /// A bone's change in model space from how PoseKit left it to how it was drawn last frame; identity when not measured.
    public Matrix4x4 ChangeOf(int index) => change != null && index >= 0 && index < change.Length ? change[index] : Matrix4x4.Identity;

    /// Where a bone was drawn last frame, after other plugins.
    public bool DrawnLast(int index, out Matrix4x4 drawn)
    {
        drawn = Matrix4x4.Identity;
        if (drawnAll == null || index < 0 || index >= drawnAll.Length) return false;
        drawn = drawnAll[index];
        return true;
    }

    /// How much higher a bone was drawn last frame than PoseKit left it (model, m): Customize+ and the like come after
    /// us, and longer legs go down standing and forward bent. False: not measured within the last few frames.
    public bool DrawnHigher(int index, out float higher)
    {
        higher = 0f;
        if (left == null || drawnAll == null || index < 0 || index >= left.Length || index >= drawnAll.Length) return false;
        if (drawnSerial != leftSerial || Environment.TickCount64 - leftAt > 250) return false;
        higher = drawnAll[index].M42 - left[index].M42;
        return float.IsFinite(higher);
    }

    private long leftAt;
    private int leftSerial, drawnSerial = -1;

    /// End of the bone stage: the bones as PoseKit leaves them.
    internal void NoteLeft()
    {
        leftAt = Environment.TickCount64;
        leftSerial++;
        var count = Math.Min(Pose->ModelPose.Length, Pose->Skeleton->Bones.Length);
        if (left == null || left.Length != count) left = new Matrix4x4[count];
        for (var i = 0; i < count; i++) left[i] = Bones.Matrix(Pose->ModelPose[i]);
    }

    /// After the draw: what other plugins did to each bone since <see cref="NoteLeft"/>. Eased, as in S&amp;G: undoing a
    /// change by its measure and measuring what that gives went back and forth every frame.
    internal void NoteDrawn(hkaPose* pose)
    {
        if (left == null || pose->ModelInSync == 0) return;
        if (pose->ModelPose.Length < left.Length)
        {
            change = localChange = drawnAll = null;
            return;
        }
        var n = left.Length;
        var posts = new Matrix4x4[n];
        var delta = new Matrix4x4[n];
        for (var i = 0; i < n; i++)
        {
            posts[i] = Bones.Matrix(pose->ModelPose[i]);
            delta[i] = Matrix4x4.Invert(left[i], out var undo) ? undo * posts[i] : Matrix4x4.Identity;
            if (!float.IsFinite(delta[i].M11) || !float.IsFinite(delta[i].M41)) delta[i] = Matrix4x4.Identity;
        }
        var parents = pose->Skeleton->ParentIndices;
        var local = new Matrix4x4[n];
        for (var i = 0; i < n; i++)
        {
            local[i] = Matrix4x4.Identity;
            int parent = i < parents.Length ? parents[i] : -1;
            if (parent < 0 || parent >= n) continue;
            // Turns and shifts only: sizes don't carry to a bone's children, so with them left in, a child against a
            // stretched parent comes out skewed.
            if (!Matrix4x4.Invert(Bones.Rigid(left[parent]), out var leftParentUndo) || !Matrix4x4.Invert(Bones.Rigid(posts[parent]), out var postParentUndo)) continue;
            var localLeft = Bones.Rigid(left[i]) * leftParentUndo;
            var localPost = Bones.Rigid(posts[i]) * postParentUndo;
            if (!Matrix4x4.Invert(localLeft, out var localLeftUndo)) continue;
            var d = localPost * localLeftUndo;
            if (float.IsFinite(d.M11) && float.IsFinite(d.M41)) local[i] = d;
        }
        if (localChange != null && localChange.Length == n)
            for (var i = 0; i < n; i++) local[i] = Matrix4x4.Lerp(localChange[i], local[i], LocalChangeEase);
        if (change != null && change.Length == n)
            for (var i = 0; i < n; i++) delta[i] = Matrix4x4.Lerp(change[i], delta[i], 0.5f);
        localChange = local;
        change = delta;
        drawnAll = posts;
        drawnSerial = leftSerial;
    }

    internal bool Begin()
    {
        Pose = null;
        var obj = (GameObject*)Actor;
        var pose = Bones.Pose(obj, out var skeleton);
        if (pose == null || pose->ModelInSync == 0 || !Bones.Root(skeleton, out var at, out var turn, out var scale)) return false;
        if (skeletonKey != (nint)pose->Skeleton || boneCount != pose->Skeleton->Bones.Length)
        {
            skeletonKey = (nint)pose->Skeleton;
            boneCount = pose->Skeleton->Bones.Length;
            names.Clear();
            subtrees.Clear();
            Last.Clear();
            left = drawnAll = change = localChange = null;
            for (var i = 0; i < boneCount; i++)
                if (pose->Skeleton->Bones[i].Name.String is { Length: > 0 } name) names.TryAdd(name, i);
        }
        Pose = pose;
        Skeleton = skeleton;
        RootAt = at;
        RootTurn = turn;
        RootScale = scale;
        return true;
    }

    internal void End() => Pose = null;

    public int Index(string name) => names.GetValueOrDefault(name, -1);

    public int[] Subtree(int root)
    {
        if (subtrees.TryGetValue(root, out var tree)) return tree;
        return subtrees[root] = Bones.Subtree(Pose, root);
    }

    public bool Read(int index, out Vector3 at, out Quaternion turn) => Bones.Read(Pose, index, out at, out turn);

    public bool Read(string name, out Vector3 at, out Quaternion turn) => Bones.Read(Pose, Index(name), out at, out turn);

    public Vector3 ToWorld(Vector3 model) => RootAt + Vector3.Transform(model * RootScale, RootTurn);

    public Vector3 ToModel(Vector3 world) => Vector3.Transform(world - RootAt, Quaternion.Inverse(RootTurn)) / Size;

    public Vector3 DirToModel(Vector3 world) => Vector3.Transform(world, Quaternion.Inverse(RootTurn));

    public Vector3 DirToWorld(Vector3 model) => Vector3.Transform(model, RootTurn);

    /// The bone as the animation posed it this frame, before anything of PoseKit's this frame.
    public hkQsTransformf AnimationOf(int index) => index >= 0 && index < BeforeCount ? Before[index] : Pose->ModelPose[index];

    /// What PoseKit left on a bone last frame and how it was drawn after other plugins (Customize+), when both are known.
    public bool LastDrawn(int index, out hkQsTransformf left, out hkQsTransformf drawn)
    {
        left = drawn = default;
        if (!Last.TryGetValue(index, out var w) || !w.HasDrawn) return false;
        left = w.Result;
        drawn = w.Drawn;
        return true;
    }

    /// The current transform of a bone as written so far this frame.
    public hkQsTransformf Now(int index) => Pose->ModelPose[index];
}

/// <summary>What the writers get each frame: the bodies and the time since the last frame.</summary>
public sealed class BodyFrame
{
    private readonly BodyPipeline pipeline;

    internal BodyFrame(BodyPipeline pipeline) => this.pipeline = pipeline;

    public float Dt { get; internal set; }
    public long Number { get; internal set; }

    /// A character's body this frame, or null when it isn't drawn or wasn't asked for (<see cref="BodyPipeline.Want"/>).
    public Body? BodyOf(nint actor) => pipeline.Started(actor);
}

/// <summary>
/// Runs the body writers on the bone stage in one explicit order (<see cref="BodySlot"/>), and makes every one of them safe
/// for frozen poses: before the slots run, each bone PoseKit wrote last frame that still holds what was written (or what
/// was drawn after other plugins changed it) is put back to what the animation had, so a paused animation or GPose
/// doesn't get the same change again each frame. Slappy &amp; Grabby applies that rule in its bend only; here every writer
/// gets it. The character's other skeletons (face, hair) hang off body bones and are moved with them afterwards.
/// </summary>
public sealed unsafe class BodyPipeline : IBoneWriter
{
    private readonly List<IBodyWriter>[] slots;
    private readonly Dictionary<nint, Body> bodies = [];
    private readonly HashSet<nint> wanted = [];
    private readonly HashSet<nint> started = [];
    private readonly HashSet<nint> written = [];
    private readonly HashSet<nint> present = [];
    private readonly BodyFrame frame;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double lastTime = -1;

    public BodyPipeline()
    {
        slots = new List<IBodyWriter>[(int)BodySlot.Climax + 1];
        for (var i = 0; i < slots.Length; i++) slots[i] = [];
        frame = new BodyFrame(this);
    }

    /// Hair under a tipped head (Body/Hair): told how the game left it as a body starts, hung again as it finishes.
    public Hair.HairFall? Hair { get; set; }

    public void Register(BodySlot slot, IBodyWriter writer) => slots[(int)slot].Add(writer);

    /// A writer put just before one already in the slot (last if that one isn't there), for a stage made later than
    /// the one it must run ahead of.
    public void InsertBefore(BodySlot slot, IBodyWriter before, IBodyWriter writer)
    {
        var list = slots[(int)slot];
        var at = list.IndexOf(before);
        list.Insert(at < 0 ? list.Count : at, writer);
    }

    /// Asks for a character's body to be started this frame. Framework thread, every frame it's needed.
    public void Want(nint actor)
    {
        if (actor != 0 && !BodyRegistry.DrawnLalafell(actor)) wanted.Add(actor);
    }

    public bool Active => wanted.Count > 0 || written.Count > 0;

    internal Body? Started(nint actor) => started.Contains(actor) && bodies.TryGetValue(actor, out var b) && b.Valid ? b : null;

    public void BeforeDraw()
    {
        var now = clock.Elapsed.TotalSeconds;
        frame.Dt = lastTime < 0 ? 1f / 60 : (float)Math.Clamp(now - lastTime, 0, 0.1);
        lastTime = now;
        frame.Number++;

        // A character gone from the object table may have left a freed pointer behind: never touched again.
        present.Clear();
        foreach (var obj in Plugin.ObjectTable) present.Add(obj.Address);
        if (Hair != null) Hair.Self = Plugin.ObjectTable[0]?.Address ?? 0;
        started.Clear();
        foreach (var actor in wanted)
            if (present.Contains(actor)) Start(actor);
        foreach (var actor in written)
            if (!started.Contains(actor) && present.Contains(actor)) Start(actor);
        wanted.Clear();
        if (bodies.Count > 16)
            foreach (var actor in new List<nint>(bodies.Keys))
                if (!present.Contains(actor)) bodies.Remove(actor);

        foreach (var list in slots)
            foreach (var writer in list)
                writer.Write(frame);

        written.Clear();
        foreach (var actor in started)
        {
            var body = bodies[actor];
            if (Finish(body)) written.Add(actor);
        }
    }

    public void AfterDraw()
    {
        foreach (var actor in started)
        {
            if (!bodies.TryGetValue(actor, out var body)) continue;
            var pose = Bones.Pose((GameObject*)actor, out _);
            if (pose == null || pose != body.Pose) continue;
            body.NoteDrawn(pose);
            foreach (var key in new List<long>(body.Last.Keys))
            {
                if (key >> 16 != 0) continue;
                var index = (int)(key & 0xFFFF);
                if (index >= pose->ModelPose.Length) continue;
                var w = body.Last[key];
                body.Last[key] = (w.Base, w.Result, pose->ModelPose[index], true);
            }
        }
        foreach (var actor in started)
            if (bodies.TryGetValue(actor, out var body)) body.End();
        if (bodies.Count > 64)
            foreach (var actor in new List<nint>(bodies.Keys))
                if (!written.Contains(actor)) bodies.Remove(actor);
    }

    private void Start(nint actor)
    {
        if (!bodies.TryGetValue(actor, out var body)) bodies[actor] = body = new Body(actor);
        if (!body.Begin()) return;
        var pose = body.Pose;
        // The frozen-pose rule: last frame's writes still in place mean the animation didn't pose those bones again.
        foreach (var (key, w) in body.Last)
        {
            var p = (int)(key >> 16);
            var index = (int)(key & 0xFFFF);
            var target = p == 0 ? pose : PartialPose(body, p);
            if (target == null) continue;
            var bone = Bones.At(target, index);
            if (bone == null) continue;
            if (Bones.Same(*bone, w.Result) || Bones.Near(*bone, w.Result) || (w.HasDrawn && Bones.Near(*bone, w.Drawn))) *bone = w.Base;
        }
        var count = Math.Min(pose->ModelPose.Length, pose->Skeleton->Bones.Length);
        if (body.Before.Length < count) body.Before = new hkQsTransformf[count];
        for (var i = 0; i < count; i++) body.Before[i] = pose->ModelPose[i];
        body.BeforeCount = count;
        started.Add(actor);
        Hair?.Note(body, frame.Number);
    }

    private static hkaPose* PartialPose(Body body, int p)
    {
        var skeleton = body.Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || p >= skeleton->PartialSkeletonCount) return null;
        var pose = skeleton->PartialSkeletons[p].GetHavokPose(0);
        return pose == null || pose->Skeleton == null || pose->ModelInSync == 0 ? null : pose;
    }

    /// Records what changed this frame, and moves the hung skeletons with the bones they hang on. True: something was written.
    private bool Finish(Body body)
    {
        var pose = body.Pose;
        if (pose == null) return false;
        // Bones written last frame and not this one keep no memory: they were put back already in Start.
        body.Last.Clear();
        var count = Math.Min(body.BeforeCount, pose->ModelPose.Length);
        for (var i = 0; i < count; i++)
        {
            var now = pose->ModelPose[i];
            if (Bones.Same(now, body.Before[i])) continue;
            body.Last[i] = (body.Before[i], now, default, false);
        }

        var skeleton = body.Skeleton;
        if (skeleton != null && skeleton->PartialSkeletons != null)
            for (var p = 1; p < skeleton->PartialSkeletonCount; p++)
            {
                int on = skeleton->PartialSkeletons[p].ConnectedParentBoneIndex;
                if (on < 0 || !body.Last.TryGetValue(on, out var moved)) continue;
                var partial = PartialPose(body, p);
                if (partial == null) continue;
                var turn = Quaternion.Normalize(Bones.Rotation(moved.Result) * Quaternion.Inverse(Bones.Rotation(moved.Base)));
                var pivot = Bones.Translation(moved.Base);
                var movedPivot = Bones.Translation(moved.Result);
                var bones = Math.Min(partial->Skeleton->Bones.Length, partial->ModelPose.Length);
                for (var i = 0; i < bones; i++)
                {
                    var bone = Bones.At(partial, i);
                    if (bone == null) continue;
                    var start = *bone;
                    var at = movedPivot + Vector3.Transform(Bones.Translation(start) - pivot, turn);
                    var result = Bones.Make(at, Quaternion.Normalize(turn * Bones.Rotation(start)), Bones.Scale(start));
                    *bone = result;
                    body.Last[((long)p << 16) | (uint)i] = (start, result, default, false);
                }
            }
        Hair?.Hang(body, frame.Dt, frame.Number);
        // The bones as PoseKit leaves them, the hair included: what other plugins do after is measured against this.
        body.NoteLeft();
        return body.Last.Count > 0;
    }
}
