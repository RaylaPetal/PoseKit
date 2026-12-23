using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Sounds;

/// <summary>
/// The sounds of a DPS: impacts, wet holes, sucks and gags, licks, strokes and moans, each when, how often and how loud
/// Slappy &amp; Grabby has it. Notes come from the bone stage's events; everything is started on the framework tick.
/// <see cref="Play"/> is the way in for later stages (a climax's throbs, fluids).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Sounds.cs, SoundDemo.cs, DpsSounds.cs,
/// Plaps.cs, Moans.cs and MouthFace.cs's UpdateMouthSounds. The sounds themselves are PoseKit's own.</remarks>
public sealed class BodySounds : IDisposable
{
    /// How much of the side a sound is on is heard, and how dull the furthest are (S&amp;G's SfxPan, SfxMuffle, SfxFarCutoff).
    private const float Pan = 0.7f, Muffle = 0.61f, FarCutoff = 3500f, FarReverb = 3f;

    /// Each hole's wetness: up by this with every stroke, dried off again in so many seconds.
    private const float WetPerStroke = 0.025f, WetPerThrob = 0.06f, WetDriesIn = 600f;
    private readonly Dictionary<nint, (Vector3 At, nint On, Spot Spot, double When)> shaftAt = [];

    private readonly record struct Wanted(BodySound Kind, int Style, int Way, Vector3? At, float Volume, float? Far, bool Echo, bool Voice);

    /// <summary>Something going in and out, or a hand up and down: where it last turned.</summary>
    private sealed class Turning
    {
        public float Was, Turned, Speed;
        public int Way;
        public double Seen;
    }


    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly BodyReactions reactions;
    private readonly Oral oral;
    private readonly SoundBank bank = new();

    /// Recorded sounds turned on or off: every set made again.
    public void Recorded(bool on)
    {
        SoundClips.On = on;
        bank.Forget();
    }
    private readonly SoundOut output = new();
    private readonly ConcurrentQueue<Wanted> wanted = new();
    private readonly ConcurrentQueue<(nint Actor, nint Partner, float Speed, float Depth)> moanImpacts = new();
    private readonly ConcurrentQueue<(nint Actor, double Start, bool Receiver)> moanPeaks = new();
    private readonly ConcurrentDictionary<nint, (float Rate, double At)> strokeRates = new();
    private readonly HashSet<nint> sequence = [];
    private readonly ConcurrentQueue<MouthStrokeNote> mouthStrokes = new();
    private readonly Dictionary<(nint, nint), Turning> thrusts = [];
    private readonly Dictionary<(nint, nint, int), Turning> hands = [];
    private readonly Dictionary<(nint On, Spot Which), (float Wet, double At)> holeWet = [];
    private readonly Dictionary<nint, double> fingersIn = [];
    private readonly Dictionary<nint, double> mouthBusy = [];
    private readonly Dictionary<nint, MoanVoice> throats = [];
    private readonly Random random = new();
    private string lastError = "";

    public SoundSettings Settings { get; }

    /// Stage 5: how much more often someone moans now (1 as they've set it), through a climax's build-up.
    public Func<nint, float>? MoanPaceOf { get; set; }

    /// The faces, which open the jaw on each moan's own samples and show each voice's energy.
    public Reactions.Faces? Faces { get; set; }

    /// How long a climax sequence still has before its peak, for someone in it (S&amp;G leaves room for the first wave).
    public Func<nint, double?>? RoomBeforePeak { get; set; }

    /// For the Debug panel.
    public string Status => output.Status;
    public BodySound? LastPlayed { get; private set; }

    public BodySounds(Configuration config, DpsState dps, BodyReactions reactions, Oral oral, Func<nint, BodyWhose> whoseOf, BodySync sync)
    {
        this.config = config;
        SoundClips.On = config.RecordedSounds;
        this.dps = dps;
        this.reactions = reactions;
        this.oral = oral;
        Settings = new SoundSettings(config, whoseOf, sync);
        reactions.Impact += OnImpact;
        reactions.MouthStroke += OnMouthStroke;
        reactions.Licked += OnMouthStroke;
        dps.DepthChanged += OnDepth;
        dps.HandMoved += OnHand;
    }

    public void Dispose()
    {
        reactions.Impact -= OnImpact;
        reactions.MouthStroke -= OnMouthStroke;
        reactions.Licked -= OnMouthStroke;
        dps.DepthChanged -= OnDepth;
        dps.HandMoved -= OnHand;
        bank.Dispose();
        output.Dispose();
    }

    // ---------------------------------------------------------------- the way in

    /// <summary>Plays a body sound, from any thread, while the body sounds are on: at a spot in the world (null: in this
    /// player's ears), this loud (0 to 2, before the volume setting and the game's own).</summary>
    /// <param name="kind">Which; its takes are picked at random.</param>
    /// <param name="at">Where, world; quieter, duller and to its side from there.</param>
    /// <param name="volume">How loud, 1 as it's made.</param>
    /// <param name="heardWithin">Gone at this far from the camera (m); null: the general distance setting.</param>
    /// <param name="style">Which of the kind's sets.</param>
    /// <param name="way">1 in, 2 out, 0 either, for kinds with both.</param>
    /// <param name="echo">With the room around it.</param>
    /// <param name="voice">As loud as the game's voices are set, not its sound effects.</param>
    public void Play(BodySound kind, Vector3? at, float volume = 1f, float? heardWithin = null, int style = 0, int way = 0, bool echo = false, bool voice = false)
    {
        if (!config.BodySoundsOn || !(volume > 0.001f) || wanted.Count > 64) return;
        wanted.Enqueue(new Wanted(kind, style, way, at, Math.Min(volume, 3f), heardWithin, echo, voice));
    }

    /// Someone began to come, as a body (receiver) or a shaft: their moans go with its waves.
    public void MoanPeak(nint actor, bool receiver)
    {
        if (actor != 0 && moanPeaks.Count < 16) moanPeaks.Enqueue((actor, reactions.Now, receiver));
    }

    /// Stage 5: something came in a hole: wetter by this much (S&amp;G: 0.06 a throb).
    public void Wetter(nint actor, Spot hole, float by) => Wetness((actor, hole), by);

    /// A "heard within" distance as set; something wrong with it: as it comes.
    public static float HeardWithin(float set, float otherwise) => float.IsFinite(set) && set >= 0.5f ? MathF.Min(set, 40f) : otherwise;

    // ---------------------------------------------------------------- what happened (the bone stage)

    private void OnImpact(ReactionImpact hit)
    {
        var set = Settings.ImpactOf(hit.Receiver);
        if (set.On)
            Play(BodySound.Impact, hit.HoleAt, Math.Clamp(0.55f + hit.Speed * 0.45f, 0.55f, 1.1f) * 2f * set.Boost, HeardWithin(config.PlapFar, 16f), set.Sound, echo: set.Echo);
        var depth = hit.Length > 0.01f ? Math.Clamp(hit.Deepest / hit.Length, 0f, 1f) : 0.5f;
        Moaned(hit.Receiver, hit.Giver, hit.Speed, depth);
        Moaned(hit.Giver, hit.Receiver, hit.Speed, depth);
    }

    /// A stroke into a mouth, or a lick (Inside NaN).
    private void OnMouthStroke(MouthStrokeNote stroke)
    {
        if (config.BodySoundsOn && mouthStrokes.Count < 32) mouthStrokes.Enqueue(stroke);
        Moaned(stroke.Giver, stroke.Receiver, stroke.Speed);
    }

    private void ShaftAt(nint giver, Vector3 at, nint on, Spot spot)
    {
        if (shaftAt.Count > 16 && !shaftAt.ContainsKey(giver)) shaftAt.Clear();
        shaftAt[giver] = (at, on, spot, reactions.Now);
    }

    /// One throb of a shaft that's coming: heard where it was last in something (a hole, breasts, a hand, a mouth), else
    /// at its tip; in a pussy or anus that gets wetter.
    public void Throb(nint actor, Vector3? tip)
    {
        var at = tip;
        if (shaftAt.TryGetValue(actor, out var spot) && reactions.Now - spot.When <= 1.5)
        {
            at = spot.At;
            if (spot.Spot is Spot.Pussy or Spot.Anus) Wetness((spot.On, spot.Spot), WetPerThrob);
        }
        if (at == null || !config.BodySoundsOn || !config.SndThrobOn) return;
        Play(BodySound.Throb, at, config.SndThrobVolume, HeardWithin(config.SndThrobFar, 10f), echo: config.RoomEcho);
    }

    /// A moan as from a hit this hard (S&amp;G's MoanImpact): the climax's waves.
    public void MoanImpact(nint actor, float speed) => Moaned(actor, 0, speed);

    private void Moaned(nint actor, nint partner, float speed, float depth = 0.5f)
    {
        if (config.BodySoundsOn && moanImpacts.Count < 64) moanImpacts.Enqueue((actor, partner, speed, depth));
    }

    /// A shaft in a spot, every frame: each turn back in a hole may squelch, each turn between breasts is a stroke.
    private void OnDepth(DpsDepth note)
    {
        var tits = note.Spot == Spot.Breasts;
        if (!config.BodySoundsOn || !(tits || note.Spot is Spot.Pussy or Spot.Anus)) return;
        var inside = note.DepthMetres;
        if (note.Weight >= 0.5f) ShaftAt(note.Giver, note.HoleAt, note.Receiver, note.Spot);
        if (!float.IsFinite(inside) || note.LengthMetres < 0.01f) return;
        var key = (note.Giver, note.Receiver);
        if (Track(thrusts, key, inside) is not { } t) return;
        if (note.Weight < 0.5f)
        {
            t.Was = t.Turned = inside;
            return;
        }
        var loud = Math.Clamp(0.65f + MathF.Abs(inside - t.Was) / MathF.Max(note.Dt, 0.001f) * 0.6f, 0.65f, 1.2f);
        var way = Turned(t, inside, 0.004f);
        // Going in counts from just before it's in.
        if (way == 0 || inside <= (way == 1 ? -0.03f : 0f)) return;
        if (tits)
        {
            if (config.SndTitsOn) Play(BodySound.Stroke, note.HoleAt, config.SndTitsVolume * loud, HeardWithin(config.SndTitsFar, 5f), way: way, echo: config.RoomEcho);
            return;
        }
        if (way != 2) return;
        // The wetter it's got, the more often and the louder.
        var wet = Wetness((note.Receiver, note.Spot), WetPerStroke);
        if (config.SndSquelchOn && random.NextSingle() < 0.35f + 0.65f * wet)
            Play(BodySound.Squelch, note.HoleAt, config.SndSquelchVolume * loud * (0.45f + 0.55f * wet), HeardWithin(config.SndSquelchFar, 3f), echo: config.RoomEcho);
    }

    /// A hand stroking or fingering, every frame: each turn up or down a shaft is a stroke, each push in a finger's.
    private void OnHand(DpsHand hand)
    {
        if (!config.BodySoundsOn || !float.IsFinite(hand.Grip)) return;
        if (hand.Finger && hand.In)
        {
            if (fingersIn.Count > 32) fingersIn.Clear();
            fingersIn[hand.Giver] = reactions.Now;
        }
        if (!hand.Finger) ShaftAt(hand.Giver, hand.At, hand.Receiver, hand.Side == 0 ? Spot.LeftHand : Spot.RightHand);
        if (Track(hands, (hand.Giver, hand.Receiver, hand.Side), hand.Grip) is not { } t) return;
        var loud = Math.Clamp(0.7f + hand.StrokesPerMinute / 300f, 0.7f, 1.15f);
        // A hand that's moving, not one held still at a high speed: its rate carries the moans and the face.
        if (MathF.Abs(hand.Grip - t.Was) > 0.0001f && float.IsFinite(hand.StrokesPerMinute) && (!hand.Finger || hand.In))
        {
            if (strokeRates.Count > 32) strokeRates.Clear();
            strokeRates[hand.Giver] = (hand.StrokesPerMinute, reactions.Now);
        }
        var dt = MathF.Max(hand.Dt, 0.001f);
        t.Speed += ((hand.Grip - t.Was) / dt - t.Speed) * (1f - MathF.Exp(-dt * 4f));
        // In is toward the base for a hand, deeper for fingers.
        var way = Turned(t, hand.Finger ? hand.Grip : -hand.Grip, hand.Finger ? 0.05f : 0.03f, hand.Grip);
        if (way == 0) return;
        if (hand.Finger)
        {
            if (way == 1 && config.SndFingerOn) Play(BodySound.Finger, hand.At, config.SndFingerVolume * loud, HeardWithin(config.SndFingerFar, 5f), echo: config.RoomEcho);
        }
        else if (config.SndStrokeOn)
            Play(BodySound.Stroke, hand.At, config.SndStrokeVolume * loud, HeardWithin(config.SndStrokeFar, 8f), way: way, echo: config.RoomEcho);
        // The one it's done to moans once a stroke, at its deepest.
        if (way == 2 && (!hand.Finger || hand.In)) Moaned(hand.Giver, hand.Receiver, 0.4f + Math.Clamp(MathF.Abs(t.Speed) / 3f, 0f, 1.5f) * 0.6f);
    }

    /// What's known of something moving, or null when it's only just begun (or begun again after a second).
    private Turning? Track<T>(Dictionary<T, Turning> all, T key, float at) where T : notnull
    {
        var now = reactions.Now;
        if (all.TryGetValue(key, out var t) && now - t.Seen <= 1.0)
        {
            t.Seen = now;
            return t;
        }
        if (all.Count > 32) all.Clear();
        all[key] = new Turning { Was = at, Turned = float.NaN, Seen = now };
        return null;
    }

    /// Whether it turned round just now, by more than <paramref name="least"/>: 1 going in, 2 coming back, 0 not.
    private static int Turned(Turning t, float inward, float least, float? was = null)
    {
        t.Was = was ?? inward;
        if (float.IsNaN(t.Turned)) t.Turned = inward;
        var now = t.Way != 1 && inward > t.Turned + least ? 1 : t.Way != 2 && inward < t.Turned - least ? 2 : 0;
        if (now != 0) t.Way = now;
        t.Turned = t.Way switch { 1 => MathF.Max(t.Turned, inward), 2 => MathF.Min(t.Turned, inward), _ => t.Turned };
        return now;
    }

    private float Wetness((nint, Spot) hole, float add)
    {
        var now = reactions.Now;
        var (wet, at) = holeWet.TryGetValue(hole, out var known) ? known : (0f, now);
        wet = Math.Clamp(wet - (float)(now - at) / WetDriesIn + add, 0f, 1f);
        if (holeWet.Count > 32) holeWet.Clear();
        holeWet[hole] = (wet, now);
        return wet;
    }

    // ---------------------------------------------------------------- the framework tick

    public void Tick()
    {
        Settings.Note(reactions.LocalActor);
        if (!config.BodySoundsOn)
        {
            wanted.Clear();
            moanImpacts.Clear();
            moanPeaks.Clear();
            if (Faces is { Activity.Count: > 0 } quiet) quiet.Activity = [];
            mouthStrokes.Clear();
            throats.Clear();
            output.RestWhenIdle();
            return;
        }
        try
        {
            if (dps.Links.Count > 0) WarmFor();
            MouthSounds();
            Moans();
            if (wanted.IsEmpty && dps.Links.Count == 0)
            {
                output.RestWhenIdle();
                return;
            }
            output.Watch();
            HushAsGame();
            while (wanted.TryDequeue(out var sound)) Start(sound);
        }
        catch (Exception ex)
        {
            // Once per kind of failure: this runs every frame.
            if (ex.Message != lastError) Plugin.Log.Warning($"[sound] {ex}");
            lastError = ex.Message;
        }
    }

    /// The output opened and the sounds of what's going on made as it starts, so the first of them aren't lost.
    private void WarmFor()
    {
        output.Warm();
        foreach (var link in dps.Links)
        {
            if (Settings.VoiceOf(link.Giver) is { On: true } giver) bank.Warm(BodySound.Moan, giver.Voice);
            if (Settings.VoiceOf(link.Receiver) is { On: true } receiver) bank.Warm(BodySound.Moan, receiver.Voice);
            if (link.Fingers) bank.Warm(BodySound.Finger, 0);
            else if (link.Licks) bank.Warm(BodySound.Lick, 0);
            else if (link.Spot == Spot.Mouth)
            {
                var sort = Settings.SoundsMale(link.Receiver) ? SoundSynth.MaleFrom : 0;
                for (var i = 0; i < 3; i++) bank.Warm(BodySound.Suck, sort + i);
                for (var i = 0; i < 5; i++) bank.Warm(BodySound.Gag, sort + i);
            }
            else if (BodySpots.IsHand(link.Spot) || link.Spot == Spot.Breasts) bank.Warm(BodySound.Stroke, 0);
            else
            {
                bank.Warm(BodySound.Impact, Settings.ImpactOf(link.Receiver).Sound);
                bank.Warm(BodySound.Squelch, 0);
                bank.Warm(BodySound.Throb, 0);
            }
        }
    }

    /// The strokes into mouths and licks since: one sound at a time from each, a breath between. Past where the throat
    /// starts it mostly gags, before it sucks.
    private void MouthSounds()
    {
        var now = reactions.Now;
        while (mouthStrokes.TryDequeue(out var s))
        {
            if (!DpsState.Alive(s.Receiver) || BodyRegistry.DrawnLalafell(s.Receiver)) continue;
            if (mouthBusy.TryGetValue(s.Receiver, out var until) && now < until) continue;
            BodySound kind;
            float volume;
            var style = 0;
            if (float.IsNaN(s.Inside))
            {
                volume = oral.SetOf(s.Receiver).LickVolume;
                if (volume <= 0.001f || random.NextDouble() > 0.7) continue;
                kind = BodySound.Lick;
            }
            else
            {
                var set = Settings.MouthOf(s.Receiver);
                var sucks = set.Sucks && set.SuckVolume > 0.001f;
                var gag = set.Gags && set.GagVolume > 0.001f && s.Inside >= reactions.SettingsOf(s.Receiver).ThroatDepths().From && (!sucks || random.NextDouble() < 0.75);
                if ((!gag && !sucks) || random.NextDouble() > (gag ? 0.85 : 0.7)) continue;
                kind = gag ? BodySound.Gag : BodySound.Suck;
                volume = gag ? set.GagVolume : set.SuckVolume;
                var either = random.Next(2);
                style = gag
                    ? s.Speed > 0.9f ? either : s.Speed > 0.5f ? 1 + either : s.Speed > 0.25f ? 2 + either : 3 + either
                    : s.Speed > 0.5f ? 1 + either : random.Next(3);
                if (Settings.SoundsMale(s.Receiver)) style += SoundSynth.MaleFrom;
            }
            // A long one cut short of the next stroke: no more than most of a second over it.
            if (bank.Take(kind, style) is not { } clip) continue;
            if (mouthBusy.Count > 32) mouthBusy.Clear();
            mouthBusy[s.Receiver] = now + Math.Min(clip.Length / (double)SoundSynth.Rate, 0.9) + 0.05;
            Start(clip, new Wanted(kind, style, 0, HeadOf(s.Receiver), Math.Clamp(volume, 0f, 2f) * Vary(), HeardWithin(config.MouthFar, 10f),
                Settings.ImpactOf(s.Receiver).Echo, false));
        }
    }

    /// Whoever's in it, with their moans on: likely after an impact, the likelier the harder; a pause after each; and one
    /// now and then with nothing going on. Nobody with it in their mouth, or whose hand or breasts it's on.
    private void Moans()
    {
        var now = reactions.Now;
        var inIt = new HashSet<nint>();
        foreach (var link in dps.Links)
        {
            if (!link.Fingers || (fingersIn.TryGetValue(link.Giver, out var at) && now - at < 0.5)) inIt.Add(link.Giver);
            if (link.Spot is Spot.Pussy or Spot.Anus) inIt.Add(link.Receiver);
        }
        // Only the playing clip is kept when a contact drops out for a moment: a change of partner mustn't start a
        // voice again that's still heard.
        List<nint>? gone = null;
        foreach (var (actor, v) in throats)
            if (!inIt.Contains(actor))
            {
                v.Pause();
                if (now >= v.ClipEnd) (gone ??= []).Add(actor);
            }
        if (gone != null)
            foreach (var actor in gone) throats.Remove(actor);
        foreach (var actor in inIt)
            if (actor != 0 && !throats.ContainsKey(actor) && DpsState.Alive(actor) && !BodyRegistry.DrawnLalafell(actor))
                throats[actor] = new MoanVoice(now, random);
        while (moanImpacts.TryDequeue(out var hit))
            if (inIt.Contains(hit.Actor) && throats.TryGetValue(hit.Actor, out var v)) v.Impact(now, hit.Partner, hit.Speed, hit.Depth);
        while (moanPeaks.TryDequeue(out var cue))
            if (inIt.Contains(cue.Actor) && throats.TryGetValue(cue.Actor, out var v)) v.Peak(cue.Start, cue.Receiver);
        if (inIt.Count == 0 && (Faces?.Activity.Count ?? 0) == 0) return;

        sequence.Clear();
        foreach (var actor in inIt)
            if (RoomBeforePeak?.Invoke(actor) != null || MathF.Abs((MoanPaceOf?.Invoke(actor) ?? 1f) - 1f) > 0.001f) sequence.Add(actor);
        var activity = new Dictionary<nint, (float Stroke, float Energy)>(inIt.Count);
        foreach (var actor in inIt)
        {
            if (!throats.TryGetValue(actor, out var v)) continue;
            if (!DpsState.Alive(actor) || BodyRegistry.DrawnLalafell(actor))
            {
                v.Pause();
                continue;
            }
            var set = Settings.VoiceOf(actor);
            var pace = MathF.Max(MoanPaceOf?.Invoke(actor) ?? 1f, 0.1f);
            var stroke = strokeRates.TryGetValue(actor, out var rate) && now - rate.At < 0.16 ? rate.Rate : 0f;
            var due = v.Due(now, set.Rate, pace, stroke, random);
            activity[actor] = (stroke, v.Energy);
            if (!set.On || set.Volume <= 0.001f)
            {
                v.Pause();
                continue;
            }
            if (!due || v.Stagger(actor, now, throats, sequence, random)) continue;
            // Room is left for the first wave of a climax that's known to be coming.
            var room = RoomBeforePeak?.Invoke(actor) ?? double.PositiveInfinity;
            if (bank.Take(BodySound.Moan, set.Voice) is not { Length: > 0 } clip)
            {
                v.BreatheUntil(now + 0.25);
                continue;
            }
            var length = clip.Length / (double)SoundSynth.Rate;
            if (length > room)
            {
                v.BreatheUntil(now + Math.Clamp(room, 0.05, 1.5));
                continue;
            }
            v.Started(now, length, set.Rate, pace, random);
            Faces?.Voice(actor, now, clip);
            // The takes here aren't graded by how strong they are, so the moment's energy is only in how loud it is.
            var gain = 0.78f + 0.22f * v.TakeEnergy + 0.08f * random.NextSingle();
            Start(clip, new Wanted(BodySound.Moan, set.Voice, 0, HeadOf(actor), Math.Clamp(set.Volume, 0f, 2f) * gain, HeardWithin(config.MoanFar, 13f),
                Settings.ImpactOf(actor).Echo, true));
        }
        if (Faces is { } faces) faces.Activity = activity;
    }

    private float Vary() => 0.85f + 0.3f * random.NextSingle();

    /// Where someone's head is (world); in the ears if they aren't drawn.
    public static Vector3? HeadOf(nint actor)
    {
        if (!DpsState.Alive(actor) || Body.ForReading(actor) is not { } body) return null;
        return body.Read("j_kao", out var at, out _)
            ? body.RootAt + Vector3.Transform(at * body.RootScale, body.RootTurn)
            : body.RootAt + Vector3.UnitY * 1.5f * body.RootScale.Y;
    }

    // ---------------------------------------------------------------- played

    private void Start(in Wanted sound)
    {
        if (bank.Take(sound.Kind, sound.Style, sound.Way) is { } clip) Start(clip, sound);
    }

    private void Start(float[] clip, in Wanted sound)
    {
        var gain = sound.Volume * Math.Clamp(config.BodySoundVolume, 0f, 2f) * GameVolume(sound.Voice);
        float pan = 0f, share = 0f;
        var general = Math.Clamp(config.BodySoundDistance, 5f, 35f);
        if (sound.At is { } spot && DpsState.CameraPosition(out var camera))
        {
            var distance = Vector3.Distance(camera, spot);
            share = Math.Clamp(distance / general, 0f, 1f);
            if (sound.Far is { } far)
            {
                // Full only right up close, then dropping off quickly: gone at the distance.
                var near = MathF.Min(1f, far * 0.15f);
                var left = Math.Clamp(1f - (distance - near) / MathF.Max(far - near, 0.01f), 0f, 1f);
                gain *= left * left;
            }
            else
            {
                var near = general * 0.1f;
                gain *= Math.Clamp(1f - (distance - near) / (general - near), 0f, 1f);
            }
            if (Plugin.GameGui.WorldToScreen(spot, out var screen) && ImGui.GetMainViewport().Size.X is > 0f and var width)
                pan = Math.Clamp(screen.X / width * 2f - 1f, -1f, 1f) * Pan;
        }
        if (!(gain > 0.001f)) return;
        // The room: duller and more of it further off.
        var (smooth, send) = (1f, 0f);
        if (sound.Echo)
        {
            smooth = Math.Clamp(1f - MathF.Exp(-MathF.Tau * (18000f + (FarCutoff - 18000f) * share * Muffle) / SoundSynth.Rate), 0.01f, 1f);
            send = 1f + FarReverb * share;
        }
        output.Play(clip, gain, pan, sound.Voice, smooth, send);
        LastPlayed = sound.Kind;
    }

    /// The game's own loudness: master times sound effects, or voices; nothing if either is muted, 1 if it can't be read.
    private static float GameVolume(bool voice)
    {
        var system = Plugin.GameConfig.System;
        if ((system.TryGet("IsSndMaster", out bool masterOff) && masterOff) || (system.TryGet(voice ? "IsSndVoice" : "IsSndSe", out bool off) && off)) return 0f;
        var volume = 1f;
        if (system.TryGet("SoundMaster", out uint master)) volume *= master / 100f;
        if (system.TryGet(voice ? "SoundVoice" : "SoundSe", out uint part)) volume *= part / 100f;
        return Math.Clamp(volume, 0f, 1f);
    }

    /// Tabbed out: quiet where the game keeps its own quiet (System Configuration, Sound: play while inactive).
    private void HushAsGame()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        if (process == (uint)Environment.ProcessId)
        {
            output.SetHush(false, false);
            return;
        }
        static bool Always(string option) => !Plugin.GameConfig.System.TryGet(option, out bool always) || always;
        var master = Always("IsSoundAlways");
        output.SetHush(!master || !Always("IsSoundSeAlways"), !master || !Always("IsSoundVoiceAlways"));
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);
}
