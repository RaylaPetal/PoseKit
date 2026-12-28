using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body.Dps;

namespace PoseKit.Windows;

/// <summary>This player's own mouth in a DPS, as Slappy &amp; Grabby's Blowjob and Licking sections have it: the head
/// bobbing on a shaft, licking a pussy or an anus. The partner sees it as set here.</summary>
public static class BodyOralSettings
{
    private static float Scale => ImGuiHelpers.GlobalScale;

    /// Draws the sections; true when something changed (the caller saves).
    public static bool Draw(Configuration c)
    {
        var changed = false;
        var rest = Math.Clamp(c.DpsRestHands, 0, Body.ApeBridge.ApeBodies.RestNames.Length - 1);
        ImGui.SetNextItemWidth(140f * Scale);
        if (ImGui.Combo("Rest hands on partner##PoseKitDpsRest", ref rest, Body.ApeBridge.ApeBodies.RestNames, Body.ApeBridge.ApeBodies.RestNames.Length))
        {
            c.DpsRestHands = rest;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Where your free hands go on the other during a DPS (not a hand DPS). A hand is only laid where your arm\nreaches without going through either body; out of reach it stays as it is. Your partner and others see it.");
        var helpHands = c.OralHands;
        if (ImGui.Checkbox("Hands join in when no animation plays##PoseKitOralHands", ref helpHands))
        {
            c.OralHands = helpHands;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Oral started from the DPS row while standing: one hand holds the shaft and the other rests on a thigh. Licking, both rest on the thighs.");
        if (ImGui.TreeNode("Head bobbing##PoseKitOralBob"))
        {
            var bob = c.OralBob;
            if (ImGui.Checkbox("Your head bobs on it by itself##PoseKitOralBobOn", ref bob))
            {
                c.OralBob = bob;
                changed = true;
            }
            using (ImRaii.Disabled(!c.OralBob))
            {
                changed |= Slider("Speed##PoseKitOralBobSpeed", c.OralBobSpeed, 10f, 120f, "%.0f a minute", 40f, x => c.OralBobSpeed = x, "");
                changed |= Slider("From##PoseKitOralBobFrom", c.OralBobFrom * 100f, 2f, 93f, "%.0f%%", 15f, x =>
                {
                    c.OralBobFrom = x / 100f;
                    c.OralBobTo = MathF.Max(c.OralBobTo, MathF.Min(c.OralBobFrom + 0.02f, 0.95f));
                }, "The shallowest it's in, of its length.");
                changed |= Slider("To##PoseKitOralBobTo", c.OralBobTo * 100f, 4f, 95f, "%.0f%%", 60f, x =>
                {
                    c.OralBobTo = x / 100f;
                    c.OralBobFrom = MathF.Min(c.OralBobFrom, MathF.Max(c.OralBobTo - 0.02f, 0.02f));
                }, "The deepest you take it, of its length.");
            }
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Licking##PoseKitOralLick"))
        {
            var lick = c.OralLick;
            if (ImGui.Checkbox("Your head licks by itself##PoseKitOralLickOn", ref lick))
            {
                c.OralLick = lick;
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("On a pussy (no penis showing) or an anus.");
            using (ImRaii.Disabled(!c.OralLick))
            {
                var tongue = c.OralTongue;
                if (ImGui.Checkbox("Tongue out##PoseKitOralTongue", ref tongue))
                {
                    c.OralTongue = tongue;
                    changed = true;
                }
                changed |= Slider("Speed##PoseKitOralLickSpeed", c.OralLickSpeed, 10f, 150f, "%.0f a minute", 50f, x => c.OralLickSpeed = x, "");
                changed |= Slider("Length##PoseKitOralLickLength", c.OralLickLength * 100f, 1f, 10f, "%.0f cm", 4f, x => c.OralLickLength = x / 100f,
                    "How long each lick is. Your lips move by a quarter of this; your tongue and body do the rest.");
            }
            changed |= Slider("Distance, pussy##PoseKitOralLickGap", c.OralLickGap, -OralSet.GapMost, OralSet.GapMost, "%.1f cm", 0f, x => c.OralLickGap = x,
                "Your mouth further off, or below 0 pressed in closer.");
            changed |= Slider("Distance, anus##PoseKitOralRimGap", c.OralRimGap, -OralSet.GapMost, OralSet.GapMost, "%.1f cm", 0f, x => c.OralRimGap = x,
                "Your mouth further off, or below 0 pressed in closer.");
            ImGui.TreePop();
        }
        return changed;
    }

    /// A slider that a right-click puts back to its default.
    private static bool Slider(string label, float value, float least, float most, string format, float usual, Action<float> set, string tip)
    {
        ImGui.SetNextItemWidth(160 * Scale);
        var x = Math.Clamp(value, least, most);
        var changed = ImGui.SliderFloat(label, ref x, least, most, format);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            x = usual;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip((tip.Length > 0 ? tip + "\n" : "") + "Right-click for the default.");
        if (changed) set(Math.Clamp(x, least, most));
        return changed;
    }
}
