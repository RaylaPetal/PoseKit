using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>Where two mouths meet, shared out by height (S&amp;G's KissShared).</summary>
public struct KissShared
{
    /// How far across from the kisser's mouth to the other's; how far up from the lower mouth to the higher (world heights).
    public float Fx, Fy, Low, High, Slope;
    /// 1: the kisser is the shorter; 2: the other is.
    public int Tiptoe;
    public bool TheirLegs;
}

// Mouth to mouth, shared out by height: where the two mouths meet is looked for (a handful of heights between them as
// they stand, a little nearer one or the other) and the one that's the least strain on the two bodies together taken. The
// shorter may go up on tiptoes, the taller down on bent knees, or kneeling when a long way taller. Worked out once for
// where the two stand; side on, on each body's own lengths. S&G's KissShare (Kiss.cs, GPL-3.0, see THIRD-PARTY-NOTICES.md).
public sealed unsafe partial class KissLean
{
    private readonly Dictionary<nint, (nint Target, Vector3 Mine, Vector3 Theirs, long Frame, bool Legs, bool Ok, KissShared Found, long Made)> shares = [];

    private bool SideOf(Body body, out KissSide b, out float size, out bool upright)
    {
        b = default;
        size = 0f;
        upright = false;
        var count = CountOf(body);
        if (count <= 0 || count > 4096) return false;
        int hara = body.Index("n_hara"), back1 = body.Index("j_sebo_b"), back2 = body.Index("j_sebo_c"), neck = body.Index("j_kubi"),
            head = body.Index("j_kao"), thigh = body.Index("j_asi_a_l"), knee = body.Index("j_asi_b_l"), ankle = body.Index("j_asi_d_l");
        ReadOnlySpan<int> joints = [hara, back1, back2, neck, head, thigh, knee, ankle];
        foreach (var index in joints)
            if (index < 0 || index >= count) return false;
        var unit = BodyCrouch.Unit(body);
        if (unit <= 0f || !Bones.ReferenceModelTurn(body.Pose, head, out var restHead)) return false;
        var lips = LipsOf(body, head, restHead, unit);
        b = new KissSide { Hara = Flat(body, unit, hara), Hip = Flat(body, unit, thigh), Knee = Flat(body, unit, knee), Ankle = Flat(body, unit, ankle) };
        b.S0 = Flat(body, unit, back1) - b.Hara;
        b.S1 = Flat(body, unit, back2) - Flat(body, unit, back1);
        b.S2 = Flat(body, unit, neck) - Flat(body, unit, back2);
        b.S3 = Flat(body, unit, head) - Flat(body, unit, neck);
        b.S4 = new Vector2(lips.Z, lips.Y) / unit;
        b.Thigh = Vector2.Distance(b.Hip, b.Knee);
        b.Shin = Vector2.Distance(b.Knee, b.Ankle);
        b.Aside = MathF.Abs(Bones.Translation(Bones.ReferenceModel(body.Pose, thigh)).X) / unit;
        if (b.Thigh < 0.05f || b.Shin < 0.05f || !float.IsFinite(b.Thigh) || !float.IsFinite(b.Shin)) return false;
        size = unit * body.RootScale.Y;
        // On their feet: the hips about as high as they are at rest. Sat down or lying isn't something to share out by height.
        var rest = Bones.Translation(Bones.ReferenceModel(body.Pose, hara)).Y;
        upright = rest > 0.05f && body.Read(hara, out var hips, out _) && hips.Y > 0.85f * rest;
        return size > 0.05f && float.IsFinite(size);
    }

    private bool LegsFree(Body body) => crouch.LevelOf(body.Actor) <= 0.001f && !BodyCrouch.Seated(body.Actor);

    /// <summary>The meeting of the two mouths (world), kept while the two stand where they stood: mouths move as they lean
    /// in, where they stand doesn't. False when one of them isn't standing: the plain kiss then.</summary>
    /// <param name="legs">The kisser's legs may take part.</param>
    /// <param name="theirLegs">The other's may.</param>
    public bool Share(Body kisser, Body target, Vector3 mine, Vector3 theirs, bool legs, bool theirLegs, out KissShared found)
    {
        found = default;
        if (shares.Count > 64) shares.Clear();
        legs = legs && LegsFree(kisser);
        theirLegs = theirLegs && LegsFree(target);
        if (shares.TryGetValue(kisser.Actor, out var had) && had.Target == target.Actor && had.Legs == legs && had.Frame >= frame - 30 &&
            (!had.Ok || had.Found.TheirLegs == theirLegs) &&
            // One of them on the move: not worked out all over again every frame, a few times a second at most.
            ((Vector3.Distance(kisser.RootAt, had.Mine) < 0.05f && Vector3.Distance(target.RootAt, had.Theirs) < 0.05f) || frame - had.Made < 20))
        {
            shares[kisser.Actor] = had with { Frame = frame };
            found = had.Found;
            return had.Ok;
        }
        var ok = ShareFind(kisser, target, mine, theirs, legs, theirLegs, out found);
        shares[kisser.Actor] = (target.Actor, kisser.RootAt, target.RootAt, frame, legs, ok, found, frame);
        return ok;
    }

    private bool ShareFind(Body kisser, Body target, Vector3 mine, Vector3 theirs, bool legs, bool theirLegs, out KissShared found)
    {
        found = default;
        if (!SideOf(kisser, out var a, out var sizeA, out var uprightA) || !SideOf(target, out var b, out var sizeB, out var uprightB)) return false;
        if (!uprightA || !uprightB) return false;
        Vector3 mineAt = kisser.RootAt, theirsAt = target.RootAt;
        // Side on: the kisser at 0 looking along +x; the other stands facing, their mouth as far off as the two mouths are now.
        Vector2 lipsA = a.Hara + a.S0 + a.S1 + a.S2 + a.S3 + a.S4, lipsB = b.Hara + b.S0 + b.S1 + b.S2 + b.S3 + b.S4;
        var gap = MathF.Max(new Vector2(theirs.X - mine.X, theirs.Z - mine.Z).Length(), 0.02f);
        float mouthA = lipsA.X * sizeA, mouthB = mouthA + gap, standB = mouthB + lipsB.X * sizeB, floorB = theirsAt.Y - mineAt.Y;
        float highA = lipsA.Y * sizeA, highB = floorB + lipsB.Y * sizeB;
        float low = MathF.Min(highA, highB), high = MathF.Max(highA, highB);
        bool tallerA = highA > highB + 0.03f, tallerB = highB > highA + 0.03f;
        var slope = Math.Clamp(0.8f * MathF.Atan2(highA - highB, gap), -32f * Deg, 32f * Deg);
        Vector2 faceA = new(-MathF.Cos(slope), MathF.Sin(slope)), faceB = new(-MathF.Cos(slope), -MathF.Sin(slope));
        var least = float.MaxValue;
        for (var y = 0; y <= 6; y++)
            for (var x = 0; x < 3; x++)
            {
                float fy = high - low < 0.01f ? 0f : y / 6f, fx = 0.3f + 0.2f * x;
                var meet = new Vector2(mouthA + fx * gap, low + fy * (high - low));
                Vector2 forA = meet / sizeA, forB = new Vector2(standB - meet.X, meet.Y - floorB) / sizeB;
                var legsA = KissSolve.SideSolve(a, forA, faceA, MathF.Min(forA.X - 0.02f, 0.6f), 0f, tallerB, legs);
                var legsB = KissSolve.SideSolve(b, forB, faceB, MathF.Min(forB.X - 0.02f, 0.6f), 0f, tallerA, theirLegs);
                var cost = legsA.Cost + legsB.Cost;
                if (cost >= least) continue;
                least = cost;
                found = new KissShared { Fx = fx, Fy = fy, Low = mineAt.Y + low, High = mineAt.Y + high, Slope = slope, Tiptoe = tallerB ? 1 : tallerA ? 2 : 0, TheirLegs = theirLegs };
                if (high - low < 0.01f && x == 2) y = 7;
            }
        return least < float.MaxValue;
    }
}
