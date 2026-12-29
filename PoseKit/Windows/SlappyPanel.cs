using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Slappy;

namespace PoseKit.Windows;

/// <summary>Slappy &amp; Grabby's DPS with the partner, driven through its IPC: PoseKit only asks, and shows what it answers.</summary>
public static class SlappyPanel
{
    private static readonly string[] Sides = ["Yours into theirs", "Theirs into yours"];

    private static readonly (int Bit, int Press, string Label)[] HeartButtons =
    [
        (SlappyBridge.HeartClimax, 0, "Climax"),
        (SlappyBridge.HeartCum, 1, "Cum"),
        (SlappyBridge.HeartCleanUp, 2, "Clean up"),
        (SlappyBridge.HeartPushOut, 3, "Push out"),
    ];

    public static void Draw(Plugin plugin)
    {
        var bridge = plugin.SlappyBridge;
        bridge.Watch();
        // Players without it see nothing of this.
        if (!bridge.Installed) return;

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        PoseKitUi.StatusDot(bridge.Ready ? PoseKitUi.Good : PoseKitUi.Muted, Status(bridge));
        if (!bridge.Enabled) return;
        if (!bridge.DpsOn)
        {
            if (PoseKitUi.WideButton("Turn its DPS on##PoseKitSlappyOn"))
                bridge.TurnDpsOn();
            return;
        }

        DrawStart(plugin, bridge);
        DrawRunning(bridge);
        DrawStartWithPlay(plugin);
    }

    private static string Status(SlappyBridge bridge) =>
        bridge.Outdated ? $"{SlappyBridge.Name}: update it to use it from here"
        : !bridge.Enabled ? $"{SlappyBridge.Name} is switched off"
        : !bridge.DpsOn ? $"{SlappyBridge.Name}: DPS is off"
        : $"{SlappyBridge.Name} DPS";

    private static void DrawStart(Plugin plugin, SlappyBridge bridge)
    {
        var config = plugin.Configuration;
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2;

        ImGui.SetNextItemWidth(half);
        var side = config.SlappyReceive ? 1 : 0;
        if (Combo("##PoseKitSlappySide", Sides, ref side))
        {
            config.SlappyReceive = side == 1;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Whose goes into whose spot. Licking and fingering count the mouth or the hand as the spot,\n" +
                             "so the one licking or fingering picks \"Theirs into yours\".");

        ImGui.SameLine();
        ImGui.SetNextItemWidth(half);
        var spot = System.Math.Clamp(config.SlappySpot, 0, SlappyBridge.Spots.Length - 1);
        if (Combo("##PoseKitSlappySpot", SlappyBridge.Spots, ref spot))
        {
            config.SlappySpot = spot;
            config.Save();
        }

        var partner = Plugin.ObjectTable.LocalPlayer is { } localPlayer ? plugin.BoneAlign.FindPartner(localPlayer) : null;
        using (ImRaii.Disabled(partner == null))
        {
            if (PoseKitUi.WideButton("Start DPS##PoseKitSlappyStart") && partner != null)
                bridge.Start(partner, spot, config.SlappyReceive);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(partner == null
                ? "Pair with someone or target them first."
                : $"Asks {SlappyBridge.Name} to start it with {partner.Name.TextValue}. They have to be a pair of yours there,\n" +
                  "and it asks them as it always does. It doesn't move either of you.");
    }

    private static void DrawRunning(SlappyBridge bridge)
    {
        if (bridge.Pairs.Count == 0) return;
        const string stopLabel = "Stop all##PoseKitSlappyStop";
        foreach (var pair in bridge.Pairs)
        {
            var spot = pair.Spot >= 0 && pair.Spot < SlappyBridge.Spots.Length ? SlappyBridge.Spots[pair.Spot] : "?";
            if (ImGui.SmallButton($"End##PoseKitSlappyEnd{pair.Giver}_{pair.Receiver}_{pair.Spot}"))
                bridge.End(pair);
            ImGui.SameLine();
            ImGui.TextColored(PoseKitUi.Muted, $"{NameAt(pair.Giver)} into {NameAt(pair.Receiver)}: {spot.ToLowerInvariant()}");
        }

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - PoseKitUi.ButtonWidth(stopLabel) - ImGui.GetStyle().ItemSpacing.X);
        var speed = bridge.Speed;
        if (ImGui.SliderFloat("##PoseKitSlappySpeed", ref speed, 0f, 4f, "Speed %.1f"))
            bridge.SetSpeed(speed);
        ImGui.SameLine();
        if (ImGui.Button(stopLabel))
            bridge.StopAll();

        var first = true;
        foreach (var (bit, press, label) in HeartButtons)
        {
            if ((bridge.Heart & bit) == 0) continue;
            if (!first) ImGui.SameLine();
            first = false;
            if (ImGui.Button($"{label}##PoseKitSlappyHeart{press}"))
                bridge.PressHeart(press);
        }
    }

    private static void DrawStartWithPlay(Plugin plugin)
    {
        var config = plugin.Configuration;
        var startWithPlay = config.SlappyStartWithPlay;
        if (ImGui.Checkbox("Start it with a play##PoseKitSlappyAuto", ref startWithPlay))
        {
            config.SlappyStartWithPlay = startWithPlay;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A library play whose name says what it is (blowjob, anal, cowgirl...) starts the matching DPS with your\n" +
                             "partner, on the side picked above, and ends it when the pose ends. Other names start nothing.");
    }

    private static bool Combo(string id, string[] items, ref int selected)
    {
        using var combo = ImRaii.Combo(id, items[selected]);
        if (!combo) return false;
        var changed = false;
        for (var i = 0; i < items.Length; i++)
        {
            if (!ImGui.Selectable(items[i], i == selected)) continue;
            selected = i;
            changed = true;
        }
        return changed;
    }

    private static string NameAt(int index)
    {
        if (Plugin.ObjectTable.LocalPlayer is { } localPlayer && localPlayer.ObjectIndex == index) return "You";
        return index >= 0 && index < Plugin.ObjectTable.Length && Plugin.ObjectTable[index] is { } other ? other.Name.TextValue : "?";
    }
}
