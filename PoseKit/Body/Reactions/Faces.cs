using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Reactions;

/// <summary>
/// Reactive faces in a DPS: the one taking it and the one giving each wear a face that goes with it, calm to begin with,
/// more strained the more it goes on (each impact adds to it, quiet lets it settle); an impact's own reaction on top (a
/// wince, a moan, a gasp at a hard one); now and then a smile; blinks. Over: a smirk, fading. The poses are the game's own
/// face animations' (FacePoses), put on each face as a change from its own rest pose, so any race and face. Everyone in a
/// DPS on this screen, by their own setting; a face with the shaft in its mouth is left to the mouth.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Faces.cs. Its kiss hide is left out
/// (kissing isn't part of PoseKit).</remarks>
public sealed unsafe class Faces : IBodyWriter
{
    private sealed class Mood
    {
        public float Arousal, Show, Strength = 1f;
        public bool Giver, Mouth, In, GiveNow, TakeNow, MouthNow;
        public FaceDelta[]? Flash;
        public float FlashPeak;
        public double FlashAt, FlashHold, FlashFade;
        public FaceDelta[]? Prev;
        public float PrevWeight;
        public double PrevAt;
        public float ArousalShown = 0.15f;
        public double NextIdle, NextBlink, BlinkAt = -10, LastImpact = -10, EndedAt = -10;
    }

    /// Left as the animation has them: the eyes' look and the iris, the head and jaw roots.
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal)
    {
        "j_kao", "j_ago", "j_f_face", "j_f_eye_l", "j_f_eye_r", "j_f_irisprm_l", "j_f_irisprm_r", "j_f_noanim_ago", "j_f_noanim_eyesize_l",
        "j_f_noanim_eyesize_r",
    };

    private readonly BodyReactions reactions;
    private readonly FaceBones faces;
    private readonly Dictionary<nint, Mood> moods = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<(nint Actor, float Speed)> impacts = new();
    // Fed from the framework thread too (the climax sequence).
    private readonly System.Collections.Concurrent.ConcurrentQueue<(nint Actor, float Arousal, int Show)> drives = new();
    private readonly Dictionary<nint, bool[]> keptOf = [];
    private readonly Random random = new();

    public Faces(BodyReactions reactions, FaceBones faces)
    {
        this.reactions = reactions;
        this.faces = faces;
        reactions.FaceImpact += (actor, speed) =>
        {
            if (impacts.Count < 64) impacts.Enqueue((actor, speed));
        };
        reactions.FaceDriven += (actor, arousal, show) =>
        {
            if (drives.Count < 64) drives.Enqueue((actor, arousal, show));
        };
    }

    /// For the Debug panel: who wears a face now and how far gone.
    public IEnumerable<(nint Actor, float Arousal, bool Giver)> Now()
    {
        foreach (var (actor, m) in moods) yield return (actor, m.ArousalShown, m.Giver);
    }

    public void Write(BodyFrame frame)
    {
        var now = reactions.Now;
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.05f);
        foreach (var m in moods.Values) m.In = m.GiveNow = m.TakeNow = m.MouthNow = false;
        foreach (var link in reactions.Dps.Links)
        {
            // A hand's owner wears no face for it.
            if (!BodySpots.IsHand(link.Spot)) Join(link.Receiver, false, link.Spot == Spot.Mouth, now);
            Join(link.Giver, true, false, now);
        }
        var tests = reactions.Tests;
        var testPose = tests.Active(now) && tests.FacePose >= 0 && tests.FacePose < FacePoses.All.Length ? FacePoses.All[tests.FacePose].Pose : null;
        if (testPose != null) Join(tests.Actor, false, false, now);
        // Taking it, from anyone, wins over giving it.
        foreach (var m in moods.Values)
            if (m.In)
            {
                m.Giver = m.GiveNow && !m.TakeNow;
                m.Mouth = m.MouthNow;
            }
        while (impacts.TryDequeue(out var hit))
        {
            if (!moods.TryGetValue(hit.Actor, out var m) || !m.In) continue;
            var hard = Math.Clamp(hit.Speed / 1.5f, 0f, 1f);
            m.Arousal = MathF.Min(1f, m.Arousal + (m.Giver ? 0.05f : 0.08f) + 0.1f * hard);
            m.LastImpact = now;
            // The impact's own reaction: harder and further in, stronger; not every one.
            if (random.NextDouble() < (m.Giver ? 0.35 : 0.6) * (0.5 + 0.5 * hard) && now - m.FlashAt > 0.35)
            {
                FaceDelta[] pose;
                if (m.Giver)
                    pose = m.Arousal > 0.7 && random.NextDouble() < 0.4 ? FacePoses.GiverMoan : random.NextDouble() < 0.5 ? FacePoses.GiverOpen : FacePoses.GiverLidded;
                else
                {
                    var roll = random.NextDouble();
                    pose = hard > 0.7 && roll < 0.2 ? FacePoses.Gasp : m.Arousal > 0.55 && roll < 0.6 ? FacePoses.Moan : FacePoses.Wince;
                }
                Flash(m, pose, 0.55f + 0.45f * hard, 0.12 + 0.25 * hard, 0.5 + 0.4 * m.Arousal, now);
            }
        }
        while (drives.TryDequeue(out var drive))
        {
            if (!moods.TryGetValue(drive.Actor, out var m) || !m.In) continue;
            m.Arousal = drive.Arousal >= 0 ? MathF.Max(m.Arousal, drive.Arousal) : MathF.Min(m.Arousal, -drive.Arousal);
            if (drive.Show == 0) continue;
            m.LastImpact = now;
            if (drive.Show == 1)
            {
                // Coming: the strongest face there is, held through the wave.
                var pose = m.Giver ? (random.NextDouble() < 0.5 ? FacePoses.GiverStrain : FacePoses.GiverMoan) : (random.NextDouble() < 0.55 ? FacePoses.Gasp : FacePoses.Moan);
                Flash(m, pose, 1f, 0.45, 0.55, now);
            }
            else if (drive.Show == 2)
            {
                Flash(m, m.Giver ? FacePoses.GiverLidded : (random.NextDouble() < 0.5 ? FacePoses.Relaxed : FacePoses.Smile), 0.8f, 2.6, 2.2, now);
                m.NextIdle = now + 5 + random.NextDouble() * 4;
            }
            else if (drive.Show == 3 && now - m.FlashAt > 0.3)
                Flash(m, m.Giver ? FacePoses.GiverStrain : FacePoses.Wince, 0.85f, 0.25, 0.35, now);
        }
        List<nint>? gone = null;
        foreach (var (actor, m) in moods)
        {
            if (!DpsState.Alive(actor))
            {
                (gone ??= []).Add(actor);
                continue;
            }
            var settings = reactions.SettingsOf(actor);
            m.Strength = settings.FacesOn ? Math.Clamp(settings.FaceStrength, 0f, 1.5f) : 0f;
            if (testPose != null && actor == tests.Actor) m.Strength = MathF.Max(m.Strength, 1f);
            m.ArousalShown += (m.Arousal - m.ArousalShown) * (1f - MathF.Exp(-dt / 0.7f));
            if (m.In)
            {
                m.Show = MathF.Min(1f, m.Show + dt / 1.2f);
                m.Arousal = MathF.Max(0.15f, m.Arousal - dt / 18f);
                m.EndedAt = -10;
                // Quiet a while: now and then a smile, a flustered smirk.
                if (now > m.NextIdle && now - m.LastImpact > 1.5)
                {
                    m.NextIdle = now + 7 + random.NextDouble() * 8;
                    if (now - m.FlashAt > 2)
                        Flash(m, m.Giver ? FacePoses.GiverSmile : random.NextDouble() < 0.5 ? FacePoses.Smile : FacePoses.Smirk, 0.65f, 1.2, 1.2, now);
                }
            }
            else
            {
                // Over: a smirk, then the face its own again.
                if (m.EndedAt < 0)
                {
                    m.EndedAt = now;
                    Flash(m, FacePoses.Smirk, 0.7f, 2.5, 2.0, now);
                }
                m.Show = MathF.Max(0f, m.Show - dt / 4.5f);
                if (m.Show <= 0f)
                {
                    (gone ??= []).Add(actor);
                    continue;
                }
            }
            if (now > m.NextBlink)
            {
                m.BlinkAt = now;
                m.NextBlink = now + 2.5 + random.NextDouble() * 4;
            }
            if (m.Strength <= 0.001f || m.Mouth) continue;
            var body = frame.BodyOf(actor);
            if (body == null || reactions.FarFromCamera(body)) continue;
            try
            {
                Wear(body, m, now, frame.Number, actor == tests.Actor ? testPose : null);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[faces] {ex.Message}");
            }
        }
        if (gone != null)
            foreach (var who in gone) moods.Remove(who);
    }

    private void Join(nint actor, bool giver, bool mouth, double now)
    {
        if (actor == 0) return;
        if (!moods.TryGetValue(actor, out var m))
        {
            if (moods.Count > 32) return;
            moods[actor] = m = new Mood { Arousal = 0.15f, NextIdle = now + 6 + random.NextDouble() * 6, NextBlink = now + 1 };
        }
        m.In = true;
        if (giver) m.GiveNow = true;
        else m.TakeNow = true;
        m.MouthNow |= mouth;
    }

    private static void Flash(Mood m, FaceDelta[] pose, float peak, double hold, double fade, double now)
    {
        // The one showing now is kept, fading from as strong as it is.
        var showing = m.Flash != null ? ReactionMath.FlashEnvelope(now - m.FlashAt, m.FlashHold, m.FlashFade) * m.FlashPeak : 0f;
        var prevLeft = m.Prev != null ? m.PrevWeight * ReactionMath.PrevFade(now - m.PrevAt) : 0f;
        if (showing >= prevLeft)
        {
            m.Prev = m.Flash;
            m.PrevWeight = showing;
            m.PrevAt = now;
        }
        m.Flash = pose;
        m.FlashPeak = peak;
        m.FlashAt = now;
        m.FlashHold = hold;
        m.FlashFade = fade;
    }

    /// The face as its mood has it: the steady face for how far gone, the reaction, the blink, each blended onto what the
    /// game has it doing bone by bone, the bones hung on them moved along.
    private void Wear(Body body, Mood m, double now, long frameNumber, FaceDelta[]? testPose)
    {
        var pose = faces.Begin(body, frameNumber);
        if (pose == null || pose->Skeleton == null) return;
        var count = Math.Min(Math.Min(pose->Skeleton->Bones.Length, pose->ModelPose.Length), pose->Skeleton->ReferencePose.Length);
        if (count <= 0 || count > 1024) return;
        var parents = pose->Skeleton->ParentIndices;
        if (parents.Length < count) return;
        var show = m.Show;
        var amount = show * MathF.Min(m.Strength, 1f);
        var over = MathF.Max(m.Strength - 1f, 0f);
        var game = new hkQsTransformf[count];
        for (var i = 0; i < count; i++) game[i] = pose->ModelPose[i];
        // Each bone against the one it hangs on.
        var local = new (Vector3 At, Quaternion Turn, Vector3 Size)[count];
        for (var i = 0; i < count; i++)
        {
            int p = parents[i];
            local[i] = p >= 0 && p < i ? Relative(game[p], game[i]) : (Bones.Translation(game[i]), Bones.Rotation(game[i]), Bones.Scale(game[i]));
        }
        var names = faces.Names(body);
        var skip = m.Mouth ? MouthFace.MouthBones : null;
        var kept = KeptOf(pose);
        // The animation's own expression taken off first: the face at rest, the eyes still looking where they look.
        for (var i = 0; i < count; i++)
        {
            if (parents[i] < 0 || parents[i] >= i || (i < kept.Length && kept[i])) continue;
            var rest = pose->Skeleton->ReferencePose[i];
            local[i] = (Vector3.Lerp(local[i].At, Bones.Translation(rest), show), Quaternion.Slerp(local[i].Turn, Bones.Rotation(rest), show),
                Vector3.Lerp(local[i].Size, Bones.Scale(rest), show));
        }
        void Blend(FaceDelta[] deltas, float weight)
        {
            weight = Math.Clamp(weight, 0f, 1f);
            if (weight <= 0.001f) return;
            var push = 1f + over;
            foreach (var d in deltas)
            {
                if (skip != null && skip.Contains(d.Bone)) continue;
                if (!names.TryGetValue(d.Bone, out var i) || i >= count) continue;
                var rest = pose->Skeleton->ReferencePose[i];
                var turn = push == 1f ? d.Turn : Quaternion.Slerp(Quaternion.Identity, d.Turn, push);
                var wantAt = Bones.Translation(rest) + d.Move * push;
                var wantTurn = Quaternion.Normalize(Bones.Rotation(rest) * turn);
                var wantSize = Bones.Scale(rest) * (Vector3.One + (d.Size - Vector3.One) * push);
                local[i] = (Vector3.Lerp(local[i].At, wantAt, weight), Quaternion.Slerp(local[i].Turn, wantTurn, weight), Vector3.Lerp(local[i].Size, wantSize, weight));
            }
        }
        // The steady face: calm to strained, by how far gone.
        if (m.Giver)
        {
            Blend(FacePoses.GiverSmile, amount * 0.8f * (1f - m.ArousalShown));
            Blend(FacePoses.GiverFocus, amount * 0.85f * Math.Clamp((m.ArousalShown - 0.2f) / 0.5f, 0f, 1f));
            Blend(FacePoses.GiverStrain, amount * 0.6f * Math.Clamp((m.ArousalShown - 0.75f) / 0.25f, 0f, 1f));
        }
        else
        {
            Blend(FacePoses.Calm, amount * 0.85f);
            Blend(FacePoses.Worried, amount * 0.85f * Math.Clamp((m.ArousalShown - 0.15f) / 0.45f, 0f, 1f));
            Blend(FacePoses.Wince, amount * 0.7f * Math.Clamp((m.ArousalShown - 0.7f) / 0.3f, 0f, 1f));
        }
        // The reaction on top: up quick, held, eased off.
        var faceOn = MathF.Max(m.Show, m.In ? 0f : 1f) * MathF.Min(m.Strength, 1f);
        if (m.Prev is { } prev)
        {
            var left = ReactionMath.PrevFade(now - m.PrevAt);
            if (left <= 0f) m.Prev = null;
            else Blend(prev, m.PrevWeight * left * faceOn);
        }
        if (m.Flash is { } flash)
        {
            var env = ReactionMath.FlashEnvelope(now - m.FlashAt, m.FlashHold, m.FlashFade);
            if (env <= 0 && now - m.FlashAt > ReactionMath.FlashRise) m.Flash = null;
            else Blend(flash, env * m.FlashPeak * faceOn);
        }
        if (testPose != null) Blend(testPose, 1f);
        // A blink: shut and open again in a fifth of a second.
        var b = now - m.BlinkAt;
        if (b >= 0 && b < 0.2) Blend(FacePoses.Blink, (float)(b < 0.08 ? b / 0.08 : 1.0 - (b - 0.08) / 0.12) * MathF.Min(1f, m.Strength + 0.3f));
        // Back to the character's space, each from the one it hangs on, and written.
        var result = new hkQsTransformf[count];
        for (var i = 0; i < count; i++)
        {
            int p = parents[i];
            result[i] = p >= 0 && p < i ? Compose(result[p], local[i]) : game[i];
        }
        for (var i = 0; i < count; i++)
            if (!Bones.Same(result[i], game[i])) faces.Write(body, pose, i, result[i]);
    }

    private bool[] KeptOf(hkaPose* pose)
    {
        if (keptOf.TryGetValue((nint)pose->Skeleton, out var kept)) return kept;
        if (keptOf.Count > 64) keptOf.Clear();
        var bones = pose->Skeleton->Bones;
        kept = new bool[bones.Length];
        for (var i = 0; i < bones.Length; i++) kept[i] = bones[i].Name.String is { } n && Kept.Contains(n);
        return keptOf[(nint)pose->Skeleton] = kept;
    }

    internal static (Vector3 At, Quaternion Turn, Vector3 Size) Relative(in hkQsTransformf parent, in hkQsTransformf child)
    {
        var pTurn = Quaternion.Conjugate(Bones.Rotation(parent));
        var pSize = Bones.Scale(parent);
        var at = Vector3.Transform(Bones.Translation(child) - Bones.Translation(parent), pTurn);
        var size = Bones.Scale(child);
        if (MathF.Abs(pSize.X) > 1e-5f && MathF.Abs(pSize.Y) > 1e-5f && MathF.Abs(pSize.Z) > 1e-5f)
        {
            at /= pSize;
            size /= pSize;
        }
        return (at, Quaternion.Normalize(pTurn * Bones.Rotation(child)), size);
    }

    internal static hkQsTransformf Compose(in hkQsTransformf parent, (Vector3 At, Quaternion Turn, Vector3 Size) local)
    {
        var pTurn = Bones.Rotation(parent);
        var pSize = Bones.Scale(parent);
        return Bones.Make(Bones.Translation(parent) + Vector3.Transform(local.At * pSize, pTurn), Quaternion.Normalize(pTurn * local.Turn), pSize * local.Size);
    }
}
