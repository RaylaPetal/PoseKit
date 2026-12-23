using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace PoseKit.Body;

/// <summary>
/// What a stand-in's model is made of: so many blobs (each <see cref="BlobHalf"/> each way, a drop long along z) on the
/// first bones, then so many five-point tubes (<see cref="TubeFlat"/> 1 is round). Sizes are those of Slappy &amp; Grabby's
/// own models, measured; the squirt and milk models carry fewer drops than its 128 and 108, since a stand-in here has
/// the human skeleton's 102 bones (fluids design, decision 1).
/// </summary>
public sealed record StandInShape(string Name, int Blobs, Vector3 BlobHalf, int Tubes, float TubeRadius, int TubeSides, float TubeFlat, bool Splats = false)
{
    /// Cum: blobs and flat ropes, the ropes as S&amp;G's model measures (5.08 mm wide each side, 1.40 high, ten sides).
    public static readonly StandInShape Cum = new("fluid", StandIns.Blobs, new Vector3(StandIns.BlobRadius), StandIns.Tubes, 0.00508f, 10, 0.275f);

    /// Cum as splats (S&amp;G's other look, its default): the same bones, each blob a gob with fingers and thrown-off
    /// droplets, the ropes uneven.
    public static readonly StandInShape CumSplat = Cum with { Name = "splat", Splats = true };

    /// The cum shape a stand-in's key asks for (its look starts "splat," for splats).
    public static StandInShape CumFor(string key) => key.Contains("|splat,", StringComparison.Ordinal) ? CumSplat : Cum;

    /// Squirt: twelve round jets and teardrops.
    public static readonly StandInShape Squirt = new("squirt", 42, new Vector3(0.00255f, 0.003f, 0.0051f), 12, 0.0016f, 8, 1f);

    /// Milk: sixteen fine streams and round drops.
    public static readonly StandInShape Milk = new("milk", 22, new Vector3(0.0021f), 16, 0.0009f, 6, 1f);

    /// The rest of squirt's and milk's drops, on a stand-in of their own: with these there are as many as S&amp;G's
    /// models carry (128 and 108), more than one human skeleton has bones for beside the streams.
    public static readonly StandInShape SquirtDrops = new("squirtdrops", 86, new Vector3(0.00255f, 0.003f, 0.0051f), 0, 0.0016f, 8, 1f);
    public static readonly StandInShape MilkDrops = new("milkdrops", 86, new Vector3(0.0021f), 0, 0.0009f, 6, 1f);

    /// Drips: three sets of a capsule (a tube), a drop and a puddle (blobs).
    public static readonly StandInShape Drip = new("drip", 6, new Vector3(0.0032f), 3, 0.004f, 8, 1f);

    /// Drool: one thin strand of eight points (two tubes end to end) and the beads it lets go. S&amp;G's model for it is a
    /// file of its own; the sizes here are PoseKit's (a thread about a millimetre thick).
    public static readonly StandInShape Strand = new("strand", 16, new Vector3(0.0032f), 2, 0.0011f, 8, 1f);

    /// Worn toys (Body/Remote): six round tubes a centimetre thick (a vibrator, a plug, the two halves of a shaft ring,
    /// the clamps' cord) and four balls (the plug's flange, the clamps), sized as they're placed. PoseKit's own: S&amp;G's
    /// toy models are files that can't be copied.
    public static readonly StandInShape Toy = new("toy", 4, new Vector3(0.01f), 6, 0.01f, 12, 1f);

    public static readonly StandInShape[] All = [Cum, CumSplat, Squirt, Milk, SquirtDrops, MilkDrops, Drip, Strand, Toy];

    public int Bones => Blobs + Tubes * StandIns.TubePoints;

    /// How its material is made to look.
    public FluidMaterial.Kind Kind => Name == "toy" ? FluidMaterial.Kind.Toy
        : Name.StartsWith("squirt", StringComparison.Ordinal) || Name == "strand" ? FluidMaterial.Kind.Squirt
        : Name.StartsWith("milk", StringComparison.Ordinal) ? FluidMaterial.Kind.Milk : FluidMaterial.Kind.Cum;
}

/// <summary>
/// One hidden client-side character that draws fluid: a Midlander whose top is PoseKit's generated model (blobs and
/// five-point tubes, one bone each of the human skeleton, as its <see cref="StandInShape"/> says) and whose other parts are an empty model, through a Penumbra
/// temporary collection of its own that also carries its colour (<see cref="FluidMaterial"/>). A writer on the bone stage
/// calls <see cref="Begin"/> each frame it draws with it, then puts each blob and tube bone; what it doesn't put is
/// folded away, and a stand-in nobody began that frame isn't shown.
/// </summary>
public sealed unsafe class StandIn
{
    internal readonly string Key;
    internal readonly Vector3? Colour;
    public readonly StandInShape Shape;
    internal Guid Collection;
    internal ushort Index = ushort.MaxValue;
    internal nint Address;
    internal int Stage;
    internal int LookTries;
    internal long DrawnAt, WantedAt, BegunFrame = -1;
    internal volatile bool Drawn;
    internal string Status = "wanted";
    internal string LoadedFiles = "";
    internal bool FilesLogged;
    /// The model file this one was made to wear (its shape's, as written when it was made).
    internal string ModelFile = "";
    internal int ModelTries;

    private nint skeletonSeen;
    private readonly int[] bone = new int[StandIns.BoneNames.Length];
    private readonly hkQsTransformf[] rest = new hkQsTransformf[StandIns.BoneNames.Length];
    private readonly bool[] put = new bool[StandIns.BoneNames.Length];
    /// What each bone is to be this frame, written all at once by <see cref="End"/>, and the shape's bones in the
    /// skeleton's own order. Havok moves a bone's children along when the bone is written after them, so a parent folded
    /// away last dragged every rope and blob under it to the fold: each parent has to go in before its children.
    private readonly hkQsTransformf[] want = new hkQsTransformf[StandIns.BoneNames.Length];
    private int[] order = [];
    private hkaPose* pose;
    private Vector3 standAt, foldAt;
    private Quaternion toModel = Quaternion.Identity;
    private float standScale = 1f;
    private float shownSolid = -1f;

    internal StandIn(string key, Vector3? colour, StandInShape shape)
    {
        Key = key;
        Colour = colour;
        Shape = shape;
    }

    public int BonesFound { get; private set; }

    /// Drawn with all its bones: it can be begun.
    public bool Ready => Drawn && Address != 0;

    private void SeeBones(StandIns pool, hkaPose* p)
    {
        if (skeletonSeen != (nint)p->Skeleton)
        {
            skeletonSeen = (nint)p->Skeleton;
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < p->Skeleton->Bones.Length; i++)
                if (p->Skeleton->Bones[i].Name.String is { Length: > 0 } name) names.TryAdd(name, i);
            var found = 0;
            for (var b = 0; b < bone.Length; b++)
            {
                bone[b] = names.GetValueOrDefault(StandIns.BoneNames[b], -1);
                if (bone[b] < 0) continue;
                rest[b] = Bones.ReferenceModel(p, bone[b]);
                found++;
            }
            BonesFound = found;
            if (found == bone.Length) pool.LearnRest(rest.Select(r => Bones.Rotation(r)).ToArray());
            order = Enumerable.Range(0, Shape.Bones).OrderBy(k => bone[k]).ToArray();
        }
    }

    /// Render thread, a frame nobody began it: every bone folded away all the same. Hiding it doesn't always take with
    /// the frame it's asked in, and a stand-in drawn as the game poses it is the model's ropes strung between a standing
    /// man's joints, metres long.
    internal void FoldUnbegun(StandIns pool)
    {
        if (Address == 0 || Index == ushort.MaxValue) return;
        var manager = ClientObjectManager.Instance();
        if (manager == null || (nint)manager->GetObjectByIndex(Index) != Address) return;
        var p = Bones.Pose((GameObject*)Address, out var skeleton);
        if (p == null || skeleton == null) return;
        SeeBones(pool, p);
        if (BonesFound < bone.Length) return;
        var turn = skeleton->Transform.Rotation;
        toModel = Quaternion.Inverse(new Quaternion(turn.X, turn.Y, turn.Z, turn.W));
        standAt = foldAt = skeleton->Transform.Position;
        standScale = MathF.Max(skeleton->Transform.Scale.X, 0.01f);
        Array.Clear(put);
        pose = p;
        whole = skeleton;
        End();
        folds++;
    }

    internal int folds;

    /// Render thread: stands it at <paramref name="spot"/>, <paramref name="size"/> times its own size (the game leaves a
    /// character out when where it stands, at its size, is off screen), shown <paramref name="solid"/> (0..1). False when
    /// it can't be drawn with this frame; nothing may be put then.
    public bool Begin(StandIns pool, Vector3 spot, float size, float solid)
    {
        pose = null;
        if (!Ready || Index == ushort.MaxValue) return false;
        // Not begun, so folded away and hidden like any stand-in nobody draws with.
        if (Environment.TickCount64 < heldUntil) return false;
        var manager = ClientObjectManager.Instance();
        if (manager == null || (nint)manager->GetObjectByIndex(Index) != Address) return false;
        var obj = (GameObject*)Address;
        var p = Bones.Pose(obj, out var skeleton);
        if (p == null || skeleton == null || p->ModelInSync == 0) return false;
        SeeBones(pool, p);
        // A skeleton without every bone would leave pieces where the model was built, in a heap: not shown.
        var draw = obj->DrawObject;
        if (BonesFound < bone.Length || draw == null)
        {
            if (draw != null) draw->IsVisible = false;
            return false;
        }
        obj->Position = spot;
        draw->Object.Position = spot;
        draw->Object.Scale = new Vector3(size);
        skeleton->Transform.Position = spot;
        skeleton->Transform.Scale = new Vector3(size);
        if (!draw->IsVisible) draw->IsVisible = true;
        // Against what the game has now, every frame (as S&G): the game sets it itself as a character appears, so set
        // once it was back to solid.
        if (MathF.Abs(((CharacterBase*)draw)->GetTransparency() - solid) > 0.005f) ((CharacterBase*)draw)->SetTransparency(solid);
        shownSolid = solid;
        var turn = skeleton->Transform.Rotation;
        toModel = Quaternion.Inverse(new Quaternion(turn.X, turn.Y, turn.Z, turn.W));
        standAt = spot;
        foldAt = spot;
        standScale = MathF.Max(size, 0.01f);
        pose = p;
        whole = skeleton;
        Array.Clear(put);
        BegunFrame = pool.Frame;
        WantedAt = Environment.TickCount64;
        return true;
    }

    /// One blob: its middle at <paramref name="centre"/> (world), its own axes turned by <paramref name="turn"/> and
    /// stretched along them, 1 being the model's own size (S&amp;G's PutShotBone).
    public void Blob(int k, Vector3 centre, Quaternion turn, Vector3 stretch)
    {
        if (pose == null || k < 0 || k >= Shape.Blobs) return;
        stretch = Vector3.Max(stretch, new Vector3(0.0001f));
        // The blob's middle is the model's origin: the bone is put back by its rest offset, stretched.
        var r = rest[k];
        var restLocal = Vector3.Transform(Bones.Translation(r), Quaternion.Inverse(Bones.Rotation(r)));
        var world = centre + Vector3.Transform(restLocal * stretch, turn);
        var at = Vector3.Transform(world - standAt, toModel) / standScale;
        var q = Quaternion.Normalize(toModel * turn);
        if (!float.IsFinite(at.X + at.Y + at.Z + q.W)) return;
        want[k] = Bones.Make(at, q, stretch * Bones.Scale(r) / standScale);
        put[k] = true;
    }

    /// One tube bone (<paramref name="tube"/>'s point <paramref name="ring"/>): the tube's ring for it on
    /// <paramref name="point"/> (world), turned as given (z along the rope, y off the surface), <paramref name="grow"/>
    /// times as thick as the model (S&amp;G's PutStrandBone).
    public void Tube(int tube, int ring, Vector3 point, Quaternion turn, float grow)
    {
        if (pose == null || tube < 0 || tube >= Shape.Tubes || ring < 0 || ring >= StandIns.TubePoints) return;
        var k = Shape.Blobs + tube * StandIns.TubePoints + ring;
        grow = MathF.Max(grow, 0.0001f);
        if (grow > 0.001f)
        {
            var far = Vector3.Distance(point, standAt);
            var step = ring > 0 && lastTube == tube && lastRing == ring - 1 ? Vector3.Distance(point, lastPoint) : 0f;
            // The last guard, whatever the cause: a ring over a metre from the one before would draw as a line across the
            // screen, so it stays on that one (noted below as out of range all the same).
            if (step > 1f || !float.IsFinite(step)) point = lastPoint;
            if (far > oddFar) (oddFar, oddWhat) = (far, $"tube {tube} ring {ring} {far:0.00} m from its stand-in");
            if (step > oddStep) (oddStep, oddStepWhat) = (step, $"tube {tube} ring {ring} {step:0.00} m from the ring before");
            if (grow > oddGrow) (oddGrow, oddGrowWhat) = (grow, $"tube {tube} ring {ring} grown {grow:0.0}");
            (lastTube, lastRing, lastPoint) = (tube, ring, point);
        }
        var r = rest[k];
        // The model's origin, so its ring lands on the point.
        var origin = point - Vector3.Transform(new Vector3(0, 0, ring * StandIns.TubeSpacing) * grow, turn);
        var world = origin + Vector3.Transform(Bones.Translation(r) * grow, turn);
        var at = Vector3.Transform(world - standAt, toModel) / standScale;
        var q = Quaternion.Normalize(toModel * turn * Bones.Rotation(r));
        if (!float.IsFinite(at.X + at.Y + at.Z + q.W)) return;
        want[k] = Bones.Make(at, q, Bones.Scale(r) * (grow / standScale));
        put[k] = true;
    }

    /// Everything not put since <see cref="Begin"/> folded away, out of sight; then every bone written, parents first.
    public void End()
    {
        if (pose == null) return;
        for (var k = 0; k < Shape.Bones; k++)
        {
            if (put[k]) continue;
            if (k < Shape.Blobs) Blob(k, foldAt, Quaternion.Identity, new Vector3(0.0001f));
            else Tube((k - Shape.Blobs) / StandIns.TubePoints, (k - Shape.Blobs) % StandIns.TubePoints, foldAt, Quaternion.Identity, 0.0001f);
        }
        foreach (var k in order)
        {
            if (!put[k]) continue;
            var b = Bones.At(pose, bone[k]);
            if (b != null) *b = want[k];
        }
        WriteTwins();
        wrote = (nint)pose;
        pose = null;
        ended++;
        if ((oddFar > 4f || oddStep > 0.8f || oddGrow > 12f) && Environment.TickCount64 - oddAt > 1500)
        {
            oddAt = Environment.TickCount64;
            Plugin.Log.Warning($"[body] stand-in {Key} drawn out of range: {oddWhat}; {oddStepWhat}; {oddGrowWhat}");
        }
        (oddFar, oddStep, oddGrow, lastTube) = (0f, 0f, 0f, -1);
    }

    /// The head and jaw bones are in the face's and hair's own skeletons too, which the game poses itself; a blob on one
    /// of those was drawn by that copy: a round gob in the air by the stand-in, swaying with a standing man's head. The
    /// copies get what the body's bone got.
    private FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton* whole;
    private readonly List<(int Partial, int Bone, int K)> twins = [];
    private readonly List<nint> twinsSeen = [];

    private void WriteTwins()
    {
        if (whole == null || whole->PartialSkeletons == null) return;
        var count = (int)whole->PartialSkeletonCount;
        var same = twinsSeen.Count == count;
        for (var part = 1; part < count; part++)
        {
            var other = whole->PartialSkeletons[part].GetHavokPose(0);
            var seen = other == null ? 0 : (nint)other->Skeleton;
            if (same && twinsSeen[part] != seen) same = false;
        }
        if (!same)
        {
            twins.Clear();
            twinsSeen.Clear();
            twinsSeen.Add(0);
            for (var part = 1; part < count; part++)
            {
                var other = whole->PartialSkeletons[part].GetHavokPose(0);
                twinsSeen.Add(other == null ? 0 : (nint)other->Skeleton);
                if (other == null || other->Skeleton == null) continue;
                for (var i = 0; i < other->Skeleton->Bones.Length; i++)
                    if (other->Skeleton->Bones[i].Name.String is { } name && Array.IndexOf(StandIns.BoneNames, name) is >= 0 and var k && k < Shape.Bones)
                        twins.Add((part, i, k));
            }
        }
        foreach (var (part, i, k) in twins)
        {
            var other = whole->PartialSkeletons[part].GetHavokPose(0);
            if (other == null || i >= other->ModelPose.Length) continue;
            var b = Bones.At(other, i);
            if (b != null) *b = want[k];
        }
    }

    private float oddFar, oddStep, oddGrow;
    private string oddWhat = "", oddStepWhat = "", oddGrowWhat = "";
    private long oddAt;
    private int lastTube = -1, lastRing;
    private Vector3 lastPoint;

    private int ended;
    private bool probed;

    /// The guard against whatever else moves a stand-in's bones once they're written (Customize+ scaling it as the
    /// player's copy did; any plugin posing the 200+ slots could): every rope ring and blob is then drawn away from
    /// where it was put, as lines metres long. Nothing can be put right after the frame is drawn, so the stand-in is
    /// left out for a while instead, longer each time it happens again: no fluid rather than lines.
    private nint wrote;
    private long heldUntil;
    private int meddledTimes, cleanFrames;
    /// Set on the render thread, taken by <see cref="StandIns.Tick"/>: what to say about it.
    internal volatile string? Meddled;

    /// Render thread, after the frame it was begun in is drawn: whether its bones are still as written.
    internal void Check()
    {
        if (wrote == 0 || Address == 0) return;
        var p = Bones.Pose((GameObject*)Address, out var skeleton);
        // Another pose than the one written (a redraw in between) says nothing either way.
        if (p == null || skeleton == null || (nint)p != wrote || BonesFound < bone.Length) return;
        var changed = 0;
        var worst = "";
        var worstBy = 0f;
        for (var k = 0; k < Shape.Bones; k++)
        {
            if (bone[k] < 0 || bone[k] >= p->ModelPose.Length) continue;
            var now = p->ModelPose[bone[k]];
            var far = Vector3.Distance(Bones.Translation(now), Bones.Translation(want[k])) * standScale;
            var size = Bones.Scale(want[k]).Length();
            var grown = Vector3.Distance(Bones.Scale(now), Bones.Scale(want[k])) / MathF.Max(size, 1e-6f);
            // A folded bone is 0.0001 of its size: only where it sits matters for one of those.
            var by = MathF.Max(far / 0.002f, put[k] ? grown / 0.05f : 0f);
            if (!(by > 1f) && float.IsFinite(by)) continue;
            changed++;
            if (by > worstBy || !float.IsFinite(by)) (worstBy, worst) = (by, $"{StandIns.BoneNames[k]} moved {far * 1000:0.#} mm, resized {grown * 100:0}%");
        }
        if (changed == 0)
        {
            // A long clean spell forgives: the next time starts short again.
            if (++cleanFrames > 3600) meddledTimes = 0;
            return;
        }
        cleanFrames = 0;
        meddledTimes++;
        heldUntil = Environment.TickCount64 + (meddledTimes <= 1 ? 1500 : meddledTimes == 2 ? 10_000 : 60_000);
        Hide();
        Meddled = $"{changed} of {Shape.Bones} bones changed after they were written (worst: {worst}); left out for {(heldUntil - Environment.TickCount64) / 1000.0:0.#} s";
    }

    /// Once, a little after it's first drawn with: what the game left of the bones written this frame once it had drawn
    /// it, into the log (which bones it moved, which exist in another partial skeleton, which rest scaled).
    internal void Probe()
    {
        if (probed || ended < 20) return;
        probed = true;
        var p = Bones.Pose((GameObject*)Address, out var skeleton);
        if (p == null || skeleton == null) return;
        var moved = new List<string>();
        var scaled = new List<string>();
        for (var k = 0; k < Shape.Bones; k++)
        {
            if (bone[k] < 0 || bone[k] >= p->ModelPose.Length) continue;
            var now = p->ModelPose[bone[k]];
            var far = Vector3.Distance(Bones.Translation(now), Bones.Translation(want[k]));
            var turned = 1f - MathF.Abs(Quaternion.Dot(Bones.Rotation(now), Bones.Rotation(want[k])));
            var grown = Vector3.Distance(Bones.Scale(now), Bones.Scale(want[k]));
            if (far > 1e-4f || turned > 1e-4f || grown > 1e-6f) moved.Add($"{StandIns.BoneNames[k]}#{k}(d{far:0.###} r{turned:0.###} s{grown:0.#####})");
            var rs = Bones.Scale(rest[k]);
            if (Vector3.Distance(rs, Vector3.One) > 1e-3f) scaled.Add($"{StandIns.BoneNames[k]}({rs.X:0.##},{rs.Y:0.##},{rs.Z:0.##})");
        }
        var twice = new List<string>();
        for (var part = 1; part < skeleton->PartialSkeletonCount; part++)
        {
            var other = skeleton->PartialSkeletons[part].GetHavokPose(0);
            if (other == null || other->Skeleton == null) continue;
            for (var i = 0; i < other->Skeleton->Bones.Length; i++)
                if (other->Skeleton->Bones[i].Name.String is { } name && Array.IndexOf(StandIns.BoneNames, name) is >= 0 and var at && at < Shape.Bones)
                    twice.Add($"{name}@{part}");
        }
        Plugin.Log.Information($"[body] stand-in probe {Key} ({Shape.Name}, {Shape.Bones} bones, {skeleton->PartialSkeletonCount} partial skeletons, model in sync {p->ModelInSync}, local {p->LocalInSync}): " +
                               $"moved after drawing {moved.Count}: {string.Join(' ', moved)} | in another partial {twice.Count}: {string.Join(' ', twice)} | rest scaled {scaled.Count}: {string.Join(' ', scaled)}");
    }

    internal void Hide()
    {
        if (Address == 0 || Index == ushort.MaxValue) return;
        var manager = ClientObjectManager.Instance();
        if (manager == null || (nint)manager->GetObjectByIndex(Index) != Address) return;
        var draw = ((GameObject*)Address)->DrawObject;
        if (draw != null && draw->IsVisible) draw->IsVisible = false;
    }

    internal void Forget()
    {
        Drawn = false;
        Index = ushort.MaxValue;
        Address = 0;
        skeletonSeen = 0;
        shownSolid = -1f;
        pose = null;
        whole = null;
        twins.Clear();
        twinsSeen.Clear();
        wrote = 0;
    }
}

/// <summary>
/// The pool of fluid stand-ins (climax-and-cum design, decision 4): made on need, each look (a key, with its colour) its
/// own, at most <see cref="Most"/>; let go when nobody asked for one for <see cref="KeepSeconds"/>, and all of them on a
/// zone change, logout, unload, or while Slappy &amp; Grabby is enabled. Made and removed on the framework thread
/// (<see cref="Tick"/>); asked for and drawn with on the bone stage.
/// </summary>
/// <remarks>The hidden character is set up as Slappy &amp; Grabby does its own (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed unsafe class StandIns : IBoneWriter, IDisposable
{
    public const int Blobs = 62, Tubes = 8, TubePoints = 5;
    public const float BlobRadius = 0.005f, TubeSpacing = 0.02f, TubeRadius = 0.0035f;

    /// Two for the cum that's flying and ten for what stays (S&amp;G keeps six); then the fluids' own (squirt and milk for
    /// each of the two, the drips, the string, the pull-out rope, the flood's two).
    public const int Most = 26;
    private const long KeepSeconds = 30;
    private const string ModTag = "PoseKitStandIn";

    /// The human skeleton's main bones (partial 0, from `skl_c0101b0001.sklb`) without the root ones: a shape's first
    /// ones carry a blob each, the next its tubes, five in a row. <see cref="Blobs"/> and <see cref="Tubes"/> are the cum's.
    public static readonly string[] BoneNames =
    [
        "j_kosi", "j_sebo_a", "j_asi_a_l", "j_asi_a_r", "j_buki2_kosi_l", "j_buki2_kosi_r", "j_buki_kosi_l", "j_buki_kosi_r",
        "j_sebo_b", "j_sk_b_a_l", "j_sk_b_a_r", "j_sk_f_a_l", "j_sk_f_a_r", "j_sk_s_a_l", "j_sk_s_a_r", "j_asi_b_l", "j_asi_b_r",
        "j_mune_l", "j_mune_r", "j_sebo_c", "j_sk_b_b_l", "j_sk_b_b_r", "j_sk_f_b_l", "j_sk_f_b_r", "j_sk_s_b_l", "j_sk_s_b_r",
        "j_asi_c_l", "j_asi_c_r", "j_buki_sebo_l", "j_buki_sebo_r", "j_kubi", "j_sako_l", "j_sako_r", "j_sk_b_c_l", "j_sk_b_c_r",
        "j_sk_f_c_l", "j_sk_f_c_r", "j_sk_s_c_l", "j_sk_s_c_r", "n_hizasoubi_l", "n_hizasoubi_r", "j_asi_d_l", "j_asi_d_r",
        "j_kao", "j_ude_a_l", "j_ude_a_r", "n_kataarmor_l", "n_kataarmor_r", "j_ago", "j_asi_e_l", "j_asi_e_r", "j_kami_a",
        "j_kami_f_l", "j_kami_f_r", "j_mimi_l", "j_mimi_r", "j_ude_b_l", "j_ude_b_r", "n_hkata_l", "n_hkata_r", "j_kami_b",
        "j_te_l", "j_te_r", "n_buki_tate_l", "n_buki_tate_r", "n_ear_a_l", "n_ear_a_r", "n_hhiji_l", "n_hhiji_r",
        "n_hijisoubi_l", "n_hijisoubi_r", "n_hte_l", "n_hte_r", "j_hito_a_l", "j_hito_a_r", "j_ko_a_l", "j_ko_a_r",
        "j_kusu_a_l", "j_kusu_a_r", "j_naka_a_l", "j_naka_a_r", "j_oya_a_l", "j_oya_a_r", "n_buki_l", "n_buki_r",
        "n_ear_b_l", "n_ear_b_r", "j_hito_b_l", "j_hito_b_r", "j_ko_b_l", "j_ko_b_r", "j_kusu_b_l", "j_kusu_b_r",
        "j_naka_b_l", "j_naka_b_r", "j_oya_b_l", "j_oya_b_r", "n_sippo_a", "n_sippo_b", "n_sippo_c", "n_sippo_d", "n_sippo_e",
    ];

    /// Game files of a gear-less Midlander male: the top shows the model, everything else nothing.
    private static readonly string[] TopPaths =
    [
        "chara/equipment/e0000/model/c0101e0000_top.mdl",
        "chara/human/c0101/obj/body/b0001/model/c0101b0001_top.mdl",
    ];
    private static readonly string[] EmptyPaths =
    [
        "chara/equipment/e0000/model/c0101e0000_met.mdl",
        "chara/equipment/e0000/model/c0101e0000_glv.mdl",
        "chara/equipment/e0000/model/c0101e0000_dwn.mdl",
        "chara/equipment/e0000/model/c0101e0000_sho.mdl",
        "chara/human/c0101/obj/body/b0001/model/c0101b0001_glv.mdl",
        "chara/human/c0101/obj/body/b0001/model/c0101b0001_dwn.mdl",
        "chara/human/c0101/obj/body/b0001/model/c0101b0001_sho.mdl",
        // (a gear-less body also loads this one, in model slot 15: seen in the first test)
        "chara/human/c0101/obj/body/b0003/model/c0101b0003_top.mdl",
        "chara/human/c0101/obj/body/b0003/model/c0101b0003_glv.mdl",
        "chara/human/c0101/obj/body/b0003/model/c0101b0003_dwn.mdl",
        "chara/human/c0101/obj/body/b0003/model/c0101b0003_sho.mdl",
        "chara/human/c0101/obj/face/f0001/model/c0101f0001_fac.mdl",
        "chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl",
    ];

    /// The Midlander skin material the model names: a coloured stand-in's collection gives its own there.
    private const string SkinMaterialPath = "chara/human/c0101/obj/body/b0001/material/v0001/mt_c0101b0001_a.mtrl";

    private readonly BoneStage stage;
    private readonly string folder;
    private readonly CreateTemporaryCollection createCollection = new(Plugin.PluginInterface);
    private readonly AddTemporaryMod addMod = new(Plugin.PluginInterface);
    private readonly AssignTemporaryCollection assignCollection = new(Plugin.PluginInterface);
    private readonly DeleteTemporaryCollection deleteCollection = new(Plugin.PluginInterface);
    private readonly SetCutsceneParentIndex setParent = new(Plugin.PluginInterface);
    private readonly object gate = new();
    private readonly Dictionary<string, StandIn> all = new(StringComparer.Ordinal);

    /// One of the pool's own hidden characters (framework thread).
    public bool Owns(nint address)
    {
        if (address == 0) return false;
        foreach (var s in all.Values)
            if (s.Address == address) return true;
        return false;
    }
    private readonly Dictionary<string, string> modelPaths = new(StringComparer.Ordinal);
    private string? emptyPath;
    /// Each bone's turn at rest, for the models (each blob is built turned as its bone, see ModelWriter.Fluid):
    /// the stand-in's own once one has been drawn, till then the player's (the same bones, near enough the same turns).
    private Quaternion[]? restTurns;
    private bool restExact, modelsStale;
    private int modelSerial;

    /// Render thread: a drawn stand-in's own rest turns. Models written from the player's are written again for the
    /// stand-ins made after this.
    internal void LearnRest(Quaternion[] exact)
    {
        lock (gate)
        {
            if (restExact) return;
            var same = restTurns != null && restTurns.Length == exact.Length;
            for (var i = 0; same && i < exact.Length; i++) same = MathF.Abs(Quaternion.Dot(restTurns![i], exact[i])) > 0.99999f;
            restTurns = exact;
            restExact = true;
            modelsStale = !same;
        }
    }

    private Quaternion[]? PlayerRest()
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return null;
        var pose = Bones.Pose((GameObject*)me.Address, out _);
        if (pose == null) return null;
        var turns = new Quaternion[BoneNames.Length];
        for (var b = 0; b < turns.Length; b++)
        {
            turns[b] = Quaternion.Identity;
            for (var i = 0; i < pose->Skeleton->Bones.Length; i++)
                if (pose->Skeleton->Bones[i].Name.String == BoneNames[b])
                {
                    if (Bones.ReferenceModelTurn(pose, i, out var turn)) turns[b] = turn;
                    break;
                }
        }
        return turns;
    }
    private readonly Dictionary<string, string> textures = new(StringComparer.Ordinal);
    private uint territory;
    private int materials;
    private long failedUntil;

    public StandIns(BoneStage stage, string configDirectory)
    {
        this.stage = stage;
        folder = Path.Combine(configDirectory, "body-standins");
    }

    internal long Frame { get; private set; }
    public string ModelsWritten { get; private set; } = "";

    /// The stand-in of a look, asked for (so made soon, and kept); null until there is one. <paramref name="colour"/>
    /// null wears plain skin (the Debug test); <paramref name="shape"/> null is the cum's. Any thread.
    public StandIn? Get(string key, Vector3? colour, StandInShape? shape = null)
    {
        lock (gate)
        {
            if (!all.TryGetValue(key, out var s))
            {
                if (all.Count >= Most) return null;
                all[key] = s = new StandIn(key, colour, shape ?? StandInShape.Cum);
            }
            s.WantedAt = Environment.TickCount64;
            return s;
        }
    }

    /// The stand-in of a look if there is one; not asked for.
    public StandIn? Find(string key)
    {
        lock (gate) return all.GetValueOrDefault(key);
    }

    public int Count
    {
        get { lock (gate) return all.Count; }
    }

    // ---------------------------------------------------------------- the bone stage: last of the writers

    public bool Active
    {
        get { lock (gate) return all.Count > 0; }
    }

    /// After every writer that draws with stand-ins: the ones nobody began this frame aren't shown.
    public void BeforeDraw()
    {
        lock (gate)
            foreach (var s in all.Values)
                if (s.BegunFrame != Frame)
                {
                    s.FoldUnbegun(this);
                    if (s.Drawn) s.Hide();
                }
        Frame++;
    }

    public void AfterDraw()
    {
        lock (gate)
            foreach (var s in all.Values)
                if (s.Drawn && s.BegunFrame == Frame - 1)
                {
                    s.Probe();
                    s.Check();
                }
    }

    // ---------------------------------------------------------------- the framework thread

    /// Writes every shape's model and the empty one into the plugin's folder and reads their layout back.
    public bool WriteModels()
    {
        Directory.CreateDirectory(folder);
        Quaternion[]? turns;
        lock (gate)
        {
            restTurns ??= PlayerRest();
            turns = restTurns;
            modelsStale = false;
            modelSerial++;
        }
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        var report = new System.Text.StringBuilder();
        var ok = true;
        foreach (var shape in StandInShape.All)
        {
            // A new name whenever what's written changes: the game keeps a model it has loaded by its name.
            var file = Path.Combine(folder, $"{shape.Name}_{modelSerial}_{Environment.TickCount64}.mdl");
            File.WriteAllBytes(file, ModelWriter.Fluid(BoneNames[..shape.Blobs], shape.BlobHalf, BoneNames[shape.Blobs..shape.Bones], TubePoints, TubeSpacing,
                shape.TubeRadius, shape.TubeSides, shape.TubeFlat, splats: shape.Splats, blobTurns: turns));
            var check = ModelCheck.Describe(File.ReadAllBytes(file));
            report.Append($"{shape.Name}: {check}; ");
            ok &= check.StartsWith("ok", StringComparison.Ordinal);
            written[shape.Name] = file;
        }
        var empty = Path.Combine(folder, "empty.mdl");
        File.WriteAllBytes(empty, ModelWriter.Empty("j_kosi"));
        var checkEmpty = ModelCheck.Describe(File.ReadAllBytes(empty));
        ok &= checkEmpty.StartsWith("ok", StringComparison.Ordinal);
        ModelsWritten = $"{report}empty: {checkEmpty}";
        Plugin.Log.Information($"[body] stand-in models written to {folder}: {ModelsWritten}");
        if (!ok) return false;
        foreach (var (name, file) in written) modelPaths[name] = file;
        emptyPath = empty;
        (string Game, string File, Func<byte[]> Make)[] made =
        [
            (FluidMaterial.MaskPath, "fluid_m.tex", FluidMaterial.MaskTexture),
            (FluidMaterial.IdPath, "fluid_id.tex", FluidMaterial.IdTexture),
        ];
        foreach (var kind in FluidMaterial.Kind.All)
        {
            var file = Path.Combine(folder, $"fluid_n_{kind.Name}_{kind.Alpha}.tex");
            File.WriteAllBytes(file, FluidMaterial.NormalTexture(kind.Alpha));
            textures[kind.NormalPath] = file;
        }
        foreach (var (game, name, make) in made)
        {
            var file = Path.Combine(folder, name);
            File.WriteAllBytes(file, make());
            textures[game] = file;
        }
        foreach (var old in Directory.GetFiles(folder, "*.mdl"))
            if (old != empty && !written.ContainsValue(old))
                try { File.Delete(old); } catch (Exception) { /* still loaded by the game: left for the next session */ }
        foreach (var old in Directory.GetFiles(folder, "fluid_*.mtrl"))
            try { File.Delete(old); } catch (Exception) { /* still loaded by the game: left for the next session */ }
        return true;
    }

    /// Makes what's asked for, draws it, lets go of what nobody asked for lately; everything on a zone change or logout.
    private bool meddlingSaid;

    public void Tick()
    {
        StandIn[] list;
        lock (gate)
        {
            if (all.Count == 0) return;
            list = all.Values.ToArray();
        }
        var gone = !Plugin.ClientState.IsLoggedIn || stage.SteppingAside || stage.Failed ||
                   (territory != 0 && Plugin.ClientState.TerritoryType != territory);
        if (gone)
        {
            Clear("zone change, logout or stepping aside");
            return;
        }
        var now = Environment.TickCount64;
        foreach (var s in list)
        {
            if (now - s.WantedAt > KeepSeconds * 1000)
            {
                Remove(s, "not asked for");
                continue;
            }
            if (s.Index == ushort.MaxValue)
            {
                if (now >= failedUntil && !Create(s)) failedUntil = now + 10_000;
                continue;
            }
            if (s.Meddled is { } what)
            {
                s.Meddled = null;
                Plugin.Log.Warning($"[body] stand-in {s.Key}: {what}");
                // Customize+ is the one known to do this, and may have taken it for the player's copy again.
                var com = ClientObjectManager.Instance();
                var obj = com != null ? com->GetObjectByIndex(s.Index) : null;
                if (obj != null && (nint)obj == s.Address) NotThePlayers(obj->ObjectIndex);
                if (!meddlingSaid)
                {
                    meddlingSaid = true;
                    Plugin.ChatGui.PrintError("[PoseKit] Another plugin is moving the bones of PoseKit's hidden fluid characters, which draws fluids as long lines. " +
                                              "PoseKit hides the fluid while that happens. If you use Customize+, check that it's up to date.");
                }
            }
            Advance(s);
        }
    }

    private bool Create(StandIn s)
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return false;
        if (!stage.Running && !stage.Start()) return false;
        try
        {
            bool stale;
            lock (gate) stale = modelsStale;
            if ((stale || emptyPath == null || !modelPaths.ContainsKey(s.Shape.Name)) && !WriteModels())
            {
                Plugin.Log.Error($"[body] the generated stand-in models didn't read back: {ModelsWritten}");
                return false;
            }
            var paths = new Dictionary<string, string>();
            s.ModelFile = Path.GetFileName(modelPaths[s.Shape.Name]);
            foreach (var p in TopPaths) paths[p] = modelPaths[s.Shape.Name];
            foreach (var p in EmptyPaths) paths[p] = emptyPath!;
            if (s.Colour is { } colour)
            {
                // A new file name each time: the game keeps what it has loaded by name.
                var material = Path.Combine(folder, $"fluid_{++materials}_{Environment.TickCount64}.mtrl");
                File.WriteAllBytes(material, FluidMaterial.Build(colour, s.Shape.Kind));
                paths[SkinMaterialPath] = material;
                foreach (var (game, file) in textures) paths[game] = file;
            }
            var made = createCollection.Invoke("PoseKit", $"PoseKit stand-in ({s.Key})", out s.Collection);
            if (made != PenumbraApiEc.Success || s.Collection == Guid.Empty)
            {
                Plugin.Log.Warning($"[body] Penumbra couldn't make a stand-in collection ({made})");
                s.Collection = Guid.Empty;
                return false;
            }
            var added = addMod.Invoke(ModTag, s.Collection, paths, string.Empty, 99);
            if (added != PenumbraApiEc.Success)
            {
                Plugin.Log.Warning($"[body] Penumbra couldn't add the stand-in files ({added})");
                DeleteCollection(s.Collection);
                s.Collection = Guid.Empty;
                return false;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[body] stand-in files failed");
            DeleteCollection(s.Collection);
            s.Collection = Guid.Empty;
            return false;
        }

        var com = ClientObjectManager.Instance();
        var slot = com->CreateBattleCharacter();
        if (slot == 0xFFFFFFFF)
        {
            Plugin.Log.Warning("[body] no free object slot for a stand-in");
            DeleteCollection(s.Collection);
            s.Collection = Guid.Empty;
            return false;
        }
        s.Index = (ushort)slot;
        var obj = (BattleChara*)com->GetObjectByIndex(s.Index);
        if (obj == null)
        {
            Remove(s, "not made");
            return false;
        }
        s.Address = (nint)obj;
        // Set up from the player for position only (an NPC copy kept being that NPC to the game, in S&G), then nothing
        // of theirs kept: no statuses, no effects, no name, no look.
        obj->Character.CharacterSetup.CopyFromCharacter((Character*)me.Address, CharacterSetupContainer.CopyFlags.Position);
        ForgetCopiedEffects(obj);
        SetLook(&obj->Character);
        Nameless(&obj->Character);
        var go = (GameObject*)obj;
        try { setParent.Invoke(go->ObjectIndex, -1); } catch (Exception) { /* old Penumbra: the link stays, the files are ours anyway */ }
        NotThePlayers(go->ObjectIndex);
        var at = go->Position;
        go->SetPosition(at.X, at.Y, at.Z);
        territory = Plugin.ClientState.TerritoryType;
        (s.Stage, s.LookTries, s.FilesLogged, s.ModelTries) = (0, 0, false, 0);
        s.Status = $"made (object {go->ObjectIndex})";
        Plugin.Log.Information($"[body] stand-in {s.Key} made: object {go->ObjectIndex}, client index {s.Index}");
        return true;
    }

    /// Collection, then drawing, then checking what it's drawn as.
    private void Advance(StandIn s)
    {
        var com = ClientObjectManager.Instance();
        var now = (nint)com->GetObjectByIndex(s.Index);
        if (now == 0)
        {
            Plugin.Log.Warning($"[body] stand-in {s.Key} is gone by itself");
            DeleteCollection(s.Collection);
            lock (gate) all.Remove(s.Key);
            s.Forget();
            return;
        }
        s.Address = now;
        var character = (Character*)now;
        var go = (GameObject*)now;
        Nameless(character);
        switch (s.Stage)
        {
            case 0:
                var result = assignCollection.Invoke(s.Collection, go->ObjectIndex, true);
                if (result != PenumbraApiEc.Success)
                {
                    Plugin.Log.Warning($"[body] Penumbra wouldn't give stand-in {s.Key} its files ({result})");
                    Remove(s, "no collection");
                    failedUntil = Environment.TickCount64 + 10_000;
                    return;
                }
                s.Stage = 1;
                return;
            case 1:
                // One at a time: two drawn in the same moment have been given the same model by the game (seen with
                // milk and its extra drops), and a model on the wrong stand-in has ropes nothing folds away.
                if (drawing != null && drawing != s && !drawing.Drawn && drawing.Index != ushort.MaxValue && Environment.TickCount64 - drawing.DrawnAt < 3000) return;
                drawing = s;
                NotThePlayers(go->ObjectIndex);
                // The look again just before drawing: the game puts the copied one back in between (S&G).
                SetLook(character);
                go->EnableDraw();
                s.DrawnAt = Environment.TickCount64;
                s.Stage = 2;
                s.Status = "drawing";
                return;
        }
        var draw = go->DrawObject;
        var isHuman = draw != null && draw->Object.GetObjectType() == ObjectType.CharacterBase &&
                      ((CharacterBase*)draw)->GetModelType() == CharacterBase.ModelType.Human;
        if (!isHuman || character->DrawData.CustomizeData.Race != 1)
        {
            s.Drawn = false;
            if (Environment.TickCount64 - s.DrawnAt < 3000) return;
            go->DisableDraw();
            if (++s.LookTries > 5)
            {
                Plugin.Log.Warning($"[body] stand-in {s.Key} wouldn't draw as a Midlander; removed");
                Remove(s, "wrong look");
                failedUntil = Environment.TickCount64 + 10_000;
                return;
            }
            SetLook(character);
            s.Stage = 1;
            return;
        }
        if (!s.Drawn)
        {
            // Its own shape's model, or it isn't drawn with: another shape's would leave bones nobody writes where the
            // model was built, drawn as lines across the screen. Still loading: waited for.
            var worn = WornModel((CharacterBase*)draw);
            if (worn == null)
            {
                draw->IsVisible = false;
                if (Environment.TickCount64 - s.DrawnAt < 5000) return;
            }
            else if (s.ModelFile.Length > 0 && !worn.Contains(s.ModelFile, StringComparison.OrdinalIgnoreCase))
            {
                draw->IsVisible = false;
                Plugin.Log.Warning($"[body] stand-in {s.Key} was given the wrong model ({worn}, not {s.ModelFile}); drawn again");
                go->DisableDraw();
                if (++s.ModelTries > 4)
                {
                    Remove(s, "wrong model");
                    failedUntil = Environment.TickCount64 + 3_000;
                    return;
                }
                s.Stage = 1;
                return;
            }
            // Not shown until a writer begins it: where it was made is the player's own spot.
            draw->IsVisible = false;
            s.Drawn = true;
        }
        s.Status = $"drawn (object {go->ObjectIndex}), {s.BonesFound} of {BoneNames.Length} bones found";
        if (!s.FilesLogged && Environment.TickCount64 - s.DrawnAt > 2000)
        {
            s.FilesLogged = true;
            s.LoadedFiles = DrawnFiles((CharacterBase*)draw);
            Plugin.Log.Information($"[body] stand-in {s.Key} drawn with: {s.LoadedFiles}");
        }
    }

    /// Customize+ keeps its own note of whose copy a character in these slots is, and scales a copy's bones as its
    /// owner's, after the bone stage has written them: every scaled bone then drew its blob or rope ring far from where
    /// it was put (lines to the feet, strips in the air). S&amp;G's stand-in has none of a human's bones, so it never met
    /// this. Told it's nobody's copy, Customize+ leaves it alone.
    private static void NotThePlayers(ushort index)
    {
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<int, int, int>("CustomizePlus.GameState.SetCutsceneParentIndex").InvokeFunc(index, -1);
        }
        catch (Exception)
        {
            // No Customize+, or one without this call.
        }
    }

    /// Hides it at once, then deletes it and its collection after the frame is drawn.
    public void Remove(StandIn s, string why)
    {
        lock (gate) all.Remove(s.Key);
        var slot = s.Index;
        var was = s.Address;
        var dropped = s.Collection;
        s.Collection = Guid.Empty;
        s.Forget();
        if (slot == ushort.MaxValue)
        {
            DeleteCollection(dropped);
            return;
        }
        var com = ClientObjectManager.Instance();
        var obj = com->GetObjectByIndex(slot);
        if (obj != null && (nint)obj == was) obj->DisableDraw();
        stage.AfterNextDraw(() =>
        {
            var manager = ClientObjectManager.Instance();
            if (manager != null && was != 0 && (nint)manager->GetObjectByIndex(slot) == was) manager->DeleteObjectByIndex(slot, 0);
            DeleteCollection(dropped);
        });
        Plugin.Log.Information($"[body] stand-in {s.Key} removed: {why}");
    }

    public void Remove(string key, string why)
    {
        if (Find(key) is { } s) Remove(s, why);
    }

    public void Clear(string why)
    {
        StandIn[] list;
        lock (gate) list = all.Values.ToArray();
        foreach (var s in list) Remove(s, why);
        territory = 0;
    }

    public void Dispose() => Clear("unload");

    private void DeleteCollection(Guid which)
    {
        if (which == Guid.Empty) return;
        try { deleteCollection.Invoke(which); }
        catch (Exception ex) { Plugin.Log.Warning($"[body] a stand-in collection couldn't be deleted: {ex.Message}"); }
    }

    private StandIn? drawing;

    /// The generated model a stand-in is wearing (its file's name as the game has it); null while none is loaded.
    private string? WornModel(CharacterBase* characterBase)
    {
        var ours = Path.GetFileName(folder.TrimEnd('/', '\\'));
        for (var i = 0; i < characterBase->SlotCount && characterBase->Models != null; i++)
        {
            var model = characterBase->Models[i];
            if (model == null || model->ModelResourceHandle == null) continue;
            var name = model->ModelResourceHandle->ResourceHandle.FileName.ToString();
            if (name.Contains(ours, StringComparison.OrdinalIgnoreCase) && !name.EndsWith("empty.mdl", StringComparison.OrdinalIgnoreCase)) return name;
        }
        return null;
    }

    private static string DrawnFiles(CharacterBase* characterBase)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < characterBase->SlotCount && characterBase->Models != null; i++)
        {
            var model = characterBase->Models[i];
            if (model == null || model->ModelResourceHandle == null) continue;
            text.Append($"[{i}] {model->ModelResourceHandle->ResourceHandle.FileName} ");
            for (var m = 0; m < model->MaterialCount && model->Materials != null; m++)
                if (model->Materials[m] != null && model->Materials[m]->MaterialResourceHandle != null)
                    text.Append($"({model->Materials[m]->MaterialResourceHandle->FileName}, shader {model->Materials[m]->MaterialResourceHandle->ShpkName}) ");
        }
        return text.Length == 0 ? "no models" : text.ToString();
    }

    /// The copied statuses and effect flags cleared, not freed (they're the player's); S&amp;G found a stand-in copied in a
    /// hot spring's steam crashed the game otherwise. Visual effects are left alone: clearing them crashed it too.
    internal static void ForgetCopiedEffects(BattleChara* c)
    {
        ((byte*)&c->Character.Effects)[0x30] = 0;
        var statuses = (byte*)&c->StatusManager;
        for (var i = 0x8; i < 0x3C8; i++) statuses[i] = 0;
        statuses[0x3D8] = 0;
    }

    internal static void Nameless(Character* c)
    {
        c->NameId = 0;
        c->EventHandlerNameId = 0;
        c->TransformationNameId = 0;
        var obj = (GameObject*)c;
        obj->BaseId = 0;
        obj->LayoutId = 0;
        obj->TargetableStatus &= ~ObjectTargetableFlags.IsTargetable;
        var name = obj->Name;
        if (name.Length > 0 && name[0] != 0) name.Clear();
    }

    /// A Midlander male (race, sex, body, height, clan, face, hair all real values: S&amp;G found clan 0 crashed Penumbra's
    /// height lookup), with no gear and no weapons.
    private static void SetLook(Character* c)
    {
        c->ModelContainer.ModelCharaId = 0;
        c->ModelContainer.ModelSkeletonId = 0;
        c->DrawData.CustomizeData = default;
        var look = (byte*)&c->DrawData.CustomizeData;
        look[0] = 1; look[1] = 0; look[2] = 1; look[3] = 50; look[4] = 1; look[5] = 1; look[6] = 1;
        for (var slot = 0; slot < 10; slot++) c->DrawData.Equipment((DrawDataContainer.EquipmentSlot)slot) = default;
        for (var slot = 0; slot < 2; slot++) c->DrawData.Weapon((DrawDataContainer.WeaponSlot)slot).ModelId = default;
    }
}
