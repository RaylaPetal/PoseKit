using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace PoseKit.Body.Reading;

/// <summary>One point of a character's skin, kept in the rest pose with the bones it's weighted to.</summary>
public sealed class SkinVertex
{
    public Vector3 Rest;
    public Vector3 RestNormal;
    public int[] Bones = [];
    public float[] Weights = [];
    public ZoneKind Kind;
    /// Penis: how far along the shaft (0 the base, 1 the last joint; past 1, the tip).
    public float T = float.NaN;
    /// Penis: which chain (0 erect, 1 flaccid).
    public int Chain = -1;
    public string PartBone = "";
}

/// <summary>A point of the character's own hand skin: blended over the bones it's weighted to (at a knuckle it bends with
/// both), each bone's share kept in that bone's own space at rest (S&amp;G's HandPoint).</summary>
public sealed class HandPoint
{
    /// The bone it follows most: which finger, or the palm.
    public string Top = "";
    public string[] Bones = [];
    public Vector3[] Locals = [];
    public float[] Weights = [];
    public Vector3 Rest;
}

/// <summary>
/// A character's skin as read from every model it's drawn with: the points that follow the parts the body features use,
/// in the skeleton's rest pose. Read once per outfit, race and set of shown parts.
/// </summary>
public sealed class SkinCloud
{
    public readonly List<string> BoneNames = [];
    public readonly Dictionary<string, (Vector3 At, Quaternion Turn, Vector3 Scale)> Rest = new(StringComparer.Ordinal);
    public readonly List<SkinVertex> Vertices = [];
    public readonly Dictionary<string, (uint Attributes, uint Shapes)> Masks = new(StringComparer.Ordinal);
    public readonly Dictionary<string, string> Parents = new(StringComparer.Ordinal);
    public ushort Race;
    public string Note = "";
    public volatile bool Done;
    public string Signature = "";
    public long CheckedAt;
    public float[] ChainLength = [];

    /// Each hand's own skin (0 left, 1 right), for fingers that close until they touch; empty when no model has a real hand.
    public readonly List<HandPoint>[] Hand = [[], []];

    /// The lip's and the tongue's skin, for the drool's picked spot (S&amp;G's DroolSurface).
    public readonly DroolSurface Lip = new(), Tongue = new();

    /// Each palm's skin depth off its middle, measured once (HandSkin.PalmDepth); -1 not measured yet, 0 unknown.
    public readonly float[] PalmDepth = [-1f, -1f];

    /// How the drawn model shows a penis: -1 none, 0 erect, 1 flaccid (S&amp;G's PenisModeOf), counted once when read.
    public int PenisMode { get; private set; } = -1;

    public void CountPenis()
    {
        int erect = 0, flaccid = 0;
        foreach (var v in Vertices)
        {
            if (v.Kind != ZoneKind.Penis) continue;
            if (v.Chain == 1) flaccid++;
            else erect++;
        }
        PenisMode = erect == 0 && flaccid == 0 ? -1 : flaccid > erect ? 1 : 0;
    }
}

/// <summary>
/// The part of reading a skin that needs no game: models parsed, each vertex classified by the part bone it follows most,
/// reshaped for the character's race, the model covering each part best chosen and thinned (Slappy &amp; Grabby's LoadSkin,
/// without its touch areas, which belong to its grab features). Runs off the framework thread.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static class SkinLoader
{
    private const int MaxPointsPerPart = 1500;
    private const float CoverCube = 0.015f;

    private static readonly HashSet<string> TorsoBones = new(StringComparer.Ordinal)
    {
        "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_asi_a_l", "j_asi_a_r", "iv_fukubu_phys",
    };

    // The hands (they do the touching), the tail and weapons: not skin a hand rests on.
    private static readonly string[] NotTouch =
    [
        "j_sippo", "j_te_", "j_oya", "j_hito", "j_naka", "j_kusu", "j_ko_",
        "iv_hito", "iv_naka", "iv_kusu", "iv_ko_", "iv_oya", "j_buki", "j_kosi_sippo",
    ];

    private static bool TouchBone(string bone)
    {
        if (TorsoBones.Contains(bone)) return true;
        foreach (var no in NotTouch)
            if (bone.StartsWith(no, StringComparison.Ordinal)) return false;
        return bone.StartsWith("j_", StringComparison.Ordinal) || bone.StartsWith("iv_", StringComparison.Ordinal);
    }

    private static bool HeadBone(string bone) =>
        bone.StartsWith("j_kao", StringComparison.Ordinal) || bone.StartsWith("j_f_", StringComparison.Ordinal) ||
        bone.StartsWith("j_ago", StringComparison.Ordinal) || bone.StartsWith("j_mimi", StringComparison.Ordinal) ||
        bone.StartsWith("j_zera", StringComparison.Ordinal) || bone.StartsWith("j_kami", StringComparison.Ordinal) ||
        bone.StartsWith("j_ex_h", StringComparison.Ordinal) || bone.StartsWith("j_ex_top", StringComparison.Ordinal);

    private static bool IsEyesOrMouth(string material)
    {
        var name = Path.GetFileName(material).ToLowerInvariant();
        return name.Contains("_iri") || name.Contains("_etc") || name.Contains("eye") || name.Contains("teeth") || name.Contains("tongue");
    }

    private static bool IsHairMaterial(string material)
    {
        var name = Path.GetFileName(material).ToLowerInvariant();
        return name.Contains("hair") || name.Contains("_hir") || name.Contains("hir_") || name.Contains("pube") || name.Contains("fur");
    }

    private static bool IsNailMaterial(string material)
    {
        var name = Path.GetFileName(material).ToLowerInvariant();
        return name.Contains("nail") || name.Contains("tsume") || name.Contains("claw");
    }

    /// A hand skin point, blended over every bone it's weighted to (reshaped for the race first).
    private static HandPoint? HandPointOf(SkinCloud cloud, string[] meshBones, byte[] slots, float[] weights, int n, string top, Vector3 p,
                                          Func<string, RaceDeformer.Affine>? reshape)
    {
        var bones = new List<string>();
        var ws = new List<float>();
        for (var k = 0; k < n; k++)
        {
            if (weights[k] <= 0 || slots[k] >= meshBones.Length) continue;
            var bone = meshBones[slots[k]];
            if (!cloud.Rest.ContainsKey(bone)) continue;
            var at = bones.IndexOf(bone);
            if (at >= 0)
            {
                ws[at] += weights[k];
                continue;
            }
            bones.Add(bone);
            ws.Add(weights[k]);
        }
        if (bones.Count == 0) return null;
        var total = ws.Sum();
        var pos = Vector3.Zero;
        for (var k = 0; k < bones.Count; k++)
        {
            ws[k] /= total;
            pos += (reshape != null ? reshape(bones[k]).Apply(p) : p) * ws[k];
        }
        var locals = new Vector3[bones.Count];
        for (var k = 0; k < bones.Count; k++)
        {
            var rest = cloud.Rest[bones[k]];
            locals[k] = Vector3.Transform(pos - rest.At, Quaternion.Inverse(rest.Turn));
        }
        return new HandPoint { Top = top, Bones = bones.ToArray(), Locals = locals, Weights = ws.ToArray(), Rest = pos };
    }

    /// A mesh's lip and tongue skin (a fifth of a point's weight on those bones at least), with the triangles wholly
    /// inside one of the two (S&amp;G's CollectDroolMesh).
    private static void CollectDrool(SkinCloud cloud, MdlReader.MeshData mesh, Func<string, RaceDeformer.Affine>? reshape)
    {
        var kinds = Array.ConvertAll(mesh.Bones, b => DroolSkin.IsTongueBone(b) ? 2 : DroolSkin.IsDroolBone(b) ? 1 : 0);
        // Positive: the lip's point; negative: the tongue's; zero: neither.
        var map = new int[mesh.Vertices.Count];
        for (var i = 0; i < map.Length; i++)
        {
            var (position, _, slots, weights) = mesh.Vertices[i];
            var count = Math.Min(slots.Length, weights.Length);
            float lip = 0, tongue = 0;
            for (var k = 0; k < count; k++)
            {
                if (slots[k] >= kinds.Length) continue;
                if (kinds[slots[k]] == 2) tongue += weights[k];
                else if (kinds[slots[k]] == 1) lip += weights[k];
            }
            if (Math.Max(lip, tongue) < .20f) continue;
            var point = HandPointOf(cloud, mesh.Bones, slots, weights, count, string.Empty, position, reshape);
            if (point == null || !DroolSkin.ValidRest(point.Rest) || !Array.Exists(point.Bones, DroolSkin.IsDroolBone)) continue;
            // The rest pose's own size taken off too: each bone's size as drawn goes on when it's posed.
            for (var k = 0; k < point.Bones.Length; k++) point.Locals[k] /= cloud.Rest[point.Bones[k]].Scale;
            var surface = tongue > lip ? cloud.Tongue : cloud.Lip;
            surface.Points.Add(point);
            map[i] = tongue > lip ? -surface.Points.Count : surface.Points.Count;
        }
        if (mesh.Triangles is not { } indices) return;
        for (var i = 0; i + 2 < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a < 0 || b < 0 || c < 0 || a >= map.Length || b >= map.Length || c >= map.Length) continue;
            (a, b, c) = (map[a], map[b], map[c]);
            if (a > 0 && b > 0 && c > 0) cloud.Lip.Triangles.Add((a - 1, b - 1, c - 1));
            if (a < 0 && b < 0 && c < 0) cloud.Tongue.Triangles.Add((-a - 1, -b - 1, -c - 1));
        }
    }

    /// A point past the end of the finger (a long nail sticking out, even in the skin's own material).
    private static bool PastFingertip(SkinCloud cloud, HandPoint hp)
    {
        if (!hp.Top.StartsWith("iv_", StringComparison.Ordinal)) return false;
        var parts = hp.Top.Split('_');
        if (parts.Length < 4) return false;
        if (!cloud.Rest.TryGetValue(hp.Top, out var tip) || !cloud.Rest.TryGetValue($"j_{parts[1]}_b_{parts[3]}", out var mid)) return false;
        var bone = tip.At - mid.At;
        var length = bone.Length();
        if (length < 1e-4f) return false;
        // The last bit of the finger is about as long as the middle one: anything well past that is nail.
        return Vector3.Dot(hp.Rest - tip.At, bone / length) > length * 0.95f;
    }

    private static readonly Regex SlotInName = new(@"_([a-z]{3})(?:_[^.]*)?\.mdl$", RegexOptions.IgnoreCase);
    private static readonly Regex BodyModel = new(@"c\d{4}b\d{4}", RegexOptions.IgnoreCase);

    /// The equipment slot a model file is for ("glv", "top"...), "body" for a body model or a name that doesn't say.
    public static string SlotOf(string fileName)
    {
        var m = SlotInName.Match(fileName);
        if (!m.Success) return "body";
        var slot = m.Groups[1].Value.ToLowerInvariant();
        if (BodyModel.IsMatch(fileName)) return slot is "glv" ? "glv" : "body";
        return slot;
    }

    /// How much of a part a model's points cover: the 1.5 cm cubes they touch.
    public static int Coverage(List<SkinVertex> points)
    {
        var cubes = new HashSet<(int, int, int)>();
        foreach (var v in points)
            cubes.Add(((int)MathF.Floor(v.Rest.X / CoverCube), (int)MathF.Floor(v.Rest.Y / CoverCube), (int)MathF.Floor(v.Rest.Z / CoverCube)));
        return cubes.Count;
    }

    /// Reads the models into <paramref name="cloud"/>, whose rest pose, parents, race and masks are already filled in.
    /// <paramref name="gamePaths"/>: the game path each replaced (disk) file stands in for, which names its race.
    public static void Load(SkinCloud cloud, List<string> files, Dictionary<string, string> gamePaths, Func<string, byte[]?> readFile,
                            RaceDeformer? deformer, List<string> report)
    {
        string Known(string file) => gamePaths.TryGetValue(file, out var game) && !string.IsNullOrEmpty(game) ? game : file;
        var parts = BodyZones.SkinBones();
        var found = new Dictionary<ZoneKind, Dictionary<string, List<SkinVertex>>>();
        var boneSlot = new Dictionary<string, int>(StringComparer.Ordinal);
        int Slot(string bone)
        {
            if (boneSlot.TryGetValue(bone, out var slot)) return slot;
            boneSlot[bone] = cloud.BoneNames.Count;
            cloud.BoneNames.Add(bone);
            return cloud.BoneNames.Count - 1;
        }

        // The hands' own skin: in the gloves or hands model, or a body model.
        var handFound = new[] { new Dictionary<string, List<HandPoint>>(StringComparer.Ordinal), new Dictionary<string, List<HandPoint>>(StringComparer.Ordinal) };
        var handBones = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var side = 0; side < 2; side++)
        {
            var sn = side == 0 ? "l" : "r";
            handBones[$"j_te_{sn}"] = side;
            foreach (var f in new[] { "hito", "naka", "kusu", "ko" })
            {
                handBones[$"j_{f}_a_{sn}"] = side;
                handBones[$"j_{f}_b_{sn}"] = side;
                handBones[$"iv_{f}_c_{sn}"] = side;
            }
            handBones[$"j_oya_a_{sn}"] = side;
            handBones[$"j_oya_b_{sn}"] = side;
        }

        // A renamed mod file doesn't say its race: the one most of the other models are made for (other than the
        // character's own: Midlander-woman bodies are worn by every race).
        var votes = new Dictionary<ushort, int>();
        foreach (var file in files)
        {
            var race = RaceDeformer.RaceOf(Known(file));
            if (race != 0 && race != cloud.Race) votes[race] = votes.GetValueOrDefault(race) + 1;
        }
        var guessRace = cloud.Race;
        var bestVotes = 0;
        foreach (var (race, n) in votes)
            if (n > bestVotes)
            {
                bestVotes = n;
                guessRace = race;
            }

        foreach (var file in files)
        {
            var shortName = Path.GetFileName(file);
            var named = RaceDeformer.RaceOf(Known(file));
            var modelRace = named != 0 ? named : guessRace;
            var reshape = deformer?.For(cloud.Race, modelRace);
            var reshapeCache = new Dictionary<string, RaceDeformer.Affine>(StringComparer.Ordinal);
            RaceDeformer.Affine ReshapeFor(string bone)
            {
                if (reshapeCache.TryGetValue(bone, out var m)) return m;
                // A bone the reshaping doesn't list uses its nearest parent's.
                string? at = bone;
                var guard = 0;
                m = RaceDeformer.Affine.Identity;
                while (at != null && guard++ < 64)
                {
                    if (reshape!.TryGetValue(at, out var hit))
                    {
                        m = hit;
                        break;
                    }
                    at = cloud.Parents.TryGetValue(at, out var up) ? up : null;
                }
                return reshapeCache[bone] = m;
            }

            MdlReader mdl;
            try
            {
                var bytes = readFile(file);
                if (bytes == null)
                {
                    report.Add($"{shortName}: not found");
                    continue;
                }
                mdl = cloud.Masks.TryGetValue(file, out var mask) ? MdlReader.Read(bytes, shown: mask, keepTriangles: DroolSkin.IsDroolBone) : MdlReader.Read(bytes);
            }
            catch (Exception ex)
            {
                report.Add($"{shortName}: unreadable ({ex.GetType().Name})");
                continue;
            }

            // The mouth's materials count here only; every other reading leaves them out.
            foreach (var mesh in mdl.Meshes)
                if (!mesh.Hidden && Array.Exists(mesh.Bones, DroolSkin.IsDroolBone))
                    CollectDrool(cloud, mesh, reshape != null ? ReshapeFor : null);

            var counts = new Dictionary<ZoneKind, int>();
            var handCount = 0;
            var handModel = SlotOf(Path.GetFileName(Known(file))) is "glv" or "top" or "body";
            var skinMeshes = mdl.Meshes.FindAll(m => !IsEyesOrMouth(m.Material));
            for (var meshNo = 0; meshNo < skinMeshes.Count; meshNo++)
            {
                var mesh = skinMeshes[meshNo];
                // Each mesh on its own: a model can hold the body and an accessory side by side.
                var group = $"{file}#{meshNo}";
                var hairMesh = IsHairMaterial(mesh.Material);
                var nails = IsNailMaterial(mesh.Material);
                foreach (var (p, normal, slots, weights) in mesh.Vertices)
                {
                    var n = Math.Min(slots.Length, weights.Length);
                    var top = -1;
                    for (var k = 0; k < n; k++)
                        if (slots[k] < mesh.Bones.Length && (top < 0 || weights[k] > weights[top])) top = k;
                    // The hands: a point that mostly follows one hand or finger bone, kept in that bone's own space.
                    if (handModel && top >= 0 && weights[top] >= 0.5f && handBones.TryGetValue(mesh.Bones[slots[top]], out var handSide) &&
                        cloud.Rest.ContainsKey(mesh.Bones[slots[top]]))
                    {
                        // Nails aren't the finger: a long nail would stop the finger short of the skin.
                        if (nails) continue;
                        var hp = HandPointOf(cloud, mesh.Bones, slots, weights, n, mesh.Bones[slots[top]], p, reshape != null ? ReshapeFor : null);
                        if (hp == null || PastFingertip(cloud, hp)) continue;
                        if (!handFound[handSide].TryGetValue(file, out var handList)) handFound[handSide][file] = handList = [];
                        handList.Add(hp);
                        handCount++;
                        continue;
                    }
                    // Hair: only on the head counts as skin (pubic hair, fur: nothing).
                    if (hairMesh && (top < 0 || weights[top] < 0.5f || !HeadBone(mesh.Bones[slots[top]]))) continue;

                    ZoneKind? kind = null;
                    var partBone = "";
                    float best = 0, sum = 0;
                    for (var k = 0; k < n; k++)
                    {
                        if (weights[k] <= 0 || slots[k] >= mesh.Bones.Length) continue;
                        sum += weights[k];
                        if (parts.TryGetValue(mesh.Bones[slots[k]], out var partKind) && weights[k] > best)
                        {
                            best = weights[k];
                            kind = partKind;
                            partBone = mesh.Bones[slots[k]];
                        }
                    }
                    // Ears and tail: only what mostly follows them, not the head's or hips' skin next to them.
                    if (kind is ZoneKind.Ears or ZoneKind.Tail && sum > 0 && best / sum < 0.4f)
                    {
                        kind = null;
                        best = 0;
                    }
                    if (kind == null || best < 0.05f)
                    {
                        float torsoWeight = 0, touchWeight = 0, topTouch = 0;
                        var touchBone = "";
                        for (var k = 0; k < n; k++)
                        {
                            if (weights[k] <= 0 || slots[k] >= mesh.Bones.Length) continue;
                            var bone = mesh.Bones[slots[k]];
                            if (TorsoBones.Contains(bone)) torsoWeight += weights[k];
                            if (!TouchBone(bone)) continue;
                            touchWeight += weights[k];
                            if (weights[k] > topTouch)
                            {
                                topTouch = weights[k];
                                touchBone = bone;
                            }
                        }
                        if (sum > 0 && torsoWeight / sum >= 0.5f)
                        {
                            kind = ZoneKind.Body;
                            best = 1;
                        }
                        else if (sum > 0 && touchWeight / sum >= 0.5f)
                        {
                            kind = ZoneKind.Skin;
                            best = 1;
                            partBone = touchBone;
                        }
                    }
                    if (kind == null || best < 0.05f || sum <= 0) continue;

                    var used = new List<int>();
                    var ws = new List<float>();
                    for (var k = 0; k < n; k++)
                    {
                        if (weights[k] <= 0 || slots[k] >= mesh.Bones.Length) continue;
                        var bone = mesh.Bones[slots[k]];
                        if (!cloud.Rest.ContainsKey(bone)) continue;
                        used.Add(Slot(bone));
                        ws.Add(weights[k]);
                    }
                    if (used.Count == 0) continue;
                    var total = ws.Sum();
                    for (var k = 0; k < ws.Count; k++) ws[k] /= total;

                    // Made for another race: reshaped onto this skeleton first, per bone by its weights, as the game does.
                    var pos = p;
                    var facing = normal;
                    if (reshape != null)
                    {
                        pos = Vector3.Zero;
                        facing = Vector3.Zero;
                        for (var k = 0; k < used.Count; k++)
                        {
                            var m = ReshapeFor(cloud.BoneNames[used[k]]);
                            pos += m.Apply(p) * ws[k];
                            facing += (m.Apply(normal) - m.Apply(Vector3.Zero)) * ws[k];
                        }
                        facing = facing.LengthSquared() > 1e-8f ? Vector3.Normalize(facing) : Vector3.Zero;
                    }
                    if (!found.TryGetValue(kind.Value, out var byFile)) found[kind.Value] = byFile = [];
                    if (!byFile.TryGetValue(group, out var list)) byFile[group] = list = [];
                    list.Add(new SkinVertex
                    {
                        Rest = pos, RestNormal = facing, Bones = used.ToArray(), Weights = ws.ToArray(), Kind = kind.Value, PartBone = partBone,
                    });
                    counts[kind.Value] = counts.GetValueOrDefault(kind.Value) + 1;
                }
            }
            var shown = cloud.Masks.TryGetValue(file, out var drawn)
                ? $", drawn {mdl.Meshes.Sum(m => m.Vertices.Count)} of {mdl.Meshes.Sum(m => m.Total)} (attributes {drawn.Attributes:x}, shapes {drawn.Shapes:x})"
                : "";
            report.Add($"{shortName} (v{mdl.Version & 0xFF}, race {modelRace:0000}{(named == 0 ? " guessed" : "")}{(reshape != null ? $" -> {cloud.Race:0000}" : "")}{shown})" +
                       (counts.Count > 0 ? ": " + string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}")) : "") +
                       (handCount > 0 ? $", Hands {handCount}" : ""));
        }

        for (var side = 0; side < 2; side++)
        {
            string? bestFile = null;
            foreach (var (file, list) in handFound[side])
                if (bestFile == null || list.Count > handFound[side][bestFile].Count) bestFile = file;
            if (bestFile == null) continue;
            var chosen = handFound[side][bestFile];
            // Only a real hand: plenty of points, on the palm and on at least three fingers (a cuff or a bit of sleeve
            // weighted to the wrist isn't one).
            var fingersCovered = new HashSet<string>(StringComparer.Ordinal);
            var onPalm = 0;
            foreach (var hp in chosen)
            {
                if (hp.Top.StartsWith("j_te_", StringComparison.Ordinal)) onPalm++;
                else fingersCovered.Add(hp.Top.Split('_')[1]);
            }
            var sideName = side == 0 ? "left" : "right";
            // Gloves are low on points: fewer will do there.
            var glove = SlotOf(Path.GetFileName(Known(bestFile))) == "glv";
            if (chosen.Count < (glove ? 80 : 300) || onPalm < (glove ? 10 : 40) || fingersCovered.Count < 3)
            {
                report.Add($"no {sideName} hand (best: {Path.GetFileName(bestFile)}, {chosen.Count} pts, {onPalm} on the palm, {fingersCovered.Count} fingers)");
                continue;
            }
            var step = Math.Max(1f, chosen.Count / 600f);
            for (var f = 0f; f < chosen.Count; f += step) cloud.Hand[side].Add(chosen[(int)f]);
            report.Add($"{sideName} hand from {Path.GetFileName(bestFile)}");
        }

        // The thighs come from the one model covering them most (stockings, say); the others' thighs are still skin.
        if (found.TryGetValue(ZoneKind.Thighs, out var thighFiles) && thighFiles.Count > 1)
        {
            string? thighBest = null;
            var thighCover = new Dictionary<string, int>();
            foreach (var (file, list) in thighFiles)
            {
                thighCover[file] = Coverage(list);
                if (thighBest == null || thighCover[file] > thighCover[thighBest]) thighBest = file;
            }
            if (!found.TryGetValue(ZoneKind.Skin, out var skinFiles)) found[ZoneKind.Skin] = skinFiles = [];
            foreach (var (file, list) in thighFiles)
            {
                if (file == thighBest) continue;
                foreach (var v in list) v.Kind = ZoneKind.Skin;
                skinFiles[file + "#thighs"] = list;
            }
            foreach (var file in thighFiles.Keys.ToList())
                if (file != thighBest) thighFiles.Remove(file);
        }

        foreach (var (kind, byFile) in found)
        {
            // The model covering most of the part, by area: a detailed chain or piercing has many points but covers little.
            var cover = byFile.ToDictionary(e => e.Key, e => Coverage(e.Value));
            var bestFile = cover.MaxBy(e => e.Value).Key;
            var chosen = byFile[bestFile];
            // A penis can be split over several models (shaft, head, skin); the body's skin is over several (arms in the
            // top, legs in the trousers): all of those covering a real piece of it.
            if (kind is ZoneKind.Penis or ZoneKind.Skin or ZoneKind.Body)
            {
                var merged = new List<SkinVertex>(chosen);
                foreach (var (file, list) in byFile)
                    if (file != bestFile && (kind == ZoneKind.Penis ? cover[file] >= cover[bestFile] / 4 : cover[file] >= 40))
                        merged.AddRange(list);
                chosen = merged;
            }
            if (kind is ZoneKind.Skin or ZoneKind.Body)
            {
                // The body's skin thinned evenly by area: one point per small cube.
                var taken = new HashSet<(int, int, int)>();
                const float cube = 0.012f;
                foreach (var v in chosen)
                    if (taken.Add(((int)MathF.Floor(v.Rest.X / cube), (int)MathF.Floor(v.Rest.Y / cube), (int)MathF.Floor(v.Rest.Z / cube))))
                        cloud.Vertices.Add(v);
            }
            else
            {
                var step = Math.Max(1f, (float)chosen.Count / MaxPointsPerPart);
                for (var f = 0f; f < chosen.Count; f += step) cloud.Vertices.Add(chosen[(int)f]);
            }
        }
        MeasureAlongShaft(cloud);
        cloud.CountPenis();
    }

    /// Each penis point: how far along its chain it is (rest pose), so the shaft's cross-section anywhere along it is the
    /// points that far along.
    public static void MeasureAlongShaft(SkinCloud cloud)
    {
        var chains = BodyZones.PenisChains;
        cloud.ChainLength = new float[chains.Length];
        var rest = new List<Vector3>[chains.Length];
        for (var c = 0; c < chains.Length; c++)
        {
            rest[c] = [];
            foreach (var name in chains[c])
            {
                if (!cloud.Rest.TryGetValue(name, out var r)) break;
                rest[c].Add(r.At);
            }
            for (var i = 1; i < rest[c].Count; i++) cloud.ChainLength[c] += Vector3.Distance(rest[c][i - 1], rest[c][i]);
        }
        foreach (var v in cloud.Vertices)
        {
            if (v.Kind != ZoneKind.Penis) continue;
            var chain = -1;
            var best = 0f;
            for (var k = 0; k < v.Bones.Length; k++)
            {
                var name = cloud.BoneNames[v.Bones[k]];
                for (var c = 0; c < chains.Length; c++)
                    if (Array.IndexOf(chains[c], name) >= 0 && v.Weights[k] > best)
                    {
                        best = v.Weights[k];
                        chain = c;
                    }
            }
            if (chain < 0 || rest[chain].Count < 2 || cloud.ChainLength[chain] <= 0) continue;
            var points = rest[chain];
            float bestDistance = float.MaxValue, along = 0, done = 0;
            for (var i = 1; i < points.Count; i++)
            {
                var piece = points[i] - points[i - 1];
                var length = piece.Length();
                if (length < 1e-6f) continue;
                var s = Vector3.Dot(v.Rest - points[i - 1], piece) / (length * length);
                if (i > 1) s = MathF.Max(s, 0);
                if (i < points.Count - 1) s = MathF.Min(s, 1);
                var distance = Vector3.Distance(v.Rest, points[i - 1] + piece * s);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    along = done + s * length;
                }
                done += length;
            }
            v.Chain = chain;
            v.T = along / cloud.ChainLength[chain];
        }
    }

    /// How far a shaft's skin goes on past its last joint, as a share of the chain's length, per chain (S&amp;G's DpsLearnTip).
    public static float[] TipsPast(SkinCloud cloud)
    {
        var past = new float[2];
        foreach (var v in cloud.Vertices)
            if (v.Kind == ZoneKind.Penis && v.Chain is >= 0 and < 2 && float.IsFinite(v.T) && v.T - 1 > past[v.Chain])
                past[v.Chain] = MathF.Min(v.T - 1, 0.6f);
        return past;
    }
}
