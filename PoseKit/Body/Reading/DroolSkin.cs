using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Reading;

/// <summary>The lip's or the tongue's skin on a face, kept apart from the body's: its points with their bones, and its
/// triangles where the model gave them.</summary>
public sealed class DroolSurface
{
    public readonly List<HandPoint> Points = [];
    public readonly List<(int A, int B, int C)> Triangles = [];

    /// The last saved spot looked up on it and where that was (looked up once after each read of the skin).
    public Vector3 Saved;
    public DroolHit Resolved;
}

/// <summary>A spot on a surface: a triangle of its points and how much of each.</summary>
public readonly record struct DroolHit(int A, int B, int C, Vector3 Blend)
{
    public Vector3 Rest(DroolSurface surface) => surface.Points[A].Rest * Blend.X + surface.Points[B].Rest * Blend.Y + surface.Points[C].Rest * Blend.Z;

    public Vector3 Position(Vector3[] points) => points[A] * Blend.X + points[B] * Blend.Y + points[C] * Blend.Z;
}

/// <summary>
/// Where drool hangs from when the player picked the spot: which of a face's skin is lip or tongue, a saved spot found
/// again on a face read anew, and the spot under the mouse. Pure.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): DroolMesh.cs and DroolPick.cs.</remarks>
public static class DroolSkin
{
    public static bool IsTongueBone(string name) =>
        name.StartsWith("j_f_bero_", StringComparison.Ordinal) || name.StartsWith("j_bero_", StringComparison.Ordinal);

    public static bool IsDroolBone(string name) => IsTongueBone(name) ||
        (name.StartsWith("j_", StringComparison.Ordinal) && name.Contains("lip_", StringComparison.Ordinal));

    /// A saved spot that is one (zero: never picked).
    public static bool ValidRest(Vector3 p) => p.LengthSquared() is > 0 and < 25;

    /// A point's share of each corner of a triangle, projected onto its plane; works in rest space and in screen XY.
    public static bool Weights(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 blend)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        var normal = Vector3.Cross(ab, ac);
        var area = normal.LengthSquared();
        blend = default;
        if (!(area > 1e-22f)) return false;
        var v = Vector3.Dot(Vector3.Cross(ap, ac), normal) / area;
        var w = Vector3.Dot(Vector3.Cross(ab, ap), normal) / area;
        blend = new(1 - v - w, v, w);
        // A saved point on a shared edge may round just outside the triangle.
        if (!(blend.X >= -.0001f && v >= -.0001f && w >= -.0001f)) return false;
        blend = Vector3.Max(blend, Vector3.Zero);
        blend /= blend.X + blend.Y + blend.Z;
        return true;
    }

    /// Only the rest position is saved: found again once after the skin was read, on the same spot of the same triangle
    /// when the same model is worn, the nearest point otherwise.
    public static DroolHit Resolve(DroolSurface surface, Vector3 rest)
    {
        if (surface.Saved == rest) return surface.Resolved;
        var points = surface.Points;
        var best = float.MaxValue;
        var hit = default(DroolHit);
        for (var i = 0; i < points.Count; i++)
        {
            var distance = Vector3.DistanceSquared(rest, points[i].Rest);
            if (distance < best)
            {
                best = distance;
                hit = new(i, i, i, Vector3.UnitX);
            }
        }
        foreach (var (a, b, c) in surface.Triangles)
        {
            if (!Weights(rest, points[a].Rest, points[b].Rest, points[c].Rest, out var blend)) continue;
            var test = new DroolHit(a, b, c, blend);
            var distance = Vector3.DistanceSquared(rest, test.Rest(surface));
            if (distance < best)
            {
                best = distance;
                hit = test;
            }
        }
        surface.Saved = rest;
        return surface.Resolved = hit;
    }

    /// The spot under the mouse: the frontmost triangle, else (at the outline, or a model that gave only points) the
    /// point within a few pixels. <paramref name="screen"/> is each point on screen (z 0; NaN off it).
    public static DroolHit? UnderMouse(DroolSurface surface, Vector3[] world, Vector3[] screen, Vector3 camera, Vector3 forward, Vector3 mouse, float radius)
    {
        DroolHit? hit = null;
        var nearest = float.MaxValue;
        foreach (var (a, b, c) in surface.Triangles)
        {
            if (!Weights(mouse, screen[a], screen[b], screen[c], out var w)) continue;
            // Screen-space weights put right for perspective on a surface at an angle.
            var depths = new Vector3(Vector3.Dot(world[a] - camera, forward), Vector3.Dot(world[b] - camera, forward), Vector3.Dot(world[c] - camera, forward));
            if (depths.X <= 0 || depths.Y <= 0 || depths.Z <= 0) continue;
            w /= depths;
            var sum = w.X + w.Y + w.Z;
            if (!(sum > 0) || !float.IsFinite(sum)) continue;
            var test = new DroolHit(a, b, c, w / sum);
            var depth = Vector3.DistanceSquared(camera, test.Position(world));
            if (depth < nearest)
            {
                nearest = depth;
                hit = test;
            }
        }
        if (hit != null) return hit;
        var best = radius * radius;
        for (var i = 0; i < screen.Length; i++)
        {
            var d = Vector3.DistanceSquared(screen[i], mouse);
            if (!(d <= best)) continue;
            var depth = Vector3.DistanceSquared(camera, world[i]);
            if (d == best && depth >= nearest) continue;
            best = d;
            nearest = depth;
            hit = new DroolHit(i, i, i, Vector3.UnitX);
        }
        return hit;
    }
}
