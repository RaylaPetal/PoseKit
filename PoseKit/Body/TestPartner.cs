#if DEBUG
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Penumbra.Api.IpcSubscribers;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body;

/// <summary>
/// A copy of this player to try the body tests on without a second player: on this screen only, with their look and (linked
/// in Penumbra) their mods. Only ever a copy of the player themselves, never of an NPC or anyone else.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby's TestClone (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed unsafe class TestPartner : IBoneWriter, IDisposable
{
    public const string DisplayName = "the test partner";
    public static readonly string[] Places = ["In front, facing you", "In front, back to you", "On your left, facing you", "On your right, facing you"];
    public static readonly string[] Stances = ["Upright", "On its back", "On its stomach"];

    private static TestPartner? current;

    private readonly BoneStage stage;
    private readonly SetCutsceneParentIndex setParent = new(Plugin.PluginInterface);
    private ushort index = ushort.MaxValue;
    private nint address;
    private uint territory;
    private bool drawn;
    private ushort animation;

    public TestPartner(BoneStage stage)
    {
        this.stage = stage;
        // Added before the body pipeline, so everything after poses the copy where it's drawn.
        stage.Add(this);
        current = this;
    }

    public float Distance = 0.6f;
    public int Place;
    public int Stance;
    /// Centimetres: its left, up, forward, as it faces.
    public Vector3 Offset;
    public string Status { get; private set; } = "none";
    public bool Exists => index != ushort.MaxValue;
    public bool Active => drawn && address != 0 && (Stance != 0 || Offset != Vector3.Zero);

    /// The copy as the object table has it, or null.
    public static IPlayerCharacter? Character
    {
        get
        {
            if (current is not { drawn: true, address: not 0 } t) return null;
            foreach (var obj in Plugin.ObjectTable)
                if (obj.Address == t.address) return obj as IPlayerCharacter;
            return null;
        }
    }

    public void Create()
    {
        if (Exists || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        if (Lalafells.Is(me))
        {
            Status = "not available for Lalafells";
            return;
        }
        if (!stage.Start()) return;
        var com = ClientObjectManager.Instance();
        var slot = com->CreateBattleCharacter();
        if (slot == 0xFFFFFFFF)
        {
            Status = "no free slot for a copy";
            return;
        }
        index = (ushort)slot;
        var made = (BattleChara*)com->GetObjectByIndex(index);
        if (made == null)
        {
            index = ushort.MaxValue;
            com->DeleteObjectByIndex((ushort)slot, 0);
            Status = "made but not found";
            return;
        }
        address = (nint)made;
        var source = (Character*)me.Address;
        made->Character.CharacterSetup.CopyFromCharacter(source, CharacterSetupContainer.CopyFlags.Position);
        StandIns.ForgetCopiedEffects(made);
        CopyLook(source, &made->Character);
        StandIns.Nameless(&made->Character);
        var obj = (GameObject*)made;
        try { setParent.Invoke(obj->ObjectIndex, me.ObjectIndex); }
        catch (Exception ex) { Plugin.Log.Warning($"[body] the test partner couldn't be linked to your mods: {ex.Message}"); }
        territory = Plugin.ClientState.TerritoryType;
        drawn = false;
        animation = 0;
        PlaceIt();
        Status = $"made (object {obj->ObjectIndex})";
        Plugin.Log.Information($"[body] test partner made: object {obj->ObjectIndex}");
    }

    /// Put where it's set to stand, from where the player is now.
    public void PlaceIt()
    {
        if (address == 0 || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        var turn = me.Rotation;
        var forward = new Vector3(MathF.Sin(turn), 0, MathF.Cos(turn));
        var left = new Vector3(forward.Z, 0, -forward.X);
        var d = Math.Clamp(Distance, 0.1f, 3f);
        var (spot, facing) = Place switch
        {
            1 => (forward * d, turn),
            2 => (left * d, turn - MathF.PI / 2),
            3 => (-left * d, turn + MathF.PI / 2),
            _ => (forward * d, turn + MathF.PI),
        };
        var at = me.Position + spot;
        var obj = (GameObject*)address;
        obj->SetPosition(at.X, at.Y, at.Z);
        obj->SetRotation(facing);
    }

    /// Kept in the animation the player is in now, whatever they do after.
    public void CopyAnimation()
    {
        if (address == 0 || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        animation = ((Character*)me.Address)->Timeline.TimelineSequencer.GetSlotTimeline(0);
        Status = animation == 0 ? "no animation of yours to copy" : $"in your animation ({animation})";
    }

    public void FreeAnimation()
    {
        animation = 0;
        if (address != 0) ((Character*)address)->Timeline.BaseOverride = 0;
        Status = "animation let go";
    }

    /// Framework thread: drawn a tick after it's made, kept in its animation, forgotten when the game cleared it.
    public void Tick()
    {
        if (!Exists) return;
        if ((nint)ClientObjectManager.Instance()->GetObjectByIndex(index) != address)
        {
            (index, address, drawn) = (ushort.MaxValue, 0, false);
            Status = "gone";
            return;
        }
        if (!Plugin.ClientState.IsLoggedIn || Plugin.ClientState.TerritoryType != territory)
        {
            Remove("zone change or logout");
            return;
        }
        var copy = (Character*)address;
        if (!drawn)
        {
            // The look again: the game puts the copied one back in between.
            if (Plugin.ObjectTable.LocalPlayer is { } me) CopyLook((Character*)me.Address, copy);
            ((GameObject*)copy)->EnableDraw();
            drawn = true;
        }
        if (animation == 0) return;
        if (copy->Timeline.BaseOverride != animation) copy->Timeline.BaseOverride = animation;
        if (copy->Timeline.TimelineSequencer.GetSlotTimeline(0) != animation) copy->Timeline.TimelineSequencer.PlayTimeline(animation);
    }

    /// Its whole model laid down or moved as set; everything after goes by this, so the skin is where it's drawn.
    public void BeforeDraw()
    {
        var copy = (GameObject*)address;
        var pose = Bones.Pose(copy, out var skeleton);
        if (pose == null || skeleton == null) return;
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, copy->Rotation);
        var tip = Stance switch
        {
            1 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2),
            2 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
            _ => Quaternion.Identity,
        };
        // Raised by the body's thickness, so it lies on the floor rather than in it.
        var lift = Stance switch { 1 => 0.11f, 2 => 0.13f, _ => 0f } * MathF.Max(skeleton->Transform.Scale.Y, 0.3f);
        var turn = Quaternion.Normalize(yaw * tip);
        var p = copy->Position;
        var at = new Vector3(p.X, p.Y + lift, p.Z) + Vector3.Transform(Offset / 100f, yaw);
        if (!float.IsFinite(at.X + at.Y + at.Z) || !float.IsFinite(turn.W)) return;
        copy->DrawObject->Object.Position = at;
        copy->DrawObject->Object.Rotation = turn;
        skeleton->Transform.Position = at;
        skeleton->Transform.Rotation = turn;
    }

    public void AfterDraw() { }

    /// Hidden at once, deleted after the frame is drawn.
    public void Remove(string why)
    {
        if (!Exists) return;
        var (slot, was) = (index, address);
        (index, address, drawn, animation) = (ushort.MaxValue, 0, false, 0);
        var obj = ClientObjectManager.Instance()->GetObjectByIndex(slot);
        if (obj != null && (nint)obj == was) obj->DisableDraw();
        stage.AfterNextDraw(() =>
        {
            var manager = ClientObjectManager.Instance();
            if (manager != null && (nint)manager->GetObjectByIndex(slot) == was) manager->DeleteObjectByIndex(slot, 0);
        });
        Status = $"removed ({why})";
    }

    public void Dispose()
    {
        Remove("unload");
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
#endif
