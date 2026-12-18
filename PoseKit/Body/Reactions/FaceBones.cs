using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;

namespace PoseKit.Body.Reactions;

/// <summary>
/// The face skeleton (the partial skeleton with the jaw on it) and the frozen-pose memory for it. The pipeline remembers
/// the main pose only; the faces and the mouth both write the face, so they share this one memory: the first base and
/// the last result of each face bone written in a frame, and at the first face access of the next frame every bone still
/// holding that result goes back to its base. Slappy &amp; Grabby keeps one memory per feature, which can stack on a frozen
/// face when both write.
/// </summary>
public sealed unsafe class FaceBones
{
    private sealed class Memory
    {
        public nint Skeleton;
        public long Frame = -1;
        public readonly Dictionary<int, (hkQsTransformf Base, hkQsTransformf Result)> Last = [];
        public readonly Dictionary<int, (hkQsTransformf Base, hkQsTransformf Result)> Now = [];
        public Dictionary<string, int> Names = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<nint, Memory> memories = [];

    /// The face pose of a body, or null; the actor's memory brought up to this frame (last frame's writes put back).
    public hkaPose* Begin(Body body, long frame)
    {
        var pose = Find(body);
        if (!memories.TryGetValue(body.Actor, out var m))
        {
            if (memories.Count > 32) memories.Clear();
            memories[body.Actor] = m = new Memory();
        }
        if (pose == null) return null;
        if (m.Skeleton != (nint)pose->Skeleton)
        {
            m.Skeleton = (nint)pose->Skeleton;
            m.Last.Clear();
            m.Now.Clear();
            m.Names = new Dictionary<string, int>(StringComparer.Ordinal);
            var bones = pose->Skeleton->Bones;
            for (var i = 0; i < bones.Length; i++)
                if (bones[i].Name.String is { Length: > 0 } name) m.Names.TryAdd(name, i);
        }
        if (m.Frame != frame)
        {
            // Last frame's writes become what to undo; whatever still holds them wasn't posed again by the game.
            m.Last.Clear();
            foreach (var (k, v) in m.Now) m.Last[k] = v;
            m.Now.Clear();
            m.Frame = frame;
            foreach (var (index, w) in m.Last)
            {
                var bone = Bones.At(pose, index);
                if (bone != null && (Bones.Same(*bone, w.Result) || Bones.Near(*bone, w.Result))) *bone = w.Base;
            }
        }
        return pose;
    }

    /// Every remembered face whose actor isn't written this frame still gets last frame's writes undone.
    public void Settle(BodyFrame frame)
    {
        List<nint>? gone = null;
        foreach (var (actor, m) in memories)
        {
            if (m.Frame == frame.Number) continue;
            var body = frame.BodyOf(actor);
            if (body == null)
            {
                if (m.Now.Count == 0) (gone ??= []).Add(actor);
                continue;
            }
            Begin(body, frame.Number);
            if (m.Last.Count == 0 && m.Now.Count == 0) (gone ??= []).Add(actor);
        }
        if (gone != null)
            foreach (var actor in gone) memories.Remove(actor);
    }

    public int Index(Body body, string name) =>
        memories.TryGetValue(body.Actor, out var m) ? m.Names.GetValueOrDefault(name, -1) : -1;

    public IReadOnlyDictionary<string, int> Names(Body body) =>
        memories.TryGetValue(body.Actor, out var m) ? m.Names : new Dictionary<string, int>();

    /// A face bone as the game posed it, without changing anything: what PoseKit wrote over it taken off (for reading
    /// outside the face writers, such as the mouth's middle while the shaft is bent).
    public hkQsTransformf Peek(nint actor, int index, in hkQsTransformf current)
    {
        if (!memories.TryGetValue(actor, out var m)) return current;
        if (m.Now.TryGetValue(index, out var w) && (Bones.Same(current, w.Result) || Bones.Near(current, w.Result))) return w.Base;
        if (m.Last.TryGetValue(index, out w) && (Bones.Same(current, w.Result) || Bones.Near(current, w.Result))) return w.Base;
        return current;
    }

    /// Writes a face bone, keeping its first base this frame for the next frame's undo.
    public void Write(Body body, hkaPose* pose, int index, in hkQsTransformf result)
    {
        var bone = Bones.At(pose, index);
        if (bone == null || !float.IsFinite(result.Translation.X + result.Translation.Y + result.Translation.Z) || !float.IsFinite(result.Rotation.W)) return;
        if (!memories.TryGetValue(body.Actor, out var m)) return;
        var first = m.Now.TryGetValue(index, out var had) ? had.Base : *bone;
        *bone = result;
        m.Now[index] = (first, result);
    }

    /// The face's partial skeleton: the first one past the body's with the jaw bone (j_f_ago).
    public static hkaPose* Find(Body body)
    {
        var skeleton = body.Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null) return null;
        for (var p = 1; p < skeleton->PartialSkeletonCount; p++)
        {
            var pose = skeleton->PartialSkeletons[p].GetHavokPose(0);
            if (pose == null || pose->Skeleton == null || pose->ModelInSync == 0) continue;
            if (!hasJaw.TryGetValue((nint)pose->Skeleton, out var jaw))
            {
                if (hasJaw.Count > 128) hasJaw.Clear();
                var bones = pose->Skeleton->Bones;
                jaw = bones.Length <= 1024 && Bone(pose, "j_f_ago") >= 0;
                hasJaw[(nint)pose->Skeleton] = jaw;
            }
            if (jaw) return pose;
        }
        return null;
    }

    private static readonly Dictionary<nint, bool> hasJaw = [];

    /// The face's bone as it is now, without changing anything: for reading outside the pipeline (the mouth's middle).
    public static int Bone(hkaPose* pose, string name)
    {
        var bones = pose->Skeleton->Bones;
        for (var i = 0; i < bones.Length; i++)
            if (bones[i].Name.String == name) return i;
        return -1;
    }
}
