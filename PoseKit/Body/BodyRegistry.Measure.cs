using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body;

/// <summary>
/// How thick the penis really is (S&amp;G's PenisMeasure): read from the character's own models, the vertices that mostly
/// follow a shaft bone and how far they sit from that bone's own middle line. Done once per character in the background,
/// and again when what they're drawn with changes; also says whether a penis is drawn at all (S&amp;G's PenisShown).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): PenisMeasure.cs.</remarks>
public sealed unsafe partial class BodyRegistry
{
    private readonly ConcurrentDictionary<nint, float> measuredRadius = new();
    private readonly ConcurrentDictionary<nint, byte> measuring = new();
    private readonly ConcurrentDictionary<nint, bool> penisShown = new();
    private readonly ConcurrentDictionary<nint, long> penisAskedAt = new();
    private readonly ConcurrentDictionary<nint, string> measuredFrom = new();

    /// The last measuring's outcome in words, for the Debug panel.
    public string MeasureNote { get; private set; } = "";

    /// The shaft's measured radius (model units, half across); 0 while not measured or when nothing usable was found.
    public float MeasuredRadius(nint actor) => measuredRadius.TryGetValue(actor, out var r) ? r : 0f;

    /// Whether a penis is drawn: false with no shaft bones (or scaled away), else as the models have it; null while being
    /// measured. Asked often, so the signature is looked at a second apart at most.
    public bool? PenisShown(nint actor)
    {
        if (actor == 0 || Body.ForReading(actor) is not { } body || !DpsState.Chain(body, out _, out _)) return false;
        var now = Environment.TickCount64;
        if (!penisAskedAt.TryGetValue(actor, out var at) || now - at >= 1000)
        {
            penisAskedAt[actor] = now;
            RequestMeasure(actor);
        }
        return penisShown.TryGetValue(actor, out var shown) ? shown : null;
    }

    private void ForgetMeasure(nint actor)
    {
        measuredRadius.TryRemove(actor, out _);
        penisShown.TryRemove(actor, out _);
        penisAskedAt.TryRemove(actor, out _);
        measuredFrom.TryRemove(actor, out _);
    }

    public void ForgetMeasurements()
    {
        measuredRadius.Clear();
        penisShown.Clear();
        penisAskedAt.Clear();
        measuredFrom.Clear();
        MeasureNote = "";
    }

    /// Starts measuring (once per look): what's needed is collected here, the models are read in the background.
    public void RequestMeasure(nint actor)
    {
        if (actor == 0 || DrawnLalafell(actor)) return;
        var obj = (GameObject*)actor;
        var signature = Signature(obj);
        if (measuredRadius.ContainsKey(actor) && measuredFrom.TryGetValue(actor, out var was) && was != signature)
        {
            measuredRadius.TryRemove(actor, out _);
            penisShown.TryRemove(actor, out _);
        }
        if (measuredRadius.ContainsKey(actor) || !measuring.TryAdd(actor, 0)) return;
        measuredFrom[actor] = signature;
        try
        {
            var masks = new Dictionary<string, (uint Attributes, uint Shapes)>();
            var files = ModelFiles(obj, masks);
            var pose = Bones.Pose(obj, out _);
            var chains = new List<(string[] Names, Vector3[] Points)>();
            if (pose != null)
            {
                var index = new Dictionary<string, int>(StringComparer.Ordinal);
                var bones = pose->Skeleton->Bones;
                for (var i = 0; i < bones.Length; i++)
                    if (bones[i].Name.String is { Length: > 0 } n) index.TryAdd(n, i);
                foreach (var chain in BodyZones.PenisChains)
                {
                    var points = new List<Vector3>();
                    var names = new List<string>();
                    foreach (var bone in chain)
                    {
                        if (!index.TryGetValue(bone, out var i)) break;
                        points.Add(Bones.Translation(Bones.ReferenceModel(pose, i)));
                        names.Add(bone);
                    }
                    if (points.Count >= 2) chains.Add((names.ToArray(), points.ToArray()));
                }
            }
            if (files.Count == 0 || chains.Count == 0)
            {
                measuring.TryRemove(actor, out _);
                return;
            }
            Task.Run(() => Measure(actor, files, masks, chains));
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[body] Couldn't start measuring.");
            measuring.TryRemove(actor, out _);
        }
    }

    private void Measure(nint actor, List<string> files, Dictionary<string, (uint Attributes, uint Shapes)> masks, List<(string[] Names, Vector3[] Points)> chains)
    {
        try
        {
            var distances = new List<float>();
            var groups = new Dictionary<string, List<Vector3>>();
            int loaded = 0, withBones = 0, meshesUsing = 0;
            var firstProblem = "";
            var shaft = new Dictionary<string, (Vector3 From, Vector3 To)>();
            foreach (var (names, points) in chains)
                for (var i = 0; i < names.Length; i++)
                {
                    // Each bone's piece of the shaft: to the next bone (the last one: on as far again).
                    var to = i + 1 < points.Length ? points[i + 1] : points[i] + (points[i] - points[i - 1]);
                    shaft[names[i]] = (points[i], to);
                }
            foreach (var file in files)
            {
                MdlReader mdl;
                try
                {
                    var bytes = ReadModel(file);
                    if (bytes == null)
                    {
                        if (firstProblem.Length == 0) firstProblem = $"not found: {file}";
                        continue;
                    }
                    mdl = MdlReader.Read(bytes, shown: masks.TryGetValue(file, out var mask) ? mask : null);
                }
                catch (Exception ex)
                {
                    if (firstProblem.Length == 0) firstProblem = $"{Path.GetFileName(file)}: {ex.GetType().Name}: {ex.Message}";
                    continue;
                }
                loaded++;
                var hasShaft = false;
                foreach (var boneName in mdl.AllBones)
                    if (shaft.ContainsKey(boneName)) hasShaft = true;
                if (!hasShaft) continue;
                withBones++;
                foreach (var mesh in mdl.Meshes)
                {
                    var uses = false;
                    foreach (var bone in mesh.Bones)
                        if (shaft.ContainsKey(bone))
                        {
                            uses = true;
                            break;
                        }
                    if (!uses) continue;
                    meshesUsing++;
                    foreach (var (p, _, slots, weights) in mesh.Vertices)
                    {
                        // The bone this vertex mostly follows, and only if it's at least half of it.
                        var best = 0;
                        var count = Math.Min(slots.Length, weights.Length);
                        for (var k = 1; k < count; k++)
                            if (weights[k] > weights[best]) best = k;
                        if (count == 0 || weights[best] < 0.5f) continue;
                        var boneSlot = slots[best];
                        if (boneSlot >= mesh.Bones.Length || !shaft.ContainsKey(mesh.Bones[boneSlot])) continue;
                        var boneKey = mesh.Bones[boneSlot];
                        if (!groups.TryGetValue(boneKey, out var group)) groups[boneKey] = group = [];
                        group.Add(p);
                    }
                }
            }
            // Each bone's points against their own middle line (along the bone): a model sitting a little off the skeleton
            // (another race, a body mod) still measures right.
            foreach (var (boneKey, group) in groups)
            {
                if (group.Count < 8) continue;
                var piece = shaft[boneKey];
                var along = piece.To - piece.From;
                if (along.LengthSquared() < 1e-10f) continue;
                along = Vector3.Normalize(along);
                var middle = Vector3.Zero;
                foreach (var q in group) middle += q;
                middle /= group.Count;
                foreach (var q in group)
                {
                    var d = q - middle;
                    distances.Add((d - along * Vector3.Dot(d, along)).Length());
                }
            }
            var onShaft = 0;
            foreach (var group in groups.Values) onShaft += group.Count;
            // Drawn: enough shown vertices following the shaft bones (nothing read at all: taken as drawn).
            penisShown[actor] = onShaft >= 20 || loaded == 0;
            if (distances.Count < 20)
            {
                MeasureNote = $"No penis found: {files.Count} models, {loaded} read, {withBones} with shaft bones, {meshesUsing} meshes on them, " +
                              $"{distances.Count} points." + (firstProblem.Length > 0 ? $" First problem: {firstProblem}" : "");
                measuredRadius[actor] = 0;
                return;
            }
            distances.Sort();
            // The shaft's surface: most of its points sit about this far out (the middle of them; the head flares wider).
            var radius = distances[distances.Count / 2];
            if (radius is < 0.004f or > 0.05f)
            {
                MeasureNote = $"Measured {radius * 200:0.0} cm thick, which can't be right.";
                measuredRadius[actor] = 0;
                return;
            }
            measuredRadius[actor] = radius;
            MeasureNote = $"Measured from the model: {radius * 200:0.0} cm thick ({distances.Count} points).";
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[body] Measuring the penis failed.");
            penisShown[actor] = true;
            measuredRadius[actor] = 0;
            MeasureNote = "Couldn't read the model.";
        }
        finally
        {
            measuring.TryRemove(actor, out _);
        }
    }

    /// Where a character's skin points are now as drawn (model space), each moved by its bones by their weights, only the
    /// points <paramref name="keep"/> takes; <paramref name="which"/> gets the vertex of each (S&amp;G's SkinNow with a keep).
    public static bool SkinNow(GameObject* obj, SkinCloud cloud, List<Vector3> output, List<SkinVertex> which, Func<SkinVertex, bool> keep)
    {
        output.Clear();
        which.Clear();
        var pose = Bones.Pose(obj, out _);
        if (pose == null || pose->ModelInSync == 0) return false;
        var count = cloud.BoneNames.Count;
        var ok = new bool[count];
        var curAt = new Vector3[count];
        var curTurn = new Quaternion[count];
        var grow = new Vector3[count];
        var restAt = new Vector3[count];
        var restUndo = new Quaternion[count];
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var skeletonBones = pose->Skeleton->Bones;
        for (var i = 0; i < skeletonBones.Length; i++)
            if (skeletonBones[i].Name.String is { Length: > 0 } n) index.TryAdd(n, i);
        for (var b = 0; b < count; b++)
        {
            var name = cloud.BoneNames[b];
            if (!cloud.Rest.TryGetValue(name, out var rest) || !index.TryGetValue(name, out var i) || i >= pose->ModelPose.Length) continue;
            var t = pose->ModelPose[i];
            var scale = Bones.Scale(t);
            ok[b] = true;
            curAt[b] = Bones.Translation(t);
            curTurn[b] = Bones.Rotation(t);
            grow[b] = new Vector3(scale.X / MathF.Max(rest.Scale.X, 1e-4f), scale.Y / MathF.Max(rest.Scale.Y, 1e-4f), scale.Z / MathF.Max(rest.Scale.Z, 1e-4f));
            restAt[b] = rest.At;
            restUndo[b] = Quaternion.Inverse(rest.Turn);
        }
        foreach (var v in cloud.Vertices)
        {
            if (!keep(v)) continue;
            var sum = Vector3.Zero;
            var total = 0f;
            for (var k = 0; k < v.Bones.Length; k++)
            {
                var b = v.Bones[k];
                if (b < 0 || b >= count || !ok[b]) continue;
                var local = Vector3.Transform(v.Rest - restAt[b], restUndo[b]);
                sum += (curAt[b] + Vector3.Transform(local * grow[b], curTurn[b])) * v.Weights[k];
                total += v.Weights[k];
            }
            if (total <= 0.01f) continue;
            output.Add(sum / total);
            which.Add(v);
        }
        return true;
    }
}
