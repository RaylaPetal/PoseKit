using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Climax;

/// <summary>
/// Cum on an eye: a blob or a rope landing on or right by one of someone's eyes shuts that eye only, with a wince as it
/// lands; near it, a squint. It stays shut until it's cleaned off or the zone changes. The game's own blink lids, one
/// side's half of them.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): CumEyes.cs.</remarks>
public sealed unsafe class CumEyes : IBodyWriter
{
    private sealed class Cover
    {
        public readonly float[] Want = new float[2];
        public readonly float[] Shown = new float[2];
        public readonly double[] HitAt = [-10, -10];
        public bool Open;
    }

    private static readonly string[] EyeBones = ["j_f_eye_l", "j_f_eye_r"];

    private static readonly FaceDelta[][] BlinkSide =
    [
        Array.FindAll(FacePoses.Blink, d => d.Bone.EndsWith("_l", StringComparison.Ordinal)),
        Array.FindAll(FacePoses.Blink, d => d.Bone.EndsWith("_r", StringComparison.Ordinal)),
    ];

    private readonly Configuration config;
    private readonly BodyReactions reactions;
    private readonly FaceBones faces;
    private readonly Dictionary<nint, Cover> covers = [];
    private readonly float[] amount = new float[2];

    public CumEyes(Configuration config, BodyReactions reactions, FaceBones faces, CumStage stage)
    {
        this.config = config;
        this.reactions = reactions;
        this.faces = faces;
        stage.Landed += Hit;
    }

    /// Something of the cum landed on someone's skin here: an eye there shut, or squinting.
    private void Hit(nint actor, Vector3 at)
    {
        if (!config.CumEyesClose || actor == 0 || BodyRegistry.DrawnLalafell(actor)) return;
        if (Body.ForReading(actor) is not { } body || FaceBones.Find(body) is var pose && pose == null) return;
        var size = MathF.Max(body.Size, 0.3f);
        var now = reactions.Now;
        for (var side = 0; side < 2; side++)
        {
            var index = FaceBones.Bone(pose, EyeBones[side]);
            if (index < 0 || index >= pose->ModelPose.Length) continue;
            var eye = body.ToWorld(Bones.Translation(faces.Peek(actor, index, pose->ModelPose[index])));
            var far = Vector3.Distance(eye, at) / size;
            // Right on it: shut. A little off: a squint, less the further; past 3.5 cm nothing.
            var shut = far < 0.016f ? 1f : far < 0.035f ? 0.75f * (1f - (far - 0.016f) / 0.019f) + 0.25f : 0f;
            if (shut <= 0f) continue;
            if (!covers.TryGetValue(actor, out var c))
            {
                if (covers.Count > 32) return;
                covers[actor] = c = new Cover();
            }
            c.Want[side] = MathF.Max(c.Want[side], shut);
            c.HitAt[side] = now;
            c.Open = false;
        }
    }

    /// Everyone's covered eyes open again (cleaned up, a new zone), or just this one's.
    public void Clear(nint only = 0)
    {
        if (only == 0)
            foreach (var c in covers.Values) c.Open = true;
        else if (covers.TryGetValue(only, out var mine)) mine.Open = true;
    }

    /// Framework thread, every frame: the bodies whose eyes are covered asked for.
    public void Tick(BodyPipeline pipeline)
    {
        foreach (var actor in covers.Keys) pipeline.Want(actor);
    }

    public void Write(BodyFrame frame)
    {
        if (covers.Count == 0) return;
        var now = reactions.Now;
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.05f);
        List<nint>? gone = null;
        foreach (var (actor, c) in covers)
        {
            if (!DpsState.Alive(actor))
            {
                (gone ??= []).Add(actor);
                continue;
            }
            var open = c.Open || !config.CumEyesClose;
            var any = false;
            for (var side = 0; side < 2; side++)
            {
                if (open) c.Want[side] = 0f;
                var want = c.Want[side];
                // The wince: squeezed shut a moment as it lands, whatever it settles to.
                var since = now - c.HitAt[side];
                if (!open && since < 0.45) want = MathF.Max(want, since < 0.08 ? 1f : 1f - (float)((since - 0.08) / 0.37) * (1f - want));
                var tau = want > c.Shown[side] ? 0.04f : 0.6f;
                c.Shown[side] += (want - c.Shown[side]) * (1f - MathF.Exp(-dt / tau));
                amount[side] = c.Shown[side];
                any |= c.Shown[side] > 0.002f || want > 0f;
            }
            if (!any)
            {
                (gone ??= []).Add(actor);
                continue;
            }
            if (frame.BodyOf(actor) is { } body && !reactions.FarFromCamera(body)) Shut(body, frame.Number);
        }
        if (gone != null)
            foreach (var actor in gone) covers.Remove(actor);
    }

    /// One face's lids, each side by its own amount, blended toward the blink on top of what the game and the faces have
    /// them doing; the bones hung on them moved along.
    private void Shut(Body body, long frameNumber)
    {
        var pose = faces.Begin(body, frameNumber);
        if (pose == null || pose->Skeleton == null) return;
        var count = Math.Min(Math.Min(pose->Skeleton->Bones.Length, pose->ModelPose.Length), pose->Skeleton->ReferencePose.Length);
        if (count <= 0 || count > 1024) return;
        var parents = pose->Skeleton->ParentIndices;
        if (parents.Length < count) return;
        var names = faces.Names(body);
        var game = new hkQsTransformf[count];
        var local = new (Vector3 At, Quaternion Turn, Vector3 Size)[count];
        for (var i = 0; i < count; i++) game[i] = pose->ModelPose[i];
        for (var i = 0; i < count; i++)
        {
            int p = parents[i];
            local[i] = p >= 0 && p < i ? Faces.Relative(game[p], game[i]) : (Bones.Translation(game[i]), Bones.Rotation(game[i]), Bones.Scale(game[i]));
        }
        var touched = new bool[count];
        for (var side = 0; side < 2; side++)
        {
            var weight = Math.Clamp(amount[side], 0f, 1f);
            if (weight <= 0.002f) continue;
            foreach (var d in BlinkSide[side])
            {
                if (!names.TryGetValue(d.Bone, out var i) || i >= count || parents[i] < 0 || parents[i] >= i) continue;
                var rest = pose->Skeleton->ReferencePose[i];
                local[i] = (Vector3.Lerp(local[i].At, Bones.Translation(rest) + d.Move, weight),
                    Quaternion.Slerp(local[i].Turn, Quaternion.Normalize(Bones.Rotation(rest) * d.Turn), weight),
                    Vector3.Lerp(local[i].Size, Bones.Scale(rest) * d.Size, weight));
                touched[i] = true;
            }
        }
        // Back to the body's space: only the lids and what hangs on them written.
        var result = new hkQsTransformf[count];
        var moved = new bool[count];
        for (var i = 0; i < count; i++)
        {
            int p = parents[i];
            moved[i] = touched[i] || (p >= 0 && p < i && moved[p]);
            result[i] = moved[i] && p >= 0 && p < i ? Faces.Compose(result[p], local[i]) : game[i];
        }
        for (var i = 0; i < count; i++)
            if (moved[i]) faces.Write(body, pose, i, result[i]);
    }
}
