using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body.Fluids;

namespace PoseKit.Windows;

/// <summary>The fluid settings in the Body section: squirt, milk, the drips, the belly. Names, ranges and defaults are
/// Slappy &amp; Grabby's.</summary>
public static class BodyFluidSettings
{
    /// Draws them; true when one changed.
    public static bool Draw(Plugin plugin)
    {
        var c = plugin.Configuration;
        var changed = false;
        void Check(string label, bool value, Action<bool> set, string tip = "")
        {
            if (ImGui.Checkbox(label, ref value))
            {
                set(value);
                changed = true;
            }
            if (tip.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }
        void Percent(string label, float value, float low, float high, Action<float> set)
        {
            var percent = (int)MathF.Round(value * 100f);
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (!ImGui.SliderInt(label, ref percent, (int)MathF.Round(low * 100f), (int)MathF.Round(high * 100f), "%d%%")) return;
            set(Math.Clamp(percent / 100f, low, high));
            changed = true;
        }
        void Degrees(string label, float value, Action<float> set)
        {
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            if (!ImGui.SliderFloat(label, ref value, -FluidSet.AimMost, FluidSet.AimMost, "%.0f°")) return;
            set(Math.Clamp(value, -FluidSet.AimMost, FluidSet.AimMost));
            changed = true;
        }
        void Spot(string label, int what, string saved, Action clear)
        {
            var pick = plugin.FluidSpotPick;
            if (ImGui.Button(pick.Picking == what ? $"Click your skin…##PoseKitFluidPick{what}" : $"{label}##PoseKitFluidPick{what}")) pick.Picking = pick.Picking == what ? 0 : what;
            ImGui.SameLine();
            using (ImRaii.Disabled(saved.Length == 0))
                if (ImGui.Button($"Reset##PoseKitFluidClear{what}"))
                {
                    clear();
                    changed = true;
                }
            ImGui.SameLine();
            ImGui.TextDisabled(saved.Length == 0 ? "automatic" : "picked");
        }

        plugin.FluidSpotPick.Show();
        PoseKitUi.TextWrappedDisabled("Yours, as your partner sees them too. Nothing shows with \"Show cum\" off.");

        ImGui.TextColored(PoseKitUi.Accent, "Squirt");
        Check("Squirt when you come##PoseKitSquirtClimax", c.SquirtOnClimax, v => c.SquirtOnClimax = v, "A body with a pussy and no penis shown squirts when it comes.");
        Check("Drip when fingered##PoseKitPussyDrips", c.PussyDrips, v => c.PussyDrips = v, "A pussy fingered for half a minute drips while the fingers stay.");
        Percent("Squirt thickness##PoseKitSquirtThick", c.SquirtThickness, FluidSet.ThickLeast, FluidSet.ThickMost, v => c.SquirtThickness = v);
        Percent("Squirt strength##PoseKitSquirtPower", c.SquirtPower, FluidSet.PowerLeast, FluidSet.PowerMost, v => c.SquirtPower = v);
        Degrees("Squirt down / up##PoseKitSquirtAim", c.SquirtAim, v => c.SquirtAim = v);
        Degrees("Squirt left / right##PoseKitSquirtSide", c.SquirtAimSide, v => c.SquirtAimSide = v);
        Spot("Pick where squirt comes out", 1, c.SquirtSpot, () => c.SquirtSpot = "");

        ImGui.Spacing();
        ImGui.TextColored(PoseKitUi.Accent, "Milk");
        Check("Milk when you come##PoseKitLactateClimax", c.LactateOnClimax, v => c.LactateOnClimax = v,
            "Milk comes by itself when you come in the climax sequence. Shoot milk in the climax bar's More menu works either way.");
        Check("Milk drips during a titjob##PoseKitMilkDrips", c.MilkDrips, v => c.MilkDrips = v);
        Check("Milk drips during any DPS##PoseKitMilkDripsDps", c.MilkDripsDps, v => c.MilkDripsDps = v, "After half a minute of any DPS of yours.");
        Percent("Milk thickness##PoseKitMilkThick", c.MilkThickness, FluidSet.ThickLeast, FluidSet.ThickMost, v => c.MilkThickness = v);
        Percent("Milk strength##PoseKitMilkPower", c.MilkPower, FluidSet.PowerLeast, FluidSet.PowerMost, v => c.MilkPower = v);
        Degrees("Milk down / up##PoseKitMilkAim", c.MilkAim, v => c.MilkAim = v);
        Degrees("Milk left / right##PoseKitMilkSide", c.MilkAimSide, v => c.MilkAimSide = v);
        Spot("Pick where milk comes out", 2, c.MilkSpot, () => c.MilkSpot = "");

        ImGui.Spacing();
        ImGui.TextColored(PoseKitUi.Accent, "Pee");
        Check("Pee##PoseKitPeeOn", c.PeeOn, v => c.PeeOn = v,
            "Pee and Aimed pee in the round menu, and your partner's shown. It lands and stays as cum does, washes cum off where it\nhits, and in a mouth it can be swallowed or spat.");

        ImGui.Spacing();
        ImGui.TextColored(PoseKitUi.Accent, "Belly");
        Check("Belly swells when filled##PoseKitBellyFills", c.BellyFills, v => c.BellyFills = v,
            "Cum in your anus makes your belly swell, a bit more each time, till you push it out (Push out, in the climax bar's\nMore menu) or it goes down by itself.");
        var bellySize = c.BellyFillSize * 100f;
        ImGui.SetNextItemWidth(220f);
        if (ImGui.SliderFloat("Full belly size##PoseKitBellyFillSize", ref bellySize, 100f, 600f, "%.0f%%"))
        {
            c.BellyFillSize = Math.Clamp(bellySize / 100f, 1f, 6f);
            c.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How big a full belly is on this screen, yours and your partner's. 100% is small.");
        return changed;
    }
}
