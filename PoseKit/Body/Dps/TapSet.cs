using System;
using System.Globalization;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// One hand's tapping, its owner's (S&amp;G's HandStroke Pat fields, with its defaults and ranges): on a penis 0 by itself
/// (tapped when it's the flaccid one), 1 always stroked, 2 always tapped; taps a minute, how hard, the hand moved toward
/// their left, up and out in front (m), and turned round them, tilted and rolled (degrees). Profile keys <c>tl tr</c>.
/// </summary>
public readonly record struct TapSet(int Motion, float Speed, float Strength, float Left, float Up, float Forward, float Turn, float Tilt, float Roll)
{
    public static readonly TapSet Defaults = new(0, 60f, 0.5f, 0f, 0f, 0f, 0f, 0f, 0f);

    public TapSet Clamped()
    {
        static float In(float v, float lo, float hi, float otherwise) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : otherwise;
        return new TapSet(Math.Clamp(Motion, 0, 2), In(Speed, 20f, 200f, 60f), In(Strength, 0.1f, 1f, 0.5f), In(Left, -0.1f, 0.1f, 0f), In(Up, -0.1f, 0.1f, 0f),
            In(Forward, -0.05f, 0.05f, 0f), In(Turn, -90f, 90f, 0f), In(Tilt, -60f, 60f, 0f), In(Roll, -90f, 90f, 0f));
    }

    /// The profile's value; null when nothing differs from the defaults.
    public string? Write()
    {
        var s = Clamped();
        if (s == Defaults) return null;
        static string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        return $"{s.Motion},{N(s.Speed)},{N(s.Strength)},{N(s.Left)},{N(s.Up)},{N(s.Forward)},{N(s.Turn)},{N(s.Tilt)},{N(s.Roll)}";
    }

    /// A received value; missing or not nine numbers: the defaults.
    public static TapSet Parse(string? value)
    {
        var parts = value?.Split(',');
        if (parts?.Length != 9) return Defaults;
        var n = new float[9];
        for (var i = 0; i < 9; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return Defaults;
        var motion = float.IsFinite(n[0]) ? (int)MathF.Round(Math.Clamp(n[0], 0f, 2f)) : 0;
        return new TapSet(motion, n[1], n[2], n[3], n[4], n[5], n[6], n[7], n[8]).Clamped();
    }
}

/// <summary>The tap's pure rules, from S&amp;G's example animation (one hand, a 30-frame loop): the wrist cocks back, flicks
/// in, holds a moment and eases back; the shaft is knocked back and the balls swing after it.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): PenisPat.cs.</remarks>
public static class PatMath
{
    /// A tapping hand's place along the shaft: steady, so nothing reads it as strokes.
    public const float Grip = 0.55f;
    /// The example's hand (m, size 1): the wrist above the shaft's root and in front of it, the palm's middle from the
    /// wrist, each hand off the middle to its own side.
    public const float WristUp = 0.043f, WristForward = 0.047f, PalmFromWrist = 0.048f, HandApart = 0.014f;
    /// The wrist's angle (the fingers from straight down, + toward the body): resting, cocked back, the hit; the lift.
    public const float RestAngle = -10f, CockAngle = -23f, HitAngle = 14f, CockLift = 0.007f;
    /// Where in the loop the fingers land.
    public const float HitAt = 0.48f;
    /// The knock (degrees): the shaft's and the balls'.
    public const float ShaftKick = 16.5f, BallsKick = 14f;

    public static float Ease(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3 - 2 * x);
    }

    /// The wrist through a tap: its angle (degrees) and how far up the hand is (0..1). Harder: cocked back further.
    public static (float Angle, float Lift) Motion(double phase, float hard)
    {
        var u = (float)(phase / (Math.PI * 2));
        u -= MathF.Floor(u);
        var cock = RestAngle + CockAngle * (0.4f + 1.2f * hard);
        var hit = RestAngle + HitAngle;
        if (u < 0.233f)
        {
            var k = Ease(u / 0.233f);
            return (RestAngle + (cock - RestAngle) * k, k);
        }
        if (u < 0.5f)
        {
            // Flicked in: quicker and quicker, onto it.
            var k = (u - 0.233f) / 0.267f;
            return (cock + (hit - cock) * k * k, 1f - Ease(k));
        }
        if (u < 0.567f) return (hit, 0f);
        return (hit + (RestAngle - hit) * Ease((u - 0.567f) / 0.433f), 0f);
    }

    /// Whether the fingers landed between the place in the loop last seen (0..1, below 0: never) and now.
    public static bool Landed(ref double seen, double phase)
    {
        var u = phase / (Math.PI * 2);
        u -= Math.Floor(u);
        var was = seen;
        seen = u;
        return was >= 0 && (was < HitAt ? u >= HitAt || u < was : u >= HitAt && u < was);
    }

    /// How far the shaft (2 frames up, 15 back) and the balls (8 up, 9 back) are knocked, 0..1, this far (0..1) through
    /// the tap's period.
    public static (float Shaft, float Balls) Knock(float u) =>
        (u < 2f / 30 ? Ease(u * 15f) : 1f - Ease((u - 2f / 30) / (15f / 30)),
         u < 8f / 30 ? Ease(u * 30f / 8) : 1f - Ease((u - 8f / 30) / (9f / 30)));

    /// The palm's spot, facing and fingers from the wrist's spot, the body's front and up there (all the hand owner's
    /// model space). The shoulder: which side of the middle this hand keeps to.
    public static void HandPose(double phase, float hard, float size, float unit, Vector2 nudge, float forward, Vector3 turned,
        Vector3 wrist, Vector3 front, Vector3 up, Vector3 shoulder, out Vector3 palmAt, out Vector3 palmFace, out Vector3 fingers)
    {
        size = Math.Clamp(size, 0.3f, 3f) * unit;
        hard = Math.Clamp(hard, 0.1f, 1f);
        up = Bones.SafeNormal(up - front * Vector3.Dot(up, front), Vector3.UnitY);
        // Turning round it: + swings the fingers toward the body.
        var across = Bones.SafeNormal(Vector3.Cross(up, front), Vector3.UnitX);
        var (angle, lift) = Motion(phase, hard);
        var side = Vector3.Dot(shoulder - wrist, across) >= 0 ? 1f : -1f;
        wrist += across * side * HandApart * size + up * CockLift * lift * size;
        wrist += (across * nudge.X + up * nudge.Y + front * forward) * unit;
        // The hand at rest, as its owner turned it: tilted and rolled at the wrist, and turned round them.
        const float rad = MathF.PI / 180f;
        var tilt = Quaternion.CreateFromAxisAngle(across, (RestAngle + turned.Y) * rad);
        fingers = Bones.SafeNormal(Vector3.Transform(-up, tilt), -up);
        palmFace = Bones.SafeNormal(Vector3.Transform(-front, tilt), -front);
        if (turned.Z != 0) palmFace = Bones.SafeNormal(Vector3.Transform(palmFace, Quaternion.CreateFromAxisAngle(fingers, turned.Z * rad)), palmFace);
        if (turned.X != 0)
        {
            var round = Quaternion.CreateFromAxisAngle(up, turned.X * rad);
            var pivot = wrist - front * WristForward * size;
            wrist = pivot + Vector3.Transform(wrist - pivot, round);
            fingers = Bones.SafeNormal(Vector3.Transform(fingers, round), fingers);
            palmFace = Bones.SafeNormal(Vector3.Transform(palmFace, round), palmFace);
        }
        // Then the tap: the wrist bending the hand the way its palm faces, round its own hinge whichever way it's turned.
        var hinge = Bones.SafeNormal(Vector3.Cross(fingers, palmFace), across);
        var bend = Quaternion.CreateFromAxisAngle(hinge, (angle - RestAngle) * rad);
        fingers = Bones.SafeNormal(Vector3.Transform(fingers, bend), fingers);
        palmFace = Bones.SafeNormal(Vector3.Transform(palmFace, bend), palmFace);
        palmAt = wrist + fingers * PalmFromWrist * size;
    }
}
