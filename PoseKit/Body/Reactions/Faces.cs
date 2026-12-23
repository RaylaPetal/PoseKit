using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Reactions;

/// <summary>
/// Reactive faces in a DPS: the one taking it and the one giving each wear a face that goes with it, calm to begin with,
/// more strained the more it goes on (each impact adds to it, quiet lets it settle); an impact's own reaction on top (a
/// wince, a moan, a gasp at a hard one); now and then a smile; blinks. Over: a smirk, fading. The poses are the game's own
/// face animations' (FacePoses), put on each face as a change from its own rest pose, so any race and face. Everyone in a
/// DPS on this screen, by their own setting; a face with the shaft in its mouth is left to the mouth. Under all of it the
/// face moves by itself (<see cref="FaceMotion"/>): the jaw with the voice, the lids and brows with each impact and wave,
/// the eyes glancing about. An expression style (<see cref="ExpressionStyles"/>) can be held instead of the steady faces,
/// and the tongue put out.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Faces.cs at 0.1.1775. Left out: its
/// idle faces, hand signs, the kiss's pucker and the capture tools.</remarks>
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
        public double NextIdle, NextBlink, BlinkAt = -10, EndedAt = -10;
        public FaceMotion Motion = new() { SampleRate = Sounds.SoundSynth.Rate };
        /// An expression style held instead of the steady faces, and its pose this frame.
        public ExprStyle? Style;
        public FaceDelta[] StyleNow = [];
        public double StyleAt, StyleStart;
        public float StyleMouth, StrokeRate, VoiceEnergy, EyesFree, eyesOn;
        public bool TongueWanted, DroolWanted;
        public float TongueLift, TongueSide;
        /// Where drool would hang from, as the face was left this frame (model space), and the frame.
        public Vector3 DroolAt, DroolOffset, LipRest, TongueRest;
        public double PosedAt = -10;
    }

    private static readonly string[] EyeBones = ["j_f_eye_l", "j_f_eye_r"];

    /// The lip bones spread for a female Au Ra's tongue out (their mouth is narrower): the corners most.
    private static readonly (string Bone, float Part)[] AuRaMouthWiden =
    [
        ("j_f_uslip", .16f), ("j_f_dslip", .16f), ("j_f_umlip_02", .11f), ("j_f_dmlip_02", .11f), ("j_f_umlip_01", .07f), ("j_f_dmlip_01", .07f),
    ];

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
    // From the sounds (framework thread): a moan that began, with its samples; and each voice's stroke rate and energy.
    private readonly System.Collections.Concurrent.ConcurrentQueue<(nint Actor, double Start, float[] Clip)> voices = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(nint Actor, bool Giver, double Start)> climaxNotes = new();
    private readonly List<(nint Actor, bool Giver, double Start)> climaxes = [];

    /// Each moaning character's stroke rate and voice energy, swapped whole by the sounds.
    public volatile Dictionary<nint, (float Stroke, float Energy)> Activity = [];

    /// A drool spot being picked on someone's face (<see cref="DroolPicker"/>): the face held in its drooling look meanwhile.
    public volatile DroolPick? Pick;

    /// A character's skin as read, for the drool's picked spot.
    public Func<nint, Reading.SkinCloud?>? SkinOf { get; set; }

    /// Whether this player has a target (the game's own look is then left on the eyes); set on the framework thread.
    public volatile bool LocalTargeting;

    /// A moan began from someone: their jaw follows its samples from here on.
    public void Voice(nint actor, double start, float[] clip)
    {
        if (voices.Count < 64) voices.Enqueue((actor, start, clip));
    }

    /// Someone began to come, as a shaft (giver) or as a body: their face goes through it on the body's own clock,
    /// in a DPS or not.
    public void NoteClimax(nint actor, bool giver)
    {
        if (actor != 0 && climaxNotes.Count < 16) climaxNotes.Enqueue((actor, giver, reactions.Now));
    }

    /// For the drool (the bone thread, after the faces): where it hangs from on someone's face as just posed, in the
    /// body's model space; whether they're in it still, and how much of the face shows. False for a face that wants
    /// none, wasn't posed this frame or has its mouth taken.
    public bool DroolFrom(nint actor, out Vector3 at, out bool inIt, out float show)
    {
        at = default;
        inIt = false;
        show = 0f;
        if (!moods.TryGetValue(actor, out var m) || !m.DroolWanted || m.Mouth || reactions.Now - m.PosedAt > 0.1) return false;
        (at, inIt, show) = (m.DroolAt, m.In, m.Show);
        return float.IsFinite(at.LengthSquared());
    }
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
        foreach (var m in moods.Values)
        {
            m.In = m.GiveNow = m.TakeNow = m.MouthNow = false;
            m.StrokeRate = m.VoiceEnergy = 0;
        }
        foreach (var link in reactions.Dps.Links)
        {
            // A hand's owner wears no face for it.
            if (!BodySpots.IsHand(link.Spot)) Join(link.Receiver, false, link.Spot == Spot.Mouth, now);
            Join(link.Giver, true, false, now);
        }
        var tests = reactions.Tests;
        var testPose = tests.Active(now) && tests.FacePose >= 0 && tests.FacePose < FacePoses.All.Length ? FacePoses.All[tests.FacePose].Pose : null;
        if (testPose != null) Join(tests.Actor, false, false, now);
        // A drool spot being picked: that face shown, in a DPS or not.
        var picking = Pick;
        if (picking != null && (!moods.TryGetValue(picking.Actor, out var picked) || !picked.In)) Join(picking.Actor, false, false, now);
        // A climax, standalone or not: the face through it on the body's own clock.
        while (climaxNotes.TryDequeue(out var note))
            if (climaxes.Count < 16) climaxes.Add(note);
        for (var i = climaxes.Count - 1; i >= 0; i--)
        {
            var c = climaxes[i];
            if (now - c.Start > (c.Giver ? FaceMotion.ClimaxLength : FaceMotion.ReceiverBuild + FaceMotion.ReceiverPeak) || !DpsState.Alive(c.Actor) || BodyRegistry.DrawnLalafell(c.Actor))
            {
                climaxes.RemoveAt(i);
                continue;
            }
            if (!moods.TryGetValue(c.Actor, out var face) || !face.In) Join(c.Actor, c.Giver, false, now);
            if (!moods.TryGetValue(c.Actor, out face)) continue;
            if (c.Giver) face.Motion.GiverAt = c.Start;
            else face.Motion.ReceiverAt = c.Start;
        }
        foreach (var (owner, activity) in Activity)
            if (moods.TryGetValue(owner, out var face) && face.In) (face.StrokeRate, face.VoiceEnergy) = activity;
        while (voices.TryDequeue(out var cue))
        {
            if (!moods.TryGetValue(cue.Actor, out var face) || !face.In) continue;
            face.Motion.Clip = cue.Clip;
            face.Motion.VoiceStart = cue.Start;
        }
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
            if (!float.IsFinite(hit.Speed) || hit.Speed <= 0) continue;
            var hard = MathF.Sqrt(Math.Clamp(hit.Speed / 3f, 0f, 1f));
            m.Motion.Impact(now, hit.Speed);
            m.Arousal = MathF.Min(1f, m.Arousal + (m.Giver ? 0.025f : 0.04f) + 0.11f * hard);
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
            if (drive.Show == 1)
            {
                m.Motion.BeatAt = now;
                // Coming: the strongest face there is, held through the wave.
                var pose = m.Giver ? (random.NextDouble() < 0.5 ? FacePoses.GiverStrain : FacePoses.GiverMoan) : (random.NextDouble() < 0.55 ? FacePoses.Gasp : FacePoses.Moan);
                Flash(m, pose, 1f, 0.45, 0.55, now);
            }
            else if (drive.Show == 2)
            {
                m.Motion.RestAt = now;
                Flash(m, m.Giver ? FacePoses.GiverLidded : (random.NextDouble() < 0.5 ? FacePoses.Relaxed : FacePoses.Smile), 0.8f, 2.6, 2.2, now);
                m.NextIdle = now + 5 + random.NextDouble() * 4;
            }
            else if (drive.Show == 3)
            {
                m.Motion.StrainAt = now;
                if (now - m.FlashAt > 0.3) Flash(m, m.Giver ? FacePoses.GiverStrain : FacePoses.Wince, 0.85f, 0.25, 0.35, now);
            }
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
            var style = m.Strength > 0f ? ExpressionStyles.ById(m.Giver ? settings.FaceGiverStyle : settings.FaceStyle) : null;
            if (!ReferenceEquals(m.Style, style))
            {
                m.Style = style;
                m.StyleStart = m.StyleAt = now;
                m.StyleMouth = 0;
            }
            m.TongueWanted = m.Strength > 0f && (m.Giver ? settings.FaceGiverTongue : settings.FaceTongue);
            m.DroolWanted = m.Strength > 0f && settings.Drool;
            m.DroolOffset = settings.DroolAt;
            (m.LipRest, m.TongueRest) = (settings.DroolLip, settings.DroolTongue);
            if (picking != null && picking.Actor == actor)
            {
                // S&G's preview face: full on, drooling, the tongue out for the tongue's spot.
                m.Strength = MathF.Max(m.Strength, 1f);
                m.Show = 1f;
                m.DroolWanted = true;
                m.TongueWanted = picking.Tongue;
            }
            (m.TongueLift, m.TongueSide) = (settings.TongueLift, settings.TongueSide);
            m.ArousalShown += (m.Arousal - m.ArousalShown) * (1f - MathF.Exp(-dt / 0.7f));
            var waveTime = now - m.Motion.ReceiverAt - FaceMotion.ReceiverBuild;
            m.Motion.Advance(NowOf(m, waveTime >= 0 && waveTime < FaceMotion.ReceiverPeak ? PoseKit.Body.Climax.ClimaxMath.Wave(waveTime) : 0f), now, dt);
            m.EyesFree = EyesOnTarget(actor, m, dt);
            if (m.In)
            {
                m.Show = MathF.Min(1f, m.Show + dt / 1.2f);
                var quiet = now - m.Motion.LastImpact > 1.4 && m.Motion.Voice < .06f && m.Motion.Tension < .05f;
                m.Arousal = MathF.Max(0.15f, m.Arousal - dt * (quiet ? .15f : .055f));
                m.EndedAt = -10;
                // Quiet a while: now and then a smile, a flustered smirk.
                if (now > m.NextIdle && quiet && m.Motion.Rest < .05f && now - m.Motion.BeatAt > 2)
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
                    if (m.Motion.Tension < .1f && m.Motion.Rest < .1f && now - m.Motion.BeatAt > 2) Flash(m, FacePoses.Smirk, 0.7f, 2.5, 2.0, now);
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

    private static FaceNow NowOf(Mood m, float receiverWave = 0f) => new()
    {
        StrokeRate = m.StrokeRate, ArousalShown = m.ArousalShown, VoiceEnergy = m.VoiceEnergy, ReceiverWave = receiverWave, Giver = m.Giver,
        TongueWanted = m.TongueWanted, Styled = m.Style != null, Rolled = m.Style?.Beat == FaceBeat.Flutter, Blinks = m.Style?.Blinks ?? true,
        Beat = m.Style?.Beat,
    };

    /// Someone targeted: the eyes on them (the game's own look, which the expression then leaves alone): how far, 0 to
    /// 1, eased. Eyes a style rolls back stay rolled.
    private float EyesOnTarget(nint actor, Mood m, float dt)
    {
        var targeting = actor == reactions.LocalActor ? LocalTargeting : (ulong)((Character*)actor)->TargetId is not (0 or 0xE0000000UL);
        var on = targeting && !ExpressionStyles.RollsEyes(m.Style);
        m.eyesOn = Math.Clamp(m.eyesOn + (on ? 1f : -1f) * dt * 4f, 0f, 1f);
        return Bones.SmoothStep(m.eyesOn);
    }

    private static bool DrawnAuRaFemale(nint actor)
    {
        var customize = ((Character*)actor)->DrawData.CustomizeData;
        return customize.Race == 6 && customize.Sex == 1;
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
        var eyesFree = m.EyesFree;
        // The character's own face (Customize+ and the like): its sizes kept as they are, the expressions on top.
        var sizes = new Vector3[count];
        for (var i = 0; i < count; i++) sizes[i] = local[i].Size;
        // The animation's own expression taken off first: the face at rest, the eyes still looking where they look.
        for (var i = 0; i < count; i++)
        {
            if (parents[i] < 0 || parents[i] >= i || (i < kept.Length && kept[i])) continue;
            var rest = pose->Skeleton->ReferencePose[i];
            local[i] = (Vector3.Lerp(local[i].At, Bones.Translation(rest), show), Quaternion.Slerp(local[i].Turn, Bones.Rotation(rest), show), local[i].Size);
        }
        // guide: a pose with its own measured strength, not pushed past 100%.
        void Blend(FaceDelta[] deltas, float weight, bool guide = false)
        {
            weight = Math.Clamp(weight, 0f, 1f);
            if (weight <= 0.001f) return;
            var push = guide ? 1f : 1f + over;
            foreach (var d in deltas)
            {
                if (skip != null && skip.Contains(d.Bone)) continue;
                if (!names.TryGetValue(d.Bone, out var i) || i >= count) continue;
                var influence = weight;
                // Someone targeted: the eyes are the game's.
                if (eyesFree > 0f && d.Bone is "j_f_eye_l" or "j_f_eye_r")
                {
                    influence *= 1f - eyesFree;
                    if (influence <= .001f) continue;
                }
                if (d.Bone.StartsWith("j_f_bero", StringComparison.Ordinal))
                {
                    influence *= m.Motion.TongueReach;
                    if (influence <= .001f) continue;
                }
                var rest = pose->Skeleton->ReferencePose[i];
                var turn = push == 1f ? d.Turn : Quaternion.Slerp(Quaternion.Identity, d.Turn, push);
                var wantAt = Bones.Translation(rest) + d.Move * push;
                var wantTurn = Quaternion.Normalize(Bones.Rotation(rest) * turn);
                var wantSize = sizes[i] * (Vector3.One + (d.Size - Vector3.One) * push);
                local[i] = (Vector3.Lerp(local[i].At, wantAt, influence), Quaternion.Slerp(local[i].Turn, wantTurn, influence), Vector3.Lerp(local[i].Size, wantSize, influence));
            }
        }
        // The steady face: calm to strained, by how far gone; or the style, moving.
        var styled = m.Style != null;
        if (m.Style is { } style)
        {
            if (m.StyleNow.Length != style.Face.Length) m.StyleNow = new FaceDelta[style.Face.Length];
            var styleDt = (float)Math.Clamp(now - m.StyleAt, 0, 0.05);
            m.StyleAt = now;
            ExpressionStyles.Animate(style, m.Motion, m.ArousalShown, (float)(now - m.StyleStart), styleDt, ref m.StyleMouth, m.StyleNow);
            Blend(m.StyleNow, amount);
        }
        else if (m.Giver)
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
        // The reaction on top: up quick, held, eased off. Over a style: lighter, and only on the brows and cheeks; its
        // mouth, tongue and eyes are its own.
        var faceOn = MathF.Max(m.Show, m.In ? 0f : 1f) * MathF.Min(m.Strength, 1f);
        var beforeReactions = skip;
        if (styled)
        {
            faceOn *= 0.4f;
            skip = ExpressionStyles.Skip(skip);
        }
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
        // Only the reactions leave a style's lids alone: a blink needs the whole lid pose.
        skip = beforeReactions;
        if (testPose != null) Blend(testPose, 1f);
        else
        {
            // The face's own motion, shared by the steady faces and every style: the jaw, the lids and the brow each on
            // their own time scale.
            var motion = m.Motion;
            var faceNow = NowOf(m);
            var weights = motion.Response(faceNow);
            Blend(m.Giver ? ExpressionStyles.Layers.Focus : ExpressionStyles.Layers.Tense, amount * weights.Brow);
            Blend(m.Style?.Beat == FaceBeat.Surprise ? ExpressionStyles.Layers.Gasp : ExpressionStyles.Layers.Open, amount * weights.Jaw);
            Blend(ExpressionStyles.Layers.Gasp, amount * motion.LipRound * .65f);
            Blend(ExpressionStyles.Layers.Wide, amount * motion.LidLift);
            Blend(FacePoses.Blink, amount * weights.Lids);
            Blend(ExpressionStyles.Layers.Release, amount * motion.Rest * .48f);
            // One head-relative glance on both eyes, on top of where they look.
            foreach (var name in EyeBones)
            {
                if (!names.TryGetValue(name, out var i) || i >= count) continue;
                local[i].Turn = motion.TurnEye(local[i].Turn, Bones.Rotation(pose->Skeleton->ReferencePose[i]), amount * (1f - eyesFree));
            }
            // The tongue out: the lips opened for it first, borrowed from the capture, with room for what the lips do.
            if (motion.MouthClearance > 0)
            {
                var opening = motion.MouthClearance * Math.Clamp(amount * 1.65f, 0, 1);
                // Recorded game expressions also turn the jaw's root; the capture turns only the facial jaw, so that
                // extra turn goes as the mouth opens.
                if (names.TryGetValue("j_ago", out var jaw) && jaw < count && parents[jaw] is >= 0 and var jp && jp < jaw)
                {
                    var original = Relative(game[jp], game[jaw]);
                    local[jaw].At = Vector3.Lerp(local[jaw].At, original.At, opening);
                    local[jaw].Turn = Quaternion.Slerp(local[jaw].Turn, original.Turn, opening);
                }
                Blend(ExpressionStyles.Layers.TongueMouth, opening * (.86f + .11f * motion.Jaw), true);
                Blend(ExpressionStyles.Layers.Tongue, amount, true);
            }
            if (motion.TongueMix > 0)
            {
                foreach (var d in ExpressionStyles.Layers.Tongue)
                {
                    if (!names.TryGetValue(d.Bone, out var i) || i >= count) continue;
                    var depth = d.Bone == "j_f_bero_01" ? .2f : d.Bone == "j_f_bero_02" ? .4f : .65f;
                    local[i].Turn = motion.TurnTongue(local[i].Turn, depth * amount);
                }
                TongueRig.Retarget(pose, names, local, amount * motion.TongueReach);
            }
            // The tongue tipped up or down and aside as set, while it's out: bent along its length, most at its root.
            var liftBy = amount * motion.TongueMix;
            if ((m.TongueLift != 0 || m.TongueSide != 0) && liftBy > 0.001f)
            {
                var by = MathF.PI / 180 * Math.Clamp(liftBy, 0f, 1f);
                foreach (var (bone, share) in TongueRig.LiftShares)
                {
                    if (!names.TryGetValue(bone, out var i) || i >= count) continue;
                    local[i].Turn = Quaternion.Normalize(local[i].Turn * Quaternion.CreateFromYawPitchRoll(m.TongueSide * by * share, 0, m.TongueLift * by * share));
                }
            }
            if (motion.MouthClearance > 0 && DrawnAuRaFemale(body.Actor))
            {
                var widen = motion.MouthClearance * Math.Clamp(amount * 1.65f, 0, 1);
                if (widen > .001f)
                    foreach (var (bone, part) in AuRaMouthWiden)
                    {
                        if (!names.TryGetValue(bone + "_l", out var l) || !names.TryGetValue(bone + "_r", out var r) || l >= count || r >= count) continue;
                        if (parents[l] != parents[r]) continue;
                        var across = local[l].At - local[r].At;
                        local[l].At += across * (part * widen * .5f);
                        local[r].At -= across * (part * widen * .5f);
                    }
            }
        }
        // A blink: shut and open again in a fifth of a second.
        var b = now - m.BlinkAt;
        if (b >= 0 && b < 0.2 && (!styled || m.Style!.Blinks)) Blend(FacePoses.Blink, (float)(b < 0.08 ? b / 0.08 : 1.0 - (b - 0.08) / 0.12) * MathF.Min(1f, m.Strength + 0.3f));
        // Back to the character's space, each from the one it hangs on, and written.
        var result = new hkQsTransformf[count];
        for (var i = 0; i < count; i++)
        {
            int p = parents[i];
            result[i] = p >= 0 && p < i ? Compose(result[p], local[i]) : game[i];
        }
        for (var i = 0; i < count; i++)
            if (!Bones.Same(result[i], game[i])) faces.Write(body, pose, i, result[i]);
        // For the drool, S&G's own placing (DroolAnchor): on the lower lip a little to one side, and out on the tongue's
        // tip as far as the tongue is past the lips. The face's bones are in the body's model space.
        m.DroolAt = new Vector3(float.NaN);
        var pick = Pick is { } waiting && waiting.Actor == body.Actor ? waiting : null;
        var onTongue = pick?.Tongue ?? m.Motion.TongueMix > .05f;
        var saved = onTongue ? m.TongueRest : m.LipRest;
        // A spot the player picked: on the skin there, as the face was just left (S&G's DroolVertex).
        if ((pick != null || Reading.DroolSkin.ValidRest(saved)) && SkinOf?.Invoke(body.Actor) is { } cloud)
        {
            var surface = onTongue ? cloud.Tongue : cloud.Lip;
            Vector3 Vertex(Reading.HandPoint point)
            {
                var sum = Vector3.Zero;
                var total = 0f;
                for (var k = 0; k < point.Bones.Length; k++)
                {
                    hkQsTransformf bone;
                    if (names.TryGetValue(point.Bones[k], out var i) && i < count) bone = result[i];
                    else if (body.Index(point.Bones[k]) is var main and >= 0 && main < body.Pose->ModelPose.Length) bone = body.Pose->ModelPose[main];
                    else continue;
                    sum += (Bones.Translation(bone) + Vector3.Transform(point.Locals[k] * Bones.Scale(bone), Bones.Rotation(bone))) * point.Weights[k];
                    total += point.Weights[k];
                }
                return total > 0 ? sum / total : new Vector3(float.NaN);
            }
            if (pick != null)
            {
                var model = new Vector3[surface.Points.Count];
                var world = new Vector3[model.Length];
                for (var i = 0; i < model.Length; i++)
                {
                    model[i] = Vertex(surface.Points[i]);
                    world[i] = body.ToWorld(model[i]);
                }
                pick.Frame = new DroolFrame(Environment.TickCount64, surface, world);
                if (pick.Hover is { } hover && ReferenceEquals(hover.Surface, surface) && hover.Hit.Position(model) is var under && float.IsFinite(under.LengthSquared()))
                {
                    m.DroolAt = under;
                    m.PosedAt = reactions.Now;
                    return;
                }
            }
            if (surface.Points.Count != 0 && Reading.DroolSkin.ValidRest(saved))
            {
                var hit = Reading.DroolSkin.Resolve(surface, saved);
                var at = Vertex(surface.Points[hit.A]) * hit.Blend.X + Vertex(surface.Points[hit.B]) * hit.Blend.Y + Vertex(surface.Points[hit.C]) * hit.Blend.Z;
                if (float.IsFinite(at.LengthSquared()))
                {
                    m.DroolAt = at;
                    m.PosedAt = reactions.Now;
                    return;
                }
            }
        }
        // Not picked, or the skin not read yet: placed by itself.
        bool Point(string name, out Vector3 point)
        {
            point = default;
            if (!names.TryGetValue(name, out var i) || i >= count) return false;
            point = Bones.Translation(result[i]);
            return float.IsFinite(point.LengthSquared());
        }
        if (!Point("j_f_dlip_02_l", out var lipLeft) || !Point("j_f_dlip_02_r", out var lipRight)) return;
        var lipOuter = Point("j_f_dmlip_02_l", out var outerAt) ? outerAt : lipLeft;
        var lipCorner = Point("j_f_dslip_l", out var cornerAt) ? cornerAt : lipOuter;
        var hasMiddle = Point("j_f_bero_02", out var tongueMid);
        var hasTip = Point("j_f_bero_03", out var tongueEnd) && hasMiddle && Vector3.DistanceSquared(tongueEnd, tongueMid) > 1e-8f;
        var forward = hasTip ? Vector3.Normalize(tongueEnd - tongueMid) : Vector3.UnitZ;
        var lip = Vector3.Lerp(Vector3.Lerp(lipLeft, lipOuter, .42f), Vector3.Lerp(lipOuter, lipCorner, .48f), .44f) + .002f * forward;
        var tongueTip = tongueEnd + .8f * (tongueEnd - tongueMid);
        var reach = m.Motion.TongueMix > .05f && hasTip ? Math.Clamp(Vector3.Dot(tongueTip - (lipLeft + lipRight) * .5f - .002f * forward, forward) / .008f, 0f, 1f) : 0f;
        // The player's own nudge, in the head's frame so it turns with the head.
        var head = count > 0 ? Bones.Rotation(result[0]) : Quaternion.Identity;
        m.DroolAt = Vector3.Lerp(lip, tongueTip, reach) + Vector3.Transform(m.DroolOffset, head);
        m.PosedAt = reactions.Now;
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
