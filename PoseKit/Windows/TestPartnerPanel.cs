#if DEBUG
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body;

namespace PoseKit.Windows;

/// <summary>The test partner's controls, and who the body tests' "target" is. Debug builds only.</summary>
public static class TestPartnerPanel
{
    /// The targeted player, else the test partner.
    public static IPlayerCharacter? Target(IPlayerCharacter? me) =>
        Pairing.PairingTargets.TryGetTargetedPlayer(me) ?? TestPartner.Character;

    public static void Draw(Plugin plugin)
    {
        var partner = plugin.TestPartner;
        ImGui.Spacing();
        ImGui.TextUnformatted("Test partner (a copy of you, this screen only)");
        using (ImRaii.Disabled(partner.Exists))
            if (ImGui.Button("Create##PoseKitTestPartner")) partner.Create();
        ImGui.SameLine();
        using (ImRaii.Disabled(!partner.Exists))
        {
            if (ImGui.Button("Remove##PoseKitTestPartner")) partner.Remove("removed from the panel");
            ImGui.SameLine();
            if (ImGui.Button("Place from where I am##PoseKitTestPartner")) partner.PlaceIt();
            if (ImGui.Button("Copy my animation##PoseKitTestPartner")) partner.CopyAnimation();
            ImGui.SameLine();
            if (ImGui.Button("Let its animation go##PoseKitTestPartner")) partner.FreeAnimation();
        }
        ImGui.SetNextItemWidth(200);
        if (ImGui.Combo("Where##PoseKitTestPartner", ref partner.Place, TestPartner.Places, TestPartner.Places.Length)) partner.PlaceIt();
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("Distance (m)##PoseKitTestPartner", ref partner.Distance, 0.1f, 3f, "%.2f")) partner.PlaceIt();
        ImGui.SetNextItemWidth(200);
        ImGui.Combo("Lying##PoseKitTestPartner", ref partner.Stance, TestPartner.Stances, TestPartner.Stances.Length);
        ImGui.SetNextItemWidth(260);
        ImGui.DragFloat3("Left, up, forward (cm)##PoseKitTestPartner", ref partner.Offset, 0.5f, -200f, 200f, "%.1f");
        ImGui.TextUnformatted($"Status: {partner.Status}");
        PoseKitUi.TextWrappedDisabled("The tests below use it as the target while no player is targeted.");
    }
}
#endif
