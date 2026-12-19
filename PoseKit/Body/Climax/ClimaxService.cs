using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;
using PoseKit.Body.Sounds;
using PoseKit.Sync;

namespace PoseKit.Body.Climax;

/// <summary>
/// The climax, as the heart starts it: in a DPS the sequence (both animations sped up on this screen, held deep as they
/// come, rested, back at it) with both characters coming at "came"; or this player coming alone, the DPS going on. The
/// partner's screen gets one event per climax (<c>cx</c> the sequence, <c>cl</c> coming alone, <c>cc</c> cleaned) and
/// plays the rest by its own clock. Framework thread.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): TimelineSequence.cs, ClimaxHeart.cs,
/// Climax.cs.</remarks>
public sealed class ClimaxService : IDisposable
{
    private readonly BoneStage boneStage;
    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly BodyRegistry registry;
    private readonly CumStage stage;
    private readonly BodyClimax body;
    private readonly ShaftClimax shaft;
    private readonly CumEyes eyes;
    private readonly PenisSoft penisSoft;
    private readonly BodyReactions reactions;
    private readonly BodySounds sounds;
    private readonly BodySync sync;
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private readonly Dictionary<nint, float> ownSpeeds = [];
    private readonly List<nint> controls = [];
    private readonly Dictionary<nint, double> shaftUntil = [];
    private readonly List<(nint Actor, double At, int Next)> aloneBeats = [];
    private readonly DepthTrack track = new();
    private DpsLink? trackLink;
    private float depthNow = float.NaN;
    private double seqAt = -1, cameAt = -1, strainAt, readyAt;
    private int seqPart = -1, beatTaker, beatGiver;
    private bool seqCame;
    private float holdFrom, holdTo, pace = 1f;
    private nint seqGiver, seqTaker, paceA, paceB;

    public ClimaxService(BoneStage boneStage, DpsState state, DpsSessions dps, BodyRegistry registry, CumStage stage, BodyClimax body, ShaftClimax shaft,
        CumEyes eyes, PenisSoft penisSoft, BodyReactions reactions, BodySounds sounds, BodySync sync)
    {
        this.boneStage = boneStage;
        this.state = state;
        this.dps = dps;
        this.registry = registry;
        this.stage = stage;
        this.body = body;
        this.shaft = shaft;
        this.eyes = eyes;
        this.penisSoft = penisSoft;
        this.reactions = reactions;
        this.sounds = sounds;
        this.sync = sync;
        state.DepthChanged += OnDepth;
        dps.Ended += OnDpsEnded;
        sounds.MoanPaceOf = PaceOf;
        sync.OnEvent("cx", _ => PartnerSequence());
        sync.OnEvent("cl", PartnerAlone);
        sync.OnEvent("cc", _ => PartnerCleaned());
    }

    public void Dispose()
    {
        StopSequence();
        state.DepthChanged -= OnDepth;
        dps.Ended -= OnDpsEnded;
    }

    private double Now => clock.Elapsed.TotalSeconds;
    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    /// A shaft came (who, inside or not) or a body did: for the fluids.
    public event Action<nint, bool>? ShaftCame;

    /// Someone was cleaned up on this screen (0: everything): what the fluids kept of them goes too.
    public event Action<nint>? Cleaned;

    /// Nothing of the climax for Lalafells, nor while Slappy &amp; Grabby does it itself.
    public bool Available => Me is var me && me != 0 && !BodyRegistry.DrawnLalafell(me) && !boneStage.SteppingAside && !boneStage.Failed;

    public bool InDps => dps.Active && state.Links.Count > 0;
    public bool SequenceOn => seqAt >= 0;
    public string PartName => seqPart >= 0 && seqPart < SequenceMath.Parts.Length ? SequenceMath.Parts[seqPart].Name : "";

    /// This player's shaft or body is coming now.
    public bool Coming(nint actor) => body.Coming(actor) || (shaftUntil.TryGetValue(actor, out var until) && Now < until);

    /// The sequence building: how much of the build is left (1 just started, 0 coming), or -1.
    public float ToCome => SequenceOn && Now - seqAt < SequenceMath.Build ? 1f - (float)((Now - seqAt) / SequenceMath.Build) : -1f;

    /// The wait after a sequence: how much is left (1..0), or 0 when the heart can be clicked again.
    public float WaitLeft => InDps && Now < readyAt ? (float)Math.Clamp((readyAt - Now) / SequenceMath.Wait, 0, 1) : 0f;

    public bool HasPenis(nint actor) => registry.HasPenis(actor);

    /// Some of the cum is on this player.
    public bool Dirty => Me is var me && me != 0 && stage.OnBody(me);

    /// Any cum anywhere on this screen.
    /// The climax starting now comes from the heart's Cum (this player's or the partner's): no milk with it, that's
    /// Shoot milk (S&amp;G's fromHeartButton).
    public bool FromHeart { get; private set; }

    public bool AnyCum => stage.Cum.KeptCount > 0 || stage.Cum.Shooting(stage.Now);

    // ---------------------------------------------------------------- what the heart does

    /// The heart clicked (or its key, or /posekit climax): in a DPS the sequence, on both screens; otherwise this player
    /// comes. Nothing while a sequence or a climax runs, nor during the wait after one.
    public void Heart()
    {
        if (!Available) return;
        if (!InDps)
        {
            ComeAlone();
            return;
        }
        if (SequenceOn || Coming(Me) || Now < readyAt) return;
        StartSequence();
        sync.SendEvent("cx");
    }

    /// The heart's Cum: this player comes alone, the DPS going on as it was. With an aim, every shot is thrown to land
    /// there (on <paramref name="aimOn"/>'s skin at <paramref name="aimLocal"/> in their own space, or on the floor).
    public bool ComeAlone(Vector3? aimAt = null, nint aimOn = 0, Vector3 aimLocal = default) => ComeAlone(aimAt, aimOn, aimLocal, false);

    /// Between a pair of breasts, coming waits while they go quicker (the titjob's); null: none of that.
    public Func<nint, Action, bool>? ComeLater { get; set; }

    private bool ComeAlone(Vector3? aimAt, nint aimOn, Vector3 aimLocal, bool waited)
    {
        var me = Me;
        if (!Available || Coming(me)) return false;
        var link = LinkOf(me);
        var (shaftWay, bodyComes) = ClimaxMath.Alone(link, link?.Giver == me, registry.HasPenis(me));
        if (shaftWay == 0 && !bodyComes) return false;
        var aimed = shaftWay == 1 && aimAt is { } at;
        // The partner is told now either way: their screen waits by itself too.
        if (!waited) SendAlone(me, shaftWay, bodyComes, aimed, aimAt, aimOn, aimLocal);
        if (!waited && shaftWay != 0 && ComeLater?.Invoke(me, () => ComeAlone(aimAt, aimOn, aimLocal, true)) == true) return true;
        FromHeart = true;
        try
        {
            if (bodyComes) body.Start(me);
            if (aimed) stage.SetAim(me, aimAt!.Value, aimOn, aimLocal, Cum.ClimaxLength + 1.2);
            if (shaftWay != 0) Shaft(me, shaftWay == 2);
        }
        finally
        {
            FromHeart = false;
        }
        aloneBeats.Add((me, Now, 0));
        return true;
    }

    // With or without a DPS: two paired players just standing see each other's cum too.
    private void SendAlone(nint me, int shaftWay, bool bodyComes, bool aimed, Vector3? aimAt, nint aimOn, Vector3 aimLocal)
    {
        var partner = dps.PartnerActor;
        if (partner == 0) return;
        if (aimed)
        {
            // On the sender (1), on the receiver (2), or a spot in the world (0).
            var who = aimOn == me ? 1 : aimOn == partner ? 2 : 0;
            var p = who == 0 ? aimAt!.Value : aimLocal;
            sync.SendEvent("cl", shaftWay.ToString(), bodyComes ? "1" : "0", who.ToString(), N(p.X), N(p.Y), N(p.Z));
        }
        else sync.SendEvent("cl", shaftWay.ToString(), bodyComes ? "1" : "0");
    }

    /// Clean up: the cum on this player's body gone, on both screens.
    public void CleanUp()
    {
        var me = Me;
        if (me == 0) return;
        stage.Cum.CleanBody(me);
        eyes.Clear(me);
        Cleaned?.Invoke(me);
        sync.SendEvent("cc");
    }

    /// Clean all: every bit of cum on this screen gone, and this player clean on the partner's too.
    public void CleanAll()
    {
        stage.Cum.Clear();
        eyes.Clear();
        Cleaned?.Invoke(0);
        sync.SendEvent("cc");
    }

    /// Debug: one character's shaft or body comes on this screen, no DPS needed, nothing sent.
    public void TestShaft(nint actor, bool inside) => Shaft(actor, inside);

    public void TestBody(nint actor) => body.Start(actor);

    /// Debug: the sequence, the hold's depth track and the cum, in a line.
    public string Status =>
        $"{(SequenceOn ? $"{PartName} {Now - seqAt:0.0}/{SequenceMath.Total:0} s" : "no sequence")}; depth track {track.Frames} frames" +
        $"{(track.Whole ? $", whole, a thrust {track.Thrust()} frames" : ", not whole yet")}; cum kept {stage.Cum.KeptCount}";

    // ---------------------------------------------------------------- the partner's events

    private void PartnerSequence()
    {
        if (!Available || !InDps || SequenceOn || Now < readyAt) return;
        StartSequence();
    }

    private void PartnerAlone(string[] args)
    {
        var partner = dps.PartnerActor;
        if (!Available || partner == 0 || BodyRegistry.DrawnLalafell(partner) || args.Length < 2) return;
        if (!int.TryParse(args[0], out var shaftWay) || shaftWay is < 0 or > 2) return;
        PartnerAloneNow(partner, shaftWay, args, false);
    }

    private void PartnerAloneNow(nint partner, int shaftWay, string[] args, bool waited)
    {
        if (!waited && shaftWay != 0 && ComeLater?.Invoke(partner, () =>
            {
                if (dps.PartnerActor == partner && Available) PartnerAloneNow(partner, shaftWay, args, true);
            }) == true) return;
        FromHeart = true;
        try
        {
            PartnerComes(partner, shaftWay, args);
        }
        finally
        {
            FromHeart = false;
        }
        aloneBeats.Add((partner, Now, 0));
    }

    private void PartnerComes(nint partner, int shaftWay, string[] args)
    {
        if (args[1] == "1") body.Start(partner);
        if (shaftWay == 1 && args.Length >= 6 && int.TryParse(args[2], out var who) && BodySync.TryNumber(args[3], out var x)
            && BodySync.TryNumber(args[4], out var y) && BodySync.TryNumber(args[5], out var z))
        {
            var p = new Vector3(x, y, z);
            var on = who == 1 ? partner : who == 2 ? Me : 0;
            if (on == 0) stage.SetAim(partner, p, 0, default, Cum.ClimaxLength + 1.2);
            else if (BodyReactions.Root(on, out var rootAt, out var rootTurn, out var scale) && p.Length() < 3f)
                stage.SetAim(partner, rootAt + Vector3.Transform(p * MathF.Max(scale.Y, 0.01f), rootTurn), on, p, Cum.ClimaxLength + 1.2);
        }
        if (shaftWay != 0) Shaft(partner, shaftWay == 2);
    }

    private void PartnerCleaned()
    {
        var partner = dps.PartnerActor;
        if (partner == 0) return;
        stage.Cum.CleanBody(partner);
        eyes.Clear(partner);
        Cleaned?.Invoke(partner);
    }

    // ---------------------------------------------------------------- coming

    private DpsLink? LinkOf(nint actor)
    {
        if (!dps.Active) return null;
        foreach (var link in state.Links)
            if (link.Giver == actor || link.Receiver == actor) return link;
        return null;
    }

    /// A shaft comes: six throbs, shots unless it's inside; it goes soft after, and a hole it came in stays open a while.
    private void Shaft(nint actor, bool inside)
    {
        if (actor == 0 || !registry.HasPenis(actor) || BodyRegistry.DrawnLalafell(actor)) return;
        if (shaftUntil.TryGetValue(actor, out var until) && Now < until) return;
        if (shaftUntil.Count > 16) shaftUntil.Clear();
        shaftUntil[actor] = Now + Cum.ClimaxLength;
        stage.Start(actor, inside);
        penisSoft.Came(actor);
        if (inside) shaft.CameIn(actor);
        ShaftCame?.Invoke(actor, inside);
    }

    /// The sequence reached "came": both characters come as the link has them.
    private void ComeTogether()
    {
        seqGiver = seqTaker = 0;
        if (!dps.Active) return;
        foreach (var link in state.Links)
        {
            if (seqGiver == 0) (seqGiver, seqTaker) = link.Licks || link.Fingers ? (link.Receiver, link.Giver) : (link.Giver, link.Receiver);
            var who = ClimaxMath.Together(link, registry.HasPenis(link.Giver), registry.HasPenis(link.Receiver));
            if (who.GiverBody && !body.Coming(link.Giver)) body.Start(link.Giver);
            if (who.ReceiverBody && !body.Coming(link.Receiver)) body.Start(link.Receiver);
            if (who.GiverShaft) Shaft(link.Giver, who.GiverInside);
            if (who.ReceiverShoots) Shaft(link.Receiver, false);
        }
    }

    // ---------------------------------------------------------------- the sequence

    private void StartSequence()
    {
        if (SequenceOn) StopSequence();
        seqAt = Now;
        seqPart = -1;
        seqCame = false;
        cameAt = -1;
        ownSpeeds.Clear();
    }

    /// Ends the sequence and plays each animation on at its own speed again (only what's still playing).
    public void StopSequence()
    {
        if (!SequenceOn) return;
        if (!seqCame) readyAt = Now + SequenceMath.Wait;
        seqAt = -1;
        seqPart = -1;
        cameAt = -1;
        pace = 1f;
        paceA = paceB = 0;
        controls.Clear();
        var me = Me;
        if (me != 0) LoopReader.BaseControls(me, controls, out _, out _);
        var partner = dps.PartnerActor;
        if (partner != 0 && DpsState.Alive(partner)) LoopReader.BaseControls(partner, controls, out _, out _);
        // One first seen while held has no own speed remembered: it mustn't be left standing still.
        foreach (var control in controls)
            if (ownSpeeds.TryGetValue(control, out var speed)) LoopReader.SetSpeed(control, speed);
            else if (LoopReader.SpeedOf(control) == 0f) LoopReader.SetSpeed(control, 1f);
        ownSpeeds.Clear();
    }

    private void OnDpsEnded(DpsLink link, string why)
    {
        StopSequence();
        trackLink = null;
    }

    private void OnDepth(DpsDepth note)
    {
        if (note.Weight >= 0.5f && float.IsFinite(note.DepthMetres)) depthNow = note.DepthMetres;
    }

    private float PaceOf(nint actor)
    {
        if (SequenceOn && (actor == paceA || actor == paceB)) return pace;
        return 1f;
    }

    public void Tick()
    {
        var now = Now;
        var me = Me;
        if (!Available)
        {
            StopSequence();
            aloneBeats.Clear();
            depthNow = float.NaN;
            return;
        }
        Track(me);
        UpdateSequence(me, now);
        // Coming alone: a face and a moan on each throb.
        for (var i = aloneBeats.Count - 1; i >= 0; i--)
        {
            var (actor, at, next) = aloneBeats[i];
            while (next < Cum.Pulses.Length && now >= at + Cum.Pulses[next])
            {
                reactions.FaceDrive(actor, 1f, 1);
                sounds.MoanNow(actor);
                next++;
            }
            if (next >= Cum.Pulses.Length) aloneBeats.RemoveAt(i);
            else aloneBeats[i] = (actor, at, next);
        }
    }

    /// The depth of the running loop, frame by frame, for the hold.
    private void Track(nint me)
    {
        var depth = depthNow;
        depthNow = float.NaN;
        var link = LinkOf(me);
        if (link == null || SequenceOn && seqPart >= 0 && SequenceMath.Parts[seqPart].Held) return;
        controls.Clear();
        if (!LoopReader.BaseControls(me, controls, out var time, out var length) || length <= 0) return;
        var frames = Math.Max(1, (int)MathF.Round(length * SequenceMath.Fps));
        if (frames != track.Frames || link != trackLink)
        {
            track.Reset(frames);
            trackLink = link;
        }
        if (float.IsFinite(depth)) track.Note(time * SequenceMath.Fps, depth);
    }

    private void UpdateSequence(nint me, double now)
    {
        if (!SequenceOn) return;
        controls.Clear();
        if (!InDps || !LoopReader.BaseControls(me, controls, out var time, out var length) || length <= 0)
        {
            StopSequence();
            return;
        }
        var partner = dps.PartnerActor;
        if (partner != 0 && DpsState.Alive(partner)) LoopReader.BaseControls(partner, controls, out _, out _);
        else partner = 0;
        var part = SequenceMath.PartAt(now - seqAt, out var into);
        if (part < 0)
        {
            StopSequence();
            return;
        }
        var p = SequenceMath.Parts[part];
        Mood(me, partner, p, part, now);
        foreach (var control in controls)
            if (!ownSpeeds.ContainsKey(control) && LoopReader.SpeedOf(control) is var speed && float.IsFinite(speed) && speed > 0) ownSpeeds[control] = speed;
        var frames = Math.Max(1, (int)MathF.Round(length * SequenceMath.Fps));
        var frameNow = time * SequenceMath.Fps;
        if (part != seqPart)
        {
            seqPart = part;
            if (p.Held)
            {
                // Forward, round the loop, never backward; with no depth seen for a whole loop, where it is.
                var target = track.Frames == frames ? track.Deepest((int)frameNow) : (int)frameNow;
                holdFrom = frameNow;
                holdTo = target == (int)frameNow ? frameNow : target < frameNow ? target + frames : target;
                cameAt = now;
                beatTaker = beatGiver = 0;
                seqCame = true;
                readyAt = now + SequenceMath.Wait;
                ComeTogether();
            }
        }
        if (!p.Held)
        {
            var speed = SequenceMath.Speed(part, into);
            foreach (var control in controls) LoopReader.SetSpeed(control, (ownSpeeds.TryGetValue(control, out var own) ? own : 1f) * speed);
            return;
        }
        var at = SequenceMath.HeldFrame(holdFrom, holdTo, into, p.Length, Math.Max(body.TimeOf(seqTaker), body.TimeOf(seqGiver)));
        var seconds = (at % frames + frames) % frames / SequenceMath.Fps;
        foreach (var control in controls) LoopReader.Hold(control, seconds);
    }

    /// The faces and moans going with it: how far gone, how often they moan, and coming, a face and a moan on each beat:
    /// the taker's on each of their waves, the giver's on each throb.
    private void Mood(nint me, nint partner, SequencePart p, int part, double now)
    {
        paceA = me;
        paceB = partner;
        pace = p.Moans;
        reactions.FaceDrive(me, p.Mood);
        reactions.FaceDrive(partner, p.Mood);
        if (part == SequenceMath.AboutToCome && now >= strainAt)
        {
            strainAt = now + 0.4;
            reactions.FaceDrive(me, p.Mood, 3);
            reactions.FaceDrive(partner, p.Mood, 3);
        }
        if (cameAt < 0) return;
        var since = now - cameAt;
        while (beatTaker < ClimaxMath.Waves.Length && since >= ClimaxMath.BodyBuild + ClimaxMath.Waves[beatTaker])
        {
            if (seqTaker != 0)
            {
                reactions.FaceDrive(seqTaker, 1f, 1);
                if (ClimaxMath.WaveStrength[beatTaker] > 0.3f) sounds.MoanNow(seqTaker);
            }
            beatTaker++;
        }
        while (beatGiver < Cum.Pulses.Length && since >= Cum.Pulses[beatGiver])
        {
            if (seqGiver != 0)
            {
                reactions.FaceDrive(seqGiver, 1f, 1);
                if (beatGiver % 2 == 0) sounds.MoanNow(seqGiver);
            }
            beatGiver++;
        }
        // Resting: the glow after, once.
        if (part == SequenceMath.Rest && since > 0)
        {
            reactions.FaceDrive(me, -0.35f, 2);
            reactions.FaceDrive(partner, -0.35f, 2);
            cameAt = -1;
        }
    }

    private static string N(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
