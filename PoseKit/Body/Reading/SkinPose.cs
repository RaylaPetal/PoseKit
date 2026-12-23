using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Reading;

/// <summary>A body's skin as posed now, each point with the way it faces (S&amp;G's SkinNow with normals).</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static unsafe class SkinPose
{
    /// Every skin point in model space: moved by all its bones, by their weights, the way the game skins the mesh. False
    /// when nothing could be placed.
    public static bool Now(Body body, SkinCloud cloud, List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> output, List<int>? which = null)
    {
        output.Clear();
        which?.Clear();
        var pose = body.Pose;
        if (pose == null) return false;
        var count = cloud.BoneNames.Count;
        var ok = new bool[count];
        var curAt = new Vector3[count];
        var curTurn = new Quaternion[count];
        var grow = new Vector3[count];
        var restAt = new Vector3[count];
        var restUndo = new Quaternion[count];
        var spin = new Quaternion[count];
        for (var b = 0; b < count; b++)
        {
            var i = body.Index(cloud.BoneNames[b]);
            if (i < 0 || i >= pose->ModelPose.Length || !cloud.Rest.TryGetValue(cloud.BoneNames[b], out var rest)) continue;
            var t = pose->ModelPose[i];
            var scale = Bones.Scale(t);
            ok[b] = true;
            curAt[b] = Bones.Translation(t);
            curTurn[b] = Bones.Rotation(t);
            grow[b] = new Vector3(scale.X / MathF.Max(rest.Scale.X, 1e-4f), scale.Y / MathF.Max(rest.Scale.Y, 1e-4f), scale.Z / MathF.Max(rest.Scale.Z, 1e-4f));
            restAt[b] = rest.At;
            restUndo[b] = Quaternion.Inverse(rest.Turn);
            spin[b] = Quaternion.Normalize(curTurn[b] * restUndo[b]);
        }
        for (var index = 0; index < cloud.Vertices.Count; index++)
        {
            var v = cloud.Vertices[index];
            var sum = Vector3.Zero;
            var facing = Vector3.Zero;
            var total = 0f;
            for (var k = 0; k < v.Bones.Length; k++)
            {
                var b = v.Bones[k];
                if (!ok[b]) continue;
                var local = Vector3.Transform(v.Rest - restAt[b], restUndo[b]);
                sum += (curAt[b] + Vector3.Transform(local * grow[b], curTurn[b])) * v.Weights[k];
                facing += Vector3.Transform(v.RestNormal, spin[b]) * v.Weights[k];
                total += v.Weights[k];
            }
            if (total <= 0.01f) continue;
            output.Add((sum / total, facing.LengthSquared() > 1e-8f ? Vector3.Normalize(facing) : Vector3.Zero, v.Kind));
            which?.Add(index);
        }
        return output.Count > 0;
    }

    /// One skin point as posed now (model space) and the way it faces, moved by all its bones as <see cref="Now"/> does
    /// (S&amp;G's SkinPointNow).
    public static bool One(Body body, SkinCloud cloud, SkinVertex v, out Vector3 at, out Vector3 normal)
    {
        at = normal = default;
        var pose = body.Pose;
        if (pose == null) return false;
        var sum = Vector3.Zero;
        var facing = Vector3.Zero;
        var total = 0f;
        for (var k = 0; k < v.Bones.Length; k++)
        {
            var b = v.Bones[k];
            if (b < 0 || b >= cloud.BoneNames.Count) continue;
            var i = body.Index(cloud.BoneNames[b]);
            if (i < 0 || i >= pose->ModelPose.Length || !cloud.Rest.TryGetValue(cloud.BoneNames[b], out var rest)) continue;
            var t = pose->ModelPose[i];
            var scale = Bones.Scale(t);
            var turn = Bones.Rotation(t);
            var undo = Quaternion.Inverse(rest.Turn);
            var grow = new Vector3(scale.X / MathF.Max(rest.Scale.X, 1e-4f), scale.Y / MathF.Max(rest.Scale.Y, 1e-4f), scale.Z / MathF.Max(rest.Scale.Z, 1e-4f));
            sum += (Bones.Translation(t) + Vector3.Transform(Vector3.Transform(v.Rest - rest.At, undo) * grow, turn)) * v.Weights[k];
            facing += Vector3.Transform(v.RestNormal, Quaternion.Normalize(turn * undo)) * v.Weights[k];
            total += v.Weights[k];
        }
        if (total <= 0.01f) return false;
        at = sum / total;
        normal = facing.LengthSquared() > 1e-8f ? Vector3.Normalize(facing) : Vector3.Zero;
        return float.IsFinite(at.X + at.Y + at.Z);
    }
}
