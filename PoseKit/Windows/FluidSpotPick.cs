using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using PoseKit.Body;
using PoseKit.Body.Dps;
using PoseKit.Body.Fluids;
using PoseKit.Body.Reading;

namespace PoseKit.Windows;

/// <summary>Where squirt and milk come out, clicked on this player's own skin: squirting a spot at the pussy, milk a spot
/// on one breast (the other mirrored). Kept as the skin point's place in the rest pose, so it stays on that bit of skin
/// however the body moves. The spots set are shown as dots while the settings have them open.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): FluidPick.cs.</remarks>
public sealed class FluidSpotPick(Plugin plugin)
{
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> skin = [];
    private readonly List<int> which = [];
    private bool show;

    /// 0 not, 1 squirting, 2 milk.
    public int Picking { get; set; }

    /// The settings have the spots open this frame: the set ones are shown.
    public void Show() => show = true;

    /// Every frame, from <see cref="Plugin.DrawInterface"/>, after the windows.
    public void Draw()
    {
        var shown = show;
        show = false;
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (me == 0 || BodyRegistry.DrawnLalafell(me))
        {
            Picking = 0;
            return;
        }
        if (Picking != 0 && !shown) Picking = 0;
        if (!shown || Body.Body.ForReading(me) is not { } body) return;
        plugin.BodyRegistry.Request(me);
        if (plugin.BodyRegistry.SkinOf(me) is not { Done: true } cloud) return;
        Dots(body, cloud);
        if (Picking != 0) Pick(body, cloud);
    }

    private static int Nearest(SkinCloud cloud, Vector3 rest)
    {
        var best = float.MaxValue;
        var found = -1;
        for (var i = 0; i < cloud.Vertices.Count; i++)
        {
            var v = cloud.Vertices[i];
            if (v.Kind is ZoneKind.Hand or ZoneKind.Hair or ZoneKind.Penis or ZoneKind.Balls) continue;
            var d = Vector3.DistanceSquared(v.Rest, rest);
            if (d < best) (best, found) = (d, i);
        }
        return found;
    }

    private void Dots(Body.Body body, SkinCloud cloud)
    {
        var spots = plugin.Configuration.FluidSpots();
        if (spots.Squirt == null && spots.Milk == null) return;
        if (!SkinPose.Now(body, cloud, skin, which)) return;
        var draw = ImGui.GetForegroundDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        void Dot(Vector3 rest)
        {
            var at = which.IndexOf(Nearest(cloud, rest));
            if (at < 0 || !Plugin.GameGui.WorldToScreen(body.ToWorld(skin[at].Model), out var screen)) return;
            draw.AddCircleFilled(screen, 4f * scale, 0xFFFFE040, 16);
            draw.AddCircle(screen, 6.5f * scale, 0xFFFFFFFF, 20, 1.2f);
        }
        if (spots.Squirt is { } squirt) Dot(squirt);
        if (spots.Milk is { } milk)
        {
            Dot(milk);
            Dot(milk with { X = -milk.X });
        }
    }

    private void Pick(Body.Body body, SkinCloud cloud)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            Picking = 0;
            return;
        }
        var draw = ImGui.GetForegroundDrawList();
        var mouse = ImGui.GetMousePos();
        var hint = Picking == 1 ? "Click where squirting comes out (Esc: cancel)" : "Click where milk comes out, a nipple (Esc: cancel)";
        draw.AddText(mouse + new Vector2(19, 9), 0xE0000000, hint);
        draw.AddText(mouse + new Vector2(18, 8), 0xFFFFFFFF, hint);
        if (ImGui.GetIO().WantCaptureMouse || !DpsState.CameraPosition(out var camera)) return;
        var milk = Picking == 2;
        var scale = ImGuiHelpers.GlobalScale;
        if (SkinPick.Under(body, plugin.BodyRegistry, skin, mouse, camera, 22 * scale,
                kind => milk ? kind == ZoneKind.Breasts : kind is not (ZoneKind.Hand or ZoneKind.Hair or ZoneKind.Penis or ZoneKind.Balls or ZoneKind.Ears or ZoneKind.Tail)) is not { } hit) return;
        if (Plugin.GameGui.WorldToScreen(body.ToWorld(hit.Model), out var dot))
        {
            draw.AddCircleFilled(dot, 4 * scale, 0xE0FFFFFF);
            draw.AddCircle(dot, 4 * scale, 0xC0000000, 16, 1.5f);
        }
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left) || hit.Vertex < 0 || hit.Vertex >= cloud.Vertices.Count) return;
        var v = cloud.Vertices[hit.Vertex];
        var rest = v.Rest;
        // Milk: kept on the left breast; picked on the right, its mirror is kept and the right one mirrors it back.
        if (milk && v.PartBone.EndsWith("_r", StringComparison.Ordinal) && Nearest(cloud, rest with { X = -rest.X }) is var m and >= 0) rest = cloud.Vertices[m].Rest;
        var config = plugin.Configuration;
        if (milk) config.MilkSpot = FluidSpots.ToSaved(rest);
        else config.SquirtSpot = FluidSpots.ToSaved(rest);
        config.Save();
        Plugin.ChatGui.Print(milk ? "[PoseKit] Milk comes out there now, and the same spot on the other breast." : "[PoseKit] Squirting comes out there now.");
        Picking = 0;
    }
}
