using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using PoseKit.Body.Dps;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace PoseKit.Body.Hair;

/// <summary>
/// Hair under a head PoseKit tipped. The game swings the hair before the bone stage, on the head as the animation has it:
/// tipped after that, the head took the hair with it, stiff, a long lock stuck out in line with the head. So each lock is
/// worked out hanging still twice by the game's own rules (<see cref="HairStrands"/>): from the head as the game had it,
/// and from the head as PoseKit left it. The turn between the two goes on top of the game's swing, eased, within the
/// lock's own limits. Bone thread, called by <see cref="BodyPipeline"/> only.
/// </summary>
/// <remarks>
/// Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): the first half of HairFall.cs, numbers kept.
/// S&amp;G tells its own writes from the game's bone by bone; here the pipeline's frozen-pose rule has put every bone back
/// before <see cref="Note"/>, so what is read there is the game's. A lock held by a hand isn't done (no hair grabs).
/// </remarks>
public sealed unsafe class HairFall
{
    private const float TipOn = 2f, TipOff = 0.5f;
    private const float FallTime = 0.12f;
    /// As S&amp;G's posed bodies: within this of the camera, the player always.
    private const float Within = 16f;

    private sealed class State
    {
        public long Print;
        public Task<HairFile?[]>? Files;
        public int Tries;
        public long TryAt, Frame = -1, SeenFrame;
        public HairStrands? Strands;
        public (int Partial, int Bone)[] Reads = [];
        public (int Partial, int Bone, int Parent)[] Bones = [];
        public (int Partial, int Bone, int Parent, int Strand)[] Under = [];
        public (Vector3 At, Quaternion Turn)[] Was = [], Now = [];
        public hkQsTransformf[] Local = [];
        public bool On;
        public Quaternion[] Turn = [];
        public HairStrands.Hang HangWas = new(), HangNow = new();
        public readonly Dictionary<(int, int), (hkQsTransformf Was, hkQsTransformf Now)> Posed = [];
    }

    private readonly Dictionary<nint, State> states = [];
    private readonly Func<bool> on;
    private bool broken;

    /// The player's own character, told by the pipeline each frame: never too far for it.
    internal nint Self;

    public HairFall(Func<bool> on) => this.on = on;

    private static bool HairBone(string name) => name.StartsWith("j_kami", StringComparison.Ordinal) || name.StartsWith("j_ex_h", StringComparison.Ordinal);

    private static Skeleton* SkeletonOf(nint actor, out CharacterBase* character)
    {
        character = null;
        var draw = ((GameCharacter*)actor)->GameObject.DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase) return null;
        character = (CharacterBase*)draw;
        if (character->GetModelType() != CharacterBase.ModelType.Human) return null;
        var skeleton = character->Skeleton;
        return skeleton == null || skeleton->PartialSkeletons == null ? null : skeleton;
    }

    private static hkaPose* PoseOf(Skeleton* skeleton, int partial)
    {
        if (partial < 0 || partial >= skeleton->PartialSkeletonCount) return null;
        var pose = skeleton->PartialSkeletons[partial].GetHavokPose(0);
        return pose == null || pose->Skeleton == null || pose->ModelInSync == 0 ? null : pose;
    }

    /// Its skeletons as they are: a redraw makes new ones.
    private static long PrintOf(Skeleton* skeleton)
    {
        var print = new HashCode();
        for (var p = 0; p < skeleton->PartialSkeletonCount; p++)
        {
            var partial = skeleton->PartialSkeletons[p].GetHavokPose(0);
            print.Add((nint)partial);
            if (partial != null && partial->Skeleton != null)
            {
                print.Add((nint)partial->Skeleton);
                print.Add(partial->Skeleton->Bones.Length);
            }
        }
        return ((long)print.ToHashCode() << 1) | 1;
    }

    private static bool Peek(hkaPose* pose, int index, out hkQsTransformf t)
    {
        t = default;
        if (pose == null || index < 0 || index >= pose->ModelPose.Length) return false;
        t = pose->ModelPose[index];
        return float.IsFinite(t.Translation.X);
    }

    /// A bone against its parent (model space both).
    private static hkQsTransformf LocalOf(in hkQsTransformf parent, in hkQsTransformf child)
    {
        var undo = Quaternion.Inverse(Bones.Rotation(parent));
        var ps = Vector3.Max(Bones.Scale(parent), new Vector3(1e-4f));
        return Bones.Make(Vector3.Transform(Bones.Translation(child) - Bones.Translation(parent), undo) / ps,
            Quaternion.Normalize(undo * Bones.Rotation(child)), Bones.Scale(child) / ps);
    }

    /// The start of the bone stage, once the pipeline has put last frame's writes back: the hair as the game left it, and
    /// what it hangs from.
    internal void Note(Body body, long frame)
    {
        if (broken || !on()) return;
        try
        {
            if (!states.TryGetValue(body.Actor, out var hair)) states[body.Actor] = hair = new State();
            hair.SeenFrame = frame;
            hair.Frame = -1;
            var skeleton = SkeletonOf(body.Actor, out var character);
            if (skeleton == null || skeleton != body.Skeleton)
            {
                hair.Strands = null;
                hair.Print = 0;
                return;
            }
            var print = PrintOf(skeleton);
            if (print != hair.Print)
            {
                hair.Print = print;
                hair.Strands = null;
                hair.On = false;
                hair.Files = null;
                hair.Tries = 0;
                hair.TryAt = frame;
            }
            // Just drawn, the files may not be there yet: looked for again a few times, each wait twice the last.
            if (hair.Strands == null && hair.Files == null && hair.Tries < 6 && frame >= hair.TryAt)
            {
                hair.TryAt = frame + (30 << hair.Tries++);
                hair.Files = FilesOf(character);
            }
            if (hair.Files is { IsCompleted: true } read)
            {
                hair.Files = null;
                if (read.IsCompletedSuccessfully) Build(skeleton, hair, read.Result);
            }
            if (hair.Strands == null) return;
            for (var i = 0; i < hair.Reads.Length; i++)
            {
                var (partial, bone) = hair.Reads[i];
                if (!Peek(PoseOf(skeleton, partial), bone, out var t)) return;
                hair.Was[i] = (Bones.Translation(t), Quaternion.Normalize(Bones.Rotation(t)));
            }
            for (var i = 0; i < hair.Bones.Length; i++)
            {
                var (partial, bone, parent) = hair.Bones[i];
                var pose = PoseOf(skeleton, partial);
                if (!Peek(pose, bone, out var t) || !Peek(pose, parent, out var onto)) return;
                hair.Local[i] = LocalOf(onto, t);
            }
            hair.Frame = frame;
            if (frame % 600 != 0) return;
            foreach (var actor in new List<nint>(states.Keys))
                if (states[actor].SeenFrame < frame - 600) states.Remove(actor);
        }
        catch (Exception ex)
        {
            Fail(body.Actor, ex);
        }
    }

    /// The end of the bone stage, the bodies posed and the hung skeletons moved with them: the hair of a tipped head hung
    /// from it as it is now. What it writes goes into the body's memory of this frame's writes.
    internal void Hang(Body body, float dt, long frame)
    {
        if (broken || !states.TryGetValue(body.Actor, out var hair) || hair.Frame != frame || hair.Strands is not { } strands) return;
        try
        {
            if (body.Actor != Self && DpsState.CameraPosition(out var camera) && Vector3.Distance(camera, body.RootAt) > Within)
            {
                hair.On = false;
                return;
            }
            HangNow(body, hair, strands, dt);
        }
        catch (Exception ex)
        {
            Fail(body.Actor, ex);
        }
    }

    private void Fail(nint actor, Exception ex)
    {
        // Twice is no accident: off until the plugin is loaded again, the rest of the bone stage goes on.
        if (states.TryGetValue(actor, out var hair) && hair.Strands == null) broken = true;
        if (hair != null) hair.Strands = null;
        Plugin.Log.Warning($"[body] hair: {ex.Message}");
    }

    /// The physics files the game has loaded for this character (a mod's, where it has one), read in the background.
    private static Task<HairFile?[]>? FilesOf(CharacterBase* character)
    {
        var physics = character->BonePhysicsModule;
        if (physics == null) return null;
        var handles = physics->BonePhysicsResourceHandles;
        var paths = new string?[handles.Length];
        for (var i = 0; i < handles.Length; i++)
        {
            if (handles[i].Value == null) continue;
            string name;
            try
            {
                name = new UTF8Encoding(false, true).GetString(handles[i].Value->FileName.AsSpan());
            }
            catch
            {
                name = handles[i].Value->FileName.ToString();
            }
            var bar = name.LastIndexOf('|');
            if (bar >= 0) name = name[(bar + 1)..];
            if (name.EndsWith(".phyb", StringComparison.OrdinalIgnoreCase)) paths[i] = name;
        }
        return Task.Run(() =>
        {
            var files = new HairFile?[paths.Length];
            for (var i = 0; i < paths.Length; i++)
            {
                if (paths[i] is not { } path) continue;
                try
                {
                    var data = System.IO.Path.IsPathRooted(path) ? System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : null : Plugin.DataManager.GetFile(path)?.Data;
                    files[i] = data != null ? HairFile.Read(data) : null;
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning($"[body] hair: physics not read ({ex.Message})");
                }
            }
            return files;
        });
    }

    private static void Build(Skeleton* skeleton, State hair, HairFile?[] files)
    {
        // A bone's number here: its skeleton's times this, plus its own.
        const int step = 1 << 16;
        // As the game looks bones up: the first skeleton that has the name; the head and jaw past the body's.
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var p = 0; p < skeleton->PartialSkeletonCount; p++)
        {
            var pose = PoseOf(skeleton, p);
            if (pose == null) continue;
            var bones = pose->Skeleton->Bones;
            for (var b = 0; b < bones.Length; b++)
                if (bones[b].Name.String is { Length: > 0 } name && !(p == 0 && name is "j_kao" or "j_ago" && skeleton->PartialSkeletonCount > 1)) names.TryAdd(name, p * step + b);
        }
        var at = (nint)skeleton;
        int Parent(int id)
        {
            var pose = PoseOf((Skeleton*)at, id / step);
            int parent = pose == null || id % step >= pose->Skeleton->ParentIndices.Length ? -1 : pose->Skeleton->ParentIndices[id % step];
            return parent < 0 ? -1 : id / step * step + parent;
        }
        (Vector3, Quaternion) Rest(int id)
        {
            var pose = PoseOf((Skeleton*)at, id / step);
            if (pose == null) return (Vector3.Zero, Quaternion.Identity);
            var rest = Bones.ReferenceModel(pose, id % step);
            return (Bones.Translation(rest), Quaternion.Normalize(Bones.Rotation(rest)));
        }
        var strands = HairStrands.Build(files, name => names.TryGetValue(name, out var id) ? id : -1, Parent, Rest, HairBone);
        if (strands == null) return;
        hair.Reads = Array.ConvertAll(strands.Reads, id => (id / step, id % step));
        hair.Bones = Array.ConvertAll(strands.Bones, id => (id / step, id % step, Parent(id) % step));
        var under = new List<(int, int, int, int)>();
        for (var p = 0; p < skeleton->PartialSkeletonCount; p++)
        {
            var pose = PoseOf(skeleton, p);
            if (pose == null) continue;
            var parents = pose->Skeleton->ParentIndices;
            var inside = new bool[Math.Min(pose->Skeleton->Bones.Length, parents.Length)];
            for (var b = 0; b < inside.Length; b++)
            {
                var strand = Array.IndexOf(strands.Bones, p * step + b);
                int parent = parents[b];
                if (strand < 0 && !(parent >= 0 && parent < inside.Length && inside[parent])) continue;
                // A strand's first bone with nothing to hang on can't be put anywhere.
                if (parent < 0) continue;
                inside[b] = true;
                under.Add((p, b, parent, strand));
            }
        }
        hair.Under = under.ToArray();
        hair.Was = new (Vector3, Quaternion)[hair.Reads.Length];
        hair.Now = new (Vector3, Quaternion)[hair.Reads.Length];
        hair.Local = new hkQsTransformf[hair.Bones.Length];
        hair.Turn = new Quaternion[hair.Bones.Length];
        Array.Fill(hair.Turn, Quaternion.Identity);
        hair.HangWas = new();
        hair.HangNow = new();
        hair.On = false;
        hair.Strands = strands;
    }

    private static void HangNow(Body body, State hair, HairStrands strands, float dt)
    {
        var skeleton = SkeletonOf(body.Actor, out var character);
        if (skeleton == null || skeleton != body.Skeleton || PrintOf(skeleton) != hair.Print) return;
        // Where what it hangs from is now: the pipeline has moved the face's and the hair's own skeletons already.
        for (var i = 0; i < hair.Reads.Length; i++)
        {
            var (partial, bone) = hair.Reads[i];
            if (!Peek(PoseOf(skeleton, partial), bone, out var t)) return;
            hair.Now[i] = (Bones.Translation(t), Quaternion.Normalize(Bones.Rotation(t)));
        }
        // The bone stage never turns the character, so down is the same way before and after.
        var down = Vector3.Transform(-Vector3.UnitY, Quaternion.Inverse(body.RootTurn));
        // How far the head was tipped: which way is down, as the head has it.
        var tipped = 0f;
        foreach (var i in strands.Roots)
            tipped = MathF.Max(tipped, HairStrands.Degrees(Vector3.Transform(down, Quaternion.Inverse(hair.Was[i].Turn)), Vector3.Transform(down, Quaternion.Inverse(hair.Now[i].Turn))));
        if (!float.IsFinite(tipped)) return;
        if (!hair.On)
        {
            if (tipped < TipOn) return;
            hair.On = true;
            hair.HangWas.Fresh = hair.HangNow.Fresh = true;
            for (var i = 0; i < hair.Turn.Length; i++) hair.Turn[i] = Quaternion.Identity;
        }
        var was = strands.Settle(hair.Was, down, hair.HangWas);
        var now = strands.Settle(hair.Now, down, hair.HangNow);
        var ease = 1f - MathF.Exp(-Math.Clamp(dt, 0f, 0.1f) / FallTime);
        var most = 0f;
        for (var i = 0; i < hair.Bones.Length; i++)
        {
            // A strand the game isn't swinging now (physics off, by the settings or the animation): carried along, as it does.
            var to = Swings(character, strands, i) ? Quaternion.Normalize(now[i] * Quaternion.Inverse(was[i])) : Quaternion.Identity;
            hair.Turn[i] = Quaternion.Normalize(Quaternion.Slerp(hair.Turn[i], to, ease));
            most = MathF.Max(most, 1f - MathF.Abs(hair.Turn[i].W));
        }
        // The head back as the game has it, and the hair with it: done, this once put back exactly.
        var done = tipped < TipOff && most < 1e-6f;
        if (done)
            for (var i = 0; i < hair.Turn.Length; i++) hair.Turn[i] = Quaternion.Identity;
        var posed = hair.Posed;
        posed.Clear();
        foreach (var (partial, bone, parent, strand) in hair.Under)
        {
            var pose = PoseOf(skeleton, partial);
            if (!Peek(pose, bone, out var current)) return;
            if (!posed.TryGetValue((partial, parent), out var onto))
            {
                if (!Peek(pose, parent, out var t)) return;
                onto = (t, t);
            }
            var result = Bones.Compose(onto.Now, LocalOf(onto.Was, current));
            if (strand >= 0)
            {
                var local = hair.Local[strand];
                result = Bones.Compose(onto.Now, Bones.Make(Bones.Translation(local), Quaternion.Normalize(hair.Turn[strand] * Bones.Rotation(local)), Bones.Scale(local)));
            }
            if (!float.IsFinite(result.Translation.X + result.Translation.Y + result.Translation.Z + result.Rotation.W + result.Scale.X)) return;
            posed[(partial, bone)] = (current, result);
        }
        foreach (var (partial, bone, _, _) in hair.Under)
        {
            var at = Bones.At(PoseOf(skeleton, partial), bone);
            if (at == null) continue;
            var (current, result) = posed[(partial, bone)];
            if (Bones.Same(current, result)) continue;
            *at = result;
            // The pipeline's memory of this frame's writes: put back next frame if the game doesn't pose the bone again.
            var key = partial == 0 ? bone : ((long)partial << 16) | (uint)bone;
            var start = body.Last.TryGetValue(key, out var w) ? w.Base : partial == 0 && bone < body.BeforeCount ? body.Before[bone] : current;
            body.Last[key] = (start, result, default, false);
        }
        if (done) hair.On = false;
    }

    /// Whether the game is swinging this strand bone now.
    private static bool Swings(CharacterBase* character, HairStrands strands, int bone)
    {
        var physics = character->BonePhysicsModule;
        if (physics == null) return false;
        var (slot, sim, of) = strands.Sources[bone];
        ref var all = ref physics->BoneSimulators;
        var list = slot switch { 0 => all.BoneSimulator_1, 1 => all.BoneSimulator_2, 2 => all.BoneSimulator_3, 3 => all.BoneSimulator_4, _ => all.BoneSimulator_5 };
        // Not one for one with the file: can't tell which, taken as swinging.
        if (list.Count != of) return list.Count > 0;
        var simulator = list[sim].Value;
        return simulator != null && simulator->IsSimulating;
    }
}
