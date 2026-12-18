using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Reactions;

/// <summary>
/// A DPS into the anus or the pussy: it opens round the shaft as hand-made shapes of each have it (part of the way round a
/// usual one, all the way round a thick one), its bones moved and grown against the hip bone, eased in as it goes in and
/// out again once it's out. Used two minutes or more, or come in (stage 5, <see cref="BodyReactions.CameIn"/>), it stays
/// open a while after, clenching now and then, then closing slowly. A lick can draw the clit along
/// (<see cref="BodyReactions.ClitNote"/>). The one receiving's own settings decide.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): HoleOpen.cs.</remarks>
public sealed unsafe class HoleOpen : IBodyWriter
{
    private const float GapeAfterUse = 120f;

    /// The hip bone's children where they rest, against it in its own directions as the shapes were made.
    private static readonly (string Bone, Vector3 At)[] Marks =
    [
        ("j_asi_a_l", new(-0.00000f, 0.10529f, -0.08023f)),
        ("j_asi_a_r", new(0.00000f, 0.10530f, 0.08023f)),
        ("iv_koumon", new(0.05280f, 0.12973f, -0.00115f)),
        ("iv_koumon_l", new(0.05280f, 0.12973f, -0.00115f)),
        ("iv_koumon_r", new(0.05280f, 0.12973f, -0.00115f)),
        ("iv_omanko", new(0.03278f, 0.13808f, -0.00016f)),
        ("iv_kuritto", new(-0.00012f, 0.14560f, -0.00000f)),
        ("iv_inshin_l", new(0.02827f, 0.14283f, -0.00639f)),
        ("iv_inshin_r", new(0.02827f, 0.14283f, 0.00639f)),
        ("iv_shiri_l", new(0.06240f, 0.10577f, -0.06624f)),
        ("iv_shiri_r", new(0.06240f, 0.10577f, 0.06623f)),
        ("n_sippo_a", new(0.10068f, 0.05839f, -0.00000f)),
    ];

    /// Each bone moved (in the hip bone's directions) and grown, open all the way (big) and part of the way (small).
    private static readonly (string Bone, Vector3 BigMove, float BigScale, Vector3 SmallMove, float SmallScale)[] AnusShape =
    [
        ("iv_koumon", new(0.06371f, -0.04869f, -0.00862f), 1.0841f, new(0.04855f, -0.03370f, -0.00441f), 0.8243f),
        ("iv_koumon_l", new(0.00324f, 0.02232f, -0.08516f), 1.6704f, new(0.00258f, 0.02029f, -0.06260f), 1.2701f),
        ("iv_koumon_r", new(-0.01780f, 0.01941f, 0.08560f), 1.6704f, new(-0.01342f, 0.01807f, 0.06723f), 1.2701f),
    ];

    private static readonly (string Bone, Vector3 BigMove, float BigScale, Vector3 SmallMove, float SmallScale)[] PussyShape =
    [
        ("iv_omanko", new(0.01235f, -0.02132f, -0.01402f), 1.0000f, new(-0.01225f, -0.02301f, -0.01155f), 1.0000f),
        ("iv_inshin_l", new(0.14895f, -0.07327f, -0.11156f), 5.6318f, new(0.12783f, -0.10646f, -0.09180f), 5.6318f),
        ("iv_inshin_r", new(0.14895f, -0.07327f, 0.11156f), 5.6318f, new(0.12784f, -0.10645f, 0.09180f), 5.6318f),
        ("iv_kuritto", new(-0.01537f, -0.00697f, 0.00258f), 1.2281f, new(-0.00602f, -0.00865f, -0.00109f), 1.2281f),
    ];

    private readonly BodyReactions reactions;
    private readonly Dictionary<nint, (double[,] Turn, float Big)?> fits = [];
    private readonly HashSet<nint> clitPosed = [];

    private readonly HoleFit fit;

    public HoleOpen(BodyReactions reactions, HoleFit fit)
    {
        this.reactions = reactions;
        this.fit = fit;
    }

    public void Write(BodyFrame frame)
    {
        try
        {
            Holes(frame);
        }
        finally
        {
            Clits(frame);
        }
    }

    private void Holes(BodyFrame frame)
    {
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.1f);
        var now = reactions.Now;
        var tests = reactions.Tests;
        var holes = reactions.Holes;
        if (tests.TakeGape() is { } gape)
        {
            if (!holes.TryGetValue(gape, out var t))
            {
                if (holes.Count > 32) holes.Clear();
                holes[gape] = t = new BodyReactions.HoleState();
            }
            t.WasIn = false;
            t.Want = 0f;
            t.Seen = now - 1;
            t.Open = MathF.Max(t.Open, 0.9f);
            t.GapeAt = now;
            t.GapeSize = 0.6f;
            t.GapeClose = 40f + reactions.Random.NextSingle() * 20f;
            t.GapeSeed = reactions.Random.NextSingle() * 6.283f;
        }
        var testing = tests.Active(now);
        if (testing && tests.Fingers) reactions.FingerNote(tests.Actor, Spot.Pussy, 0.03f, HandMath.FingerOpen);
        foreach (var (which, amount) in new[] { (Spot.Pussy, tests.Pussy), (Spot.Anus, tests.Anus) })
        {
            if (!testing || amount <= 0f) continue;
            if (!holes.TryGetValue((tests.Actor, which), out var t)) holes[(tests.Actor, which)] = t = new BodyReactions.HoleState();
            t.Want = amount;
            t.Seen = now;
            t.Girth = 1f;
        }
        if (holes.Count == 0) return;
        List<(nint, Spot)>? gone = null;
        foreach (var (key, h) in holes)
        {
            var settings = reactions.SettingsOf(key.Actor);
            var gapes = key.Which == Spot.Pussy ? settings.PussyGapes : settings.AnusGapes;
            var inUse = now - h.Seen < 0.2;
            var want = inUse ? h.Want : 0f;
            if (inUse)
            {
                if (h.Want > 0.2f)
                {
                    h.Used += dt;
                    h.WasIn = true;
                    h.GapeAt = -1;
                }
            }
            else if (h.WasIn)
            {
                // Just out: used long enough, or come in, it stays open a while.
                h.WasIn = false;
                if ((h.Filled || h.Used >= GapeAfterUse) && gapes)
                {
                    h.GapeAt = now;
                    h.GapeSize = Math.Clamp(0.45f + 0.15f * Math.Clamp((h.Girth - 1f) / 0.8f, 0f, 1f) + (h.Filled && h.Used >= GapeAfterUse ? 0.1f : 0f), 0.4f, 0.75f);
                    h.GapeClose = 40f + reactions.Random.NextSingle() * 20f;
                    h.GapeSeed = reactions.Random.NextSingle() * 6.283f;
                    h.Used = 0f;
                    h.Filled = false;
                }
            }
            var gaping = false;
            if (h.GapeAt >= 0)
            {
                var g = ReactionMath.GapeOpen(h.GapeSize, h.GapeClose, h.GapeSeed, (float)(now - h.GapeAt));
                if (now - h.GapeAt > ReactionMath.GapeFlutter + h.GapeClose || !gapes) h.GapeAt = -1;
                else if (g > want)
                {
                    want = g;
                    gaping = true;
                }
            }
            h.Open += (want - h.Open) * (1 - MathF.Exp(-dt * (want > h.Open ? 10f : gaping ? 9f : 4f)));
            if (!inUse && want <= 0f && h.Open < 0.003f)
            {
                (gone ??= []).Add(key);
                continue;
            }
            var body = frame.BodyOf(key.Actor);
            if (body == null)
            {
                if (!DpsState.Alive(key.Actor)) (gone ??= []).Add(key);
                continue;
            }
            var (on, strength) = key.Which == Spot.Pussy ? (settings.PussyOn, settings.Pussy) : (settings.AnusOn, settings.Anus);
            if (!on || strength <= 0.001f || reactions.FarFromCamera(body)) continue;
            try
            {
                Pose(body, key.Which, ReactionMath.SmoothStep(h.Open) * Math.Clamp(strength, 0f, 2f) * (inUse ? fit.FitOf(key, h.Open) : 1f),
                    Math.Clamp((h.Girth - 1.2f) / 0.8f, 0f, 1f), frame.Number);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[hole] {ex.Message}");
            }
        }
        if (gone != null)
            foreach (var key in gone) holes.Remove(key);
    }

    private void Pose(Body body, Spot which, float amount, float thick, long frameNumber)
    {
        if (amount < 0.002f) return;
        var pose = body.Pose;
        var hip = body.Index("j_kosi");
        if (hip < 0 || hip >= pose->ModelPose.Length) return;
        if (!fits.TryGetValue((nint)pose->Skeleton, out var fitted))
        {
            if (fits.Count > 64) fits.Clear();
            fits[(nint)pose->Skeleton] = fitted = Fit(body, pose, hip);
        }
        if (fitted is not { } shape) return;
        var hipNow = pose->ModelPose[hip];
        var hipTurn = Quaternion.Normalize(Bones.Rotation(hipNow));
        var hipScale = Bones.Scale(hipNow);
        var parents = pose->Skeleton->ParentIndices;
        var count = Math.Min(pose->Skeleton->Bones.Length, pose->ModelPose.Length);
        foreach (var (name, bigMove, bigScale, smallMove, smallScale) in which == Spot.Pussy ? PussyShape : AnusShape)
        {
            var i = body.Index(name);
            var bone = Bones.At(pose, i);
            if (bone == null) continue;
            var s = *bone;
            // The shape: part of the way round a usual one, all the way round a thick one, as much as it's open.
            var move = Vector3.Lerp(smallMove, bigMove, thick) * amount;
            var grow = 1f + (smallScale + (bigScale - smallScale) * thick - 1f) * amount;
            var by = Vector3.Transform(ReactionMath.Map(shape.Turn, move) * shape.Big * hipScale, hipTurn);
            // Licked meanwhile: the clit drawn along with the lick too, on top of its opening.
            if (which == Spot.Pussy && name == "iv_kuritto")
            {
                if (reactions.ClitNudges.TryGetValue(body.Actor, out var nudge) && nudge.Frame == frameNumber) by += nudge.By;
                clitPosed.Add(body.Actor);
            }
            var at = Bones.Translation(s) + by;
            *bone = Bones.Make(at, Bones.Rotation(s), Bones.Scale(s) * grow);
            // What hangs on it: carried and grown with it.
            for (var c = 0; c < count; c++)
            {
                if (c >= parents.Length || parents[c] != i) continue;
                var child = Bones.At(pose, c);
                if (child == null) continue;
                var cs = *child;
                *child = Bones.Make(at + (Bones.Translation(cs) - Bones.Translation(s)) * grow, Bones.Rotation(cs), Bones.Scale(cs) * grow);
            }
        }
    }

    /// Each one being licked: the clit drawn along with the lick, what hangs on it carried along.
    private void Clits(BodyFrame frame)
    {
        var nudges = reactions.ClitNudges;
        if (nudges.Count == 0)
        {
            clitPosed.Clear();
            return;
        }
        List<nint>? stale = null;
        foreach (var (actor, nudge) in nudges)
        {
            // No lick this frame: stopped at once (the pipeline puts the bone back for a frozen pose).
            if (nudge.Frame != frame.Number)
            {
                (stale ??= []).Add(actor);
                continue;
            }
            if (clitPosed.Contains(actor)) continue;
            var body = frame.BodyOf(actor);
            if (body == null || reactions.FarFromCamera(body)) continue;
            try
            {
                var pose = body.Pose;
                var i = body.Index("iv_kuritto");
                var bone = Bones.At(pose, i);
                if (bone == null) continue;
                var parents = pose->Skeleton->ParentIndices;
                var count = Math.Min(pose->Skeleton->Bones.Length, pose->ModelPose.Length);
                *bone = Bones.Make(Bones.Translation(*bone) + nudge.By, Bones.Rotation(*bone), Bones.Scale(*bone));
                for (var c = 0; c < count; c++)
                {
                    if (c >= parents.Length || parents[c] != i) continue;
                    var child = Bones.At(pose, c);
                    if (child == null) continue;
                    *child = Bones.Make(Bones.Translation(*child) + nudge.By, Bones.Rotation(*child), Bones.Scale(*child));
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[clit] {ex.Message}");
            }
        }
        if (stale != null)
            foreach (var actor in stale) nudges.Remove(actor);
        clitPosed.Clear();
    }

    /// The hip bone's directions as the shapes were made, against this skeleton's own (from where its children rest
    /// against it), and how big it is.
    private static (double[,] Turn, float Big)? Fit(Body body, hkaPose* pose, int hip)
    {
        var parents = pose->Skeleton->ParentIndices;
        var reference = pose->Skeleton->ReferencePose;
        var fit = new List<(Vector3 Here, Vector3 There)>();
        foreach (var (name, there) in Marks)
        {
            var i = body.Index(name);
            if (i < 0 || i >= reference.Length || i >= parents.Length || parents[i] != hip) continue;
            fit.Add((Bones.Translation(reference[i]), there));
        }
        return ReactionMath.Fit(fit, out var o, out var big, out _) ? (o, big) : null;
    }
}
