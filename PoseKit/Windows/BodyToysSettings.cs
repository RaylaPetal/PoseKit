using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Toys;

namespace PoseKit.Windows;

/// <summary>
/// The real toys' settings in the Body section: on or off, the toy server's address, how strong at most, what they follow,
/// each connected toy's routes, the status and the Stop button. Ranges and defaults are Slappy &amp; Grabby's.
/// </summary>
public static class BodyToysSettings
{
    private static float Scale => ImGuiHelpers.GlobalScale;
    private static string urlEdit = "";
    private static bool urlEditing;

    /// Draws the section; true when something changed (the caller saves).
    public static bool Draw(Plugin plugin)
    {
        var c = plugin.Configuration;
        var toys = plugin.RealToys;
        var changed = false;
        var on = c.ToysOn;
        if (ImGui.Checkbox("Connect to my toys (18+)##PoseKitToysOn", ref on))
        {
            if (on) toys.TurnOn();
            else
            {
                c.ToysOn = false;
                changed = true;
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Your own toys follow what happens to your character in a DPS: how deep, and each impact.\nNeeds Intiface Central running on this PC with its server started (intiface.com/central).\nNothing is sent to your partner or anyone else.");
        if (!urlEditing) urlEdit = c.ToysUrl ?? RealToys.DefaultUrl;
        ImGui.SetNextItemWidth(220 * Scale);
        ImGui.InputText("Intiface Central address##PoseKitToysUrl", ref urlEdit, 128);
        urlEditing = ImGui.IsItemActive();
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            var typed = urlEdit.Trim();
            c.ToysUrl = typed.Length > 0 ? typed : RealToys.DefaultUrl;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Where Intiface Central's server is, as its Server tab shows it. Usually {RealToys.DefaultUrl}");
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Status:");
        ImGui.SameLine();
        if (toys.Connected) ImGui.TextColored(new Vector4(0.45f, 0.9f, 0.45f, 1f), toys.Status);
        else ImGui.TextUnformatted(toys.Status);
        using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.7f, 0.12f, 0.12f, 1f)))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, new Vector4(0.85f, 0.18f, 0.18f, 1f)))
        using (ImRaii.PushColor(ImGuiCol.ButtonActive, new Vector4(0.95f, 0.25f, 0.25f, 1f)))
            if (ImGui.Button("Stop all toys##PoseKitToysStop", new Vector2(160 * Scale, ImGui.GetFrameHeight() * 1.5f))) toys.Panic("the Stop button");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every toy stops and toys are turned off. Also /posekit toys stop, or a key under Keys.");
        using (ImRaii.Disabled(!toys.Connected))
        {
            ImGui.SameLine();
            if (ImGui.Button("Test##PoseKitToysTest")) toys.Test();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("A short buzz on every ticked toy.");
            ImGui.SameLine();
            if (ImGui.Button("Look for toys##PoseKitToysScan")) toys.Scan();
        }

        changed |= Percent("Strongest##PoseKitToysMax", c.ToysMax, x => c.ToysMax = x, "A toy is never driven harder than this, whatever happens.");
        ImGui.Spacing();
        ImGui.TextColored(PoseKitUi.Accent, "Impacts");
        changed |= Check("Done to me##PoseKitToysImpactsTaken", c.ToysImpactsTaken, x => c.ToysImpactsTaken = x, "A short buzz on each impact your character takes.");
        ImGui.SameLine();
        changed |= Check("Done by me##PoseKitToysImpactsGiven", c.ToysImpactsGiven, x => c.ToysImpactsGiven = x, "A short buzz on each impact your character gives.");
        changed |= Percent("Strength##PoseKitToysImpacts", c.ToysImpactsStrength, x => c.ToysImpactsStrength = x, "How strong an impact is, of the strongest.");
        changed |= Check("Slaps on me##PoseKitToysSlapsTaken", c.ToysSlapsTaken, x => c.ToysSlapsTaken = x, "A short buzz on each slap your character takes.");
        changed |= Check("Slaps by me##PoseKitToysSlapsGiven", c.ToysSlapsGiven, x => c.ToysSlapsGiven = x, "A short buzz on each slap your character gives.");
        changed |= Percent("Strength##PoseKitToysSlaps", c.ToysSlapsStrength, x => c.ToysSlapsStrength = x, "How strong a slap is, of the strongest.");
        ImGui.TextColored(PoseKitUi.Accent, "Depth");
        changed |= Check("In me##PoseKitToysDepthTaken", c.ToysDepthTaken, x => c.ToysDepthTaken = x, "The deeper it is in your character, the stronger.");
        ImGui.SameLine();
        changed |= Check("Mine in someone##PoseKitToysDepthGiven", c.ToysDepthGiven, x => c.ToysDepthGiven = x, "The deeper yours is in someone, the stronger.");
        changed |= Percent("Strength##PoseKitToysDepth", c.ToysDepthStrength, x => c.ToysDepthStrength = x, "How strong all the way in is, of the strongest.");
        changed |= Check("A mouth's strokes##PoseKitToysMouth", c.ToysDepthMouth, x => c.ToysDepthMouth = x, "A blowjob's strokes count too.");
        ImGui.SameLine();
        changed |= Check("Breasts'##PoseKitToysTits", c.ToysDepthTits, x => c.ToysDepthTits = x, "A titjob's strokes count too.");
        ImGui.SameLine();
        changed |= Check("A hand's##PoseKitToysHands", c.ToysDepthHands, x => c.ToysDepthHands = x, "Your own hand's strokes and fingering count too.");

        var devices = toys.Devices;
        if (devices.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(PoseKitUi.Accent, "Toys");
            c.ToysDevicesOff ??= [];
            c.ToysRoutes ??= [];
            var routed = false;
            foreach (var device in devices)
            {
                using var id = ImRaii.PushId(device.Name);
                var ticked = !c.ToysDevicesOff.Contains(device.Name);
                if (ImGui.Checkbox(device.Shown, ref ticked))
                {
                    if (ticked) c.ToysDevicesOff.Remove(device.Name);
                    else c.ToysDevicesOff.Add(device.Name);
                    routed = true;
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Unticked: this toy is left alone.");
                if (!ticked) continue;
                if (!c.ToysRoutes.TryGetValue(device.Name, out var route)) route = new ToyRoute();
                var before = (route.Impacts, route.Depth, route.Strokes);
                ImGui.Indent();
                if (device.LevelMotors)
                {
                    ImGui.Checkbox("Impacts", ref route.Impacts);
                    ImGui.SameLine();
                    ImGui.Checkbox("Depth", ref route.Depth);
                }
                if (device.Strokes && device.LevelMotors)
                {
                    ImGui.SameLine();
                    ImGui.Checkbox("Strokes", ref route.Strokes);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Its position follows the stroke. Off: it takes a level like the others.");
                }
                ImGui.Unindent();
                if (before == (route.Impacts, route.Depth, route.Strokes)) continue;
                c.ToysRoutes[device.Name] = route;
                routed = true;
            }
            if (routed)
            {
                toys.RoutesChanged();
                changed = true;
            }
        }
        return changed;
    }

    private static bool Check(string label, bool value, Action<bool> set, string tip)
    {
        var changed = ImGui.Checkbox(label, ref value);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        if (changed) set(value);
        return changed;
    }

    private static bool Percent(string label, float value, Action<float> set, string tip)
    {
        var percent = (float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f) * 100f;
        ImGui.SetNextItemWidth(160 * Scale);
        var changed = ImGui.SliderFloat(label, ref percent, 0f, 100f, "%.0f%%");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        if (changed) set(percent / 100f);
        return changed;
    }
}
