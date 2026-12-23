using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PoseKit.Body.Toybox;

namespace PoseKit.Windows;

/// <summary>
/// The Toybox (`/posekit toybox`): a toy for each hand, its size and colour, where the hand holds it, and Motion, which
/// takes it in and out of the nearest spot. Slappy &amp; Grabby moves the hand with gizmos on the body; here it's
/// sliders. Ranges and defaults are S&amp;G's.
/// </summary>
public sealed class ToyboxWindow : Window
{
    private readonly Plugin plugin;
    private static float Scale => ImGuiHelpers.GlobalScale;
    private readonly Vector3?[] colourDraft = new Vector3?[2];

    public ToyboxWindow(Plugin plugin)
        : base("Toybox###PoseKitToybox", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 0), MaximumSize = new Vector2(420, 2000) };
    }

    public override void Draw()
    {
        PoseKitUi.PaintWindowBackground();
        using var theme = PoseKitUi.PushTheme();
        var c = plugin.Configuration;
        var box = plugin.Toybox;
        var changed = false;
        if (!c.ToyboxOn)
        {
            PoseKitUi.TextWrappedDisabled("The Toybox is turned off.");
            var on = false;
            if (ImGui.Checkbox("Toybox##PoseKitToyboxOn", ref on))
            {
                c.ToyboxOn = true;
                c.Save();
            }
            return;
        }
        PoseKitUi.TextWrappedDisabled("Take a toy in a hand, put the hand where you want it, then turn Motion on: it goes for the nearest spot, yours or your partner's.");
        // For now: where a toy stops being drawn as it's made more solid.
        var solid = PoseKit.Body.Remote.WornToyStage.Solid * 100f;
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderFloat("Solid (test)", ref solid, 0f, 100f, "%.0f%%")) PoseKit.Body.Remote.WornToyStage.Solid = Math.Clamp(solid / 100f, 0f, 1f);
        for (var side = 0; side < 2; side++)
        {
            ImGui.Spacing();
            using var id = ImRaii.PushId(side);
            var slot = box.Slot(side);
            var def = slot.Def;
            ImGui.TextColored(PoseKitUi.Accent, ToyDefs.HandNames[side]);
            ImGui.SameLine(110 * Scale);
            ImGui.SetNextItemWidth(150 * Scale);
            using (var combo = ImRaii.Combo("##kind", def.Name))
            {
                if (combo)
                    for (var k = 0; k < ToyDefs.All.Length; k++)
                    {
                        if (ImGui.Selectable($"{ToyDefs.All[k].Name}  ({ToyDefs.All[k].Blurb})", k == slot.Kind) && k != slot.Kind)
                        {
                            slot.Kind = k;
                            slot.R = -1f;
                            changed = true;
                        }
                    }
            }
            ImGui.SameLine();
            var held = box.Held[side];
            if (held ? PoseKitUi.DangerButton("Put away##hold") : ImGui.Button("Take in hand##hold")) box.Take(side, !held);
            if (!held) continue;
            if (box.NotShown(side) is { } why) PoseKitUi.TextWrappedDisabled($"Not on screen: {why}");

            // Put on when let go: each colour is a model of its own, and a drag would make one per frame.
            var colour = colourDraft[side] ?? slot.Colour;
            if (ImGui.ColorEdit3("Colour##colour", ref colour, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha)) colourDraft[side] = colour;
            if (colourDraft[side] is { } picked && !ImGui.IsItemActive() && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId))
            {
                (slot.R, slot.G, slot.B) = (picked.X, picked.Y, picked.Z);
                colourDraft[side] = null;
                changed = true;
            }
            changed |= Slider("Length", slot.Length * 100f, 50f, 200f, "%.0f%%", v => slot.Length = v / 100f);
            changed |= Slider("Thickness", slot.Width * 100f, 50f, 200f, "%.0f%%", v => slot.Width = v / 100f);
            if (def.Flop > 0f) changed |= Slider("Floppy", slot.Flop, 0f, 4f, "%.1f", v => slot.Flop = v, "How much it sags and swings out of the hand. 2 is usual.");
            if (def.Form == ToyForm.Wand) changed |= Slider("Buzz", slot.Vibe * 100f, 0f, 200f, "%.0f%%", v => slot.Vibe = v / 100f, "Hold its head to a pussy, a shaft, the balls or a breast: the one it's on feels it.");

            if (ImGui.TreeNode("Where the hand holds it##hand"))
            {
                changed |= Slider("Out / in", slot.MoveX, -0.6f, 0.6f, "%.2f", v => slot.MoveX = v);
                changed |= Slider("Up / down", slot.MoveY, -0.6f, 0.6f, "%.2f", v => slot.MoveY = v);
                changed |= Slider("Forward / back", slot.MoveZ, -0.6f, 0.6f, "%.2f", v => slot.MoveZ = v);
                changed |= Slider("Tip up / down", slot.TurnX, -180f, 180f, "%.0f°", v => slot.TurnX = v);
                changed |= Slider("Tip left / right", slot.TurnY, -180f, 180f, "%.0f°", v => slot.TurnY = v);
                changed |= Slider("Rolled", slot.TurnZ, -180f, 180f, "%.0f°", v => slot.TurnZ = v);
                changed |= Slider("Elbow out", slot.ElbowX, -1.5f, 1.5f, "%.2f", v => slot.ElbowX = v);
                changed |= Slider("Elbow up", slot.ElbowY, -1.5f, 1.5f, "%.2f", v => slot.ElbowY = v);
                if (ImGui.Button("Back to the usual hold##reset"))
                {
                    (slot.MoveX, slot.MoveY, slot.MoveZ, slot.TurnX, slot.TurnY, slot.TurnZ, slot.ElbowX, slot.ElbowY) = (0, 0, 0, 0, 0, 0, 0, 0);
                    changed = true;
                }
                ImGui.TreePop();
            }

            if (def.Form == ToyForm.Wand) continue;
            var motion = box.Motion[side];
            if (ImGui.Checkbox("Motion##motion", ref motion)) box.Motion[side] = motion;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(def.Form == ToyForm.Sleeve
                    ? "Up and down the nearest shaft to the sleeve's opening, yours or your partner's."
                    : "In and out of the spot nearest its tip, yours or your partner's, from where the hand is.\nMove the hand to come at it from another side.");
            ImGui.SameLine();
            if (motion) PoseKitUi.TextWrappedDisabled(box.GoingFor(side) is { } where ? $"Going for {where}." : "Nothing near enough: bring its tip within reach of a spot.");
            else ImGui.NewLine();
            changed |= Slider("Speed", slot.Speed, 5f, 180f, "%.0f a minute", v => slot.Speed = v);
            changed |= Slider("Shallow end", slot.DepthMin * 100f, 0f, 100f, "%.0f%%", v => slot.DepthMin = v / 100f);
            changed |= Slider("Deep end", slot.DepthMax * 100f, 5f, 100f, "%.0f%%", v => slot.DepthMax = v / 100f);
            if (def.Form != ToyForm.Sleeve) changed |= Slider("Curve", slot.Arch * 100f, 0f, 100f, "%.0f%%", v => slot.Arch = v / 100f, "How much it may bend between the hand and the spot.");
            ImGui.SetNextItemWidth(200 * Scale);
            using (var combo = ImRaii.Combo("Pattern##pattern", ToyDefs.PatternNames[Math.Clamp(slot.Pattern, 0, ToyDefs.PatternNames.Length - 1)]))
            {
                if (combo)
                    for (var k = 0; k < ToyDefs.PatternNames.Length; k++)
                    {
                        if (ImGui.Selectable(ToyDefs.PatternNames[k], k == slot.Pattern))
                        {
                            slot.Pattern = k;
                            changed = true;
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ToyDefs.PatternTips[k]);
                    }
            }
        }
        ImGui.Spacing();
        ImGui.Separator();
        var onMe = c.ToyboxOnMe;
        if (ImGui.Checkbox("My partner's toys may go on me##PoseKitToyboxOnMe", ref onMe))
        {
            c.ToyboxOnMe = onMe;
            changed = true;
        }
        if (plugin.PairingState.Active && !box.PartnerAllows) PoseKitUi.TextWrappedDisabled("Your partner has toys on them turned off: yours go for your own spots only.");
        if (changed) c.Save();
    }

    private static bool Slider(string label, float value, float min, float max, string format, Action<float> set, string? tip = null)
    {
        ImGui.SetNextItemWidth(200 * Scale);
        var changed = ImGui.SliderFloat($"{label}##{label}", ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp);
        if (changed) set(value);
        if (tip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        // Saved once let go, not on every step of a drag.
        return ImGui.IsItemDeactivatedAfterEdit();
    }
}
