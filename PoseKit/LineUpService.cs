using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using PoseKit.Pairing;
using PoseKit.Presets;

namespace PoseKit;

/// <summary>
/// Puts the player on the partner's spot, facing their way, in whatever pose is already running: what a paired library
/// play does, without playing anything. Only the presser moves; the partner's side lets go of them, or with shared offsets
/// the two would swap places. Also the nudges that fine-tune the result.
/// </summary>
public sealed class LineUpService : IDisposable
{
    private readonly Plugin plugin;
    private long? pressedAt;

    // A nudge applied but not yet announced, so holding a button announces it once.
    private bool nudging;

    public LineUpService(Plugin plugin)
    {
        this.plugin = plugin;
        plugin.PairingListener.PartnerLinedUp += OnPartnerLinedUp;
    }

    public void Dispose() => plugin.PairingListener.PartnerLinedUp -= OnPartnerLinedUp;

    public const string LalafellMessage = "Line up isn't available for Lalafells.";

    /// The button and "/posekit lineup".
    public void Press()
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return;
        if (PoseIdentifier.FromCharacter(localPlayer) == null && !plugin.PoseTrigger.HoldsIdle)
        {
            Refuse("Start a pose or emote first, then line up.");
            return;
        }
        if (Pairing.PartnerFinder.Resolve(plugin.PairingState, localPlayer, out var failure) is not { } partner)
        {
            Refuse(failure);
            return;
        }
        if (Lalafells.Is(localPlayer) || Lalafells.Is(partner))
        {
            Refuse(LalafellMessage);
            return;
        }
        if (!plugin.PoseTrigger.LineUp(localPlayer, partner))
        {
            Refuse($"{partner.Name.TextValue} is too far away to line up with. Move closer.");
            return;
        }

        // The offset no longer belongs to the preset, as after a reset.
        plugin.LoadedPreset = null;
        if (!plugin.PairingState.Active) return;
        pressedAt = Environment.TickCount64;
        plugin.PairingListener.AnnounceLineUp();
    }

    private static void Refuse(string message) => Plugin.ChatGui.PrintError($"[PoseKit] {message}");

    private void OnPartnerLinedUp(PartnerIdentity sender)
    {
        if (plugin.PoseTrigger.FollowedPartner is not { } followed || !followed.Equals(sender)) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return;
        if (!LineUpRule.LetsGo(pressedAt, Environment.TickCount64, PartnerIdentity.FromCharacter(localPlayer).TellAddress, sender.TellAddress))
            return;

        plugin.PoseTrigger.ClearOffset(localPlayer);
        plugin.LoadedPreset = null;
        Plugin.ChatGui.Print($"[PoseKit] {sender.Name} lined up with you, so you're back on your own spot.");
    }

    /// Moves or turns the drawn player by this many steps. Call FinishNudge once the button is let go.
    public unsafe void Nudge(NudgeDirection direction, int steps)
    {
        if (steps <= 0 || Plugin.ObjectTable.LocalPlayer is not { } localPlayer || PoseIdentifier.FromCharacter(localPlayer) == null) return;
        var engine = plugin.OffsetEngine;
        if (direction is NudgeDirection.TurnLeft or NudgeDirection.TurnRight && !engine.RotationHookResolved) return;

        // While SimpleHeels draws the offset, the draw offset can't be told apart into the game's part and ours.
        var gameOffset = engine.Active ? (Vector3)((GameObject*)localPlayer.Address)->DrawOffset - engine.DesiredOffset.Position : Vector3.Zero;
        plugin.PoseTrigger.ApplyManualOffset(OffsetNudge.Apply(engine.DesiredOffset, gameOffset, direction, steps), finished: false);
        nudging = true;
    }

    /// Announces the nudges made since the last call as one edit.
    public void FinishNudge()
    {
        if (!nudging) return;
        nudging = false;
        plugin.PoseTrigger.FinishManualOffset();
    }
}
