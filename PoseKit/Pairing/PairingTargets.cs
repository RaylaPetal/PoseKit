namespace PoseKit.Pairing;

using Dalamud.Game.ClientState.Objects.SubKinds;

/// <summary>Finds the player character the local player is targeting, for pairing and the features that act on one other player.</summary>
public static class PairingTargets
{
    /// The target, else the soft target, if it's another player character.
    public static IPlayerCharacter? TryGetTargetedPlayer(IPlayerCharacter? localPlayer)
    {
        if (localPlayer == null) return null;
        if ((Plugin.TargetManager.Target ?? Plugin.TargetManager.SoftTarget) is not IPlayerCharacter target) return null;
        return target.GameObjectId == localPlayer.GameObjectId ? null : target;
    }

    public static PartnerIdentity? TryGetTargetedIdentity(IPlayerCharacter? localPlayer) =>
        TryGetTargetedPlayer(localPlayer) is { } target ? PartnerIdentity.FromCharacter(target) : null;

    /// Whether a new invite may be sent: no invite already waiting for an answer. While paired it is an invite into the
    /// pairing; a full group or a member on an old build is said in chat when it's tried.
    public static bool CanInvite(PairingState state) => state.OutgoingInvite == null;

    /// Whether this player can be invited now: not a member already.
    public static bool CanInvite(PairingState state, PartnerIdentity target) => CanInvite(state) && !state.IsMember(target);
}
