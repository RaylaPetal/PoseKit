using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body.Limp;

namespace PoseKit.Windows;

/// <summary>
/// The limp limbs' settings in the Body section: on or off, the style, and each part ticked or not with how limp it is
/// and, for the parts there are two of, each side. Ranges and defaults are Slappy &amp; Grabby's Loose Limbs.
/// </summary>
public static class BodyLimpSettings
{
    private static float Scale => ImGuiHelpers.GlobalScale;

    /// Draws the section; true when something changed (the caller saves).
    public static bool Draw(Configuration c)
    {
        var changed = false;
        var on = c.LimpOn;
        if (ImGui.Checkbox("Limp limbs##PoseKitLimpOn", ref on))
        {
            c.LimpOn = on;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The parts ticked below hang loose on your character, whatever the animation does with them.\nYour partner sees it. Also /posekit limp, or a key under Keys.");
        var at = Math.Clamp(c.LimpStyle, 0, LimpParts.Styles.Length - 1);
        ImGui.SetNextItemWidth(160 * Scale);
        using (var combo = ImRaii.Combo("Style##PoseKitLimpStyle", LimpParts.Styles[at].Name))
        {
            if (combo)
                for (var i = 0; i < LimpParts.Styles.Length; i++)
                {
                    if (ImGui.Selectable(LimpParts.Styles[i].Name, i == at))
                    {
                        c.LimpStyle = i;
                        changed = true;
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(LimpParts.Styles[i].Tip);
                }
        }
        var npcs = c.LimpNpcs;
        if (ImGui.Checkbox("NPCs too (cutscenes as well)##PoseKitLimpNpcs", ref npcs))
        {
            c.LimpNpcs = npcs;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The NPCs near the camera hang the same parts as you, with your strengths and style, and so do the\nactors of a cutscene. Only on your screen.");
        var strengths = Body.Limp.Limp.Strengths(c);
        foreach (var (name, part) in LimpParts.Named)
        {
            var ticked = (c.LimpParts & part) != 0;
            if (ImGui.Checkbox($"{name}##PoseKitLimp{part}", ref ticked))
            {
                c.LimpParts = ticked ? c.LimpParts | part : c.LimpParts & ~part;
                changed = true;
            }
            ImGui.SameLine(110 * Scale);
            ImGui.SetNextItemWidth(160 * Scale);
            var slot = System.Numerics.BitOperations.TrailingZeroCount(part);
            var percent = Math.Clamp(strengths[slot], 0f, 2f) * 100f;
            using (ImRaii.Disabled(!ticked))
            {
                if (ImGui.SliderFloat($"##PoseKitLimpStrength{part}", ref percent, 0f, 200f, "%.0f%%"))
                {
                    strengths[slot] = Math.Clamp(percent / 100f, 0f, 2f);
                    changed = true;
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How limp. Low: it only sinks and barely swings. Over 100%: it swings longer and further.");
                if ((part & LimpParts.Sided) == 0) continue;
                changed |= Side("L", name, part, c.LimpNoLeft, bits => c.LimpNoLeft = bits);
                changed |= Side("R", name, part, c.LimpNoRight, bits => c.LimpNoRight = bits);
            }
        }
        return changed;
    }

    /// One side of a part: lit while it's limp, a click leaves that side as the animation has it.
    private static bool Side(string letter, string name, int part, int left, Action<int> set)
    {
        var limp = (left & part) == 0;
        ImGui.SameLine();
        bool pressed;
        using (ImRaii.PushColor(ImGuiCol.Button, PoseKitUi.Accent, limp))
            pressed = ImGui.Button($"{letter}##PoseKitLimpSide{part}{letter}", new System.Numerics.Vector2(ImGui.GetFrameHeight(), 0));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{(letter == "L" ? "Left" : "Right")} {name.ToLowerInvariant()}: {(limp ? "limp" : "left as it is")}");
        if (pressed) set(limp ? left | part : left & ~part);
        return pressed;
    }
}
