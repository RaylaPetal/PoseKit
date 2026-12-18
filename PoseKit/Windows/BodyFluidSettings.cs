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
                if (ImGui.Button($"Clear##PoseKitFluidClear{what}"))
                {
                    clear();
                    changed = true;
                }
            ImGui.SameLine();
            ImGui.TextDisabled(saved.Length == 0 ? "as it comes" : "set");
        }

        using var tree = ImRaii.TreeNode("Fluids##PoseKitFluids");
        if (!tree) return changed;
        plugin.FluidSpotPick.Show();
        PoseKitUi.TextWrappedDisabled("Yours, as your partner sees them too. Nothing shows with \"Show cum\" off.");

        ImGui.TextUnformatted("Pussy");
        Check("Pussy squirt climax##PoseKitSquirtClimax", c.SquirtOnClimax, v => c.SquirtOnClimax = v, "A body with a pussy and no penis shown squirts when it comes.");
        Check("Pussy drip##PoseKitPussyDrips", c.PussyDrips, v => c.PussyDrips = v, "A pussy fingered for half a minute drips while the fingers stay.");
        Percent("Pussy liquid thickness##PoseKitSquirtThick", c.SquirtThickness, FluidSet.ThickLeast, FluidSet.ThickMost, v => c.SquirtThickness = v);
        Percent("Squirt power##PoseKitSquirtPower", c.SquirtPower, FluidSet.PowerLeast, FluidSet.PowerMost, v => c.SquirtPower = v);
        Degrees("Squirt down / up##PoseKitSquirtAim", c.SquirtAim, v => c.SquirtAim = v);
        Degrees("Squirt left / right##PoseKitSquirtSide", c.SquirtAimSide, v => c.SquirtAimSide = v);
        Spot("Pick where squirting comes out", 1, c.SquirtSpot, () => c.SquirtSpot = "");

        ImGui.Spacing();
        ImGui.TextUnformatted("Breasts");
        Check("Breast milk squirt climax##PoseKitLactateClimax", c.LactateOnClimax, v => c.LactateOnClimax = v,
            "Milk comes when you come in the climax sequence, and the heart gets a Shoot milk button.");
        Check("Drip milk during titjob##PoseKitMilkDrips", c.MilkDrips, v => c.MilkDrips = v);
        Check("Drip milk during penetration##PoseKitMilkDripsDps", c.MilkDripsDps, v => c.MilkDripsDps = v, "After half a minute of any DPS of yours.");
        Percent("Milk thickness##PoseKitMilkThick", c.MilkThickness, FluidSet.ThickLeast, FluidSet.ThickMost, v => c.MilkThickness = v);
        Percent("Milk power##PoseKitMilkPower", c.MilkPower, FluidSet.PowerLeast, FluidSet.PowerMost, v => c.MilkPower = v);
        Degrees("Milk down / up##PoseKitMilkAim", c.MilkAim, v => c.MilkAim = v);
        Degrees("Milk left / right##PoseKitMilkSide", c.MilkAimSide, v => c.MilkAimSide = v);
        Spot("Pick where milk comes out", 2, c.MilkSpot, () => c.MilkSpot = "");

        ImGui.Spacing();
        ImGui.TextUnformatted("Anus");
        Check("Belly fills up##PoseKitBellyFills", c.BellyFills, v => c.BellyFills = v,
            "Come in your butthole, your belly swells with it, a bit more each time, till you push it out (the heart's Push out) or it goes down by itself.");
        var bellySize = c.BellyFillSize * 100f;
        ImGui.SetNextItemWidth(220f);
        if (ImGui.SliderFloat("Full belly size##PoseKitBellyFillSize", ref bellySize, 100f, 600f, "%.0f%%"))
        {
            c.BellyFillSize = Math.Clamp(bellySize / 100f, 1f, 6f);
            c.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How big a full belly is on this screen, yours and your partner's. 100% is Slappy & Grabby's size, which is small.");
        return changed;
    }
}
