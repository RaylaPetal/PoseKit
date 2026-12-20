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
    /// From the tip of a shaft to this player's middle: a hand's (the chest is then about a bent arm from the grip, and
    /// never nearer than <see cref="HandNearest"/>), a mouth's, and for a pussy or an anus from the hips.
    private const float HandFromGrip = 0.42f, HandNearest = 0.16f, MouthFromTip = 0.22f, HipsToFinger = 0.46f, HipsToLick = 0.44f, ChestOnShaft = 0.12f;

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
                _ => tip + away * MathF.Max(HandNearest, HandFromGrip - reach * 0.5f) * size,
            };
        }
        else
        {
            if (!theirs.Read("j_kosi", out var hips, out _)) return (false, from, from, myYaw, myYaw);
            away = anal ? -facing : facing;
            to = theirs.ToWorld(hips) + away * (spot == Spot.Mouth ? HipsToLick : HipsToFinger) * size;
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
