using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>Where a hug's two hands go on the hugged one's skin (pure).</summary>
/// <remarks>Adapted from Slappy &amp; Grabby's Hug.cs (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static class HugMath
{
    /// Metres between the two, at size 1.
    public const float Within = 1.1f;

    /// Close enough to hug: flat distance within <see cref="Within"/> (more for big characters), and about level.
    public static bool Near(Vector3 a, float sizeA, Vector3 b, float sizeB)
    {
        var flat = new Vector2(a.X - b.X, a.Z - b.Z).Length();
        return flat <= Within * MathF.Max(1f, (sizeA + sizeB) / 2) && MathF.Abs(a.Y - b.Y) < 1.5f;
    }

    /// The hugger in the hugged one's own frame (X their left, Z ahead), flat: which way they are, and which way the
    /// hugger's left is.
    public static void Frame(Vector3 toMe, Vector3 myLeft, out Vector2 toMeFlat, out Vector2 leftFlat)
    {
        toMeFlat = new Vector2(toMe.X, toMe.Z);
        if (toMeFlat.LengthSquared() < 1e-4f) toMeFlat = new Vector2(0, 1);
        toMeFlat = Vector2.Normalize(toMeFlat);
        leftFlat = new Vector2(myLeft.X, myLeft.Z);
        leftFlat = leftFlat.LengthSquared() > 1e-6f ? Vector2.Normalize(leftFlat) : new Vector2(1, 0);
    }

    /// From behind: round the waist.
    public static bool Behind(Vector2 toMeFlat) => toMeFlat.Y < -0.35f;

    /// Round the waist rather than the upper back: from behind, or when they're much the taller.
    public static bool Waist(bool behind, float theirNeck, float myNeck, float theirFloor) =>
        behind || theirNeck > myNeck + 0.15f * MathF.Max(theirNeck - theirFloor, 0.5f);

    /// <summary>
    /// The two skin points (rest pose): on the far side of them from the hugger, either side of their middle, round the
    /// height asked; loosened step by step when none fits. Index 0 is the left hand's.
    /// </summary>
    /// <param name="point">Each skin point at rest, the way it faces, and what it is: 0 torso, 1 other skin, 2 not skin to hug.</param>
    public static bool Pick(int count, Func<int, (Vector3 At, Vector3 Normal, int Tier)> point, Vector2 toMeFlat, Vector2 leftFlat, float h, Span<int> picked)
    {
        var far = -toMeFlat;
        picked[0] = picked[1] = -1;
        for (var pass = 0; pass < 3 && (picked[0] < 0 || picked[1] < 0); pass++)
        {
            var most = pass < 2 ? 0 : 1;
            var facingMost = pass == 0 ? 0.3f : -0.2f;
            for (var band = 0.04f; band <= 0.2f && (picked[0] < 0 || picked[1] < 0); band += 0.04f)
            {
                var widest = 0f;
                for (var i = 0; i < count; i++)
                {
                    var v = point(i);
                    if (v.Tier > most || MathF.Abs(v.At.Y - h) > band) continue;
                    widest = MathF.Max(widest, MathF.Abs(Vector2.Dot(new Vector2(v.At.X, v.At.Z), leftFlat)));
                }
                if (widest <= 0.01f) continue;
                var aside = widest * 0.45f;
                for (var s = 0; s < 2; s++)
                {
                    var way = s == 0 ? leftFlat : -leftFlat;
                    var best = float.MinValue;
                    picked[s] = -1;
                    for (var i = 0; i < count; i++)
                    {
                        var v = point(i);
                        if (v.Tier > most || MathF.Abs(v.At.Y - h) > band) continue;
                        var normal = new Vector2(v.Normal.X, v.Normal.Z);
                        if (pass == 0 && (normal.LengthSquared() < 1e-4f || Vector2.Dot(Vector2.Normalize(normal), far) < facingMost)) continue;
                        var flat = new Vector2(v.At.X, v.At.Z);
                        var side = Vector2.Dot(flat, way);
                        if (side < 0.005f) continue;
                        var score = Vector2.Dot(flat, far) - 2f * MathF.Abs(side - aside) - MathF.Abs(v.At.Y - h);
                        if (score > best)
                        {
                            best = score;
                            picked[s] = i;
                        }
                    }
                }
            }
        }
        return picked[0] >= 0 && picked[1] >= 0;
    }
}
