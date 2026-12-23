using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// Where to stand for a hand, a mouth or the breasts on someone with no animation playing (PoseKit's own; S&amp;G leaves
/// the player where they are): in front of what it's on, facing it, at the distance the arms and the lean are made for.
/// <see cref="DpsLineUp"/> moves this player there through the offset's line-up layer, as it does for a pussy or an anus.
/// Too close, the arm folds up with the elbow in the air; too far, it's straight and the body bows after it.
/// </summary>
public static class DpsPlace
{
    /// From the tip of a shaft to this player's middle for a mouth, from the hips for a lick, and the chest on a shaft.
    private const float MouthFromTip = 0.22f, HipsToLick = 0.44f, ChestOnShaft = 0.12f;
    /// A hand: the shoulder this share of the arm's length from what it holds, so the elbow is bent about square at the
    /// middle of a stroke and never straight at its far end. A straight arm has no elbow to steer: it popped and twisted
    /// with every stroke, and past its reach the hand let go and took hold again. The shoulder is taken this far above
    /// the grip (the kneel puts it there), and fingers start this far in front of the hips.
    private const float ArmShare = 0.68f, ShoulderAbove = 0.12f, FingerInFront = 0.06f, HandLeast = 0.2f, HandMost = 0.4f;
    /// Kneeling and leaning in bring the shoulders this much nearer than the middle the player is placed by: without it
    /// the knees were at their feet and the arm folded to a third of its length.
    private const float KneelForward = 0.17f;

    /// How far this player's middle stands from what a hand of theirs holds (m, level), from their own arm and shoulders.
    private static float HandFrom(Body mine)
    {
        var size = mine.Size;
        if (!mine.Read("j_ude_a_l", out var left, out _) || !mine.Read("j_ude_a_r", out var right, out _) || !mine.Read("j_ude_b_l", out var elbow, out _) ||
            !mine.Read("j_te_l", out var wrist, out _)) return (0.29f + KneelForward) * size;
        var arm = (Vector3.Distance(left, elbow) + Vector3.Distance(elbow, wrist)) * size;
        var aside = Vector3.Distance(left, right) * 0.5f * size;
        var level = arm * ArmShare * arm * ArmShare - aside * aside - ShoulderAbove * size * ShoulderAbove * size;
        var from = level > 0 ? MathF.Sqrt(level) : HandLeast * size;
        return (float.IsFinite(from) ? Math.Clamp(from, HandLeast * size, HandMost * size) : 0.29f * size) + KneelForward * size;
    }

    /// What <see cref="DpsLineUp"/> asks each frame: this player's middle on the ground, where it should be, and the two
    /// headings (radians, as atan2(x, z)). <paramref name="theirs"/> is whose genitals it is.
    public static (bool Ok, Vector3 From, Vector3 To, float MyYaw, float WantYaw) Measure(Spot spot, bool anal, bool noShaft, Body mine, Body theirs)
    {
        var from = mine.RootAt;
        var myForward = Vector3.Transform(Vector3.UnitZ, mine.RootTurn);
        var myYaw = MathF.Atan2(myForward.X, myForward.Z);
        var facing = Flat(Vector3.Transform(Vector3.UnitZ, theirs.RootTurn), Vector3.UnitZ);
        var size = mine.Size;
        Vector3 to;
        Vector3 away;
        if (!noShaft && !anal && DpsState.Chain(theirs, out var chain, out _) && chain.Length >= 2 &&
            theirs.Read(chain[0], out var baseModel, out _) && theirs.Read(chain[^1], out var tipModel, out _))
        {
            Vector3 root = theirs.ToWorld(baseModel), tip = theirs.ToWorld(tipModel);
            var along = tip - root;
            var level = new Vector3(along.X, 0f, along.Z);
            // Pointing up or hanging down: out in front of them, the way they face.
            away = level.Length() > 0.35f * along.Length() ? Vector3.Normalize(level) : facing;
            var reach = level.Length();
            to = spot switch
            {
                Spot.Mouth => tip + away * MouthFromTip * size,
                Spot.Breasts => root + away * (reach * 0.4f + ChestOnShaft * size),
                // The middle of the shaft, where the strokes are centred.
                _ => (root + tip) * 0.5f + away * HandFrom(mine),
            };
        }
        else
        {
            if (!theirs.Read("j_kosi", out var hips, out _)) return (false, from, from, myYaw, myYaw);
            away = anal ? -facing : facing;
            to = theirs.ToWorld(hips) + away * (spot == Spot.Mouth ? HipsToLick * size : HandFrom(mine) + FingerInFront * size);
        }
        // On the ground this player stands on: never lifted or sunk.
        to.Y = from.Y;
        var ok = float.IsFinite(to.X + to.Z + myYaw);
        return (ok, from, to, myYaw, MathF.Atan2(-away.X, -away.Z));
    }

    private static Vector3 Flat(Vector3 v, Vector3 otherwise)
    {
        v.Y = 0f;
        return v.LengthSquared() > 1e-6f ? Vector3.Normalize(v) : otherwise;
    }
}
