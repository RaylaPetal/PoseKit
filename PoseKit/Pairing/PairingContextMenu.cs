namespace PoseKit.Pairing;

using System;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;

/// <summary>
/// Adds "Pair with PoseKit" to the game's player context menu, in the world and on player names in
/// chat, the party list and the friend list. Sends the same invite as the pairing panel; while paired it invites the
/// player into the pairing ("Invite to PoseKit group").
/// </summary>
public sealed class PairingContextMenu : IDisposable
{
    private readonly IContextMenu contextMenu;
    private readonly PairingState state;
    private readonly PairingListener listener;
    private readonly PairingKeeper keeper;

    public PairingContextMenu(IContextMenu contextMenu, PairingState state, PairingListener listener, PairingKeeper keeper)
    {
        this.keeper = keeper;
        this.contextMenu = contextMenu;
        this.state = state;
        this.listener = listener;
        contextMenu.OnMenuOpened += OnMenuOpened;
    }

    public void Dispose() => contextMenu.OnMenuOpened -= OnMenuOpened;

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        // Runs inside the game's menu code, so nothing may escape.
        try
        {
            if (args.MenuType != ContextMenuType.Default || args.Target is not MenuTargetDefault target) return;
            if (TryGetInvitee(target) is not { } invitee) return;
            // Someone paired with, or who invited: the way to be rid of them for good.
            if (!keeper.IsBlocked(invitee) && (state.IsMember(invitee) || state.PendingInvite is { } pending && pending.Sender.Matches(invitee.Name, invitee.World)))
                args.AddMenuItem(new MenuItem
                {
                    Name = "Block in PoseKit",
                    PrefixChar = 'P',
                    OnClicked = _ => keeper.Block(invitee),
                });
            if (keeper.IsBlocked(invitee) || !PairingTargets.CanInvite(state, invitee)) return;

            args.AddMenuItem(new MenuItem
            {
                Name = state.Active ? "Invite to PoseKit group" : "Pair with PoseKit",
                PrefixChar = 'P',
                OnClicked = _ => Invite(invitee),
            });
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[PoseKit] Failed to add the pairing context-menu entry.");
        }
    }

    /// Null for non-players, unknown home worlds and the local player's own character.
    private static PartnerIdentity? TryGetInvitee(MenuTargetDefault target)
    {
        if (target.TargetObject is { } obj && obj is not IPlayerCharacter) return null;
        if (target.TargetHomeWorld.RowId == 0 || !target.TargetHomeWorld.IsValid) return null;

        var invitee = PartnerIdentity.FromMenuTarget(target.TargetName, target.TargetHomeWorld.Value.Name.ExtractText());
        if (invitee is not { } identity) return null;

        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        if (localPlayer != null && PartnerIdentity.FromCharacter(localPlayer) is var own && identity.Matches(own.Name, own.World))
            return null;
        return identity;
    }

    private void Invite(PartnerIdentity invitee)
    {
        // The menu may have stayed open while the pairing state changed.
        if (!PairingTargets.CanInvite(state, invitee)) return;
        listener.InitiatePairing(invitee);
    }
}
