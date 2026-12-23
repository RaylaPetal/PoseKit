using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace PoseKit.Body;

/// <summary>
/// Safe access to a drawn character's main pose (partial skeleton 0), as Slappy &amp; Grabby does it: every index is checked
/// against the pose and its skeleton before it's touched, since a redraw can swap in a smaller skeleton between frames.
/// </summary>
public static unsafe class Bones
{
    /// The main pose of a human drawn character, or null. Nothing is synced or changed by asking.
    public static hkaPose* Pose(GameObject* obj, out Skeleton* skeleton)
    {
        skeleton = null;
        if (obj == null) return null;
        // In GPose the character's copy is what's drawn: everything goes on with it, keyed by the character as before.
        obj = (GameObject*)Bodies.Drawn((nint)obj);
        var draw = obj->DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase) return null;
        var characterBase = (CharacterBase*)draw;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human) return null;
        skeleton = characterBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount < 1) return null;
        var pose = skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null || pose->Skeleton->Bones.Length > 4096) return null;
        return pose;
    }

    /// A bone to change in model space, children left where they are; null when the index isn't one of the pose's bones.
    public static hkQsTransformf* At(hkaPose* pose, int index)
    {
        if (pose == null || index < 0 || pose->Skeleton == null) return null;
        if (index >= pose->ModelPose.Length || index >= pose->LocalPose.Length || index >= pose->Skeleton->Bones.Length) return null;
        return pose->AccessBoneModelSpace(index, hkaPose.PropagateOrNot.DontPropagate);
    }

    /// The character's root: model space to world.
    public static bool Root(Skeleton* skeleton, out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = default;
        rotation = Quaternion.Identity;
        scale = Vector3.One;
        if (skeleton == null) return false;
        var t = skeleton->Transform;
        position = new Vector3(t.Position.X, t.Position.Y, t.Position.Z);
        rotation = new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W);
        scale = new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z);
        return float.IsFinite(position.X) && float.IsFinite(rotation.W) && scale.Y > 0.01f;
    }

    /// A bone's rest transform in model space: its reference pose composed through its parents.
    public static hkQsTransformf ReferenceModel(hkaPose* pose, int index)
    {
        var skeleton = pose->Skeleton;
        var result = Identity();
        var guard = 0;
        for (var i = index; i >= 0 && i < skeleton->ReferencePose.Length && i < skeleton->ParentIndices.Length && guard++ < 256;
             i = skeleton->ParentIndices[i])
            result = Compose(skeleton->ReferencePose[i], result);
        return result;
    }

    /// parent ∘ child (uniform scale assumed, as the game's skeletons have).
    public static hkQsTransformf Compose(in hkQsTransformf parent, in hkQsTransformf child)
    {
        var pr = Rotation(parent);
        var ps = Scale(parent);
        var t = Translation(parent) + Vector3.Transform(Translation(child) * ps, pr);
        var r = Quaternion.Normalize(pr * Rotation(child));
        return Make(t, r, ps * Scale(child));
    }

    public static hkQsTransformf Identity() => Make(Vector3.Zero, Quaternion.Identity, Vector3.One);

    public static hkQsTransformf Make(Vector3 translation, Quaternion rotation, Vector3 scale)
    {
        var t = default(hkQsTransformf);
        t.Translation.X = translation.X; t.Translation.Y = translation.Y; t.Translation.Z = translation.Z; t.Translation.W = 0;
        t.Rotation.X = rotation.X; t.Rotation.Y = rotation.Y; t.Rotation.Z = rotation.Z; t.Rotation.W = rotation.W;
        t.Scale.X = scale.X; t.Scale.Y = scale.Y; t.Scale.Z = scale.Z; t.Scale.W = 0;
        return t;
    }

    public static Vector3 Translation(in hkQsTransformf t) => new(t.Translation.X, t.Translation.Y, t.Translation.Z);
    public static Quaternion Rotation(in hkQsTransformf t) => new(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W);
    public static Vector3 Scale(in hkQsTransformf t) => new(t.Scale.X, t.Scale.Y, t.Scale.Z);

    public static Matrix4x4 Matrix(Vector3 at, Quaternion turn, Vector3 scale) =>
        Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(at);

    public static Matrix4x4 Matrix(in hkQsTransformf t) => Matrix(Translation(t), Rotation(t), Scale(t));

    /// A bone's turn and place only (its size taken out).
    public static Matrix4x4 Rigid(Matrix4x4 m) => Matrix(m.Translation, RigidTurn(m), Vector3.One);

    public static Quaternion RigidTurn(Matrix4x4 m)
    {
        var x = SafeNormal(new Vector3(m.M11, m.M12, m.M13), Vector3.UnitX);
        var y = SafeNormal(new Vector3(m.M21, m.M22, m.M23), Vector3.UnitY);
        var z = SafeNormal(new Vector3(m.M31, m.M32, m.M33), Vector3.UnitZ);
        var r = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r));
    }

    /// A bone turned by <paramref name="turn"/> round <paramref name="pivot"/>, and grown by <paramref name="grow"/>.
    public static hkQsTransformf Turned(in hkQsTransformf start, Vector3 pivot, Quaternion turn, float grow = 1f)
    {
        var at = pivot + Vector3.Transform((Translation(start) - pivot) * grow, turn);
        return Make(at, Quaternion.Normalize(turn * Rotation(start)), Scale(start) * grow);
    }

    /// Whether <paramref name="index"/> is <paramref name="root"/> or below it.
    public static bool Under(hkaPose* pose, int index, int root)
    {
        var parents = pose->Skeleton->ParentIndices;
        for (var i = index; i >= 0 && i < parents.Length; i = parents[i])
            if (i == root) return true;
        return false;
    }

    /// The bone's model-space transform as posed now, read without marking it changed (Slappy &amp; Grabby's Read/PeekModel).
    public static bool Read(hkaPose* pose, int index, out Vector3 at, out Quaternion rotation)
    {
        at = default;
        rotation = Quaternion.Identity;
        if (pose == null || pose->Skeleton == null || index < 0 || index >= pose->ModelPose.Length || index >= pose->Skeleton->Bones.Length)
            return false;
        hkQsTransformf t;
        if (pose->ModelInSync != 0)
            t = pose->ModelPose[index];
        else
        {
            var bone = At(pose, index);
            if (bone == null) return false;
            t = *bone;
        }
        at = Translation(t);
        rotation = Rotation(t);
        return float.IsFinite(at.X) && float.IsFinite(rotation.W);
    }

    /// A bone's turn at the skeleton's rest, in model space.
    public static bool ReferenceModelTurn(hkaPose* pose, int index, out Quaternion turn)
    {
        turn = Quaternion.Identity;
        if (pose == null || pose->Skeleton == null || index < 0) return false;
        var parents = pose->Skeleton->ParentIndices;
        var reference = pose->Skeleton->ReferencePose;
        if (index >= reference.Length) return false;
        var guard = 0;
        for (var i = index; i >= 0 && i < reference.Length && i < parents.Length && guard++ < 256; i = parents[i])
            turn = Quaternion.Normalize(Rotation(reference[i]) * turn);
        return float.IsFinite(turn.W);
    }

    /// The bone and every bone under it; bones come after their parents, so one pass finds them all.
    public static int[] Subtree(hkaPose* pose, int root)
    {
        var parents = pose->Skeleton->ParentIndices;
        var count = Math.Min(parents.Length, pose->ModelPose.Length);
        var list = new List<int> { root };
        var inTree = new HashSet<int> { root };
        for (var i = root + 1; i < count; i++)
            if (inTree.Contains(parents[i]))
            {
                inTree.Add(i);
                list.Add(i);
            }
        return list.ToArray();
    }

    /// Turns a bone and everything under it round <paramref name="pivot"/> (model space).
    public static void RotateSubtree(hkaPose* pose, int[] tree, Vector3 pivot, Quaternion turn)
    {
        if (turn == Quaternion.Identity || !float.IsFinite(turn.W)) return;
        foreach (var index in tree)
        {
            var bone = At(pose, index);
            if (bone == null) continue;
            var at = pivot + Vector3.Transform(Translation(*bone) - pivot, turn);
            var rotation = Quaternion.Normalize(turn * Rotation(*bone));
            bone->Translation.X = at.X; bone->Translation.Y = at.Y; bone->Translation.Z = at.Z;
            bone->Rotation.X = rotation.X; bone->Rotation.Y = rotation.Y; bone->Rotation.Z = rotation.Z; bone->Rotation.W = rotation.W;
        }
    }

    /// Moves a bone and everything under it (model space).
    public static void MoveSubtree(hkaPose* pose, int[] tree, Vector3 by)
    {
        if (by == Vector3.Zero || !float.IsFinite(by.X + by.Y + by.Z)) return;
        foreach (var index in tree)
        {
            var bone = At(pose, index);
            if (bone == null) continue;
            bone->Translation.X += by.X; bone->Translation.Y += by.Y; bone->Translation.Z += by.Z;
        }
    }

    /// The shortest turn taking direction <paramref name="from"/> to <paramref name="to"/>.
    public static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f) return Quaternion.Identity;
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Vector3.Dot(from, to);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            var axis = Vector3.Cross(from, Vector3.UnitX);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(from, Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1 + dot));
    }

    public static float SmoothStep(float x) => x * x * (3 - 2 * x);

    public static Vector3 SafeNormal(Vector3 v, Vector3 fallback) => v.LengthSquared() > 1e-10f ? Vector3.Normalize(v) : fallback;

    public static bool Same(in hkQsTransformf a, in hkQsTransformf b) =>
        a.Translation.X == b.Translation.X && a.Translation.Y == b.Translation.Y && a.Translation.Z == b.Translation.Z &&
        a.Rotation.X == b.Rotation.X && a.Rotation.Y == b.Rotation.Y && a.Rotation.Z == b.Rotation.Z && a.Rotation.W == b.Rotation.W &&
        a.Scale.X == b.Scale.X && a.Scale.Y == b.Scale.Y && a.Scale.Z == b.Scale.Z;

    public static bool Near(in hkQsTransformf a, in hkQsTransformf b)
    {
        const float at = 2e-4f, size = 1e-4f;
        if (MathF.Abs(a.Translation.X - b.Translation.X) > at || MathF.Abs(a.Translation.Y - b.Translation.Y) > at ||
            MathF.Abs(a.Translation.Z - b.Translation.Z) > at) return false;
        if (MathF.Abs(a.Scale.X - b.Scale.X) > size || MathF.Abs(a.Scale.Y - b.Scale.Y) > size || MathF.Abs(a.Scale.Z - b.Scale.Z) > size) return false;
        var dot = a.Rotation.X * b.Rotation.X + a.Rotation.Y * b.Rotation.Y + a.Rotation.Z * b.Rotation.Z + a.Rotation.W * b.Rotation.W;
        return MathF.Abs(dot) > 1 - 2e-6f;
    }
}

/// <summary>
/// What PoseKit wrote on one character's bones, so a frame the animation didn't re-pose starts from the animation's pose
/// rather than from last frame's change (Slappy &amp; Grabby's StartOf rule), and its bone names looked up once per skeleton.
/// </summary>
public sealed unsafe class BoneMemory
{
    private struct Written
    {
        public hkQsTransformf Base, Result, Drawn;
        public bool HasDrawn;
    }

    private nint skeleton;
    private int boneCount;
    private readonly Dictionary<string, int> names = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Written> last = [];
    private readonly Dictionary<int, Written> now = [];

    /// Frames a bone was found not re-posed (the frozen-pose rule taking effect), for the test's log.
    public int FrozenStarts { get; private set; }

    public int Index(hkaPose* pose, string name)
    {
        if (skeleton != (nint)pose->Skeleton || boneCount != pose->Skeleton->Bones.Length)
        {
            skeleton = (nint)pose->Skeleton;
            boneCount = pose->Skeleton->Bones.Length;
            names.Clear();
            last.Clear();
            for (var i = 0; i < boneCount; i++)
            {
                var boneName = pose->Skeleton->Bones[i].Name.String;
                if (!string.IsNullOrEmpty(boneName)) names.TryAdd(boneName, i);
            }
        }
        return names.GetValueOrDefault(name, -1);
    }

    /// The bone as the animation posed it this frame: last frame's base when the bone still holds what was written (or
    /// what was drawn after other plugins changed it), else the bone as it is now.
    public hkQsTransformf StartOf(int index, in hkQsTransformf current)
    {
        if (last.TryGetValue(index, out var w))
        {
            if (Bones.Same(current, w.Result) || Bones.Near(current, w.Result) || (w.HasDrawn && Bones.Near(current, w.Drawn)))
            {
                FrozenStarts++;
                return w.Base;
            }
        }
        return current;
    }

    public void Record(int index, in hkQsTransformf start, in hkQsTransformf result) =>
        now[index] = new Written { Base = start, Result = result };

    /// After the frame is drawn: the bones as other plugins left them, and this frame's writes become last frame's.
    public void AfterDraw(hkaPose* pose)
    {
        last.Clear();
        foreach (var (index, w) in now)
        {
            var copy = w;
            if (pose != null && (nint)pose->Skeleton == skeleton && index < pose->ModelPose.Length)
            {
                copy.Drawn = pose->ModelPose[index];
                copy.HasDrawn = true;
            }
            last[index] = copy;
        }
        now.Clear();
    }

    public void Forget()
    {
        last.Clear();
        now.Clear();
        skeleton = 0;
        FrozenStarts = 0;
    }
}
