using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace PoseKit;

/// <summary>
/// Enters doze and chair sit so that everyone sees the character in the same place. When the game would put the
/// character on a seat or bed in range, the plain "/sit" or "/doze" is used: it names the furniture, so the server and
/// every other client place the character on it too. Otherwise the emote agent's call (the emote menu's own path)
/// enters the pose in place, with the game's furniture snap turned off for that call. Leaving the snap on there let the
/// client snap to a point nobody else knew about, which is how players showed up below a housing deck to others.
/// Standing up from an in-place pose returns to the spot where it started.
///
/// Adapted from Synastry's AnywherePoseService (AGPL-3.0, https://github.com/ShaalaXIV/Synastry): the use-emote call,
/// the snap check and the stand-up snap signatures and the SnapPosition layout are theirs.
/// </summary>
public sealed unsafe class AnywherePose : IDisposable
{
    private const ushort DozeEmoteId = 88;
    // The chair-sit emote the game itself uses on a seat; "/sit" (50) picks ground sit off furniture.
    private const ushort ChairSitEmoteId = 96;
    // Synastry's limit: further than this from the saved spot, the stand-up is something else (a teleport, a zone).
    private const float RestoreRange = 3f;

    private delegate byte ShouldSnapDelegate(Character* character, SnapPosition* snapPosition);

    private readonly delegate* unmanaged<nint, ushort, nint, byte, byte, void> useEmote;
    private readonly Hook<ShouldSnapDelegate>? shouldSnapHook;
    private readonly Hook<ShouldSnapDelegate>? standUpSnapHook;

    private bool suppressSnap;
    private Vector3? savedPosition;
    private float savedRotation;

    /// False when the call or the snap check didn't resolve (e.g. after a patch); callers then use "/doze" and "/sit",
    /// which only work on furniture but never leave the position to a guess.
    public bool Available => useEmote != null && shouldSnapHook != null;

    public AnywherePose()
    {
        try
        {
            useEmote = (delegate* unmanaged<nint, ushort, nint, byte, byte, void>)
                Plugin.SigScanner.ScanText("E8 ?? ?? ?? ?? 40 84 ED 74 ?? 48 8B 4B ?? 48 8B 01 FF 90");
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "[PoseKit] Emote agent call did not resolve; doze and chair sit will use /doze and /sit and need furniture.");
        }

        try
        {
            shouldSnapHook = Plugin.GameInteropProvider.HookFromSignature<ShouldSnapDelegate>(
                "E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? 4C 8D 74 24", ShouldSnapDetour);
            shouldSnapHook.Enable();
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "[PoseKit] Furniture snap check did not resolve; doze and chair sit will use /doze and /sit and need furniture.");
        }

        try
        {
            standUpSnapHook = Plugin.GameInteropProvider.HookFromSignature<ShouldSnapDelegate>(
                "48 83 EC 38 F3 0F 10 05 ?? ?? ?? ?? 45 33 C9", StandUpSnapDetour);
            standUpSnapHook.Enable();
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "[PoseKit] Stand-up snap did not resolve; standing up from a pose entered away from furniture may move the character.");
        }
    }

    public void Dispose()
    {
        shouldSnapHook?.Dispose();
        standUpSnapHook?.Dispose();
    }

    /// Returns false when "/doze" should be sent instead: furniture is in range, or the in-place path isn't available.
    public bool EnterDoze() => Enter(DozeEmoteId, "doze");

    /// Returns false when "/sit" should be sent instead: a seat is in range, or the in-place path isn't available.
    public bool EnterSit() => Enter(ChairSitEmoteId, "sit");

    private bool Enter(ushort emoteId, string what)
    {
        // Any new entry replaces the spot a previous in-place pose would stand up to.
        savedPosition = null;
        if (!Available) return false;

        var player = LocalCharacter();
        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.Emote);
        if (player == null || agent == null) return false;

        if (WouldSnap(player, out _))
        {
            Plugin.Log.Debug($"[PoseKit] {what}: furniture in range, using the slash command so everyone sees the same seat.");
            return false;
        }

        savedPosition = player->GameObject.Position;
        savedRotation = player->GameObject.Rotation;
        suppressSnap = true;
        try
        {
            useEmote((nint)agent, emoteId, nint.Zero, 0, 0);
        }
        finally
        {
            suppressSnap = false;
        }
        Plugin.Log.Debug($"[PoseKit] {what}: no furniture in range, entered in place.");
        return true;
    }

    /// Asks the game's own snap check whether it would move this character onto furniture now. Calls the original,
    /// not the detour, so a suppressed entry can't answer it.
    private bool WouldSnap(Character* character, out SnapPosition snap)
    {
        snap = default;
        if (shouldSnapHook == null) return false;
        fixed (SnapPosition* result = &snap)
            return shouldSnapHook.Original(character, result) != 0;
    }

    private byte ShouldSnapDetour(Character* character, SnapPosition* snapPosition)
    {
        if (suppressSnap) return 0;
        var result = shouldSnapHook!.Original(character, snapPosition);
#if DEBUG
        if (character != null)
            Plugin.Log.Debug($"[PoseKit] ShouldSnap #{character->GameObject.ObjectIndex}: {result} A={snapPosition->PositionA}/{snapPosition->RotationA:F2} B={snapPosition->PositionB}/{snapPosition->RotationB:F2}");
#endif
        return result;
    }

    /// The game picks where a character stands up to; for a pose entered in place that is the spot it started from.
    private byte StandUpSnapDetour(Character* character, SnapPosition* snapPosition)
    {
        var result = standUpSnapHook!.Original(character, snapPosition);
        if (character == null || character->GameObject.ObjectIndex != 0) return result;
        if (result != 0 && savedPosition is { } position)
        {
            if (Vector3.Distance(character->GameObject.Position, position) < RestoreRange)
            {
                snapPosition->PositionB = position;
                snapPosition->RotationB = savedRotation;
            }
            savedPosition = null;
        }
        return result;
    }

#if DEBUG
    /// /posekit snapcheck: what the game's snap check answers here, for the in-game spike.
    public string DescribeSnapHere()
    {
        if (shouldSnapHook == null) return "the snap check didn't resolve";
        var player = LocalCharacter();
        if (player == null) return "no local character";
        var would = WouldSnap(player, out var snap);
        return $"would snap: {would}; at {player->GameObject.Position} facing {player->GameObject.Rotation:F2}; " +
               $"A={snap.PositionA}/{snap.RotationA:F2} B={snap.PositionB}/{snap.RotationB:F2}";
    }
#endif

    private static Character* LocalCharacter() =>
        (Character*)(Plugin.ObjectTable.LocalPlayer?.Address ?? nint.Zero);

    [StructLayout(LayoutKind.Explicit, Size = 0x38)]
    private struct SnapPosition
    {
        [FieldOffset(0x00)] public Vector3 PositionA;
        [FieldOffset(0x10)] public float RotationA;
        [FieldOffset(0x20)] public Vector3 PositionB;
        [FieldOffset(0x30)] public float RotationB;
    }
}
