using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>A fingering hand, a left one, in the fingered one's j_kosi frame, centimetres on the body it was posed on (x down
/// her legs, -y her front, z her left): the wrist, the middle finger's knuckle, middle and last joints and tip; Forward the
/// wrist to the knuckle, Palm the way the palm faces (S&amp;G's FingerPose).</summary>
public readonly record struct FingerPose(Vector3 Wrist, Vector3 Knuckle, Vector3 Middle, Vector3 Last, Vector3 Tip, Vector3 Forward, Vector3 Palm)
{
    /// Turned round her left (kosi z) about the wrist.
    public FingerPose Turned(float degrees)
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * MathF.PI / 180);
        var wrist = Wrist;
        Vector3 Round(Vector3 p) => wrist + Vector3.Transform(p - wrist, turn);
        return new FingerPose(Wrist, Round(Knuckle), Round(Middle), Round(Last), Round(Tip), Vector3.Transform(Forward, turn), Vector3.Transform(Palm, turn));
    }
}

/// <summary>The pure rules of the DPS hands: where a stroke is, the fingering shapes and where they land on a body, the
/// turn between two hand frames, the reach bend's sum.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): HandDps.cs and Hands.cs, numbers
/// unchanged.</remarks>
public static class HandMath
{
    /// How far the hand can be along the shaft (past 1: the tip end).
    public const float GripMin = 0.05f, GripMax = 1.15f;

    /// The body the fingering shapes were posed on: its unit (<see cref="BodyCrouch.Unit"/>).
    public const float FingerShapeUnit = 1.0514f;

    /// Rubbing her: S&amp;G's standing clit rub, a left hand.
    public static readonly FingerPose FingerRubbing = new(new(10.19f, -12.63f, 3.41f), new(16.67f, -9.59f, 1.00f), new(18.66f, -6.11f, 0.47f),
        new(18.90f, -4.06f, 0.47f), new(19.08f, -2.42f, 0.46f), new(0.858f, 0.402f, -0.319f), new(-0.420f, 0.907f, 0.014f));

    /// In her: the same hand turned 10 degrees about the wrist, the tip up into her and back along her slit.
    public static readonly FingerPose FingerInside = FingerRubbing.Turned(10f);

    /// The index alongside the middle finger: aimed at its spots moved this far (cm, kosi z: toward her right for the left hand).
    public static readonly Vector3 FingerIndexBeside = new(0f, 0f, -1.2f);

    /// A hand without the last joints' bones: the middle finger's bends at its knuckle, middle and last joints (degrees).
    public const float FingerKnuckleBend = 37f, FingerMiddleBend = 25f, FingerLastBend = 5f;

    /// How much her opening opens round two fingers, as a DPS's weight; the middle fingertip this near where the shape puts
    /// it (m) is in her.
    public const float FingerOpen = 0.5f, FingerInWithin = 0.02f;

    /// How deep fingers are that far into their in-out: 0 just in, 1 as deep as they go.
    public static float FingerStroke(double phase) => 0.5f - 0.5f * MathF.Cos((float)phase);

    /// Where along the shaft a stroke is: the top just past the tip, the bottom as far down as the amount takes it.
    public static float StrokeGrip(double phase, float lowest, float amountSet)
    {
        const float top = 1.08f;
        var amount = Math.Clamp(amountSet, 0.1f, 1f);
        var bottom = MathF.Max(lowest, top - amount * 0.98f);
        return bottom + (top - bottom) * (0.5f - 0.5f * MathF.Cos((float)phase));
    }

    /// Where along the shaft one stroking hand is, that far into its stroke: never down against the body (its middle half
    /// a hand and a bit from the base). S&amp;G's StrokeGripAt. Both hands on the one shaft (<paramref name="two"/>): the
    /// left one's strokes stop a hand's width short of the bottom, the right's a hand's width short of the top, so they're
    /// never on top of each other.
    public static float StrokeGripAt(double phase, float shaftLength, float amount, bool two = false, int side = 0)
    {
        var lowest = Math.Clamp(0.065f / MathF.Max(shaftLength, 0.05f), GripMin + 0.03f, 0.6f);
        var handWidth = Math.Clamp(0.09f / MathF.Max(shaftLength, 0.05f), 0.12f, 0.45f);
        if (two && side == 1) return MathF.Max(lowest, StrokeGrip(phase, lowest + handWidth, amount) - handWidth);
        return StrokeGrip(phase, two ? MathF.Min(lowest + handWidth, 0.9f) : lowest, amount);
    }

    /// A stroke on a shaft that's in someone's mouth too (S&amp;G's StrokeUnderLips): the hand kept below the lips, its
    /// stroke squeezed into what's left out of the mouth; all the way in, held at the base. <paramref name="inside"/>: how
    /// far the shaft is in the mouth (m).
    public static float StrokeUnderLips(float grip, float shaftLength, float inside)
    {
        var length = MathF.Max(shaftLength, 0.05f);
        if (!float.IsFinite(inside)) return grip;
        var handHalf = Math.Clamp(0.05f / length, 0.06f, 0.3f);
        var top = Math.Clamp((length - inside) / length - handHalf, 0f, 1.08f);
        var lowest = Math.Clamp(0.065f / length, GripMin + 0.03f, 0.6f);
        if (top <= lowest) return lowest;
        return lowest + (grip - lowest) * (top - lowest) / (1.08f - lowest);
    }

    /// A stroke's phase a frame on, at so many a minute (10 to 240).
    public static double Advance(double phase, float dt, float perMinute)
    {
        phase += dt * Math.Clamp(perMinute, 10f, 240f) / 60.0 * Math.PI * 2;
        if (phase > Math.PI * 2) phase -= Math.PI * 2;
        return phase;
    }

    /// A shape's point (cm, a left hand's) in the kosi frame of a body that size against the shapes' own, mirrored for the
    /// right hand: metres from the kosi bone, in its own axes.
    public static Vector3 InKosi(Vector3 cm, int side, float raceScale) => new Vector3(cm.X, cm.Y, cm.Z * (side == 0 ? 1f : -1f)) * (raceScale / 100f);

    /// How far through the stroke's shapes the hand is: rubbing at 0, in her at 1, as far in as the amount takes it.
    public static float ShapeT(float gripT, float amount) => Math.Clamp(gripT, 0f, 1f) * Math.Clamp(amount, 0.1f, 1f);

    /// The turn taking one frame (fingers, palm facing) onto another, both at once.
    public static Quaternion TurnFrame(Vector3 fromFingers, Vector3 fromFacing, Vector3 toFingers, Vector3 toFacing)
    {
        static Matrix4x4 Basis(Vector3 f, Vector3 n)
        {
            n = Vector3.Normalize(n);
            var across = Vector3.Cross(n, Vector3.UnitX);
            var fallback = across.LengthSquared() > 1e-10f ? Vector3.Normalize(across) : Vector3.UnitY;
            var flat = f - n * Vector3.Dot(f, n);
            f = flat.LengthSquared() > 1e-10f ? Vector3.Normalize(flat) : fallback;
            var s = Vector3.Cross(f, n);
            return new Matrix4x4(f.X, f.Y, f.Z, 0, n.X, n.Y, n.Z, 0, s.X, s.Y, s.Z, 0, 0, 0, 0, 1);
        }
        var turn = Matrix4x4.Transpose(Basis(fromFingers, fromFacing)) * Basis(toFingers, toFacing);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(turn));
    }

    /// The lower back's three joints' shares of a forward bend (j_sebo_a, b, c).
    public static readonly float[] BendShare = [0.4f, 0.35f, 0.25f];

    /// Where a point ends up with the three joints bent forward by <paramref name="angle"/> in all, round <paramref name="axis"/>.
    public static Vector3 BendPoint(ReadOnlySpan<Vector3> joints, Vector3 axis, Vector3 point, float angle)
    {
        Span<Vector3> at = stackalloc Vector3[3];
        for (var j = 0; j < 3; j++) at[j] = joints[j];
        for (var j = 0; j < 3; j++)
        {
            var turn = Quaternion.CreateFromAxisAngle(axis, angle * BendShare[j]);
            point = at[j] + Vector3.Transform(point - at[j], turn);
            for (var k = j + 1; k < 3; k++) at[k] = at[j] + Vector3.Transform(at[k] - at[j], turn);
        }
        return point;
    }

    /// A finger's last bone's way on (no bone at its end): the bone before it, in that one's own turn, carried by the last
    /// one's, as long as the bone before.
    public static Vector3 TipWay(Vector3 before, Quaternion beforeTurn, Vector3 at, Quaternion atTurn) =>
        Vector3.Transform(Vector3.Transform(at - before, Quaternion.Inverse(beforeTurn)), atTurn);
}
