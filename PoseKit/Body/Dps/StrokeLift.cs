using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>One rotation of a shaft round its base fitted to the hand or hands on it. A grip near the base has little
/// leverage; the travel along the shaft stays the stroke's own.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): StrokeFollow.cs.</remarks>
public struct StrokeLift
{
    private float torque, leverage;

    public void Add(Vector3 axis, Vector3 radius, Vector3 offset, float weight)
    {
        var tangent = Vector3.Cross(axis, radius);
        torque += Vector3.Dot(tangent, offset) * weight;
        leverage += tangent.LengthSquared();
    }

    public readonly float Angle(float length, float room)
    {
        var soft = .24f * length;
        var angle = .8f * torque / (leverage + soft * soft);
        return Math.Clamp(angle, 0, MathF.Min(16f * MathF.PI / 180f, room));
    }
}
