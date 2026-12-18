using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Reading;

namespace PoseKit.Body;

/// <summary>A click cast onto a body's skin: shared by the spot editor and the aimed cum.</summary>
public static class SkinPick
{
    /// The skin under the mouse: of the layer nearest the camera (3.5 cm deep), the point nearest the mouse within
    /// <paramref name="wide"/> pixels. <paramref name="skin"/> is the caller's scratch list. With <paramref name="keep"/>,
    /// only the points it lets through; <c>Vertex</c> is the point's number in the body's skin.
    public static (Vector3 Model, Vector3 Normal, float Depth, int Vertex)? Under(Body body, BodyRegistry registry, List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> skin,
        Vector2 mouse, Vector3 camera, float wide, Func<ZoneKind, bool>? keep = null)
    {
        var which = new List<int>();
        if (registry.SkinOf(body.Actor) is not { } cloud || !SkinPose.Now(body, cloud, skin, which)) return null;
        var nearest = float.MaxValue;
        var candidates = new List<(int Index, float Depth, float Distance)>();
        for (var i = 0; i < skin.Count; i++)
        {
            if (keep != null && !keep(skin[i].Kind)) continue;
            var world = body.ToWorld(skin[i].Model);
            if (!Plugin.GameGui.WorldToScreen(world, out var screen)) continue;
            var distance = Vector2.Distance(mouse, screen);
            if (distance >= wide) continue;
            var depth = Vector3.Distance(camera, world);
            nearest = MathF.Min(nearest, depth);
            candidates.Add((i, depth, distance));
        }
        (Vector3, Vector3, float, int)? pick = null;
        var best = float.MaxValue;
        foreach (var c in candidates)
            if (c.Depth <= nearest + 0.035f && c.Distance < best)
            {
                best = c.Distance;
                pick = (skin[c.Index].Model, skin[c.Index].Normal, c.Depth, which[c.Index]);
            }
        return pick;
    }
}
