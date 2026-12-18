using System;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// <summary>The aimed shot's arc (S&amp;G's CumAimWay), pure.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): CumAim.cs.</remarks>
public static class CumAim
{
    /// Which way to throw a shot so it lands <paramref name="to"/> away under gravity, and how fast: the speed asked for,
    /// or the least that gets there at all (and 3% more). The flatter of the two arcs.
    public static bool Way(Vector3 to, ref float speed, out Vector3 way)
    {
        way = default;
        if (!float.IsFinite(to.X + to.Y + to.Z)) return false;
        var flat = new Vector3(to.X, 0, to.Z);
        float d = flat.Length(), h = to.Y;
        const float g = 9.8f;
        if (d < 0.02f)
        {
            way = to.LengthSquared() > 1e-10f ? Vector3.Normalize(to) : Vector3.UnitY;
            return true;
        }
        var v = MathF.Max(speed, 0.3f);
        var least = g * (h + MathF.Sqrt(h * h + d * d)) * 1.03f;
        if (v * v < least) v = MathF.Sqrt(MathF.Max(least, 0.01f));
        var under = v * v * v * v - g * (g * d * d + 2f * h * v * v);
        var tan = (v * v - MathF.Sqrt(MathF.Max(under, 0f))) / (g * d);
        var aimed = flat / d + Vector3.UnitY * tan;
        way = aimed.LengthSquared() > 1e-10f ? Vector3.Normalize(aimed) : flat / d;
        speed = v;
        return float.IsFinite(way.X + way.Y + way.Z);
    }
}
