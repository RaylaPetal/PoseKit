#if DEBUG
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body;

/// <summary>
/// "/posekit bonetest" (body-rework-spikes task 1.3): grows the target's (or the player's) upper body 1.2 times from the
/// lower back (`j_sebo_a` and everything below it), visible on any body; "bonetest bend" bends the penis chain 10° at its
/// base instead, which shows only with a penis model drawn (IVCS gives every body the chain's bones). Starts from the
/// animation's pose every frame, so a paused pose stays changed by the same amount, not more each frame.
/// </summary>
public sealed unsafe class BoneTest : IBoneWriter
{
    public enum Mode { Spine, Bend }

    private const string ChainBase = "iv_ochinko_a";
    private const string ChainSecond = "iv_ochinko_b";
    private const string Spine = "j_sebo_a";
    private const float BendDegrees = 10f;
    private const float SpineGrowth = 1.2f;

    private readonly BoneStage stage;
    private readonly BoneMemory memory = new();

    // Set on the framework thread, read by the render call.
    private volatile bool active;
    private bool resultSaid;
    private nint character;
    private ulong entityId;
    private Mode mode;

    public BoneTest(BoneStage stage)
    {
        this.stage = stage;
        stage.Add(this);
    }

    public bool Active => active;
    public string Who { get; private set; } = "";
    public Mode Running => mode;
    public int FrozenStarts => memory.FrozenStarts;
    /// What the last frame did, for the panel ("bent 12 bones", "no chain on this body", ...).
    public string LastResult { get; private set; } = "";

    /// Toggles the test: on for the target (a player) or yourself, off when it's already running.
    public void Command(Mode? wanted)
    {
        if (active && wanted == null)
        {
            Stop();
            Print("Bone test off.");
            return;
        }
        var who = Plugin.TargetManager.Target as IPlayerCharacter ?? Plugin.ObjectTable.LocalPlayer;
        if (who == null) return;
        if (Lalafells.Is(who))
        {
            Print("The bone test isn't available for Lalafells.");
            return;
        }
        if (!stage.Start()) return;
        memory.Forget();
        character = who.Address;
        entityId = who.GameObjectId;
        mode = wanted ?? Mode.Spine;
        LastResult = "";
        resultSaid = false;
        Who = who.Name.TextValue;
        active = true;
        Print($"Bone test on for {Who}: {(mode == Mode.Bend ? "the penis chain bent 10° at its base (shows only with a penis drawn)" : "the upper body grown 1.2 times from the lower back")}. " +
              "Run it again to stop. Counts go to /xllog (\"[body]\").");
    }

    public void Stop()
    {
        active = false;
        character = 0;
    }

    /// Framework thread: ends the test when its character is gone or turned into a Lalafell.
    public void Tick()
    {
        if (!active) return;
        if (!resultSaid && LastResult.Length > 0)
        {
            resultSaid = true;
            Print($"Bone test, first frame: {LastResult}.");
            Plugin.Log.Information($"[body] bone test on {Who}: {LastResult}");
        }
        IPlayerCharacter? found = null;
        foreach (var obj in Plugin.ObjectTable)
            if (obj.Address == character && obj.GameObjectId == entityId && obj is IPlayerCharacter player)
            {
                found = player;
                break;
            }
        if (found == null)
        {
            Stop();
            Print("Bone test off: its character is gone.");
        }
        else if (Lalafells.Is(found))
        {
            Stop();
            Print("Bone test off: the bone test isn't available for Lalafells.");
        }
    }

    public void BeforeDraw()
    {
        var obj = (GameObject*)character;
        var pose = Bones.Pose(obj, out _);
        if (pose == null || pose->ModelInSync == 0)
        {
            LastResult = "not drawn";
            return;
        }

        var chainBase = mode == Mode.Bend ? memory.Index(pose, ChainBase) : -1;
        if (mode == Mode.Bend && (chainBase < 0 || memory.Index(pose, ChainSecond) < 0))
        {
            LastResult = "no penis chain bones on this skeleton";
            return;
        }
        var root = mode == Mode.Bend ? chainBase : memory.Index(pose, Spine);
        var rootBone = Bones.At(pose, root);
        if (rootBone == null)
        {
            LastResult = $"no {(mode == Mode.Bend ? ChainBase : Spine)}";
            return;
        }

        // The root and everything below it turn (or grow) round the root's own position, children carried by hand (the
        // writes don't propagate). The bend is about the character's side-to-side axis, so it bends up.
        var rootStart = memory.StartOf(root, *rootBone);
        var pivot = Bones.Translation(rootStart);
        var turn = mode == Mode.Bend ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, -BendDegrees * MathF.PI / 180f) : Quaternion.Identity;
        var grow = mode == Mode.Bend ? 1f : SpineGrowth;
        var count = 0;
        var bones = pose->Skeleton->Bones.Length;
        for (var i = 0; i < bones; i++)
        {
            if (!Bones.Under(pose, i, root)) continue;
            var bone = Bones.At(pose, i);
            if (bone == null) continue;
            var start = i == root ? rootStart : memory.StartOf(i, *bone);
            var moved = Bones.Turned(start, pivot, turn, grow);
            *bone = moved;
            memory.Record(i, start, moved);
            count++;
        }
        LastResult = mode == Mode.Bend ? $"bent {count} bones" : $"grew {count} bones";
        return;
    }

    public void AfterDraw() => memory.AfterDraw(Bones.Pose((GameObject*)character, out _));

    private static void Print(string message) => Plugin.ChatGui.Print($"[PoseKit] {message}");
}
#endif
