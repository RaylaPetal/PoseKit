using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace PoseKit.Windows;

/// <summary>The DPS row, shared by the Together panel and the DPS window: which spot, and whose penis.</summary>
public static class DpsPanel
{
    private static readonly (Body.Spot Spot, string Label, string Place)[] DpsSpots =
    [
        (Body.Spot.Pussy, "Pussy", "pussy"),
        (Body.Spot.Anus, "Anus", "anus"),
        (Body.Spot.Mouth, "Mouth", "mouth"),
        (Body.Spot.Breasts, "Tits", "breasts"),
        (Body.Spot.LeftHand, "L hand", "left hand"),
        (Body.Spot.RightHand, "R hand", "right hand"),
    ];

    // The mouth or a hand on the anus instead (a rimjob, fingering it): for this session's clicks only.
    private static bool rowAnal;

    private static bool CanBeAnal(Body.Spot spot) => spot == Body.Spot.Mouth || Body.BodySpots.IsHand(spot);

    /// What a spot's button does, from this player's side. The one with no penis is licked instead.
    private static string DpsTip(Body.Spot spot, string place, bool top)
    {
        var hand = Body.BodySpots.IsHand(spot);
        if (CanBeAnal(spot) && rowAnal)
            return hand ? top ? $"Your partner's {place} fingers your anus." : $"Your {place} fingers your partner's anus."
                : top ? $"Your partner's {place} on your anus." : $"Your {place} on your partner's anus.";
        var tip = top ? $"Your penis in your partner's {place}." : $"Your partner's penis in your {place}.";
        if (!CanBeAnal(spot)) return tip;
        if (hand) return tip + (top ? $"\nWithout a penis: their {place} fingers you." : $"\nIf they have none: your {place} fingers them.");
        return tip + (top ? $"\nWithout a penis: their {place} on your pussy." : $"\nIf they have none: your {place} on their pussy.");
    }

    /// S&amp;G's DPS row: a spot, and TOP (this player's penis goes in the partner's) or BOT (the partner's in this player's).
    /// For animations whose names don't state the act; library plays that do start one by themselves.
    public static void DrawRow(Plugin plugin)
    {
        var configuration = plugin.Configuration;
        if (!configuration.DpsOn) return;
        ImGui.Spacing();
        var unavailable = TogetherPanel.LalafellReason(plugin, "DPS isn't available for Lalafells.") ??
                          (plugin.PairingState.Active ? null : "Pair with someone first.");
        var top = configuration.DpsRowTop;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var roleWidth = ImGui.CalcTextSize("TOP").X + ImGui.GetStyle().FramePadding.X * 2;
        var width = (ImGui.GetContentRegionAvail().X - roleWidth - spacing * DpsSpots.Length) / DpsSpots.Length;
        if (ImGui.Button($"{(top ? "TOP" : "BOT")}##PoseKitDpsRole", new Vector2(roleWidth, 0)))
        {
            configuration.DpsRowTop = !top;
            configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(top ? "TOP: your penis goes in your partner. Click for BOT." : "BOT: your partner's penis goes in you. Click for TOP.");
        var current = plugin.Dps.Current;
        using (ImRaii.Disabled(unavailable != null))
        {
            foreach (var (spot, label, place) in DpsSpots)
            {
                ImGui.SameLine();
                var on = current is { } c && c.IGive == top && (c.Spot == spot || (c.BothHands && Body.BodySpots.IsHand(spot))) &&
                         (!CanBeAnal(spot) || c.Anal == rowAnal);
                using (ImRaii.PushColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive), on))
                {
                    if (ImGui.Button($"{label}##PoseKitDps{spot}", new Vector2(width, 0)))
                    {
                        plugin.Dps.StartFromRow(spot, top, rowAnal && CanBeAnal(spot));
                    }
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(unavailable ?? (on ? "Click to end it." : DpsTip(spot, place, top)));
            }
        }
        ImGui.Checkbox("Mouth or hand on the anus##PoseKitDpsAnal", ref rowAnal);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The mouth or a hand goes on the anus instead of the penis or pussy. Click the running one to switch it over.");
        if (current is { } now)
        {
            if (ImGui.Button("Stop##PoseKitDpsStop")) plugin.Dps.End("you ended it");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            PoseKitUi.TextWrappedDisabled(now.On ? $"DPS with {now.Partner}." : $"Starting a DPS with {now.Partner}...");
        }
    }
}
