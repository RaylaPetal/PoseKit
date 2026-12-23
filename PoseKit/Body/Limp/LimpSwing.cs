using System;
using System.Numerics;

namespace PoseKit.Body.Limp;

/// <summary>One limp part's weight: where it is and how fast it goes, in the world or (a short part) on the body.</summary>
public struct LimpWeight
{
    public Vector3 At, Speed, PivotWas, WorldWas, WorldSpeed, Shove;
    public bool On;
}

/// <summary>
/// The limp parts' movement: each a weight on a rod from what it hangs on, left to gravity; a back or head drawn to
/// slumped forward; a short part (hands, fingers, feet, the head) worked out on the body itself with a spring toward the
/// animation, so walking doesn't fling it round; a knee kept to how a knee bends; a joint kept inside its reach. Pure.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Dangle.cs, every constant kept.</remarks>
public static class LimpSwing
{
    private const float Gravity = 9.8f;

    /// At none of its strength the air is this much thicker: moving barely swings it.
    private const float HeldDamp = 22f;

    /// A frame on for a long part. Its strength is how much moving about swings it: at full it flails; less, the air
    /// holds it and it only sinks. Returns where its end is now (world).
    public static Vector3 Step(ref LimpWeight part, in LimpSpec spec, Vector3 pivot, Vector3 posedEnd, float length, Vector3 forward, float strength, float dt, in LimpStyle style)
    {
        if (!part.On || Vector3.Distance(part.At, pivot) > length * 2.5f + 0.3f || Vector3.Distance(part.PivotWas, pivot) > 1f ||
            !float.IsFinite(part.At.X) || !float.IsFinite(part.Speed.X))
        {
            part = new LimpWeight { At = posedEnd, PivotWas = pivot, On = true };
            return posedEnd;
        }
        var pivotSpeed = (pivot - part.PivotWas) / dt;
        part.PivotWas = pivot;
        // Past full the air is thinner still: it swings longer and freer.
        var damp = (spec.Damp + HeldDamp * (1f - MathF.Min(strength, 1f))) / MathF.Max(strength, 1f) * style.Damp;
        // Drawn to slumped: never less than just enough to settle there. With less it overshot, came back, ran into
        // its joint's reach and was thrown about.
        if (spec.Slump > 0f) damp = MathF.Max(damp, 2f * MathF.Sqrt(spec.Slump * style.Slump));
        var gravity = new Vector3(0, -Gravity * style.Gravity, 0);
        var slumped = Vector3.Zero;
        if (spec.Slump > 0f)
        {
            // Where it slumps to: the animation's way, tipped forward most of its reach.
            var side = Vector3.Cross(Vector3.UnitY, forward);
            var up = posedEnd - pivot;
            slumped = side.LengthSquared() > 1e-6f && up.LengthSquared() > 1e-8f
                ? pivot + Vector3.Transform(up, Quaternion.CreateFromAxisAngle(Vector3.Normalize(side), spec.Most * 0.8f * MathF.PI / 180))
                : posedEnd;
        }
        const int steps = 3;
        var h = dt / steps;
        for (var n = 0; n < steps; n++)
        {
            var pull = (spec.Slump > 0f ? (slumped - part.At) * spec.Slump * style.Slump : gravity) - (part.Speed - pivotSpeed) * damp;
            part.Speed += pull * h;
            var was = part.At;
            part.At += part.Speed * h;
            var arm = part.At - pivot;
            var far = arm.Length();
            if (far > 1e-4f) part.At = pivot + arm / far * length;
            part.Speed = (part.At - was) / h;
            var fast = part.Speed.Length();
            // Classic has no cap here.
            if (style.MaxSpeed != 3f && fast > style.MaxSpeed * 4f) part.Speed *= style.MaxSpeed * 4f / fast;
        }
        return part.At;
    }

    /// A frame on for a short part, worked out on the body: only the body's jolts (speeding up, stopping, each step's
    /// bounce) and gravity swing it, and a spring draws it back toward the animation, the stronger the weaker it's set.
    /// <paramref name="slump"/> (radians): a head, drawn to slumped forward this far instead. Returns its end (world).
    public static Vector3 StepShort(ref LimpWeight part, Vector3 pivotWorld, Vector3 posedWorld, float length, Vector3 rootAt, Quaternion rootTurn, float strength, float dt, in LimpStyle style, float slump = 0f, bool held = false)
    {
        var toBody = Quaternion.Inverse(rootTurn);
        var pivot = Vector3.Transform(pivotWorld - rootAt, toBody);
        var posed = Vector3.Transform(posedWorld - rootAt, toBody);
        if (slump > 0f) posed = pivot + Vector3.Transform(posed - pivot, Quaternion.CreateFromAxisAngle(Vector3.UnitX, slump * style.Slump));
        if (!part.On || Vector3.Distance(part.PivotWas, pivot) > 0.25f || Vector3.Distance(part.WorldWas, pivotWorld) > 1f ||
            !float.IsFinite(part.At.X) || !float.IsFinite(part.Speed.X) || !float.IsFinite(part.Shove.X))
        {
            part = new LimpWeight { At = posed, PivotWas = pivot, WorldWas = pivotWorld, On = true };
            return posedWorld;
        }
        // The jolt: how much the spot it hangs on sped up or slowed this frame, smoothed, never more than a hard stop.
        var worldSpeed = (pivotWorld - part.WorldWas) / dt;
        var jolt = (worldSpeed - part.WorldSpeed) / dt;
        part.WorldWas = pivotWorld;
        part.WorldSpeed = worldSpeed;
        part.Shove = Vector3.Lerp(part.Shove, jolt, 1f - MathF.Exp(-dt * 15f));
        var shove = part.Shove.Length() > 25f ? part.Shove * (25f / part.Shove.Length()) : part.Shove;
        // And how the spot moved on the body itself: the part above it swinging.
        part.At += pivot - part.PivotWas;
        part.PivotWas = pivot;
        if (held)
        {
            // Held: kept where it hung, nothing swings it.
            part.Speed = Vector3.Zero;
            part.Shove = Vector3.Zero;
            var heldArm = part.At - pivot;
            if (heldArm.LengthSquared() > 1e-10f) part.At = pivot + Vector3.Normalize(heldArm) * length;
            return rootAt + Vector3.Transform(part.At, rootTurn);
        }
        var gravity = Vector3.Transform(new Vector3(0, -Gravity * style.Gravity * (slump > 0f ? 0.35f : 1f), 0), toBody);
        var push = gravity - Vector3.Transform(shove, toBody) * 0.6f * MathF.Max(strength, 1f) * style.Shove;
        // Past full the spring is weaker still.
        var stiff = (strength <= 1f ? 30f + (1f - strength) * 300f : 30f / (strength * strength)) * style.Stiff;
        var damp = 2f * MathF.Sqrt(stiff) * 0.6f * MathF.Sqrt(style.Damp);
        const int steps = 4;
        var h = dt / steps;
        for (var n = 0; n < steps; n++)
        {
            var pull = push + (posed - part.At) * stiff - part.Speed * damp;
            part.Speed += pull * h;
            var was = part.At;
            part.At += part.Speed * h;
            var arm = part.At - pivot;
            var far = arm.Length();
            if (far > 1e-5f) part.At = pivot + arm / far * length;
            part.Speed = (part.At - was) / h;
            var fast = part.Speed.Length();
            if (fast > style.MaxSpeed) part.Speed *= style.MaxSpeed / fast;
        }
        return rootAt + Vector3.Transform(part.At, rootTurn);
    }

    /// A knee's shin kept to how a knee bends: in the plane the thigh and the bend make, from straight to well bent,
    /// never backwards past straight, barely to the side. The way it bends is the animation's own bend, or with the leg
    /// straight there, the foot going behind the body. Model space; null with nothing to go by.
    public static Vector3? KneeHinge(Vector3 hip, Vector3 knee, Vector3 posedShin, Vector3 swung)
    {
        var thigh = knee - hip;
        if (thigh.LengthSquared() < 1e-8f || swung.LengthSquared() < 1e-10f) return null;
        thigh = Vector3.Normalize(thigh);
        var across = posedShin - thigh * Vector3.Dot(posedShin, thigh);
        Vector3 back;
        if (posedShin.LengthSquared() > 1e-10f && across.Length() > posedShin.Length() * 0.05f) back = Vector3.Normalize(across);
        else
        {
            var behind = new Vector3(0f, -0.3f, -1f);
            behind -= thigh * Vector3.Dot(behind, thigh);
            if (behind.LengthSquared() < 1e-6f) return null;
            back = Vector3.Normalize(behind);
        }
        var side = Vector3.Normalize(Vector3.Cross(thigh, back));
        var dir = Vector3.Normalize(swung);
        // How bent: 0 straight on from the thigh, up to 150 degrees, a hair past straight at most.
        var bend = MathF.Atan2(Vector3.Dot(dir, back), Vector3.Dot(dir, thigh));
        bend = Math.Clamp(bend, -3f * MathF.PI / 180, 150f * MathF.PI / 180);
        var sideways = Math.Clamp(Vector3.Dot(dir, side), -0.12f, 0.12f);
        var inPlane = thigh * MathF.Cos(bend) + back * MathF.Sin(bend);
        var kept = Vector3.Normalize(inPlane * MathF.Sqrt(1f - sideways * sideways) + side * sideways);
        return float.IsFinite(kept.X) ? kept * swung.Length() : null;
    }

    /// A bone kept inside the reach the game's animations give it: its turn off its rest pose against its parent, each
    /// rest axis clamped to what was seen with 5 degrees spare (none on an axis it never turns about, so a hinge stays
    /// one). Returns the turn that brings it back in (model space), or null when it's inside.
    public static Quaternion? LimitFix(Quaternion turn, Quaternion parentTurn, Quaternion rest, (Vector3 Min, Vector3 Max) limit)
    {
        turn = Quaternion.Normalize(turn);
        parentTurn = Quaternion.Normalize(parentTurn);
        rest = Quaternion.Normalize(rest);
        var off = Quaternion.Normalize(Quaternion.Inverse(rest) * Quaternion.Inverse(parentTurn) * turn);
        if (off.W < 0) off = Quaternion.Negate(off);
        var angle = 2f * MathF.Acos(Math.Clamp(off.W, -1f, 1f));
        var sin = MathF.Sqrt(MathF.Max(1f - off.W * off.W, 0f));
        var vec = sin > 1e-6f ? new Vector3(off.X, off.Y, off.Z) / sin * angle * (180f / MathF.PI) : Vector3.Zero;
        if (!float.IsFinite(vec.X + vec.Y + vec.Z)) return null;
        static float Spare(float edge, bool low, float other) => MathF.Abs(edge) < 0.5f && MathF.Abs(other) < 0.5f ? 0f : low ? edge - 5f : edge + 5f;
        var lo = new Vector3(Spare(limit.Min.X, true, limit.Max.X), Spare(limit.Min.Y, true, limit.Max.Y), Spare(limit.Min.Z, true, limit.Max.Z));
        var hi = new Vector3(Spare(limit.Max.X, false, limit.Min.X), Spare(limit.Max.Y, false, limit.Min.Y), Spare(limit.Max.Z, false, limit.Min.Z));
        var kept = Vector3.Clamp(vec, lo, hi);
        if (Vector3.DistanceSquared(kept, vec) < 0.01f) return null;
        var keptAngle = kept.Length() * MathF.PI / 180f;
        var keptOff = keptAngle > 1e-6f ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(kept), keptAngle) : Quaternion.Identity;
        var want = Quaternion.Normalize(parentTurn * rest * keptOff);
        var fix = Quaternion.Normalize(want * Quaternion.Inverse(turn));
        return float.IsFinite(fix.W + fix.X) ? fix : null;
    }

    /// How far off the animation a part may get (radians), by its style and strength.
    public static float Most(in LimpSpec spec, in LimpStyle style, float strength) =>
        MathF.Min(spec.Most * style.Reach * (1f + MathF.Max(strength - 1f, 0f) * 0.5f), 180f) * MathF.PI / 180;
}
