using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace PoseKit.Windows;

/// <summary>The finer soft-penis, ball and opening-fit settings, under the main ones in the Body section.</summary>
public static class PenisSoftSettings
{
    /// Draws them; true when one changed.
    public static bool Draw(Configuration config)
    {
        var changed = false;
        bool Check(string label, bool value, Action<bool> set, string tip = "")
        {
            if (ImGui.Checkbox(label, ref value))
            {
                set(value);
                changed = true;
            }
            if (tip.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
            return value;
        }
        void Slide(string label, float value, float low, float high, string format, Action<float> set)
        {
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (!ImGui.SliderFloat(label, ref value, low, high, format)) return;
            set(Math.Clamp(value, low, high));
            changed = true;
        }

        Check("Openings fit what's in them##PoseKitHolesFit", config.HolesFit, v => config.HolesFit = v,
            "A pussy or anus opens as wide as the penis in it is thick, measured on the skin. On your screen, for everyone.");
        using var tree = ImRaii.TreeNode("More penis and ball settings##PoseKitSoftMore");
        if (!tree) return changed;
        Check("Always soft##PoseKitPermaSoft", config.PenisPermaSoft, v => config.PenisPermaSoft = v);
        if (Check("Softens after coming##PoseKitSoftens", config.PenisSoftens, v => config.PenisSoftens = v))
        {
            var times = config.PenisSoftAfterCums;
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (ImGui.SliderInt("Times before it softens##PoseKitSoftAfter", ref times, 1, 10))
            {
                config.PenisSoftAfterCums = Math.Clamp(times, 1, 10);
                changed = true;
            }
        }
        Check("Balls draw in after coming##PoseKitShrink", config.BallsShrink, v => config.BallsShrink = v);
        Slide("Soft: swings up##PoseKitSwingUp", config.PenisSwingUp, 0f, 180f, "%.0f°", v => config.PenisSwingUp = v);
        Slide("Soft: swings down##PoseKitSwingDown", config.PenisSwingDown, 0f, 180f, "%.0f°", v => config.PenisSwingDown = v);
        Slide("Soft: swings sideways##PoseKitSwingSides", config.PenisSwingSides, 0f, 180f, "%.0f°", v => config.PenisSwingSides = v);
        Slide("Soft: moved out##PoseKitSoftOut", config.PenisSoftOut, -5f, 5f, "%.1f cm", v => config.PenisSoftOut = v);
        Slide("Soft: moved up##PoseKitSoftUp", config.PenisSoftUp, -5f, 5f, "%.1f cm", v => config.PenisSoftUp = v);
        using (ImRaii.Disabled(!config.BallPhysics))
        {
            Slide("Balls hang toward the ground##PoseKitBallDroop", config.BallDroop, 0f, 100f, "%.0f%%", v => config.BallDroop = v);
            Slide("Balls swing at most##PoseKitBallMost", config.BallDroopMost, 0f, 120f, "%.0f°", v => config.BallDroopMost = v);
            Slide("Balls lower when soft##PoseKitBallLower", config.BallLower, 0f, 3f, "%.1f cm", v => config.BallLower = v);
        }
        return changed;
    }
}
