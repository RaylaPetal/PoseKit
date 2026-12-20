using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace PoseKit.Windows;

/// <summary>Starting a DPS by hand, shared by the Together panel and the DPS window: whose, where, and Start.</summary>
public static class DpsPanel
{
    private static readonly (Body.Spot Spot, string Label, string Place)[] DpsSpots =
    [
        (Body.Spot.Pussy, "Pussy", "pussy"),
        (Body.Spot.Anus, "Anus", "anus"),
        (Body.Spot.Mouth, "Mouth", "mouth"),
        (Body.Spot.Breasts, "Tits", "breasts"),
        (Body.Spot.LeftHand, "Left hand", "left hand"),
        (Body.Spot.RightHand, "Right hand", "right hand"),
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

    // A hand on yourself: on the anus instead, for this session's clicks.
    private static bool selfAnal;

    /// PoseKit's own row for S&amp;G's hand DPS with nobody targeted: each of this player's hands on themselves, with or
    /// without a partner. A hand that's on the partner stays there.
    private static void DrawSelf(Plugin plugin)
    {
        var dps = plugin.Dps;
        var label = ImGui.CalcTextSize("Where").X + ImGui.GetStyle().ItemSpacing.X * 2;
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Self");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your own hand on yourself: stroking, or fingering if you have no penis. Works alone too.");
        ImGui.SameLine(label);
        ImGui.BeginGroup();
        for (var side = 0; side < 2; side++)
        {
            if (side == 1) ImGui.SameLine();
            var on = dps.SelfHand(side) != 0;
            if (PoseKitUi.PillTab($"{(side == 0 ? "Left hand" : "Right hand")}##PoseKitDpsSelf{side}", on))
                dps.SetSelfHand(side, on ? 0 : selfAnal ? 2 : 1);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(on ? "Take it off." : "Put this hand on yourself.");
        }
        ImGui.SameLine();
        if (ImGui.Checkbox("On the anus##PoseKitDpsSelfAnal", ref selfAnal))
            for (var side = 0; side < 2; side++)
                if (dps.SelfHand(side) != 0) dps.SetSelfHand(side, selfAnal ? 2 : 1);
        ImGui.EndGroup();
        // Why a hand that was asked for isn't on (yours, on yourself or on your partner).
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        for (var side = 0; me != 0 && side < 2; side++)
            if (plugin.DpsHands.Why(me, side) is { Length: > 0 } why)
                PoseKitUi.TextWrappedDisabled($"{(side == 0 ? "Left" : "Right")} hand {why}.");
    }

    // What the row is set to: this session's, following whatever DPS is running until the player changes it.
    private static Body.Spot rowSpot = Body.Spot.Pussy;
    private static string followed = "";

    /// Starting a DPS by hand, for animations whose names don't state the act (library plays that do start one by
    /// themselves): whose genitals, where, and Start; with one running, Switch for another choice and End. PoseKit's own
    /// layout (own-interface); the choices are S&amp;G's DPS row's.
    public static void DrawRow(Plugin plugin)
    {
        var configuration = plugin.Configuration;
        if (!configuration.DpsOn) return;
        ImGui.Spacing();
        var unavailable = TogetherPanel.LalafellReason(plugin, "DPS isn't available for Lalafells.") ??
                          (plugin.PairingState.Active ? null : "Pair with someone first.");
        var current = plugin.Dps.Current;
        // A DPS that started or changed by itself: the row shows it.
        var running = current is { } c0 ? $"{c0.Spot}|{c0.IGive}|{c0.Anal}|{c0.BothHands}" : "";
        if (running != followed)
        {
            followed = running;
            if (current is { } c1)
            {
                rowSpot = c1.Spot;
                rowAnal = c1.Anal;
                if (configuration.DpsRowTop != c1.IGive)
                {
                    configuration.DpsRowTop = c1.IGive;
                    configuration.Save();
                }
            }
        }
        var mine = configuration.DpsRowTop;
        var label = ImGui.CalcTextSize("Where").X + ImGui.GetStyle().ItemSpacing.X * 2;

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Whose");
        ImGui.SameLine(label);
        if (ImGui.RadioButton("Mine##PoseKitDpsMine", mine) && !mine) SetMine(true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Yours is the one being used: your penis in them, or you being licked or fingered.");
        ImGui.SameLine();
        if (ImGui.RadioButton("My partner's##PoseKitDpsTheirs", !mine) && mine) SetMine(false);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Theirs is the one being used: their penis in you, or them being licked or fingered.");

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Where");
        ImGui.SameLine(label);
        var place = "";
        // A group: what doesn't fit on the line goes on under the first, not back at the window's edge.
        ImGui.BeginGroup();
        foreach (var (spot, name, where) in DpsSpots)
        {
            if (spot == rowSpot) place = where;
            if (spot != DpsSpots[0].Spot) PoseKitUi.SameLineIfFits(ImGui.CalcTextSize(name).X + 28f);
            if (PoseKitUi.PillTab($"{name}##PoseKitDps{spot}", spot == rowSpot)) rowSpot = spot;
        }
        var canAnal = CanBeAnal(rowSpot);
        if (canAnal)
        {
            ImGui.Checkbox("On the anus##PoseKitDpsAnal", ref rowAnal);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The mouth or hand goes on the anus (a rimjob, fingering it) instead.");
        }
        ImGui.EndGroup();
        var anal = rowAnal && canAnal;
        PoseKitUi.TextWrappedDisabled(DpsTip(rowSpot, place, mine));

        var same = current is { } c && c.IGive == mine && c.Spot == rowSpot && !c.BothHands && (!canAnal || c.Anal == anal);
        using (ImRaii.Disabled(unavailable != null || same))
        {
            if (ImGui.Button($"{(current == null ? "Start" : "Switch")}##PoseKitDpsStart", new Vector2(110 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, 0)))
                plugin.Dps.StartFromRow(rowSpot, mine, anal);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(unavailable ?? (same ? "That's the one running." : current == null ? "Start it with what's picked above." : "Change the running one to what's picked above."));
        if (current is { } now)
        {
            ImGui.SameLine();
            if (PoseKitUi.DangerButton("End##PoseKitDpsStop")) plugin.Dps.End("you ended it");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PoseKitUi.Muted, now.On ? $"Running with {now.Partner}" : $"Starting with {now.Partner}...");
        }

        DrawSelf(plugin);

        void SetMine(bool value)
        {
            configuration.DpsRowTop = value;
            configuration.Save();
        }
    }
}
