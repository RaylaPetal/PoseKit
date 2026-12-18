using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using PoseKit.Body.Reading;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body;

/// <summary>The genitals a body is read as having (S&amp;G: a shown penis means penis, otherwise pussy).</summary>
public enum PenisMode
{
    None = -1,
    Erect = 0,
    Flaccid = 1,
}

/// <summary>
/// Every body PoseKit reads, by character address: its skin, its genitals, its race. Later stages ask here rather than read
/// models themselves. Skins are read in the background and kept until what the character is drawn with changes (checked at
/// most every 500 ms per character, as Slappy &amp; Grabby does); while one is read again the old genitals stay in use.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed unsafe partial class BodyRegistry
{
    private readonly ConcurrentDictionary<nint, SkinCloud> skins = new();
    private readonly ConcurrentDictionary<nint, PenisMode> lastModes = new();
    private readonly ConcurrentDictionary<nint, float[]> tips = new();
    private readonly Dictionary<nint, PenisMode> sentModes = [];
    private RaceDeformer? raceDeformer;
    private bool deformerTried;

    /// A paired partner's genitals as they sent them in their profile: on this screen theirs is what they say.
    public void SetSentMode(nint actor, PenisMode? mode)
    {
        if (mode is { } m) sentModes[actor] = m;
        else sentModes.Remove(actor);
    }

    public void ForgetSent() => sentModes.Clear();

    /// A character's genitals: a partner's as sent, else read off their drawn model. Not read yet: as last read; never
    /// read: none, and the reading is started.
    public PenisMode PenisModeOf(nint actor)
    {
        if (actor == 0) return PenisMode.None;
        if (sentModes.TryGetValue(actor, out var sent)) return sent;
        Request(actor);
        if (skins.TryGetValue(actor, out var cloud) && cloud.Done)
        {
            var mode = (PenisMode)cloud.PenisMode;
            lastModes[actor] = mode;
            return mode;
        }
        return lastModes.TryGetValue(actor, out var was) ? was : PenisMode.None;
    }

    /// This screen's own reading, whatever a partner sent: what goes into this player's profile.
    public PenisMode ReadModeOf(nint actor)
    {
        Request(actor);
        if (skins.TryGetValue(actor, out var cloud) && cloud.Done) return (PenisMode)cloud.PenisMode;
        return lastModes.TryGetValue(actor, out var was) ? was : PenisMode.None;
    }

    public bool HasPenis(nint actor) => PenisModeOf(actor) != PenisMode.None;

    /// A character's genitals when known (a partner's as sent, else read or last read off the model); null while never
    /// read yet (S&amp;G's Fingered and PenisShown: not known yet).
    public PenisMode? KnownModeOf(nint actor)
    {
        if (actor == 0) return null;
        if (sentModes.TryGetValue(actor, out var sent)) return sent;
        Request(actor);
        if (skins.TryGetValue(actor, out var cloud) && cloud.Done) return lastModes[actor] = (PenisMode)cloud.PenisMode;
        return lastModes.TryGetValue(actor, out var was) ? was : null;
    }

    /// Drawn as a woman: the drawn model's sex, else the character's settings (S&amp;G's DrawnFemale).
    public static bool DrawnFemale(nint actor)
    {
        if (actor == 0) return true;
        var obj = (GameObject*)actor;
        var draw = obj->DrawObject;
        if (draw != null && draw->Object.GetObjectType() == ObjectType.CharacterBase &&
            ((CharacterBase*)draw)->GetModelType() == CharacterBase.ModelType.Human)
            return ((Human*)draw)->Customize.Sex == 1;
        return ((GameCharacter*)obj)->DrawData.CustomizeData.Sex == 1;
    }

    /// The skin as read, or null while it's being read.
    public SkinCloud? SkinOf(nint actor)
    {
        Request(actor);
        return skins.TryGetValue(actor, out var cloud) && cloud.Done ? cloud : null;
    }

    public string NoteOf(nint actor) =>
        skins.TryGetValue(actor, out var cloud) ? cloud.Done ? cloud.Note : "Reading the models..." : "Not read.";

    /// How far the shaft's skin goes past its last joint (share of the chain, per chain), once the skin is read.
    public float[]? TipsOf(nint actor)
    {
        if (tips.TryGetValue(actor, out var known)) return known;
        if (SkinOf(actor) is not { } cloud) return null;
        // Learnt once per character, as S&G's DpsLearnTip: kept through a skin read again, dropped all together past 64.
        if (tips.Count > 64) tips.Clear();
        return tips[actor] = SkinLoader.TipsPast(cloud);
    }

    /// Drops what's kept of characters that aren't there any more.
    public void Prune(ICollection<nint> present)
    {
        foreach (var actor in skins.Keys)
            if (!present.Contains(actor))
            {
                skins.TryRemove(actor, out _);
                lastModes.TryRemove(actor, out _);
                tips.TryRemove(actor, out _);
                ForgetMeasure(actor);
            }
    }

    public void Clear()
    {
        skins.Clear();
        lastModes.Clear();
        tips.Clear();
        sentModes.Clear();
        ForgetMeasurements();
    }

    /// The race a character is drawn as (its skeleton: 1801 Viera woman...), not its settings, which Glamourer or a sync
    /// service may say otherwise.
    public static ushort DrawnRace(GameObject* obj)
    {
        if (obj == null) return 0;
        var customize = (byte*)&((GameCharacter*)obj)->DrawData.CustomizeData;
        var fromSettings = RaceDeformer.RaceCode(customize[0], customize[1], customize[4]);
        var draw = obj->DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase) return fromSettings;
        var characterBase = (CharacterBase*)draw;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human) return fromSettings;
        var drawn = ((Human*)characterBase)->RaceSexId;
        return drawn is < 101 or > 1899 ? fromSettings : drawn;
    }

    /// Drawn as a Lalafell: left out of every body feature (S&amp;G's DrawnLalafell).
    public static bool DrawnLalafell(nint actor)
    {
        if (actor == 0) return false;
        var obj = (GameObject*)actor;
        var draw = obj->DrawObject;
        if (draw != null && draw->Object.GetObjectType() == ObjectType.CharacterBase &&
            ((CharacterBase*)draw)->GetModelType() == CharacterBase.ModelType.Human)
        {
            var race = ((Human*)draw)->RaceSexId / 100;
            if (race is >= 1 and <= 18) return race is 11 or 12;
        }
        return ((GameCharacter*)obj)->DrawData.CustomizeData.Race == 3;
    }

    /// Every model file the character is drawn with (disk paths for mods, game paths otherwise), with each one's shown
    /// attributes and shape keys.
    private static List<string> ModelFiles(GameObject* obj, Dictionary<string, (uint Attributes, uint Shapes)>? masks)
    {
        var files = new List<string>();
        var draw = obj->DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase) return files;
        var characterBase = (CharacterBase*)draw;
        for (var i = 0; i < characterBase->SlotCount; i++)
        {
            var model = characterBase->Models[i];
            if (model == null || model->ModelResourceHandle == null) continue;
            var name = ResourcePath(model->ModelResourceHandle->ResourceHandle.FileName.AsSpan());
            var bar = name.LastIndexOf('|');
            if (bar >= 0) name = name[(bar + 1)..];
            if (!name.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || files.Contains(name)) continue;
            files.Add(name);
            if (masks != null) masks[name] = (model->EnabledAttributeIndexMask, model->EnabledShapeKeyIndexMask);
        }
        return files;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// A resource path: its bytes are UTF-8 (a mod's folder can be in any language); not UTF-8 after all, as Latin-1.
    private static string ResourcePath(ReadOnlySpan<byte> bytes)
    {
        try { return StrictUtf8.GetString(bytes); }
        catch (Exception) { return Encoding.Latin1.GetString(bytes); }
    }

    /// What a character is drawn with: race, model files and their masks. A change means read again.
    internal static string Signature(GameObject* obj)
    {
        try
        {
            var masks = new Dictionary<string, (uint Attributes, uint Shapes)>();
            var files = ModelFiles(obj, masks);
            return $"{DrawnRace(obj)}|{string.Join("|", files.Select(f => masks.TryGetValue(f, out var m) ? $"{f}#{m.Attributes:x}#{m.Shapes:x}" : f))}";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// A bone's rest transform in model space, from the skeleton's reference pose.
    private static (Vector3 At, Quaternion Turn, Vector3 Scale) RestTransform(hkaPose* pose, int index)
    {
        var t = Bones.ReferenceModel(pose, index);
        return (Bones.Translation(t), Bones.Rotation(t), Bones.Scale(t));
    }

    /// Starts reading a character's skin, or reads it again when what they're drawn with changed. Framework thread.
    public void Request(nint actor)
    {
        if (actor == 0 || DrawnLalafell(actor)) return;
        var obj = (GameObject*)actor;
        if (skins.TryGetValue(actor, out var old))
        {
            var now = Environment.TickCount64;
            if (!old.Done || now - old.CheckedAt < 500) return;
            old.CheckedAt = now;
            if (Signature(obj) == old.Signature) return;
            skins.TryRemove(actor, out _);
        }
        var cloud = new SkinCloud { Signature = Signature(obj), CheckedAt = Environment.TickCount64 };
        if (!skins.TryAdd(actor, cloud)) return;
        try
        {
            var pose = Bones.Pose(obj, out _);
            var files = ModelFiles(obj, cloud.Masks);
            if (pose != null)
            {
                var bones = pose->Skeleton->Bones;
                var parents = pose->Skeleton->ParentIndices;
                for (var i = 0; i < bones.Length; i++)
                {
                    var name = bones[i].Name.String;
                    if (string.IsNullOrEmpty(name)) continue;
                    cloud.Rest[name] = RestTransform(pose, i);
                    if (parents[i] >= 0 && parents[i] < bones.Length && bones[parents[i]].Name.String is { } parent) cloud.Parents[name] = parent;
                }
                AddOtherSkeletons(obj, cloud.Rest, cloud.Parents);
                cloud.Race = DrawnRace(obj);
            }
            if (pose == null || files.Count == 0)
            {
                cloud.Note = $"Nothing to read: {files.Count} models, skeleton {(pose == null ? "missing" : "ok")}.";
                cloud.Done = true;
                return;
            }
            var gamePaths = new Dictionary<string, string>();
            foreach (var file in files)
                if (Path.IsPathRooted(file)) gamePaths[file] = GamePathOf(file, obj->ObjectIndex);
            if (!deformerTried)
            {
                deformerTried = true;
                try
                {
                    var pbd = Plugin.DataManager.GetFile("chara/xls/boneDeformer/human.pbd")?.Data;
                    if (pbd != null) raceDeformer = new RaceDeformer(pbd);
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning($"[body] couldn't read the race deformer: {ex.Message}");
                }
            }
            var deformer = raceDeformer;
            Task.Run(() => Load(cloud, files, gamePaths, deformer));
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[body] Couldn't start reading a skin.");
            cloud.Note = "Couldn't start reading the skin.";
            cloud.Done = true;
        }
    }

    private static void Load(SkinCloud cloud, List<string> files, Dictionary<string, string> gamePaths, RaceDeformer? deformer)
    {
        var report = new List<string>();
        try
        {
            SkinLoader.Load(cloud, files, gamePaths, ReadModel, deformer, report);
            var mode = (PenisMode)cloud.PenisMode switch
            {
                PenisMode.Erect => "an erect penis",
                PenisMode.Flaccid => "a flaccid penis",
                _ => "a pussy",
            };
            cloud.Note = $"Drawn as race {cloud.Race:0000}, read as having {mode}.\n" + string.Join("\n", report);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[body] Reading a skin failed.");
            cloud.Note = $"Reading the skin failed: {ex.Message}\n" + string.Join("\n", report);
        }
        finally
        {
            cloud.Done = true;
        }
    }

    private static byte[]? ReadModel(string file) =>
        Path.IsPathRooted(file) ? File.Exists(file) ? File.ReadAllBytes(file) : null : Plugin.DataManager.GetFile(file)?.Data;

    /// The game path a replaced file stands in for, asked of Penumbra; empty if it doesn't say.
    private static string GamePathOf(string file, int objectIndex)
    {
        foreach (var label in new[] { "Penumbra.ReverseResolveGameObjectPath", "Penumbra.ReverseResolveGameObjectPath.V5" })
        {
            try
            {
                var paths = Plugin.PluginInterface.GetIpcSubscriber<string, int, string[]>(label).InvokeFunc(file, objectIndex);
                foreach (var path in paths)
                    if (path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) return path;
                return paths.Length > 0 ? paths[0] : "";
            }
            catch (Exception)
            {
                // That name isn't there: the other.
            }
        }
        return "";
    }

    /// The bones of the character's other skeletons (face, hair, tail) that the body's doesn't have, with their rest
    /// transforms, each from the nearest bone above it the body does have.
    private static void AddOtherSkeletons(GameObject* obj, Dictionary<string, (Vector3 At, Quaternion Turn, Vector3 Scale)> rest,
                                          Dictionary<string, string> parentsOut)
    {
        var draw = obj->DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase) return;
        var skeleton = ((CharacterBase*)draw)->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null) return;
        var known = new Dictionary<string, (Vector3 At, Quaternion Turn, Vector3 Scale)>(rest);
        for (var p = 1; p < skeleton->PartialSkeletonCount; p++)
        {
            var partial = skeleton->PartialSkeletons[p].GetHavokPose(0);
            if (partial == null || partial->Skeleton == null) continue;
            var bones = partial->Skeleton->Bones;
            var parents = partial->Skeleton->ParentIndices;
            var reference = partial->Skeleton->ReferencePose;
            if (bones.Length > 4096) continue;
            var names = new string[bones.Length];
            for (var i = 0; i < bones.Length; i++) names[i] = bones[i].Name.String ?? "";
            for (var i = 0; i < bones.Length; i++)
            {
                var name = names[i];
                if (string.IsNullOrEmpty(name) || rest.ContainsKey(name)) continue;
                if (parents[i] >= 0 && parents[i] < bones.Length) parentsOut[name] = names[parents[i]];
                var chain = new List<int>();
                (Vector3 At, Quaternion Turn, Vector3 Scale) from = (Vector3.Zero, Quaternion.Identity, Vector3.One);
                for (var b = i; b >= 0 && b < bones.Length; b = parents[b])
                {
                    if (b != i && known.TryGetValue(names[b], out var anchor))
                    {
                        from = anchor;
                        break;
                    }
                    chain.Add(b);
                }
                var (at, turn, scale) = from;
                for (var k = chain.Count - 1; k >= 0; k--)
                {
                    var local = reference[chain[k]];
                    at += Vector3.Transform(Bones.Translation(local) * scale, turn);
                    turn = Quaternion.Normalize(turn * Bones.Rotation(local));
                    scale *= Bones.Scale(local);
                }
                rest[name] = (at, turn, scale);
            }
        }
    }

    /// Where a character's skin points of one kind are now (model space): each moved by all its bones, by their weights,
    /// the way the game skins the mesh (S&amp;G's SkinNow).
    public static int SkinNow(GameObject* obj, SkinCloud cloud, ZoneKind kind, List<Vector3> output)
    {
        output.Clear();
        var pose = Bones.Pose(obj, out _);
        if (pose == null) return 0;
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
            if (v.Kind != kind) continue;
            var sum = Vector3.Zero;
            var total = 0f;
            for (var k = 0; k < v.Bones.Length; k++)
            {
                var b = v.Bones[k];
                if (!ok[b]) continue;
                var local = Vector3.Transform(v.Rest - restAt[b], restUndo[b]);
                sum += (curAt[b] + Vector3.Transform(local * grow[b], curTurn[b])) * v.Weights[k];
                total += v.Weights[k];
            }
            if (total > 0.01f) output.Add(sum / total);
        }
        return output.Count;
    }
}
