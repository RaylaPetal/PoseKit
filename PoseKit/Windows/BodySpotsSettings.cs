using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body;

namespace PoseKit.Windows;

/// <summary>Setting up this player's own DPS spots, as Slappy &amp; Grabby's Configure Holes: a click on the skin, then
/// sliders for the start, the middle and the end, with their ranges.</summary>
public static class BodySpotsSettings
{
    private static readonly (Spot Spot, string Name)[] Spots = [(Spot.Pussy, "Pussy"), (Spot.Anus, "Anus"), (Spot.Mouth, "Mouth")];

    public static void Draw(SpotEditor editor)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var any = false;
        foreach (var (spot, name) in Spots)
        {
            using var node = ImRaii.TreeNode($"{name} spot##PoseKitSpot{spot}");
            if (!node) continue;
            any = true;
            editor.Show(spot);
            DrawSpot(editor, spot, name.ToLowerInvariant(), scale);
        }
        if (!any) return;
        ImGui.SetNextItemWidth(160 * scale);
        var solid = editor.Solid * 100f;
        if (ImGui.SliderFloat("How solid you're drawn##PoseKitSpotSolid", ref solid, 10f, 100f, "%.0f%%")) editor.Solid = solid / 100f;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Only here, and only while a spot is open, to see the points inside you.");
    }

    private static void DrawSpot(SpotEditor editor, Spot spot, string name, float scale)
    {
        var picking = editor.Picking == (int)spot;
        if (ImGui.Button($"{(picking ? "Click it on you... (Esc)" : "Click where it is")}###PoseKitSpotPick{spot}", new Vector2(190 * scale, 0)))
            editor.Picking = picking ? -1 : (int)spot;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Then click your {name} on your own character: its start is put there.");
        ImGui.SameLine();
        if (ImGui.Button($"Clear##PoseKitSpotClear{spot}")) editor.Clear(spot);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Back to how it comes.");

        var hole = (editor.Own(spot) ?? BodySpots.Default(spot)).Clone();
        var changed = false;

        ImGui.TextDisabled("Start (the opening)");
        var inOut = hole.InOut * 100f;
        if (Slider("In / out", "InOut", ref inOut, -5f, 5f)) hole.InOut = inOut / 100f;
        Vector("Start", ref hole.StartBy, 5f, 5f, 5f);

        ImGui.TextDisabled("Middle (as deep as it goes; past it, it's pushed into itself)");
        var along = hole.MidAlong * 100f;
        if (Slider("How far to the end", "MidAlong", ref along, 5f, 95f, "%.0f%%")) hole.MidAlong = along / 100f;
        Vector("Mid", ref hole.Mid, 15f, 15f, 15f);

        ImGui.TextDisabled(spot == Spot.Mouth ? "End (where it heads for, from the neck)" : "End (where it heads for, from the spine's middle)");
        Vector("Inside", ref hole.Inside, 15f, 25f, 20f);

        if (changed) editor.Set(spot, hole);
        return;

        bool Slider(string label, string id, ref float value, float least, float most, string format = "%.1f cm")
        {
            ImGui.SetNextItemWidth(160 * scale);
            if (!ImGui.SliderFloat($"{label}##PoseKitSpot{id}{spot}", ref value, least, most, format)) return false;
            // Ctrl+click can type past the ends; partners clamp to the same ranges.
            value = float.IsFinite(value) ? Math.Clamp(value, least, most) : 0f;
            return changed = true;
        }

        void Vector(string id, ref Vector3 value, float x, float y, float z)
        {
            var cm = value * 100f;
            var moved = Slider("Left / right", $"{id}X", ref cm.X, -x, x);
            moved |= Slider("Up / down", $"{id}Y", ref cm.Y, -y, y);
            moved |= Slider("Forward / back", $"{id}Z", ref cm.Z, -z, z);
            if (moved) value = cm / 100f;
        }
    }
}
