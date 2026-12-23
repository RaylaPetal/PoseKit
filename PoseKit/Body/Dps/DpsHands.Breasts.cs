using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Dps;

// Where a milking hand goes: the front of the breast on its own skin, as S&G's Grab Tits finds it (GrabTitsFrontVertex,
// GPL-3.0, see THIRD-PARTY-NOTICES.md), not a point guessed from its bone. On a big chest the guess sat on the collarbone,
// and a hand sent there from below broke its wrist.
public sealed unsafe partial class DpsHands
{
    private const double BreastReadEvery = 0.15;

    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> breastSkin = [];
    // The spot in the breast's own bone's space, so it goes with the breast as it's moved, turned and squeezed.
    private readonly Dictionary<(nint Actor, int Side), (Vector3 Local, Vector3 Facing, double When)> breastSpots = new();

    /// The front of one breast on the skin and the way the skin faces there (model space): its middle, the furthest
    /// forward, a little above (the palm over it), read a few times a second and eased. False until the skin is read:
    /// the bone's guess is used meanwhile.
    internal bool BreastSkinSpot(Body body, int side, out Vector3 spot, out Vector3 facing)
    {
        spot = facing = default;
        var index = body.Index(side == 0 ? "j_mune_l" : "j_mune_r");
        if (!body.Read(index, out var bone, out var chestTurn) || Bones.At(body.Pose, index) is var raw && raw == null) return false;
        var grown = Bones.Scale(*Bones.At(body.Pose, index));
        var boneSize = MathF.Max((MathF.Abs(grown.X) + MathF.Abs(grown.Y) + MathF.Abs(grown.Z)) / 3f, 0.05f);
        var key = (body.Actor, side);
        var known = breastSpots.TryGetValue(key, out var kept);
        if (!known || now - kept.When >= BreastReadEvery)
        {
            if (breastSpots.Count > 32) breastSpots.Clear();
            registry.Request(body.Actor);
            if (registry.SkinOf(body.Actor) is { Done: true } cloud && SkinPose.Now(body, cloud, breastSkin) &&
                body.Read("j_mune_l", out var l, out _) && body.Read("j_mune_r", out var r, out _))
            {
                var middle = (l + r) * 0.5f;
                var outward = Bones.SafeNormal(side == 0 ? l - r : r - l, side == 0 ? Vector3.UnitX : -Vector3.UnitX);
                var sum = Vector3.Zero;
                var count = 0;
                foreach (var p in breastSkin)
                    if (p.Kind == ZoneKind.Breasts && Vector3.Dot(p.Model - middle, outward) > 0.01f)
                    {
                        sum += p.Model;
                        count++;
                    }
                if (count >= 10)
                {
                    var centre = sum / count;
                    var best = float.MinValue;
                    var bestAt = centre;
                    var bestFacing = Vector3.UnitZ;
                    foreach (var p in breastSkin)
                    {
                        if (p.Kind != ZoneKind.Breasts || Vector3.Dot(p.Model - middle, outward) <= 0.01f) continue;
                        var d = p.Model - centre;
                        // As far forward as it goes, kept near its middle side to side and up and down.
                        var score = d.Z - 0.6f * MathF.Abs(Vector3.Dot(d, outward)) - 0.6f * MathF.Abs(d.Y - 0.015f);
                        if (score > best)
                        {
                            best = score;
                            bestAt = p.Model;
                            bestFacing = p.Normal;
                        }
                    }
                    var local = Vector3.Transform(bestAt - bone, Quaternion.Inverse(chestTurn)) / boneSize;
                    var way = Vector3.Transform(Bones.SafeNormal(bestFacing, Vector3.UnitZ), Quaternion.Inverse(chestTurn));
                    if (float.IsFinite(local.X + local.Y + local.Z + way.X + way.Y + way.Z))
                    {
                        kept = known ? (Vector3.Lerp(kept.Local, local, 0.3f), Bones.SafeNormal(Vector3.Lerp(kept.Facing, way, 0.3f), way), now) : (local, way, now);
                        known = true;
                    }
                }
            }
            if (known) breastSpots[key] = (kept.Local, kept.Facing, now);
        }
        if (!known) return false;
        spot = bone + Vector3.Transform(kept.Local * boneSize, chestTurn);
        facing = Bones.SafeNormal(Vector3.Transform(kept.Facing, chestTurn), Vector3.UnitZ);
        return true;
    }
}
