using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// The shoulder's range as the game's own animations use it, and how near a wrist may come to its shoulder (S&amp;G's
/// JointLimits.cs: measured over the game's emotes, dances, combat and sitting). The hands let go of a reach that takes the
/// shoulder past it, and the natural arm weighs its elbow swings by it.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md), numbers unchanged.</remarks>
public static class JointLimits
{
    /// Degrees past the measured range still allowed.
    public const float Room = 15f;

    // Twist round the bone's own X: least, most; the bend left over about Y and Z: least, most.
    private static readonly (string Bone, float TwistMin, float TwistMax, Vector2 BendMin, Vector2 BendMax)[] Table =
    [
        ("j_sako_l", -4.7f, 8.3f, new(-32.3f, -10.8f), new(26f, 47.2f)),
        ("j_sako_r", -9.8f, 10.3f, new(-35.4f, -21.2f), new(28.8f, 44.4f)),
        ("j_ude_a_l", -123.1f, 96.7f, new(-85.1f, -116.9f), new(55.4f, 67.2f)),
        ("j_ude_a_r", -107.8f, 135.2f, new(-70.1f, -104.6f), new(85.8f, 68.9f)),
    ];

    /// A bone's measured range; false when it has none.
    public static bool Of(string bone, out float twistMin, out float twistMax, out Vector2 bendMin, out Vector2 bendMax)
    {
        twistMin = twistMax = 0f;
        bendMin = bendMax = default;
        var entry = Array.FindIndex(Table, e => e.Bone == bone);
        if (entry < 0) return false;
        (_, twistMin, twistMax, bendMin, bendMax) = Table[entry];
        return true;
    }

    /// How far (degrees) a bone is turned past its range and <paramref name="room"/>: its twist or its bend, whichever is
    /// further out; 0 inside (S&amp;G's JointOver). <paramref name="rest"/>: its rest turn against its parent;
    /// <paramref name="parentTurn"/> and <paramref name="turn"/>: the parent's and its own as posed (model).
    public static float Over(string bone, Quaternion rest, Quaternion parentTurn, Quaternion turn, float room)
    {
        if (!Of(bone, out var twistMin, out var twistMax, out var bendMin, out var bendMax)) return 0f;
        var off = Quaternion.Normalize(Quaternion.Inverse(rest) * Quaternion.Inverse(parentTurn) * turn);
        if (off.W < 0) off = Quaternion.Negate(off);
        var twistQ = new Quaternion(off.X, 0f, 0f, off.W);
        if (twistQ.LengthSquared() < 1e-10f) return 0f;
        twistQ = Quaternion.Normalize(twistQ);
        var twist = 2f * MathF.Atan2(twistQ.X, twistQ.W) * 180f / MathF.PI;
        if (twist > 180f) twist -= 360f;
        if (twist < -180f) twist += 360f;
        var bendQ = Quaternion.Normalize(off * Quaternion.Inverse(twistQ));
        if (bendQ.W < 0) bendQ = Quaternion.Negate(bendQ);
        var bendAngle = 2f * MathF.Acos(Math.Clamp(bendQ.W, -1f, 1f));
        var bs = MathF.Sqrt(MathF.Max(1f - bendQ.W * bendQ.W, 0f));
        var bend = (bs > 1e-6f ? new Vector3(bendQ.X, bendQ.Y, bendQ.Z) / bs * bendAngle : Vector3.Zero) * (180f / MathF.PI);
        static float Past(float v, float lo, float hi) => v < lo ? lo - v : v > hi ? v - hi : 0f;
        var over = MathF.Max(Past(twist, twistMin - room, twistMax + room),
            MathF.Max(Past(bend.Y, bendMin.X - room, bendMax.X + room), Past(bend.Z, bendMin.Y - room, bendMax.Y + room)));
        return float.IsFinite(over) ? over : 0f;
    }

    /// How near and far a wrist may be from its shoulder, for an arm of these two lengths (pose units). False for an arm
    /// read wrong: a skeleton mid-redraw reads bones kilometres long (S&amp;G's ArmRange).
    public static bool ArmRange(float upper, float fore, float reachShare, out float near, out float far)
    {
        far = (upper + fore) * reachShare;
        near = 0f;
        if (!float.IsFinite(upper) || !float.IsFinite(fore) || upper < 0.02f || fore < 0.02f || upper > 2f || fore > 2f) return false;
        near = MathF.Min(ElbowNearest(upper, fore), far);
        return true;
    }

    /// The nearest a wrist may come to its shoulder: the elbow folded no further than the game's own arms ever fold it
    /// (138 degrees) and a little (S&amp;G's ElbowNearest).
    public static float ElbowNearest(float upper, float fore)
    {
        const float mostFold = (138f + 10f) * MathF.PI / 180f;
        var inside = MathF.PI - mostFold;
        var near = MathF.Sqrt(MathF.Max(upper * upper + fore * fore - 2f * upper * fore * MathF.Cos(inside), 0f));
        return MathF.Max(near, MathF.Abs(upper - fore) + 0.001f);
    }
}
