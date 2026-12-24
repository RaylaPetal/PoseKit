using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body;

namespace PoseKit.Windows;

/// <summary>The climax and cum settings in the Body section: the heart, how this player comes, where it comes out.
/// Ranges are Slappy &amp; Grabby's.</summary>
public static class BodyCumSettings
{
    /// Where a part of them is drawn in the settings (own-interface): the bar under On screen, the tip under My body, the
    /// rest under Cum and fluids.
    public enum Part { Bar, Cum, Tip }

    /// Draws one part; true when a setting changed.
    public static bool Draw(Plugin plugin, Part part)
    {
        var c = plugin.Configuration;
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
        void Percent(string label, float value, int low, int high, Action<float> set, float width = 150)
        {
            var percent = (int)MathF.Round(value * 100f);
            ImGui.SetNextItemWidth(width * ImGuiHelpers.GlobalScale);
            if (!ImGui.SliderInt(label, ref percent, low, high, "%d%%")) return;
            set(Math.Clamp(percent, low, high) / 100f);
            changed = true;
        }
        void Slide(string label, float value, float low, float high, string format, Action<float> set)
        {
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (!ImGui.SliderFloat(label, ref value, low, high, format)) return;
            set(Math.Clamp(value, low, high));
            changed = true;
        }

        if (part == Part.Bar)
        {
            var bar = Check("Climax bar##PoseKitHeart", c.ClimaxHeart, v => c.ClimaxHeart = v,
                "A small bar on the screen while you're paired: Climax (both of you, in a DPS), Cum or Squirt, Aimed cum, Clean up,\n" +
                "Push out and the DPS window. Drag it by its grip. Off, the quick keys and /posekit climax, /posekit cum do the same.");
            using (ImRaii.Disabled(!bar))
            {
                Check("Hide it with the game's UI##PoseKitHeartHide", c.HeartHideWithUi, v => c.HeartHideWithUi = v,
                    "Off: the bar stays when you hide the game's interface, and the rest of PoseKit hides without it.");
                Percent("Size##PoseKitHeartSize", c.HeartScale, 50, 200, v => c.HeartScale = v);
                Percent("Opacity##PoseKitHeartOpacity", c.HeartOpacity, 10, 100, v => c.HeartOpacity = v);
            }
            plugin.ApplyUiHide();
            return changed;
        }
        if (part == Part.Tip) return Tip();

        var on = Check("Show cum##PoseKitCumOn", c.CumOn, v => c.CumOn = v, "Off: shafts still throb, and nothing flies, lands or stays, from anyone. On your screen only.");
        using (ImRaii.Disabled(!on))
            Check("Eyes close when cum lands on them##PoseKitCumEyes", c.CumEyesClose, v => c.CumEyesClose = v);

        if (ImGui.TreeNode("Over time##PoseKitCumTime"))
        {
            using (ImRaii.Disabled(!on))
            {
                void Whole(string label, int value, int low, int high, string format, Action<int> set)
                {
                    ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
                    if (!ImGui.SliderInt(label, ref value, low, high, format)) return;
                    set(Math.Clamp(value, low, high));
                    changed = true;
                }
                Check("Washes off in water##PoseKitWashWater", c.WashInWater, v => c.WashInWater = v,
                    "Swimming, diving, or in a placed bathtub, shower stand or open-air bath: a rinse every 5 seconds, clean after three.\n" +
                    "For everyone with cum on them on your screen. Clean up works as always.");
                var rain = Check("Washes off in the rain##PoseKitWashRain", c.WashInRain, v => c.WashInRain = v,
                    "Outdoors in rain, showers or a thunderstorm: a rinse every so many minutes, clean after three. The floor's goes too.");
                using (ImRaii.Disabled(!rain))
                    Whole("Minutes of rain per rinse##PoseKitWashRainMinutes", c.RainWashMinutes, 1, 10, "%d min", v => c.RainWashMinutes = v);
                var drips = Check("Drips down over time##PoseKitCumDrips", c.CumDrips, v => c.CumDrips = v,
                    "Cum on skin runs further down the body now and then, the way it's posed, and drops off where the skin ends.\n" +
                    "It thins where it came from and stops by itself.");
                using (ImRaii.Disabled(!drips))
                    Whole("Seconds between drips##PoseKitCumDripSeconds", c.CumDripSeconds, 10, 120, "%d s", v => c.CumDripSeconds = v);
                var dries = Check("Dries off##PoseKitCumDries", c.CumDries, v => c.CumDries = v, "Cum goes by itself once it's this old, on skin and the floor.");
                using (ImRaii.Disabled(!dries))
                    Whole("Minutes until dry##PoseKitCumDryMinutes", c.CumDryMinutes, 5, 120, "%d min", v => c.CumDryMinutes = v);
            }
            ImGui.TreePop();
        }

        if (ImGui.TreeNode("Your cum's look##PoseKitCumStyle"))
        {
            var colour = new Vector3(c.CumColorR, c.CumColorG, c.CumColorB);
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (ImGui.ColorEdit3("Colour##PoseKitCumColour", ref colour, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha) && !ImGui.IsItemActive())
            {
                (c.CumColorR, c.CumColorG, c.CumColorB) = (colour.X, colour.Y, colour.Z);
                changed = true;
            }
            else if (ImGui.IsItemActive()) (c.CumColorR, c.CumColorG, c.CumColorB) = (colour.X, colour.Y, colour.Z);
            if (ImGui.IsItemDeactivatedAfterEdit()) changed = true;
            var style = c.CumDroplets ? 1 : 0;
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (ImGui.Combo("Style##PoseKitCumDroplets", ref style, ["Ropes only", "Ropes and droplets"], 2))
            {
                c.CumDroplets = style == 1;
                changed = true;
            }
            var shape = c.CumSplats ? 1 : 0;
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (ImGui.Combo("Shape##PoseKitCumShape", ref shape, ["Smooth", "Splats"], 2))
            {
                c.CumSplats = shape == 1;
                changed = true;
            }
            Percent("Thickness##PoseKitCumThick", c.CumThickness, 40, 200, v => c.CumThickness = v);
            Percent("##PoseKitCumRopeThin", c.CumRopeThickMin, 30, 100, v =>
            {
                c.CumRopeThickMin = v;
                if (c.CumRopeThickMax < v) c.CumRopeThickMax = v;
            }, 71);
            ImGui.SameLine(0, 8 * ImGuiHelpers.GlobalScale);
            Percent("Rope thickness##PoseKitCumRopeFat", c.CumRopeThickMax, 30, 100, v =>
            {
                c.CumRopeThickMax = v;
                if (c.CumRopeThickMin > v) c.CumRopeThickMin = v;
            }, 71);
            Percent("Amount##PoseKitCumAmount", c.CumAmount, 25, 300, v => c.CumAmount = v);
            Percent("##PoseKitCumNear", c.CumDistanceMin, 10, 150, v =>
            {
                c.CumDistanceMin = v;
                if (c.CumDistanceMax < v) c.CumDistanceMax = v;
            }, 71);
            ImGui.SameLine(0, 8 * ImGuiHelpers.GlobalScale);
            Percent("Distance##PoseKitCumFar", c.CumDistanceMax, 10, 150, v =>
            {
                c.CumDistanceMax = v;
                if (c.CumDistanceMin > v) c.CumDistanceMin = v;
            }, 71);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Each throb goes somewhere between the two, the stronger ones further.");
            Percent("Spread##PoseKitCumSpread", c.CumSpread, 0, 100, v => c.CumSpread = v);
            ImGui.TreePop();
        }

        return changed;

        bool Tip()
        {
            if (ImGui.TreeNode("Where cum comes out##PoseKitCumTip"))
            {
                plugin.ClimaxBar.ShowTip();
                PoseKitUi.TextWrappedDisabled("The dot on your character is where the shots come out, its line the way they go. Shown while this is open.");
                var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
                var flaccid = me != 0 && plugin.BodyRegistry.PenisModeOf(me) == PenisMode.Flaccid;
                ImGui.TextUnformatted(flaccid ? "Soft shaft" : "Hard shaft");
                if (flaccid)
                {
                    Slide("Along##PoseKitTipAlongF", c.CumTipAlongF, -5f, 5f, "%.1f cm", v => c.CumTipAlongF = v);
                    Slide("Down / up##PoseKitTipUpF", c.CumTipUpF, -3f, 3f, "%.1f cm", v => c.CumTipUpF = v);
                    Slide("Left / right##PoseKitTipSideF", c.CumTipSideF, -3f, 3f, "%.1f cm", v => c.CumTipSideF = v);
                    Slide("Aim down / up##PoseKitTipPitchF", c.CumTipPitchF, -180f, 180f, "%.0f°", v => c.CumTipPitchF = v);
                    Slide("Aim left / right##PoseKitTipYawF", c.CumTipYawF, -180f, 180f, "%.0f°", v => c.CumTipYawF = v);
                    if (ImGui.Button("Reset##PoseKitTipResetF"))
                    {
                        c.CumTipAlongF = c.CumTipUpF = c.CumTipSideF = c.CumTipPitchF = c.CumTipYawF = 0;
                        changed = true;
                    }
                }
                else
                {
                    Slide("Along##PoseKitTipAlong", c.CumTipAlong, -5f, 5f, "%.1f cm", v => c.CumTipAlong = v);
                    Slide("Down / up##PoseKitTipUp", c.CumTipUp, -3f, 3f, "%.1f cm", v => c.CumTipUp = v);
                    Slide("Left / right##PoseKitTipSide", c.CumTipSide, -3f, 3f, "%.1f cm", v => c.CumTipSide = v);
                    Slide("Aim down / up##PoseKitTipPitch", c.CumTipPitch, -180f, 180f, "%.0f°", v => c.CumTipPitch = v);
                    Slide("Aim left / right##PoseKitTipYaw", c.CumTipYaw, -180f, 180f, "%.0f°", v => c.CumTipYaw = v);
                    if (ImGui.Button("Reset##PoseKitTipReset"))
                    {
                        c.CumTipAlong = c.CumTipSide = c.CumTipPitch = c.CumTipYaw = 0;
                        c.CumTipUp = 0.5f;
                        changed = true;
                    }
                }
                ImGui.TreePop();
            }
            return changed;
        }
    }
}
