using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace PoseKit.Body;

/// <summary>The spots a DPS goes to (S&amp;G's DPS spot numbers, which travel in sync lines).</summary>
public enum Spot
{
    Pussy = 0,
    Anus = 1,
    Mouth = 2,
    LeftHand = 3,
    RightHand = 4,
    Breasts = 5,
}

/// <summary>One spot on a body: where it is and which way in, against the bone it's on (S&amp;G's DpsHole).</summary>
public sealed class DpsHole
{
    public Vector3 At;
    public Vector3 Way;
    public float InOut;
    public float Tilt, Turn;
    public Vector3 StartBy;
    public float MidAlong = 0.5f;
    public Vector3 Mid;
    public Vector3 Inside;

    public DpsHole Clone() => (DpsHole)MemberwiseClone();

    /// S&amp;G's sixteen numbers, in its order: At, Way, InOut, Tilt, Turn, Inside, MidAlong, Mid; then StartBy (its "dps2").
    public float[] ToNumbers() =>
    [
        At.X, At.Y, At.Z, Way.X, Way.Y, Way.Z, InOut, Tilt, Turn, Inside.X, Inside.Y, Inside.Z, MidAlong, Mid.X, Mid.Y, Mid.Z,
        StartBy.X, StartBy.Y, StartBy.Z,
    ];

    /// A spot from a partner's numbers, each clamped to S&amp;G's ranges; null when they're out of range.
    public static DpsHole? FromNumbers(IReadOnlyList<float> n)
    {
        if (n.Count < 16) return null;
        foreach (var v in n)
            if (!float.IsFinite(v)) return null;
        var at = new Vector3(n[0], n[1], n[2]);
        var way = new Vector3(n[3], n[4], n[5]);
        if (at.Length() > 1.5f || way.LengthSquared() < 0.25f || way.LengthSquared() > 4f) return null;
        var hole = new DpsHole
        {
            At = at,
            Way = Vector3.Normalize(way),
            InOut = Math.Clamp(n[6], -0.1f, 0.1f),
            Tilt = Math.Clamp(n[7], -60f, 60f),
            Turn = Math.Clamp(n[8], -60f, 60f),
            Inside = Vector3.Clamp(new Vector3(n[9], n[10], n[11]), new Vector3(-0.3f), new Vector3(0.3f)),
            MidAlong = Math.Clamp(n[12], 0.05f, 0.95f),
            Mid = Vector3.Clamp(new Vector3(n[13], n[14], n[15]), new Vector3(-0.3f), new Vector3(0.3f)),
        };
        if (n.Count >= 19) hole.StartBy = Vector3.Clamp(new Vector3(n[16], n[17], n[18]), new Vector3(-0.1f), new Vector3(0.1f));
        return hole;
    }

    public bool SameAs(DpsHole other)
    {
        var a = ToNumbers();
        var b = other.ToNumbers();
        for (var i = 0; i < a.Length; i++)
            if (MathF.Abs(a[i] - b[i]) > 1e-5f) return false;
        return true;
    }

    public string Encode() => string.Join(",", Array.ConvertAll(ToNumbers(), v => v.ToString("0.#####", CultureInfo.InvariantCulture)));

    public static DpsHole? Decode(string text)
    {
        var parts = text.Split(',');
        if (parts.Length is not (16 or 19)) return null;
        var n = new float[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return null;
        return FromNumbers(n);
    }
}

/// <summary>
/// Where each spot is on a body as it's posed now (S&amp;G's DpsDefault and DpsHoleWorld): its entry, the way in, a middle
/// point and an inside point the shaft goes by. Spots come with S&amp;G's defaults; a partner's own come from their profile.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static unsafe class BodySpots
{
    /// The breasts' cleavage spot (TitsData.SpotAt/SpotWay), the middle point almost at the inside one: the shaft only
    /// bunches up 30 cm and more up the cleavage, never reached, so the tip goes on out the top.
    public static readonly Vector3 TitsSpotAt = new(-0.09155f, 0.05973f, -0.00091f), TitsSpotWay = new(0.94911f, -0.30453f, 0.08038f);

    public static readonly DpsHole TitsSpot = new() { At = TitsSpotAt, Way = TitsSpotWay, MidAlong = 0.95f };
    private static readonly DpsHole HandSpot = new();

    /// Each character's breasts' cleavage as read from their skin (against j_sebo_c), when a titjob has read it.
    public static readonly ConcurrentDictionary<nint, Vector3> CleavageFromSkin = new();

    /// How much deeper in between them the shaft sits, as their owner set it (m; less: out in front), while a titjob runs.
    public static readonly ConcurrentDictionary<nint, float> CleavageSunk = new();

    /// The mouth's middle opened wide round the shaft (model space), from the mouth posing (Reactions/MouthFace); null when
    /// the face hasn't the bones for it. Read-only, so markers can use it outside the pipeline.
    public static Func<Body, Vector3?>? MouthMiddle;

    public static bool IsHand(Spot spot) => spot is Spot.LeftHand or Spot.RightHand;

    /// A spot as it comes (set up on one body: near enough on most).
    private static readonly Vector3 MouthAsItComes = Default(Spot.Mouth).At;

    public static DpsHole Default(Spot which) => which switch
    {
        Spot.Pussy => new DpsHole
        {
            At = new(0.18637f, -0.0107f, 0.00021f), Way = new(-0.99694f, 0.03958f, -0.06738f), StartBy = new(0f, 0f, -0.025f), MidAlong = 0.13f,
            Mid = new(0f, 0f, -0.006f),
        },
        Spot.Anus => new DpsHole
        {
            At = new(0.1739f, 0.04225f, -0.00756f), Way = new(-0.63795f, -0.18798f, -0.74678f), StartBy = new(0.007f, 0f, -0.005f), MidAlong = 0.13f,
            Mid = new(0f, 0f, 0.012f),
        },
        Spot.Mouth => new DpsHole
        {
            At = new(0.06193f, 0.01775f, 0.00254f), Way = new(-0.13414f, -0.97653f, -0.16851f), StartBy = new(0f, -0.014f, 0f),
            Inside = new(0.008f, 0.164f, 0.060f), MidAlong = 0.05f, Mid = new(0f, 0.023f, -0.052f),
        },
        Spot.Breasts => TitsSpot.Clone(),
        _ => HandSpot.Clone(),
    };

    public static string BoneOf(Spot which) => which == Spot.Mouth ? "j_kao" : which == Spot.Breasts ? "j_sebo_c" : "j_kosi";

    /// The bone inside the body the way in heads for: the mid spine (as the animations' rigs have the shaft's end follow),
    /// the neck for the mouth, none for the breasts (straight up the cleavage).
    public static string InsideOf(Spot which) => which == Spot.Mouth ? "j_kubi" : which == Spot.Breasts ? "" : "j_sebo_b";

    private static Vector3 InsideAt(Spot which) => which == Spot.Mouth ? Vector3.Zero : new Vector3(0f, -0.035f, 0.04f);

    /// A spot on a body as posed now (world): its entry, the way in, the point between and the inside point.
    public static bool World(Body body, Spot which, DpsHole hole, out Vector3 at, out Vector3 way, out Vector3 midAt, out Vector3 insideAt)
    {
        at = way = midAt = insideAt = default;
        var anchor = body.Index(BoneOf(which));
        if (!body.Read(anchor, out var boneAt, out var boneTurn)) return false;
        const float deg = MathF.PI / 180;
        var spot = boneAt + Vector3.Transform(hole.At, boneTurn);
        if (which == Spot.Breasts)
        {
            if (CleavageFromSkin.TryGetValue(body.Actor, out var fromSkin)) spot = boneAt + Vector3.Transform(fromSkin, boneTurn);
            else if (Cleavage(body, boneTurn, out var cleavage, out _)) spot = cleavage;
            // Deeper in between them, or further out, as its owner set it: along the chest's own front.
            if (CleavageSunk.TryGetValue(body.Actor, out var sunk) && sunk != 0f)
            {
                var up = Bones.SafeNormal(Vector3.Transform(hole.Way, boneTurn), Vector3.UnitY);
                var front = spot - boneAt;
                front -= up * Vector3.Dot(front, up);
                if (front.LengthSquared() > 1e-6f) spot -= Vector3.Normalize(front) * sunk;
            }
        }
        // The mouth: the middle of it as it opens round the shaft, found from its lips wherever they are on this face.
        // Not when its owner clicked where it is: on a face whose lips are found wrong, that click was the only way to put
        // it right, and it was thrown away here.
        if (which == Spot.Mouth && Vector3.DistanceSquared(hole.At, MouthAsItComes) < 1e-10f && MouthMiddle?.Invoke(body) is { } middle &&
            Vector3.Distance(middle, boneAt) < 0.3f)
            spot = middle;
        var modelWay = Bones.SafeNormal(Vector3.Transform(hole.Way, boneTurn), Vector3.UnitZ);
        // Everything set "left / up / forward" is in the body's own directions there: turned as its bones are turned from
        // how they rest (lying down, bent over, "up" is still toward the head).
        var lean = Bones.ReferenceModelTurn(body.Pose, anchor, out var anchorRest) ? Quaternion.Normalize(boneTurn * Quaternion.Inverse(anchorRest)) : Quaternion.Identity;
        if (!float.IsFinite(lean.W)) lean = Quaternion.Identity;
        if (hole.StartBy.LengthSquared() > 1e-10f) spot += Vector3.Transform(hole.StartBy, lean);
        var insideBone = InsideOf(which).Length > 0 ? body.Index(InsideOf(which)) : -1;
        var hasInside = body.Read(insideBone, out var inside, out var insideTurn);
        if (hasInside)
        {
            var insideLean = Bones.ReferenceModelTurn(body.Pose, insideBone, out var insideRest)
                ? Quaternion.Normalize(insideTurn * Quaternion.Inverse(insideRest)) : lean;
            if (!float.IsFinite(insideLean.W)) insideLean = lean;
            inside += Vector3.Transform(InsideAt(which) + hole.Inside, insideLean);
            if (Vector3.Distance(inside, spot) > 0.03f) modelWay = Bones.SafeNormal(inside - spot, modelWay);
        }
        var tipped = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -hole.Tilt * deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, hole.Turn * deg);
        modelWay = Bones.SafeNormal(Vector3.Transform(Vector3.Transform(Vector3.Transform(modelWay, Quaternion.Inverse(lean)), tipped), lean), modelWay);
        var model = spot + modelWay * (hole.InOut / body.Size);
        at = body.ToWorld(model);
        var deep = hasInside ? MathF.Max(Vector3.Distance(inside, spot), 0.03f) : which == Spot.Breasts ? 0.35f : 0.12f;
        var modelInside = model + modelWay * deep;
        var modelMid = Vector3.Lerp(model, modelInside, Math.Clamp(hole.MidAlong, 0.05f, 0.95f)) + Vector3.Transform(hole.Mid, lean);
        insideAt = body.ToWorld(modelInside);
        midAt = body.ToWorld(modelMid);
        way = Bones.SafeNormal(body.DirToWorld(modelWay), Vector3.UnitZ);
        return float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z);
    }

    // Each breast's front from its bone, in the bone's own axes, and its length at scale 1 (as the pose's body has it).
    private static readonly Vector3 FrontL = new(0.991f, 0.055f, -0.121f), FrontR = new(0.991f, 0.055f, 0.121f);
    private const float BreastLength = 0.1193f;

    /// The middle of each breast as it is now (model) and how far a breast reaches from its bone (S&amp;G's TitsBreasts).
    /// The way a breast faces in its own bone's space (0 the left).
    public static Vector3 BreastFront(int breast) => breast == 0 ? FrontL : FrontR;

    public static bool Breasts(Body body, out Vector3 left, out Vector3 right, out float size)
    {
        left = right = default;
        size = 0f;
        int l = body.Index("j_mune_l"), r = body.Index("j_mune_r"), back = body.Index("j_sebo_b");
        if (!body.Read(l, out var lAt, out var lTurn) || !body.Read(r, out var rAt, out var rTurn)) return false;
        static float Mean(Vector3 s) => (MathF.Abs(s.X) + MathF.Abs(s.Y) + MathF.Abs(s.Z)) / 3f;
        var pose = body.Pose;
        var against = back >= 0 && Mean(Bones.Scale(pose->ModelPose[back])) > 0.05f ? Mean(Bones.Scale(pose->ModelPose[back])) : 1f;
        var grow = Math.Clamp((Mean(Bones.Scale(pose->ModelPose[l])) + Mean(Bones.Scale(pose->ModelPose[r]))) * 0.5f / against, 0.5f, 3f);
        size = BreastLength * grow;
        left = lAt + Vector3.Transform(FrontL, lTurn) * (size * 0.5f);
        right = rAt + Vector3.Transform(FrontR, rTurn) * (size * 0.5f);
        return float.IsFinite(left.X + left.Y + left.Z + right.X + right.Y + right.Z);
    }

    /// The cleavage's bottom (model): between the breasts' middles, down the breastbone by half a breast.
    public static bool Cleavage(Body body, Quaternion chestTurn, out Vector3 at, out Vector3 way)
    {
        at = default;
        way = Bones.SafeNormal(Vector3.Transform(TitsSpotWay, chestTurn), Vector3.UnitY);
        if (!Breasts(body, out var left, out var right, out var size)) return false;
        at = (left + right) * 0.5f - way * (size * 0.45f);
        return float.IsFinite(at.X + at.Y + at.Z);
    }
}
