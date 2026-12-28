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

    private readonly List<nint> controls = [];
    private readonly Dictionary<nint, double> shaftUntil = [];
    private readonly Dictionary<nint, double> insideUntil = [];
    private readonly List<(nint Actor, double At, int Next)> aloneBeats = [];
    private readonly DepthTrack track = new();
    private DpsLink? trackLink;
    private float depthNow = float.NaN;
    private double seqAt = -1, cameAt = -1, strainAt, readyAt;
    private int seqPart = -1, beatTaker, beatGiver;
    private bool seqCame;
    private float holdFrom, holdTo, pace = 1f, seqSpeed = 1f, seqBase = 1f;

    /// The one writer of animation speed: the sequence writes through it and builds from its value.
    public required DpsSpeed Speed { get; init; }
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
        sounds.RoomBeforePeak = RoomBeforePeak;
        sync.OnEvent("cx", _ => PartnerSequence());
        sync.OnEvent("cl", PartnerAlone);
        sync.OnEvent("cc", _ => PartnerCleaned());
        // Watched bodies (seen-by-others): the same three, drawn between the two of them and never sent on.
        sync.OnWatched("cx", (who, with, _) => WatchedSequence(who, with));
        sync.OnWatched("cl", WatchedComes);
        sync.OnWatched("cc", (who, _, _) => WatchedCleaned(who));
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

    public bool InDps => dps.Active && (Grouped ? PickedLinks().Count > 0 : state.Links.Count > 0);

    /// In a group the sequence is the picked member's DPS alone: this player's other sessions and the members' own go on
    /// as they are.
    private bool Grouped => sync.MemberActors.Length > 1;
    private readonly List<DpsLink> pickedLinks = [];

    private List<DpsLink> PickedLinks()
    {
        pickedLinks.Clear();
        var (me, partner) = (Me, dps.PartnerActor);
        if (partner == 0) return pickedLinks;
        foreach (var link in state.OwnLinks)
            if ((link.Giver == me && link.Receiver == partner) || (link.Giver == partner && link.Receiver == me)) pickedLinks.Add(link);
        return pickedLinks;
    }
    public bool SequenceOn => seqAt >= 0;
    /// How much faster than the DPS's own speed the sequence plays the animations now (1: not building); a bob takes half
    /// of it (S&amp;G's seqOralPace).
    public float SequenceSpeed => SequenceOn ? seqSpeed : 1f;

    /// A shaft coming in what it's in right now: its throbs going, not shot out. A bob goes down and holds for it.
    public bool ShaftComingInside(nint actor) => actor != 0 && insideUntil.TryGetValue(actor, out var until) && Now < until;

    public string PartName => seqPart >= 0 && seqPart < SequenceMath.Parts.Length ? SequenceMath.Parts[seqPart].Name : "";

    /// This player's shaft or body is coming now.
    public bool Coming(nint actor) => body.Coming(actor) || (shaftUntil.TryGetValue(actor, out var until) && Now < until);

    /// The sequence building: how much of the build is left (1 just started, 0 coming), or -1.
    public float ToCome => SequenceOn && Now - seqAt < SequenceMath.Build ? 1f - (float)((Now - seqAt) / SequenceMath.Build) : Solo?.ToCome(Me) ?? -1f;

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
    public bool ComeAlone(Vector3? aimAt = null, nint aimOn = 0, Vector3 aimLocal = default)
    {
        // A hand on oneself and nothing aimed: a climax of one's own, built up to first (S&G's SoloSeqStart). One going
        // already: it comes when it's built.
        if (aimAt == null && Solo is { } solo && Available && !SequenceOn && !Coming(Me))
        {
            if (solo.On(Me)) return false;
            if (solo.TryStart(Me)) return true;
        }
        return ComeAlone(aimAt, aimOn, aimLocal, false);
    }

    /// The climax of one's own (SoloClimax), built up to with a hand on oneself.
    public SoloClimax? Solo { get; set; }

    /// The end of that build: this player's shaft shoots and/or their body comes, on both screens.
    public void ComeSolo(bool shaft, bool bodyComes)
    {
        var me = Me;
        if (!Available || (!shaft && !bodyComes)) return;
        var shaftWay = shaft && registry.HasPenis(me) ? 1 : 0;
        SendAlone(me, shaftWay, bodyComes, false, null, 0, default);
        FromHeart = true;
        try
        {
            if (bodyComes) body.Start(me);
            if (shaftWay != 0) Shaft(me, false);
        }
        finally
        {
            FromHeart = false;
        }
        aloneBeats.Add((me, Now, 0));
    }

    /// A shaft throbbing now, and a moment after: its owner's own hand holds still at the base (S&G's ClimaxHoldsHand).
    public bool ShaftThrobbing(nint actor) => actor != 0 && shaftUntil.TryGetValue(actor, out var until) && Now < until + 0.4;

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
        // With nobody it still goes out: nothing reaches a partner, but those this player shares with see it.
        var partner = dps.PartnerActor;
        if (aimed)
        {
            // On the sender (1), on the receiver (2), or a spot in the world (0).
            var who = aimOn == me ? 1 : partner != 0 && aimOn == partner ? 2 : 0;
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

    /// Water, rain or time took the cum off someone on this screen: what a clean-up ends for them ends here too. Nothing
    /// is sent; the partner's screen sees the water for itself.
    public void CleanedBy(nint actor)
    {
        if (actor == 0) return;
        eyes.Clear(actor);
        Cleaned?.Invoke(actor);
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

    /// Whoever the player is with of their own (a companion, a GPose actor) comes, on this screen: a shaft where it is
    /// (inside, in a DPS that has it in), a body with none. A real partner's climax is theirs to start.
    public void OtherComes()
    {
        var other = dps.PartnerActor;
        if (!Available || other == 0 || dps.Roster is not { Synced: false } || BodyRegistry.DrawnLalafell(other)) return;
        var shaft = registry.HasPenis(other);
        var inside = shaft && LinkOf(other) is { } link && link.Giver == other && !link.NoShaft && link.Spot is Spot.Pussy or Spot.Anus or Spot.Mouth;
        var shaftWay = !shaft ? 0 : inside ? 2 : 1;
        PartnerAloneNow(other, shaftWay, [shaftWay.ToString(), shaft ? "0" : "1"], false);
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

    // ---------------------------------------------------------------- watched bodies (seen-by-others)

    /// A sharing player who is watched comes, as their own <c>cl</c> says: on this screen only, nothing sent.
    /// <paramref name="with"/> is who they are with (0 alone), for a shot aimed at that one.
    private void WatchedComes(nint who, nint with, string[] args)
    {
        if (!Available || who == 0 || who == Me || BodyRegistry.DrawnLalafell(who) || args.Length < 2) return;
        if (!int.TryParse(args[0], out var shaftWay) || shaftWay is < 0 or > 2) return;
        FromHeart = true;
        try
        {
            PartnerComes(who, shaftWay, args, with);
        }
        finally
        {
            FromHeart = false;
        }
        aloneBeats.Add((who, Now, 0));
    }

    /// A watched pair's climax sequence, as far as this screen can play it: both animations sped up through the
    /// build, their faces going with it, both coming at its end, the rest after. It isn't held at the deepest frame
    /// (that is found from the bend on the pair's own screens): the animations nearly stop where they are instead.
    private sealed class WatchedSeq
    {
        public nint A, B, Taker, Giver;
        public double At, CameAt = -1, StrainAt;
        public float Base = 1f;
        public bool Came;
        public int BeatTaker, BeatGiver;
    }

    private readonly List<WatchedSeq> watchedSeqs = [];

    private DpsLink? LinkBetween(nint a, nint b)
    {
        foreach (var link in state.Links)
            if ((link.Giver == a && link.Receiver == b) || (link.Giver == b && link.Receiver == a)) return link;
        return null;
    }

    private void WatchedSequence(nint who, nint with)
    {
        // Both of a pair say it: the first one heard starts it.
        if (!Available || who == 0 || with == 0 || who == Me || with == Me || watchedSeqs.Count >= 6) return;
        if (watchedSeqs.Exists(s => s.A == who || s.B == who || s.A == with || s.B == with)) return;
        if (LinkBetween(who, with) is not { } link) return;
        watchedSeqs.Add(new WatchedSeq { A = who, B = with, Taker = link.Receiver, Giver = link.Giver, At = Now, Base = Speed?.WatchedValue(who) ?? 1f });
    }

    private void EndWatched()
    {
        foreach (var s in watchedSeqs) EndWatched(s);
        watchedSeqs.Clear();
    }

    private void EndWatched(WatchedSeq s)
    {
        Speed?.WatchedSequence(s.A, null);
        Speed?.WatchedSequence(s.B, null);
    }

    private void UpdateWatched(double now)
    {
        for (var i = watchedSeqs.Count - 1; i >= 0; i--)
        {
            var s = watchedSeqs[i];
            var part = SequenceMath.PartAt(now - s.At, out var into);
            if (part < 0 || !sync.IsSeen(s.A) || !sync.IsSeen(s.B) || !DpsState.Alive(s.A) || !DpsState.Alive(s.B) || LinkBetween(s.A, s.B) == null)
            {
                EndWatched(s);
                watchedSeqs.RemoveAt(i);
                continue;
            }
            var p = SequenceMath.Parts[part];
            reactions.FaceDrive(s.A, p.Mood);
            reactions.FaceDrive(s.B, p.Mood);
            if (part == SequenceMath.AboutToCome && now >= s.StrainAt)
            {
                s.StrainAt = now + 0.4;
                reactions.FaceDrive(s.A, p.Mood, 3);
                reactions.FaceDrive(s.B, p.Mood, 3);
            }
            if (p.Held && !s.Came)
            {
                s.Came = true;
                s.CameAt = now;
                WatchedTogether(s.A, s.B);
            }
            if (s.CameAt >= 0)
            {
                var since = now - s.CameAt;
                while (s.BeatTaker < ClimaxMath.Waves.Length && since >= ClimaxMath.BodyBuild + ClimaxMath.Waves[s.BeatTaker])
                {
                    reactions.FaceDrive(s.Taker, 1f, 1);
                    s.BeatTaker++;
                }
                while (s.BeatGiver < Cum.Pulses.Length && since >= Cum.Pulses[s.BeatGiver])
                {
                    reactions.FaceDrive(s.Giver, 1f, 1);
                    s.BeatGiver++;
                }
                if (part == SequenceMath.Rest)
                {
                    reactions.FaceDrive(s.A, -0.35f, 2);
                    reactions.FaceDrive(s.B, -0.35f, 2);
                    s.CameAt = -1;
                }
            }
            var speed = p.Held ? 0.02f : SequenceMath.SpeedFrom(part, into, s.Base);
            if (!float.IsFinite(speed)) speed = 1f;
            Speed?.WatchedSequence(s.A, speed);
            Speed?.WatchedSequence(s.B, speed);
        }
    }

    /// A watched pair come together (the end of their climax sequence): who comes is worked out from their DPS here, as
    /// on their own screens.
    private void WatchedTogether(nint a, nint b)
    {
        if (!Available || a == 0 || b == 0) return;
        foreach (var link in state.Links)
        {
            if (!((link.Giver == a && link.Receiver == b) || (link.Giver == b && link.Receiver == a))) continue;
            var who = ClimaxMath.Together(link, registry.HasPenis(link.Giver), registry.HasPenis(link.Receiver));
            if (who.GiverBody && !body.Coming(link.Giver)) body.Start(link.Giver);
            if (who.ReceiverBody && !body.Coming(link.Receiver)) body.Start(link.Receiver);
            if (who.GiverShaft) Shaft(link.Giver, who.GiverInside);
            if (who.ReceiverShoots) Shaft(link.Receiver, false);
        }
    }

    /// A watched player cleaned up: the cum on them gone on this screen.
    private void WatchedCleaned(nint who)
    {
        if (who == 0 || who == Me) return;
        stage.Cum.CleanBody(who);
        eyes.Clear(who);
        Cleaned?.Invoke(who);
    }

    private void PartnerComes(nint partner, int shaftWay, string[] args) => PartnerComes(partner, shaftWay, args, Me);

    /// <paramref name="other"/>: who a shot aimed "at the receiver" is aimed at.
    private void PartnerComes(nint partner, int shaftWay, string[] args, nint other)
    {
        if (args[1] == "1") body.Start(partner);
        if (shaftWay == 1 && args.Length >= 6 && int.TryParse(args[2], out var who) && BodySync.TryNumber(args[3], out var x)
            && BodySync.TryNumber(args[4], out var y) && BodySync.TryNumber(args[5], out var z))
        {
            var p = new Vector3(x, y, z);
            var on = who == 1 ? partner : who == 2 ? other : 0;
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
        // The picked member's first: with a hand on one and a hand on another, it is theirs that counts.
        if (Grouped)
            foreach (var link in PickedLinks())
                if (link.Giver == actor || link.Receiver == actor) return link;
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
        if (insideUntil.Count > 16) insideUntil.Clear();
        if (inside) insideUntil[actor] = Now + Cum.ClimaxLength;
        else insideUntil.Remove(actor);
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
        foreach (var link in Grouped ? PickedLinks() : state.Links)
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
        // Already going fast, it comes on fast: the sequence builds from the DPS's speed.
        seqBase = InDps ? Speed.Value : 1f;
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
        seqSpeed = 1f;
        paceA = paceB = 0;
        controls.Clear();
        var me = Me;
        if (me != 0) LoopReader.BaseControls(me, controls, out _, out _);
        var partner = dps.PartnerActor;
        if (partner != 0 && DpsState.Alive(partner)) LoopReader.BaseControls(partner, controls, out _, out _);
        Speed.Release(controls);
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
        return Solo?.PaceOf(actor) ?? 1f;
    }

    /// How long before the peak for someone in the sequence's last build, or in their own: a moan that wouldn't end
    /// by then waits (S&amp;G's UpdateMoans). Null outside both.
    private double? RoomBeforePeak(nint actor)
    {
        if (SequenceOn && seqPart == SequenceMath.AboutToCome && (actor == paceA || actor == paceB)
            && SequenceMath.PartAt(Now - seqAt, out var into) == SequenceMath.AboutToCome)
            return Math.Max(0, SequenceMath.Parts[SequenceMath.AboutToCome].Length - into);
        return Solo?.TimeOf(actor) is >= 0 and < SoloMath.Build and var t ? SoloMath.Build - t : null;
    }

    public void Tick()
    {
        var now = Now;
        var me = Me;
        if (!Available)
        {
            StopSequence();
            EndWatched();
            Solo?.Stop();
            aloneBeats.Clear();
            depthNow = float.NaN;
            return;
        }
        Track(me);
        UpdateSequence(me, now);
        UpdateWatched(now);
        // Coming alone: a face and a moan on each throb.
        for (var i = aloneBeats.Count - 1; i >= 0; i--)
        {
            var (actor, at, next) = aloneBeats[i];
            while (next < Cum.Pulses.Length && now >= at + Cum.Pulses[next])
            {
                reactions.FaceDrive(actor, 1f, 1);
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
            var speed = SequenceMath.SpeedFrom(part, into, seqBase);
            if (!float.IsFinite(speed)) speed = 1f;
            // What the mouths and hands are paced by: against where it started.
            seqSpeed = seqBase > 0.01f ? speed / seqBase : 1f;
            Speed.Drive(controls, speed);
            return;
        }
        seqSpeed = 1f;
        var at = SequenceMath.HeldFrame(holdFrom, holdTo, into, p.Length, Math.Max(body.TimeOf(seqTaker), body.TimeOf(seqGiver)));
        var seconds = (at % frames + frames) % frames / SequenceMath.Fps;
        Speed.HoldAt(controls, seconds);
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
                reactions.FaceDrive(seqTaker, 1f, 1);
            beatTaker++;
        }
        while (beatGiver < Cum.Pulses.Length && since >= Cum.Pulses[beatGiver])
        {
            if (seqGiver != 0)
                reactions.FaceDrive(seqGiver, 1f, 1);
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
