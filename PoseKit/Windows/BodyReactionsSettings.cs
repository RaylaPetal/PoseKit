using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body.Reactions;

namespace PoseKit.Windows;

/// <summary>
/// The body reactions' settings inside the settings window's Body section, grouped as Slappy &amp; Grabby's DPS window has
/// them (Jiggle, Bulge, Blowjob, Anus, Pussy, Facial expressions), with its ranges.
/// </summary>
public static class BodyReactionsSettings
{
    private static float Scale => ImGuiHelpers.GlobalScale;

    /// Draws the sections; true when something changed (the caller saves).
    public static bool Draw(Configuration c, Body.Reactions.DroolPicker? picker = null)
    {
        var changed = false;
        if (ImGui.TreeNode("Jiggle##PoseKitReactJiggle"))
        {
            changed |= Part("Breasts", c.JiggleBreastsOn, c.JiggleBreasts, c.JiggleBreastsStyle, 3f,
                (on, x, style) => { c.JiggleBreastsOn = on; c.JiggleBreasts = x; c.JiggleBreastsStyle = style; });
            changed |= Part("Butt", c.JiggleButtOn, c.JiggleButt, c.JiggleButtStyle, 3f,
                (on, x, style) => { c.JiggleButtOn = on; c.JiggleButt = x; c.JiggleButtStyle = style; });
            changed |= Part("Thighs", c.JiggleThighsOn, c.JiggleThighs, c.JiggleThighsStyle, 3f,
                (on, x, style) => { c.JiggleThighsOn = on; c.JiggleThighs = x; c.JiggleThighsStyle = style; });
            changed |= Toggle("Body##PoseKitReactBody", c.ReactOn, c.ReactStrength, 3f, (on, x) => { c.ReactOn = on; c.ReactStrength = x; },
                "The whole body takes each thrust: the hips jolt, the upper body rocks.");
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Belly bulge##PoseKitReactBelly"))
        {
            changed |= Part("Belly", c.BellyOn, c.Belly, c.BellyStyle, 10f, (on, x, style) => { c.BellyOn = on; c.Belly = x; c.BellyStyle = style; });
            changed |= Depths("##PoseKitBellyDepth", c.BellyDepthFrom, c.BellyDepthTo, ReactionSettings.BellyDeepest,
                (from, to) => { c.BellyDepthFrom = from; c.BellyDepthTo = to; }, "Your belly starts to swell this deep and is swollen all the way this deep.");
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Mouth and throat##PoseKitReactMouth"))
        {
            // 100% is the shape as made, kept as the jaw's degrees (18 to the 100%).
            changed |= Toggle("Mouth opens##PoseKitMouthOpens", c.MouthOpens, Math.Clamp(c.MouthJaw / 18f, 0.25f, 2f), 2f,
                (on, x) => { c.MouthOpens = on; c.MouthJaw = Math.Clamp(x, 0.25f, 2f) * 18f; }, "Your jaw drops and your lips open round it.", 0.25f);
            changed |= Toggle("Throat bulge##PoseKitThroat", c.ThroatOn, c.ThroatStrength, 3f, (on, x) => { c.ThroatOn = on; c.ThroatStrength = x; },
                "Your throat swells with it deep in.");
            changed |= Depths("##PoseKitThroatDepth", c.ThroatDepthFrom, c.ThroatDepthTo, ReactionSettings.ThroatDeepest,
                (from, to) => { c.ThroatDepthFrom = from; c.ThroatDepthTo = to; }, "Your throat starts to swell this deep and is all the way out this deep.");
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Anus##PoseKitReactAnus"))
        {
            changed |= Hole("Anus", c.ButtholeOpens, c.ButtholeStrength, c.ButtholeGapes,
                (on, x, gapes) => { c.ButtholeOpens = on; c.ButtholeStrength = x; c.ButtholeGapes = gapes; });
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Pussy##PoseKitReactPussy"))
        {
            changed |= Hole("Pussy", c.PussyOpens, c.PussyStrength, c.PussyGapes,
                (on, x, gapes) => { c.PussyOpens = on; c.PussyStrength = x; c.PussyGapes = gapes; });
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Facial expressions##PoseKitReactFaces"))
        {
            changed |= Toggle("Reactive faces##PoseKitFaces", c.FacesOn, c.FaceStrength, 1.5f, (on, x) => { c.FacesOn = on; c.FaceStrength = x; },
                "Your face goes with it: calm, then strained, a reaction on hard thrusts, a smirk after.");
            using (ImRaii.Disabled(!c.FacesOn))
            {
                changed |= Style("When receiving##PoseKitFaceStyle", c.FaceStyle, id => c.FaceStyle = id,
                    "The look your face settles into while it's done to you. It moves with each thrust, your moans and the climax.");
                changed |= Tongue("Tongue out##PoseKitFaceTongue", c.FaceTongue, on => c.FaceTongue = on);
                changed |= Style("When giving##PoseKitFaceGiverStyle", c.FaceGiverStyle, id => c.FaceGiverStyle = id,
                    "The look your face settles into while you're the one doing it.");
                changed |= Tongue("Tongue out##PoseKitFaceGiverTongue", c.FaceGiverTongue, on => c.FaceGiverTongue = on);
                changed |= Degrees("Tongue up or down##PoseKitTongueLift", c.FaceTongueLift, x => c.FaceTongueLift = x,
                    "Tips the tongue up or down when it's out.");
                changed |= Degrees("Tongue to a side##PoseKitTongueSide", c.FaceTongueSide, x => c.FaceTongueSide = x,
                    "Turns the tongue left or right when it's out.");
                var drool = c.FaceDrool;
                if (ImGui.Checkbox("Drool##PoseKitFaceDrool", ref drool))
                {
                    c.FaceDrool = drool;
                    changed = true;
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("A thin strand hangs from your lower lip in a DPS, or from your tongue when it's out, and drips.\nDrawn only close to the camera.");
                using (ImRaii.Disabled(!c.FaceDrool))
                {
                    if (picker != null)
                    {
                        picker.Shown();
                        Spot(picker, false, "Pick on lip");
                        ImGui.SameLine();
                        Spot(picker, true, "Pick on tongue");
                    }
                    changed |= Millimetres("Drool to a side##PoseKitDroolX", c.FaceDroolX, x => c.FaceDroolX = x);
                    changed |= Millimetres("Drool higher##PoseKitDroolY", c.FaceDroolY, x => c.FaceDroolY = x);
                    changed |= Millimetres("Drool forward##PoseKitDroolZ", c.FaceDroolZ, x => c.FaceDroolZ = x);
                }
            }
            ImGui.TreePop();
        }
        return changed;
    }

    /// A drool spot's button: waits for a click on the own lip or tongue; right click forgets the spot.
    private static void Spot(Body.Reactions.DroolPicker picker, bool tongue, string label)
    {
        var picking = picker.Picking(tongue);
        var picked = picker.Picked(tongue);
        using (ImRaii.PushColor(ImGuiCol.Button, PoseKitUi.Accent, picking || picked))
            if (ImGui.Button($"{(picking ? "Cancel" : label)}##PoseKitDroolPick{(tongue ? 1 : 0)}", new System.Numerics.Vector2(120 * ImGuiHelpers.GlobalScale, 0)))
            {
                if (picking) picker.Cancel();
                else picker.Begin(tongue);
            }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) picker.Reset(tongue);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tongue
                ? "Click a point on your tongue: drool hangs from there when your tongue is out, and follows the skin.\nRight click: back to where it hangs by itself."
                : "Click a point on your lower lip: drool hangs from there, and follows the skin as your face moves.\nRight click: back to where it hangs by itself.");
    }

    /// One of the expression styles, or none: the reactive faces alone.
    private static bool Style(string label, int id, Action<int> set, string tip)
    {
        var changed = false;
        var now = ExpressionStyles.ById(id);
        ImGui.SetNextItemWidth(160 * Scale);
        using (var combo = ImRaii.Combo(label, now?.Name ?? "None"))
        {
            if (combo)
            {
                if (ImGui.Selectable("None", now == null))
                {
                    set(0);
                    changed = true;
                }
                foreach (var style in ExpressionStyles.All)
                    if (ImGui.Selectable(style.Name, style.Id == id))
                    {
                        set(style.Id);
                        changed = true;
                    }
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        return changed;
    }

    private static bool Tongue(string label, bool on, Action<bool> set)
    {
        ImGui.SameLine();
        if (!ImGui.Checkbox(label, ref on))
        {
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The tongue comes out as it builds, and stays out through a climax.");
            return false;
        }
        set(on);
        return true;
    }

    /// A nudge to where the drool hangs from, kept in metres and shown in millimetres.
    private static bool Millimetres(string label, float value, Action<float> set)
    {
        var mm = float.IsFinite(value) ? Math.Clamp(value * 1000f, -20f, 20f) : 0f;
        ImGui.SetNextItemWidth(160 * Scale);
        var changed = ImGui.SliderFloat(label, ref mm, -20f, 20f, "%.0f mm");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Moves the spot the drool hangs from. 0 is where it's found on your face.");
        if (changed) set(mm / 1000f);
        return changed;
    }

    private static bool Degrees(string label, float value, Action<float> set, string tip)
    {
        var most = ReactionSettings.TongueLiftMost;
        var degrees = float.IsFinite(value) ? Math.Clamp(value, -most, most) : 0f;
        ImGui.SetNextItemWidth(160 * Scale);
        var changed = ImGui.SliderFloat(label, ref degrees, -most, most, "%.0f°");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        if (changed) set(degrees);
        return changed;
    }

    /// A checkbox and its strength in percent, with an optional tooltip.
    private static bool Toggle(string label, bool on, float value, float most, Action<bool, float> set, string tip, float least = 0f)
    {
        var changed = false;
        if (ImGui.Checkbox(label, ref on)) changed = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        ImGui.SameLine(140 * Scale);
        ImGui.SetNextItemWidth(160 * Scale);
        var percent = Math.Clamp(value, least, most) * 100f;
        using (ImRaii.Disabled(!on))
            if (ImGui.SliderFloat($"##{label}Strength", ref percent, least * 100f, most * 100f, "%.0f%%"))
            {
                value = Math.Clamp(percent / 100f, least, most);
                changed = true;
            }
        if (changed) set(on, value);
        return changed;
    }

    /// A jiggling part: on, strength, style.
    private static bool Part(string name, bool on, float value, int style, float most, Action<bool, float, int> set)
    {
        var changed = Toggle($"{name}##PoseKitJiggle{name}", on, value, most, (o, x) => { on = o; value = x; },
            $"{name} jiggle during a DPS: how strong, and how it moves.");
        ImGui.SameLine(0, 4 * Scale);
        ImGui.SetNextItemWidth(90 * Scale);
        style = ReactionSettings.ClampStyle(style);
        using (ImRaii.Disabled(!on))
            if (ImGui.Combo($"##PoseKitJiggleStyle{name}", ref style, ReactionSettings.StyleNames, ReactionSettings.StyleNames.Length))
                changed = true;
        if (changed) set(on, value, style);
        return changed;
    }

    /// From how deep to how deep (cm), kept at least 1 cm apart.
    private static bool Depths(string id, float from, float to, float deepest, Action<float, float> set, string tip)
    {
        var changed = false;
        var a = from * 100f;
        var b = to * 100f;
        ImGui.SetCursorPosX(140 * Scale);
        ImGui.SetNextItemWidth(78 * Scale);
        if (ImGui.SliderFloat($"{id}From", ref a, 0f, deepest * 100f, "%.0f cm"))
        {
            from = Math.Clamp(a / 100f, 0f, deepest);
            if (to < from + 0.01f) to = MathF.Min(from + 0.01f, deepest);
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        ImGui.SameLine(0, 4 * Scale);
        ImGui.SetNextItemWidth(78 * Scale);
        if (ImGui.SliderFloat($"Depth{id}To", ref b, 0f, deepest * 100f, "%.0f cm"))
        {
            to = Math.Clamp(b / 100f, 0f, deepest);
            if (from > to - 0.01f) from = MathF.Max(to - 0.01f, 0f);
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        if (changed) set(from, to);
        return changed;
    }

    private static bool Hole(string name, bool on, float value, bool gapes, Action<bool, float, bool> set)
    {
        var changed = Toggle($"Opens##PoseKitHole{name}", on, value, 2f, (o, x) => { on = o; value = x; }, $"Your {name.ToLowerInvariant()} opens round it.");
        if (ImGui.Checkbox($"Stays open after##PoseKitGape{name}", ref gapes)) changed = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("After a climax inside, or 2+ minutes of use.");
        if (changed) set(on, value, gapes);
        return changed;
    }
}
