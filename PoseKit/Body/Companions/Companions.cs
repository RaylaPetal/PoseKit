using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using Penumbra.Api.IpcSubscribers;
using PoseKit.Body.Dps;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body.Companions;

/// <summary>One companion: a character of the player's own beside them, on this screen only.</summary>
public sealed class Companion
{
    public static readonly string[] Places = ["In front, facing you", "In front, back to you", "On your left, facing you", "On your right, facing you", "On your spot, facing your way"];
    public static readonly string[] Stances = ["Upright", "On its back", "On its stomach"];
    public static readonly string[] Genitals = ["As it looks", "No penis", "A penis", "A soft penis"];

    internal ushort Index = ushort.MaxValue;
    internal uint Territory;
    internal bool Drawn;
    internal ushort Animation;

    public int Number { get; internal init; }
    public nint Address { get; internal set; }
    public string Name => Look is { Name.Length: > 0 } look ? look.Name : $"Companion {Number}";
    /// The file its look came from; null: a copy of the player.
    public string? LookFile { get; internal set; }
    internal Looks.FileLook? Look;

    public float Distance = 0.6f;
    public int Place;
    /// Degrees, on top of where it's placed.
    public float Turn;
    public int Stance;
    /// Centimetres: its left, up, forward, as it faces.
    public Vector3 Offset;
    /// How far down it is, on the crouch wheel's scale (0: standing).
    public float Crouch;
    /// 0 as it looks, 1 no penis, 2 a penis, 3 a soft one.
    public int Genital;

    public string Status { get; internal set; } = "";
    public bool Exists => Index != ushort.MaxValue;
    public bool Shown => Exists && Drawn && Address != 0;
    public bool InAnimation => Animation != 0;
}

/// <summary>
/// The player's companions: up to six characters beside them, on this screen only, that take every body feature in
/// place of a second player. Each is a copy of the player's own look (mods included, through Penumbra's parent link) or
/// a look from a character file the player picked. Never a copy of anyone else's character from the game. Gone on a
/// zone change, logout, a duty, PvP and unload.
/// </summary>
/// <remarks>
/// Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Actors.cs and its TestClone, whose create and
/// remove paths PoseKit's Debug test partner had proven; that test partner is now the first companion. Not done:
/// leading or carrying one, leashes, a companion seen by others. Framework thread, except the bone writer.
/// </remarks>
public sealed unsafe class Companions : IBoneWriter, IDisposable
{
    public const int Most = 6;

    private readonly BoneStage stage;
    private BodyRegistry? registry;
    private BodyCrouch? crouch;
    private readonly Looks looks;
    private readonly SetCutsceneParentIndex setParent = new(Plugin.PluginInterface);
    private readonly List<Companion> all = [];
    // Read by the render thread: replaced, never changed.
    private volatile Companion[] shown = [];
    private volatile nint[] restart = [];

    private static Companions? current;

    /// The first companion as the object table has it, or null (the Debug tests' target).
    public static IPlayerCharacter? FirstCharacter => current is { } c && c.all.Find(x => x.Shown) is { } first ? Bodies.CharacterOf(first.Address) : null;

    public Companions(BoneStage stage)
    {
        this.stage = stage;
        looks = new Looks();
        current = this;
        // Added before the body pipeline, so everything after poses each one where it's drawn.
        stage.Add(this);
    }

    /// Wired once the body services exist: a companion's genitals and crouch level are handed to them every tick.
    public void Attach(BodyRegistry bodies, BodyCrouch legs)
    {
        registry = bodies;
        crouch = legs;
    }

    public IReadOnlyList<Companion> All => all;
    public bool LooksFromFiles => looks.Available;
    public string LooksMissing => looks.Missing;

    public bool Is(nint address) => Of(address) != null;

    public Companion? Of(nint address)
    {
        if (address == 0) return null;
        foreach (var c in all)
            if (c.Address == address) return c;
        return null;
    }

    public IPlayerCharacter? CharacterOf(Companion? c) => c is { Shown: true } ? Bodies.CharacterOf(c.Address) : null;

    private static void Say(string text) => Plugin.ChatGui.Print($"[PoseKit] {text}");
    private static void Refuse(string text) => Plugin.ChatGui.PrintError($"[PoseKit] {text}");

    private static string? NotNow()
    {
        if (!Plugin.ClientState.IsLoggedIn) return "not logged in";
        if (Plugin.ClientState.IsPvP) return "not in PvP";
        if (Plugin.Condition[ConditionFlag.BoundByDuty] || Plugin.Condition[ConditionFlag.BoundByDuty56] || Plugin.Condition[ConditionFlag.BoundByDuty95]) return "not in a duty";
        return null;
    }

    /// A new companion in front of the player, facing them: a copy of them, or (with a file) wearing that file's look.
    public Companion? Add() => Add(null);

    /// A companion wearing a character file's look: read in the background, added once it's read, refused with the reason
    /// in chat when the file can't be used.
    public void AddFromFile(string path)
    {
        if (!looks.Available)
        {
            Refuse($"A look from a file needs {looks.Missing}.");
            return;
        }
        if (all.Count >= Most)
        {
            Refuse($"You already have {Most} companions: remove one first.");
            return;
        }
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
        {
            Refuse("That file isn't there.");
            return;
        }
        looks.Begin(path);
        Say("Reading the look's file...");
    }

    private Companion? Add(Looks.FileLook? look)
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } me) return null;
        if (NotNow() is { } why)
        {
            Refuse($"Companions are {why}.");
            return null;
        }
        if (all.Count >= Most)
        {
            Refuse($"You already have {Most} companions: remove one first.");
            return null;
        }
        if (!stage.Start())
        {
            Refuse("The body features couldn't start, so no companion can be shown.");
            return null;
        }
        var com = ClientObjectManager.Instance();
        var slot = com->CreateBattleCharacter();
        if (slot == 0xFFFFFFFF)
        {
            Refuse("The game has no free slot for a companion.");
            return null;
        }
        var made = (BattleChara*)com->GetObjectByIndex((ushort)slot);
        if (made == null)
        {
            com->DeleteObjectByIndex((ushort)slot, 0);
            Refuse("The companion was made but couldn't be found.");
            return null;
        }
        var number = 1;
        while (all.Exists(c => c.Number == number)) number++;
        var companion = new Companion
        {
            Number = number, Index = (ushort)slot, Address = (nint)made, Territory = Plugin.ClientState.TerritoryType, LookFile = look?.File, Look = look,
            // Each new one a little further round, so they don't stand in each other.
            Place = all.Count switch { 1 => 2, 2 => 3, _ => 0 }, Distance = all.Count >= 3 ? 1.2f : 0.6f,
        };
        var source = (Character*)me.Address;
        made->Character.CharacterSetup.CopyFromCharacter(source, CharacterSetupContainer.CopyFlags.Position);
        StandIns.ForgetCopiedEffects(made);
        CopyLook(source, &made->Character);
        StandIns.Nameless(&made->Character);
        var obj = (GameObject*)made;
        if (look == null)
        {
            // The player's own mods on it: Penumbra treats it as their copy.
            try { setParent.Invoke(obj->ObjectIndex, me.ObjectIndex); }
            catch (Exception ex) { Plugin.Log.Warning($"[companions] {companion.Name} couldn't be linked to your mods: {ex.Message}"); }
        }
        all.Add(companion);
        if (look != null) looks.Wear(companion, obj->ObjectIndex, all);
        PlaceIt(companion);
        companion.Status = "made";
        Plugin.Log.Information($"[companions] {companion.Name} made: object {obj->ObjectIndex}{(look != null ? ", look from a file" : "")}");
        return companion;
    }

    /// Put where it's set to stand, from where the player is now.
    public void PlaceIt(Companion c)
    {
        if (c.Address == 0 || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        var turn = me.Rotation;
        var forward = new Vector3(MathF.Sin(turn), 0, MathF.Cos(turn));
        var left = new Vector3(forward.Z, 0, -forward.X);
        var d = Math.Clamp(c.Distance, 0f, 3f);
        var (spot, facing) = c.Place switch
        {
            1 => (forward * d, turn),
            2 => (left * d, turn - MathF.PI / 2),
            3 => (-left * d, turn + MathF.PI / 2),
            4 => (Vector3.Zero, turn),
            _ => (forward * d, turn + MathF.PI),
        };
        var at = me.Position + spot;
        var obj = (GameObject*)c.Address;
        obj->SetPosition(at.X, at.Y, at.Z);
        obj->SetRotation(facing + c.Turn * MathF.PI / 180f);
    }

    /// Framework thread: a companion moved over the ground and turned by this much (a DPS putting it at arm's length,
    /// facing what it's to reach). False if it isn't one of ours or the move is no real one.
    public bool StepTo(nint address, Vector3 move, float turn)
    {
        if (all.Find(c => c.Address == address) is not { } c || c.Stance != 0) return false;
        move.Y = 0f;
        if (!float.IsFinite(move.X + move.Z + turn) || move.Length() > 4f) return false;
        var obj = (GameObject*)c.Address;
        var at = obj->Position;
        obj->SetPosition(at.X + move.X, at.Y, at.Z + move.Z);
        obj->SetRotation(obj->Rotation + turn);
        return true;
    }

    /// Put into the animation the player is in now and kept in it, whatever they play after; both started over together.
    public void Join(Companion c)
    {
        if (c.Address == 0 || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        c.Animation = ((Character*)me.Address)->Timeline.TimelineSequencer.GetSlotTimeline(0);
        if (c.Animation == 0)
        {
            c.Status = "no animation of yours to join";
            return;
        }
        c.Status = "in your animation";
        InStep(c);
    }

    /// Its animation and the player's started over at the same moment.
    public void InStep(Companion c)
    {
        if (c.Address != 0 && Plugin.ObjectTable.LocalPlayer is { } me) restart = [me.Address, c.Address];
    }

    public void Free(Companion c)
    {
        c.Animation = 0;
        if (c.Address != 0) ((Character*)c.Address)->Timeline.BaseOverride = 0;
        c.Status = "animation let go";
    }

    /// Framework thread: each drawn a tick after it's made, kept in its animation, its settings handed on, forgotten when
    /// the game cleared it, removed where companions can't be.
    public void Tick()
    {
        while (looks.Poll(out var read, out var error))
        {
            if (read == null) Refuse($"That file can't be used: {error}.");
            else if (Add(read) == null) looks.TakeOff(new Companion { Look = read });
        }
        if (all.Count == 0)
        {
            if (shown.Length > 0) shown = [];
            return;
        }
        var why = !Plugin.ClientState.IsLoggedIn ? "logout" : NotNow();
        var manager = ClientObjectManager.Instance();
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var c = all[i];
            if (manager == null || (nint)manager->GetObjectByIndex(c.Index) != c.Address)
            {
                Plugin.Log.Information($"[companions] {c.Name} gone: the game cleared it");
                Forget(c);
                all.RemoveAt(i);
                continue;
            }
            if (why != null || Plugin.ClientState.TerritoryType != c.Territory)
            {
                Remove(c, why ?? "zone change");
                continue;
            }
            var copy = (Character*)c.Address;
            if (!c.Drawn)
            {
                // The look again: the game puts the copied one back in between.
                if (Plugin.ObjectTable.LocalPlayer is { } me) CopyLook((Character*)me.Address, copy);
                ((GameObject*)copy)->EnableDraw();
                c.Drawn = true;
                c.Status = c.Look != null ? "wearing its file's look" : "a copy of you";
            }
            looks.Tick(c);
            registry?.SetSentMode(c.Address, c.Genital switch { 1 => PenisMode.None, 2 => PenisMode.Erect, 3 => PenisMode.Flaccid, _ => null });
            crouch?.SetHandLevel(c.Address, c.Crouch);
            if (c.Animation == 0) continue;
            if (copy->Timeline.BaseOverride != c.Animation) copy->Timeline.BaseOverride = c.Animation;
            if (copy->Timeline.TimelineSequencer.GetSlotTimeline(0) != c.Animation) copy->Timeline.TimelineSequencer.PlayTimeline(c.Animation);
        }
        var list = all.FindAll(c => c.Shown);
        if (list.Count != shown.Length || !list.TrueForAll(c => Array.IndexOf(shown, c) >= 0)) shown = list.ToArray();
    }

    public bool Active => shown.Length > 0;

    /// Each one's whole model laid down, moved or turned as set; everything after goes by this, so the skin is where it's
    /// drawn. And an animation restart, on the frame it was asked.
    public void BeforeDraw()
    {
        foreach (var c in shown)
        {
            if (c.Stance == 0 && c.Offset == Vector3.Zero) continue;
            var copy = (GameObject*)c.Address;
            if (!DpsState.Alive(c.Address)) continue;
            var pose = Bones.Pose(copy, out var skeleton);
            if (pose == null || skeleton == null || copy->DrawObject == null) continue;
            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, copy->Rotation);
            var tip = c.Stance switch
            {
                1 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2),
                2 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
                _ => Quaternion.Identity,
            };
            // Raised by the body's thickness, so it lies on the floor rather than in it.
            var lift = c.Stance switch { 1 => 0.11f, 2 => 0.13f, _ => 0f } * MathF.Max(skeleton->Transform.Scale.Y, 0.3f);
            var turn = Quaternion.Normalize(yaw * tip);
            var p = copy->Position;
            var at = new Vector3(p.X, p.Y + lift, p.Z) + Vector3.Transform(c.Offset / 100f, yaw);
            if (!float.IsFinite(at.X + at.Y + at.Z) || !float.IsFinite(turn.W)) continue;
            copy->DrawObject->Object.Position = at;
            copy->DrawObject->Object.Rotation = turn;
            skeleton->Transform.Position = at;
            skeleton->Transform.Rotation = turn;
        }
        var again = restart;
        if (again.Length == 0) return;
        restart = [];
        foreach (var actor in again)
        {
            if (!DpsState.Alive(actor)) continue;
            foreach (var pointer in DpsLineUp.AnimationControls(actor))
            {
                var control = (hkaDefaultAnimationControl*)pointer;
                if (control->EaseStatus == hkaDefaultAnimationControl.EaseStatusEnum.EasingOut || control->PlaybackSpeed <= 0) continue;
                control->hkaAnimationControl.LocalTime = 0f;
            }
        }
    }

    public void AfterDraw() { }

    private void Forget(Companion c)
    {
        if (c.Address != 0)
        {
            looks.Tick(c);
            registry?.SetSentMode(c.Address, null);
            crouch?.SetHandLevel(c.Address, 0f);
        }
        looks.TakeOff(c);
        (c.Index, c.Address, c.Drawn, c.Animation) = (ushort.MaxValue, 0, false, 0);
    }

    /// Hidden at once, deleted after the frame is drawn.
    public void Remove(Companion c, string why)
    {
        if (!all.Remove(c) || !c.Exists) return;
        var (slot, was) = (c.Index, c.Address);
        Forget(c);
        shown = all.FindAll(x => x.Shown).ToArray();
        var manager = ClientObjectManager.Instance();
        var obj = manager == null ? null : manager->GetObjectByIndex(slot);
        if (obj != null && (nint)obj == was) obj->DisableDraw();
        stage.AfterNextDraw(() =>
        {
            var m = ClientObjectManager.Instance();
            if (m != null && (nint)m->GetObjectByIndex(slot) == was) m->DeleteObjectByIndex(slot, 0);
        });
        c.Status = $"removed ({why})";
        Plugin.Log.Information($"[companions] {c.Name} removed: {why}");
    }

    public void RemoveAll(string why)
    {
        foreach (var c in all.ToArray()) Remove(c, why);
    }

    public void Dispose()
    {
        RemoveAll("unload");
        looks.Dispose();
        if (current == this) current = null;
    }

    private static void CopyLook(Character* from, Character* to)
    {
        to->ModelContainer.ModelCharaId = from->ModelContainer.ModelCharaId;
        to->ModelContainer.ModelSkeletonId = from->ModelContainer.ModelSkeletonId;
        to->DrawData.CustomizeData = from->DrawData.CustomizeData;
        for (var slot = 0; slot < 10; slot++)
            to->DrawData.Equipment((DrawDataContainer.EquipmentSlot)slot) = from->DrawData.Equipment((DrawDataContainer.EquipmentSlot)slot);
        for (var slot = 0; slot < 2; slot++)
            to->DrawData.Weapon((DrawDataContainer.WeaponSlot)slot).ModelId = default;
    }
}
