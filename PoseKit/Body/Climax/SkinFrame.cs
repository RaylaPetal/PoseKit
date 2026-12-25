using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Climax;

/// <summary>
/// One body's skin for the cum, frame by frame: a point where it is now (moved by all its bones, by their weights, the way
/// the game skins the mesh), and the point a path hits. Bones are read once a frame; all points are posed only on a frame
/// something flies past the body, into a grid so each path looks only at the skin near it (S&amp;G looks through patches
/// of skin kept per bone for the same reason).
/// </summary>
/// <remarks>The hit rule and what cum never sticks to are Slappy &amp; Grabby's ShotHitSkin (GPL-3.0, see
/// THIRD-PARTY-NOTICES.md).</remarks>
public sealed unsafe class SkinFrame
{
    private const float Cell = 0.04f;
    private const float ThroughWithin = 0.03f;
    private const int Buckets = 4096;

    public readonly Body Body;
    private SkinCloud? cloud;
    private long frame = -1, gridFrame = -1;
    private bool ok;
    private bool[] boneOk = [];
    private Vector3[] curAt = [], grow = [], restAt = [];
    private Quaternion[] curTurn = [], restUndo = [], spin = [];
    private bool[] lands = [];
    private Vector3[] posed = [], posedNormal = [];
    private bool[] posedOk = [];
    private readonly int[] bucketStart = new int[Buckets + 1];
    private int[] bucketItems = [];
    private int[] bucketOf = [];

    internal SkinFrame(nint actor) => Body = new Body(actor);

    public int Points => cloud?.Vertices.Count ?? 0;
    public bool Valid => ok;

    /// The body's pose was read this frame, skin or no skin.
    public bool BodyOk { get; private set; }

    /// Reads the body's bones for this frame (once); false when it isn't drawn or its skin isn't read.
    internal bool Begin(long number, SkinCloud? now)
    {
        if (frame == number) return ok;
        frame = number;
        ok = false;
        BodyOk = Body.Begin();
        if (!BodyOk || now == null || !now.Done) return false;
        if (!ReferenceEquals(cloud, now))
        {
            cloud = now;
            restNearest.Clear();
            var bones = now.BoneNames.Count;
            boneOk = new bool[bones];
            curAt = new Vector3[bones];
            grow = new Vector3[bones];
            restAt = new Vector3[bones];
            curTurn = new Quaternion[bones];
            restUndo = new Quaternion[bones];
            spin = new Quaternion[bones];
            rawAt = new Vector3[bones];
            rawScale = new Vector3[bones];
            rawTurn = new Quaternion[bones];
            fixAt = new Vector3[bones];
            fixGrow = new Vector3[bones];
            fixTurn = new Quaternion[bones];
            fixOk = new bool[bones];
            drawnAt = new Vector3[bones];
            drawnScale = new Vector3[bones];
            held = new bool[bones];
            fixSaid = false;
            var genital = new bool[bones];
            for (var b = 0; b < bones; b++)
            {
                var n = now.BoneNames[b];
                genital[b] = n.StartsWith("iv_ochinko", StringComparison.Ordinal) || n.StartsWith("iv_funyachin", StringComparison.Ordinal) ||
                             n.StartsWith("iv_kintama", StringComparison.Ordinal) || n.StartsWith("iv_tama", StringComparison.Ordinal);
            }
            // No one's shaft, nor a hand (it never sticks there: it slides off, on by), nor anything hung on a penis's or
            // testicle's bones; hair, ears and tails it passes by: skin only.
            var headRest = now.Rest.TryGetValue("j_kao", out var kaoRest) ? kaoRest.At : new Vector3(0, 1.5f, 0);
            lands = new bool[now.Vertices.Count];
            for (var i = 0; i < lands.Length; i++)
            {
                var v = now.Vertices[i];
                var land = v.Kind is not (ZoneKind.Penis or ZoneKind.Balls or ZoneKind.Hand or ZoneKind.Hair or ZoneKind.Ears or ZoneKind.Tail);
                for (var w = 0; land && w < v.Bones.Length; w++)
                    if (v.Weights[w] > 0.25f && v.Bones[w] < bones && genital[v.Bones[w]]) land = false;
                // On the head, only the face: scalp and hair points aren't where the drawn hair is.
                if (land && OnHead(v) && (OnHair(v) || !FaceLike(v, headRest))) land = false;
                lands[i] = land;
            }
            posed = new Vector3[lands.Length];
            posedNormal = new Vector3[lands.Length];
            posedOk = new bool[lands.Length];
            bucketItems = new int[lands.Length];
            bucketOf = new int[lands.Length];
            gridFrame = -1;
            parts = null;
        }
        var pose = Body.Pose;
        var carried = CarryFix(pose);
        for (var b = 0; b < boneOk.Length; b++)
        {
            boneOk[b] = false;
            var i = Body.Index(now.BoneNames[b]);
            if (i < 0 || i >= pose->ModelPose.Length || !now.Rest.TryGetValue(now.BoneNames[b], out var rest)) continue;
            var t = pose->ModelPose[i];
            var scale = Bones.Scale(t);
            boneOk[b] = true;
            rawAt[b] = Bones.Translation(t);
            rawTurn[b] = Bones.Rotation(t);
            rawScale[b] = scale;
            // As it was drawn last frame, not as it is now: see After. Not when the game didn't pose it again since (a
            // held frame, a far character posed every other frame): it's still as drawn, and the difference would go on
            // twice (S&G's StartOf has the same rule).
            held[b] = Vector3.DistanceSquared(rawAt[b], drawnAt[b]) < 1e-8f && Vector3.DistanceSquared(rawScale[b], drawnScale[b]) < 1e-6f;
            var late = fixOk[b] && !held[b];
            curAt[b] = late ? rawAt[b] + (carried ? allFix[i] : fixAt[b]) : rawAt[b];
            curTurn[b] = late ? Quaternion.Normalize(fixTurn[b] * rawTurn[b]) : rawTurn[b];
            if (late) scale *= fixGrow[b];
            grow[b] = new Vector3(scale.X / MathF.Max(rest.Scale.X, 1e-4f), scale.Y / MathF.Max(rest.Scale.Y, 1e-4f), scale.Z / MathF.Max(rest.Scale.Z, 1e-4f));
            restAt[b] = rest.At;
            restUndo[b] = Quaternion.Inverse(rest.Turn);
            spin[b] = Quaternion.Normalize(curTurn[b] * restUndo[b]);
        }
        ok = true;
        return true;
    }

    /// The whole skeleton, for what a reshaping moves: a bone under a scaled one is moved along its parent, so how far
    /// it was moved turns with the parent as the body moves. Put on as last frame's model-space difference, cum on a
    /// thick thigh or below it was off by the parent's turn since, a few millimetres in and out of the skin with every
    /// thrust. Kept instead as each bone's move beyond its parent's, in the parent's own turn, and built up again from
    /// this frame's bones.
    private Vector3[] allRawAt = [], allRel = [], allFix = [], allMove = [];
    private Quaternion[] allRawTurn = [];
    private bool relOk;

    /// Reads every bone as posed now and, with a reshaping measured, where it moves each of them this frame.
    private bool CarryFix(hkaPose* pose)
    {
        var n = pose->ModelPose.Length;
        var parents = pose->Skeleton->ParentIndices;
        if (parents.Length < n) return false;
        if (allRawAt.Length != n)
        {
            allRawAt = new Vector3[n];
            allRel = new Vector3[n];
            allFix = new Vector3[n];
            allMove = new Vector3[n];
            allRawTurn = new Quaternion[n];
            relOk = false;
        }
        for (var i = 0; i < n; i++)
        {
            var t = pose->ModelPose[i];
            allRawAt[i] = Bones.Translation(t);
            allRawTurn[i] = Bones.Rotation(t);
        }
        if (!relOk) return false;
        // Parents come before their children in the skeleton.
        for (var i = 0; i < n; i++)
        {
            var parent = parents[i];
            allFix[i] = parent >= 0 && parent < i ? allFix[parent] + Vector3.Transform(allRel[i], allRawTurn[parent]) : allRel[i];
        }
        return true;
    }

    /// After drawing: each bone's move beyond its parent's, in the parent's turn as it was read.
    private void MeasureFix(hkaPose* pose)
    {
        var n = pose->ModelPose.Length;
        var parents = pose->Skeleton->ParentIndices;
        if (allRawAt.Length != n || parents.Length < n) return;
        for (var i = 0; i < n; i++)
        {
            var move = Bones.Translation(pose->ModelPose[i]) - allRawAt[i];
            if (!float.IsFinite(move.X + move.Y + move.Z) || move.Length() > 0.6f)
            {
                relOk = false;
                return;
            }
            allMove[i] = move;
        }
        for (var i = 0; i < n; i++)
        {
            var parent = parents[i];
            allRel[i] = parent >= 0 && parent < i ? Vector3.Transform(allMove[i] - allMove[parent], Quaternion.Inverse(allRawTurn[parent])) : allMove[i];
        }
        relOk = true;
    }

    private Vector3[] rawAt = [], rawScale = [], fixAt = [], fixGrow = [], drawnAt = [], drawnScale = [];
    private Quaternion[] rawTurn = [], fixTurn = [];
    private bool[] fixOk = [], held = [];
    private bool fixSaid;

    /// After the body is drawn: what moved or resized each bone since it was read. Customize+ reshapes a body (wider
    /// hips, thicker thighs, another head size) after the bone stage, every frame, so the bones as read are the unshaped
    /// body's and cum laid on them ends up inside thick thighs or in the air by a smaller head. The difference, measured
    /// here, is put on the next frame's bones.
    internal void After(long number)
    {
        if (frame != number || !ok || cloud == null || fixOk.Length != boneOk.Length || !Body.Begin()) return;
        var pose = Body.Pose;
        var changed = 0;
        var most = 1f;
        var which = new System.Text.StringBuilder();
        // Not on a frame the game didn't pose it again: read and drawn are the same then, and nothing would be measured.
        var posedAgain = false;
        for (var b = 0; b < boneOk.Length; b++) posedAgain |= boneOk[b] && !held[b];
        if (posedAgain) MeasureFix(pose);
        for (var b = 0; b < boneOk.Length; b++)
        {
            if (!boneOk[b])
            {
                fixOk[b] = false;
                continue;
            }
            var i = Body.Index(cloud.BoneNames[b]);
            if (i < 0 || i >= pose->ModelPose.Length) continue;
            var t = pose->ModelPose[i];
            // Not posed again this frame: nothing new to measure, and what was measured still holds for when it is.
            if (held[b]) continue;
            fixOk[b] = false;
            drawnAt[b] = Bones.Translation(t);
            drawnScale[b] = Bones.Scale(t);
            var move = Bones.Translation(t) - rawAt[b];
            var turn = Quaternion.Normalize(Bones.Rotation(t) * Quaternion.Inverse(rawTurn[b]));
            var scale = Bones.Scale(t);
            var size = new Vector3(scale.X / MathF.Max(MathF.Abs(rawScale[b].X), 1e-4f), scale.Y / MathF.Max(MathF.Abs(rawScale[b].Y), 1e-4f),
                scale.Z / MathF.Max(MathF.Abs(rawScale[b].Z), 1e-4f));
            if (!float.IsFinite(move.X + move.Y + move.Z + turn.W + size.X + size.Y + size.Z) || move.Length() > 0.6f || size.X is < 0.1f or > 10f ||
                size.Y is < 0.1f or > 10f || size.Z is < 0.1f or > 10f)
                continue;
            fixAt[b] = move;
            fixTurn[b] = turn;
            fixGrow[b] = size;
            fixOk[b] = true;
            if (move.Length() > 0.002f || MathF.Abs(size.X - 1f) + MathF.Abs(size.Y - 1f) + MathF.Abs(size.Z - 1f) > 0.02f)
            {
                if (!fixSaid) which.Append($" {cloud.BoneNames[b]}(x{MathF.Max(size.X, MathF.Max(size.Y, size.Z)):0.##} {move.Length() * 100f:0.#}cm)");
                changed++;
                most = MathF.Max(most, MathF.Max(size.X, MathF.Max(size.Y, size.Z)));
            }
        }
        Body.End();
        if (changed > 0 && !fixSaid)
        {
            fixSaid = true;
            Plugin.Log.Information($"[body] skin of {Body.Actor:X}: {changed} bones reshaped after the bone stage (largest x{most:0.00}); cum follows the drawn shape:{which}");
        }
    }

    private readonly Dictionary<Vector3, int> restNearest = [];

    /// Where a skin point is in the rest pose: what a kept piece is found by again on another skin.
    public bool RestOf(int vertex, out Vector3 rest)
    {
        rest = default;
        if (cloud == null || vertex < 0 || vertex >= cloud.Vertices.Count) return false;
        rest = cloud.Vertices[vertex].Rest;
        return true;
    }

    /// The point cum can lie on nearest a place in the rest pose, within so far of it; -1 when this skin has none there
    /// (clothes cover it now).
    public int NearestLand(Vector3 rest, float within)
    {
        if (!ok || cloud == null) return -1;
        var best = within * within;
        var found = -1;
        for (var i = 0; i < cloud.Vertices.Count && i < lands.Length; i++)
        {
            if (!lands[i]) continue;
            var d = Vector3.DistanceSquared(cloud.Vertices[i].Rest, rest);
            if (d <= best) (best, found) = (d, i);
        }
        return found;
    }

    /// The skin point nearest a place in the rest pose (a fluid's picked spot), not on a hand, hair or genitals; -1 with
    /// no skin read. Looked up once for each place and skin.
    public int NearestRest(Vector3 rest)
    {
        if (!ok || cloud == null) return -1;
        if (restNearest.TryGetValue(rest, out var known)) return known;
        var best = float.MaxValue;
        var found = -1;
        for (var i = 0; i < cloud.Vertices.Count; i++)
        {
            var v = cloud.Vertices[i];
            if (v.Kind is ZoneKind.Hand or ZoneKind.Hair or ZoneKind.Penis or ZoneKind.Balls) continue;
            var d = Vector3.DistanceSquared(v.Rest, rest);
            if (d < best) (best, found) = (d, i);
        }
        if (restNearest.Count > 16) restNearest.Clear();
        restNearest[rest] = found;
        return found;
    }

    /// The parts a cover is spread over, and how much of it each gets: breasts, torso (belly and back), butt, thighs, the
    /// rest of the limbs, the face, and round the mouth (lips and chin).
    private static readonly float[] PartShare = [0.22f, 0.28f, 0.12f, 0.22f, 0.05f, 0.06f, 0.05f];
    private List<int>[]? parts;
    private (Vector3 Lo, Vector3 Hi)[] partBox = [];

    /// A point on the head that's the face's own skin: facing forward, between the chin and the brow. The rest of what
    /// follows the head bone is scalp and hair, where the drawn hair is somewhere else and cum would hang in the air.
    private static bool FaceLike(SkinVertex v, Vector3 head) =>
        v.RestNormal.Z > 0.45f && v.Rest.Y > head.Y + 0.015f && v.Rest.Y < head.Y + 0.125f && MathF.Abs(v.Rest.X) < 0.075f;

    /// Follows the head: its bone, the face's own, the jaw, or hair and ears (which never take cum).
    private static bool OnHead(SkinVertex v) => v.Kind == ZoneKind.Skin && (v.PartBone.StartsWith("j_kao", StringComparison.Ordinal) ||
        v.PartBone.StartsWith("j_f_", StringComparison.Ordinal) || v.PartBone.StartsWith("j_ago", StringComparison.Ordinal) || OnHair(v));

    private static bool OnHair(SkinVertex v) => v.PartBone.StartsWith("j_kami", StringComparison.Ordinal) || v.PartBone.StartsWith("j_ex_", StringComparison.Ordinal) ||
        v.PartBone.StartsWith("j_mimi", StringComparison.Ordinal) || v.PartBone.StartsWith("j_zer", StringComparison.Ordinal);

    /// A skin point cum can land on, picked by body part (most on the breasts, torso and thighs) and evenly within one,
    /// not by how finely it's meshed; -1 with no skin read.
    public int RandomLand(Random random)
    {
        if (!ok || cloud == null || lands.Length == 0) return -1;
        if (parts == null)
        {
            parts = [[], [], [], [], [], [], []];
            partBox = new (Vector3, Vector3)[parts.Length];
            for (var k = 0; k < parts.Length; k++) partBox[k] = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            var head = cloud.Rest.TryGetValue("j_kao", out var kao) ? kao.At : new Vector3(0, 1.5f, 0);
            for (var i = 0; i < lands.Length; i++)
            {
                if (!lands[i]) continue;
                var v = cloud.Vertices[i];
                var part = v.Kind switch
                {
                    ZoneKind.Breasts => 0,
                    ZoneKind.Body or ZoneKind.Belly => 1,
                    ZoneKind.Butt => 2,
                    ZoneKind.Thighs => 3,
                    _ => !OnHead(v) ? 4 : MathF.Abs(v.Rest.X) < 0.03f && v.Rest.Y < head.Y + 0.06f ? 6 : 5,
                };
                parts[part].Add(i);
                partBox[part] = (Vector3.Min(partBox[part].Lo, v.Rest), Vector3.Max(partBox[part].Hi, v.Rest));
            }
        }
        var roll = random.NextSingle();
        var pick = 0;
        for (; pick < PartShare.Length - 1 && roll > PartShare[pick]; pick++) roll -= PartShare[pick];
        // A body with none of that part (no breasts read, say): the torso's instead.
        for (var tries = 0; tries < parts.Length && parts[pick].Count == 0; tries++) pick = tries == 0 ? 1 : (pick + 1) % parts.Length;
        var list = parts[pick];
        if (list.Count == 0) return -1;
        var (lo, hi) = partBox[pick];
        var want = lo + (hi - lo) * new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
        var best = float.MaxValue;
        var found = -1;
        for (var tries = 0; tries < 120; tries++)
        {
            var i = list[random.Next(list.Count)];
            var d = Vector3.DistanceSquared(cloud.Vertices[i].Rest, want);
            if (d < best) (best, found) = (d, i);
        }
        return found;
    }

    /// A skin point now and its facing, in the body's model space.
    public bool Point(int index, out Vector3 at, out Vector3 normal)
    {
        at = normal = default;
        if (!ok || cloud == null || index < 0 || index >= cloud.Vertices.Count) return false;
        var v = cloud.Vertices[index];
        var sum = Vector3.Zero;
        var facing = Vector3.Zero;
        var total = 0f;
        for (var k = 0; k < v.Bones.Length; k++)
        {
            var b = v.Bones[k];
            if (b < 0 || b >= boneOk.Length || !boneOk[b]) continue;
            var local = Vector3.Transform(v.Rest - restAt[b], restUndo[b]);
            sum += (curAt[b] + Vector3.Transform(local * grow[b], curTurn[b])) * v.Weights[k];
            facing += Vector3.Transform(v.RestNormal, spin[b]) * v.Weights[k];
            total += v.Weights[k];
        }
        if (total <= 0.01f) return false;
        at = sum / total;
        normal = facing.LengthSquared() > 1e-8f ? Vector3.Normalize(facing) : Vector3.UnitY;
        return float.IsFinite(at.X + at.Y + at.Z);
    }

    /// A skin point now (world) and its facing, smoothed with the points round it (one point's can lean off the surface).
    public bool Spot(int vertex, int[] around, out Vector3 at, out Vector3 normal)
    {
        at = normal = default;
        if (!Point(vertex, out var spot, out var facing)) return false;
        var smooth = facing;
        foreach (var other in around)
            if (Point(other, out _, out var otherFacing) && Vector3.Dot(otherFacing, facing) > 0.3f) smooth += otherFacing;
        smooth = smooth.LengthSquared() > 1e-8f ? Vector3.Normalize(smooth) : facing;
        normal = Vector3.Transform(smooth, Body.RootTurn);
        normal = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
        at = Body.RootAt + Vector3.Transform(spot * Body.Size, Body.RootTurn);
        return true;
    }

    /// The skin points nearest one at rest, a couple of centimetres round it: for its smoothed facing.
    public int[] Around(int vertex)
    {
        if (cloud == null || vertex < 0 || vertex >= cloud.Vertices.Count) return [];
        var centre = cloud.Vertices[vertex].Rest;
        var near = new List<(float D, int I)>();
        for (var i = 0; i < cloud.Vertices.Count; i++)
        {
            if (i == vertex) continue;
            var d = Vector3.DistanceSquared(cloud.Vertices[i].Rest, centre);
            if (d < 0.025f * 0.025f) near.Add((d, i));
        }
        near.Sort((a, b) => a.D.CompareTo(b.D));
        var take = Math.Min(8, near.Count);
        var result = new int[take];
        for (var i = 0; i < take; i++) result[i] = near[i].I;
        return result;
    }

    /// Where a run of cum would go from a skin point: point after point down the body as it's posed now, each the
    /// neighbour that's furthest down, until there's none lower (the underside of a breast, the floor side of a thigh).
    public int[] Run(int vertex, int steps)
    {
        if (!ok || cloud == null || !Point(vertex, out var at, out var facing)) return [];
        var down = Vector3.Transform(-Vector3.UnitY, Quaternion.Inverse(Body.RootTurn));
        var run = new List<int>();
        var here = vertex;
        for (var step = 0; step < steps; step++)
        {
            var rest = cloud.Vertices[here].Rest;
            var best = -1;
            var bestFall = 0.006f;
            var bestAt = at;
            var bestFacing = facing;
            for (var i = 0; i < lands.Length; i++)
            {
                if (!lands[i] || i == here || Vector3.DistanceSquared(cloud.Vertices[i].Rest, rest) > 0.045f * 0.045f) continue;
                if (!Point(i, out var p, out var pFacing)) continue;
                var gap = p - at;
                var far = gap.Length();
                if (far is < 0.008f or > 0.05f) continue;
                // Along the skin only: not off an overhang (under a breast, off the chin) to the skin below it, which
                // drew a line hanging in the air.
                if (Vector3.Dot(facing, pFacing) < 0.5f || MathF.Abs(Vector3.Dot(gap, facing)) > far * 0.55f) continue;
                // Mostly down, not sideways: a run doesn't wander round the body.
                var fall = Vector3.Dot(gap, down);
                if (fall < far * 0.6f || fall <= bestFall) continue;
                (best, bestFall, bestAt, bestFacing) = (i, fall, p, pFacing);
            }
            if (best < 0) break;
            run.Add(best);
            here = best;
            at = bestAt;
            facing = bestFacing;
        }
        return run.ToArray();
    }

    private static int Bucket(int x, int y, int z) => ((x * 73856093) ^ (y * 19349663) ^ (z * 83492791)) & (Buckets - 1);

    private void BuildGrid()
    {
        gridFrame = frame;
        Array.Clear(bucketStart);
        for (var i = 0; i < lands.Length; i++)
        {
            posedOk[i] = lands[i] && Point(i, out posed[i], out posedNormal[i]);
            if (!posedOk[i]) continue;
            var p = posed[i];
            bucketOf[i] = Bucket((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));
            bucketStart[bucketOf[i] + 1]++;
        }
        for (var b = 0; b < Buckets; b++) bucketStart[b + 1] += bucketStart[b];
        Span<int> next = stackalloc int[Buckets];
        for (var i = 0; i < lands.Length; i++)
        {
            if (!posedOk[i]) continue;
            var b = bucketOf[i];
            bucketItems[bucketStart[b] + next[b]++] = i;
        }
    }

    /// A piece's path this frame (world) against the skin: the point it hits, the nearest to the path that faces it and is
    /// within <paramref name="reach"/>.
    public bool Hit(Vector3 from, Vector3 to, float reach, out int vertex, out Vector3 at, out Vector3 normal)
    {
        vertex = -1;
        at = normal = default;
        if (!ok) return false;
        var size = Body.Size;
        var undo = Quaternion.Inverse(Body.RootTurn);
        // The path in their model space.
        var a = Vector3.Transform(from - Body.RootAt, undo) / size;
        var b = Vector3.Transform(to - Body.RootAt, undo) / size;
        var near = reach / size;
        // PoseKit's own: the skin is only its points, and on a big or reshaped body they lie further apart than the reach,
        // so a piece went between them, through the body and on to the floor behind. One that passes through the skin's
        // surface between points (from outside, coming at it) lands on the nearest of them.
        var through = MathF.Max(near, ThroughWithin / size);
        var lo = Vector3.Min(a, b) - new Vector3(through);
        var hi = Vector3.Max(a, b) + new Vector3(through);
        // Nowhere near the body: nothing to pose.
        if (Vector3.Distance((a + b) / 2f, new Vector3(0, 1, 0)) > 3f + near + Vector3.Distance(a, b)) return false;
        if (gridFrame != frame) BuildGrid();
        var ab = b - a;
        var abLength2 = MathF.Max(ab.LengthSquared(), 1e-10f);
        var best = float.MaxValue;
        var found = -1;
        var bestThrough = float.MaxValue;
        var foundThrough = -1;
        var abLength = MathF.Sqrt(abLength2);
        void Look(int index)
        {
            if (!posedOk[index]) return;
            var p = posed[index];
            var along = Math.Clamp(Vector3.Dot(p - a, ab) / abLength2, 0f, 1f);
            var d = Vector3.Distance(p, a + ab * along);
            if (d > near)
            {
                var n = posedNormal[index];
                var before = Vector3.Dot(a - p, n);
                var after = Vector3.Dot(b - p, n);
                if (before <= 0f || after > 0f || Vector3.Dot(n, ab) > -0.3f * abLength) return;
                var across = Vector3.Distance(a + ab * (before / (before - after)), p);
                if (across > through || across >= bestThrough) return;
                bestThrough = across;
                foundThrough = index;
                return;
            }
            if (d >= best) return;
            // Coming at it from inside: no, unless it starts right at the skin (a tip pressed to it).
            if (Vector3.Dot(posedNormal[index], ab) > 0.2f * MathF.Sqrt(abLength2) && Vector3.Distance(p, a) > 0.025f / size) return;
            best = d;
            found = index;
        }
        int x0 = (int)MathF.Floor(lo.X / Cell), x1 = (int)MathF.Floor(hi.X / Cell);
        int y0 = (int)MathF.Floor(lo.Y / Cell), y1 = (int)MathF.Floor(hi.Y / Cell);
        int z0 = (int)MathF.Floor(lo.Z / Cell), z1 = (int)MathF.Floor(hi.Z / Cell);
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 600)
        {
            for (var i = 0; i < posedOk.Length; i++) Look(i);
        }
        else
        {
            for (var x = x0; x <= x1; x++)
                for (var y = y0; y <= y1; y++)
                    for (var z = z0; z <= z1; z++)
                    {
                        var bucket = Bucket(x, y, z);
                        for (var k = bucketStart[bucket]; k < bucketStart[bucket + 1]; k++) Look(bucketItems[k]);
                    }
        }
        if (found < 0) found = foundThrough;
        if (found < 0) return false;
        vertex = found;
        at = Body.RootAt + Vector3.Transform(posed[found] * size, Body.RootTurn);
        normal = Vector3.Transform(posedNormal[found], Body.RootTurn);
        normal = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
        return true;
    }

    internal void End() => Body.End();
}
