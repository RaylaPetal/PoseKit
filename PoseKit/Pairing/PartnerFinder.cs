using Dalamud.Game.ClientState.Objects.SubKinds;
using PoseKit.Presets;

namespace PoseKit.Pairing;

/// <summary>Who "the partner" is for features that act on one other player: the paired one, else the target.</summary>
public static class PartnerFinder
{
    /// The paired partner when paired (only them, even with someone else targeted), or else the targeted player, with
    /// what to tell the player when there's neither.
    public static IPlayerCharacter? Resolve(PairingState pairingState, IPlayerCharacter localPlayer, out string failure)
    {
        failure = "";
        if (pairingState.Active && pairingState.Peer is { } peer)
        {
            var paired = PartnerAnchor.TryFindLive(peer);
            if (paired == null) failure = $"{peer.Name} isn't nearby.";
            return paired;
        }

        if (PairingTargets.TryGetTargetedPlayer(localPlayer) is { } target)
            return target;

        failure = "Pair with someone or target a player first.";
        return null;
    }

    public static IPlayerCharacter? Find(PairingState pairingState, IPlayerCharacter localPlayer) =>
        Resolve(pairingState, localPlayer, out _);
}
