#if DEBUG
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using PoseKit.Body.Companions;

namespace PoseKit.Windows;

/// <summary>Who the body tests' "target" is: the targeted player, else the first companion (which the Debug test
/// partner became). Debug builds only.</summary>
public static class TestPartnerPanel
{
    public static IPlayerCharacter? Target(IPlayerCharacter? me) =>
        Pairing.PairingTargets.TryGetTargetedPlayer(me) ?? Companions.FirstCharacter;

    public static void Draw(Plugin plugin)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Test partner: a companion (a copy of you, this screen only)");
        if (ImGui.Button("Companions...##PoseKitTestPartner")) plugin.ToggleCompanions();
        PoseKitUi.TextWrappedDisabled("The tests below use the first companion as the target while no player is targeted.");
    }
}
#endif
