using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace PoseKit.Body.Dps;

/// <summary>
/// Slappy &amp; Grabby's crouch (Crouch.cs) as the DPS uses it: how far down each character is, 0 standing, 0.4 knees bent
/// all the way, past that on both knees and sat back toward the heels at 1, folded forward up to 1.6. The titjob crouches
/// the one whose breasts they are down to the shaft (S&amp;G's TitsCrouch). As a body writer it poses everyone who is down,
/// with the legs the kiss lean has (<see cref="Legs"/>); walking stands them up again. The partner sees it (profile key
/// <c>cr</c>, S&amp;G's too).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md). The level above is the one a DPS
/// sets by itself, as it was. Crouching by hand (S&amp;G's crouch key and wheel, 0.1.17xx) is a second level on S&amp;G's
/// newer scale (<see cref="KissSolve.HandLegs"/>: 0 to 1 squatting, to 1.4 on the knees and sat back, to 2 folded over,
/// past 2 risen on the knees); while it's above 0 it is the one that counts.</remarks>
public sealed class BodyCrouch : IBodyWriter
{
    /// Past 1: folded forward, sat on the heels (S&amp;G's CrouchMost).
    public const float Most = KissSolve.CrouchMost;

    /// A knee and an ankle joint above the floor they rest on, of the body's unit (S&amp;G's KissKneeUp, KissAnkleUp).
    public const float KneeUp = KissSolve.KneeUp, AnkleUp = KissSolve.AnkleUp;

    /// Once the level is back to 0, the legs are still seen up to standing for this long (ms).
    private const long RisesFor = 2000;

    /// Kneeling for a hand: each knee this far out to its side (size 1).
    private const float HandSpread = 0.14f;

    /// The hips' height on the rig S&amp;G's poses were made on, of n_hara's rest height (CarryData.CarriedHipsHigh).
    public const float HipsHigh = 0.95f;

    private readonly Dictionary<nint, float> levels = [];
    private readonly Dictionary<nint, long> seen = [];
    private readonly HashSet<nint> early = [];
    private DpsState? dps;
    private Func<nint> partnerActor = () => 0;
    private Func<bool> on = () => true;
    private float handLevel, partnerHand, sentHand;
    private long handChangedAt;
    private bool held, partnerKnown;
    private nint toldTo;
    private BodySync? bodySync;
    private double loggedAt;

    public BodyCrouch()
    {
        Legs = new KissLean(this) { Holding = HandBusy, HeldDown = actor => held && actor == Local };
        BeforeHands = new Step(CrouchBeforeHands);
        AfterLeans = new Step(frame => Legs.HoldAll(frame));
    }

    private sealed class Step(Action<BodyFrame> write) : IBodyWriter
    {
        public void Write(BodyFrame frame) => write(frame);
    }

    /// The lean and the legs, shared by everything that kneels or crouches: each character has one way of standing.
    public KissLean Legs { get; }

    /// Registered first of all that poses a hand (S&amp;G's CrouchBeforeHands, before the soft penis): a stroking hand
    /// reaches for the shaft from where the crouch has put the body.
    public IBodyWriter BeforeHands { get; }

    /// Registered after the oral, the crouch and the titjob: whoever is still down on their knees is kept there.
    public IBodyWriter AfterLeans { get; }

    /// Wired once: the links (whose hands stroke), the partner's level as they send it, and whether DPS is on at all.
    public void Attach(DpsState state, BodySync sync, Func<nint> partner, Func<bool> dpsOn)
    {
        dps = state;
        partnerActor = partner;
        on = dpsOn;
        bodySync = sync;
        sync.OnEvent("cw", args => partnerHand = args.Length > 0 ? HandSent(args[0]) : 0f);
        sync.PartnerAway += () => partnerHand = 0f;
        // For those watching (seen-by-others): the level by hand as it is, and theirs kept per body.
        sync.AddSharedState("cw", () => handLevel > 0.001f ? BodySync.Number(handLevel) : null, (who, _, value) =>
        {
            if (HandSent(value) is > 0.001f and var level) watchedHand[who] = level;
            else watchedHand.TryRemove(who, out float _);
        });
        watchedLevel = sync.AddProfileKey("cr",
            () => LevelOf(Plugin.ObjectTable.LocalPlayer?.Address ?? 0) is > 0.001f and var level ? BodySync.Number(level) : null,
            LevelSent);
    }

    private static float HandSent(string? value) => value != null && BodySync.TryNumber(value, out var down) && float.IsFinite(down) ? Math.Clamp(down, 0f, KissSolve.HandTop) : 0f;
    private static float LevelSent(string? value) => value != null && BodySync.TryNumber(value, out var sent) ? Math.Clamp(sent, 0f, Most) : 0f;

    // Members' and watched bodies' levels: the automatic one from their profile, the one by hand from their state (the`n    // picked member's by hand comes as their event).
    private PerBody<float>? watchedLevel;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, float> watchedHand = new();

    private float WatchedLevel(nint actor) => bodySync?.IsSeen(actor) == true && on() ? watchedLevel?[actor] ?? 0f : 0f;
    private float WatchedHand(nint actor) => bodySync?.IsSeen(actor) == true && watchedHand.TryGetValue(actor, out var level) ? level : 0f;

    /// How far down a character is crouched (S&amp;G's CrouchLevelOf); 0 when standing. The partner's as they sent it, unless
    /// it was set on this screen.
    public float LevelOf(nint actor) =>
        actor == 0 ? 0f : levels.TryGetValue(actor, out var level) ? level : WatchedLevel(actor);

    // Taken each framework tick: the writers ask from the bone stage.
    private nint Local;

    // A companion's level, set in its panel: the framework tick writes, the bone stage reads.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, float> setLevels = new();

    /// A level by hand for someone of this screen's own (a companion); 0 takes it off.
    public void SetHandLevel(nint actor, float level)
    {
        if (actor == 0) return;
        if (level <= 0.001f) setLevels.TryRemove(actor, out _);
        else setLevels[actor] = Math.Clamp(level, 0f, KissSolve.HandTop);
    }

    /// How far down a character is by hand, on the wheel's scale; 0 when not. The partner's as they sent it.
    public float HandLevelOf(nint actor) =>
        actor == 0 || !on() ? 0f : actor == Local ? handLevel : setLevels.TryGetValue(actor, out var set) ? set : actor == partnerActor() && partnerHand > 0f ? partnerHand : WatchedHand(actor);

    /// This player's own level by hand.
    public float HandLevel => handLevel;

    /// The crouch key, every framework tick: whether it's held, and the wheel's notches since (above 0: up).
    public void Hand(bool keyHeld, float notches)
    {
        held = keyHeld && on();
        if (!held || notches == 0f) return;
        Notch(-notches);
    }

    /// Down by this many notches of the wheel (below 0: up), from wherever a DPS or a lean already has the legs
    /// (S&amp;G's UpdateCrouch).
    public void Notch(float notches)
    {
        var me = Local;
        if (me == 0 || !on() || notches == 0f || Plugin.ObjectTable.LocalPlayer is not { } player || Lalafells.Is(player)) return;
        if (handLevel <= 0.001f && Legs.WheelLevelOf(me) is > 0.02f and var now)
            handLevel = now > KissSolve.HandMost
                ? KissSolve.HandRisen + MathF.Round((now - KissSolve.HandRisen) / KissSolve.HandStep) * KissSolve.HandStep
                : MathF.Round(now / KissSolve.HandStep) * KissSolve.HandStep;
        handLevel = KissSolve.HandWheel(handLevel, notches * KissSolve.HandStep);
        handChangedAt = Environment.TickCount64;
    }

    /// Every framework tick: whoever walked off stands up, and the bodies still being posed are asked for.
    public void Tick(BodyPipeline pipeline)
    {
        Local = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        // Walked off: up, and standing once they stop; the key still held: kept down, moving or not.
        if (handLevel > 0f && !held && Legs.Moved(Local))
        {
            handLevel = 0f;
            handChangedAt = Environment.TickCount64;
        }
        // The partner is told once the wheel has been still a moment (a tell each notch would fill the queue), and again
        // when they've just paired.
        if (bodySync is { } sync)
        {
            var partner = partnerActor();
            var known = sync.HasProfile(partner);
            // Another member picked: theirs by hand starts from nothing, and they're told this player's.
            if (partner != toldTo)
            {
                toldTo = partner;
                partnerHand = 0f;
                partnerKnown = false;
            }
            if (known && !partnerKnown && handLevel > 0.001f) sentHand = -1f;
            if (!known) partnerHand = 0f;
            partnerKnown = known;
            if (MathF.Abs(sentHand - handLevel) > 0.001f && Environment.TickCount64 - handChangedAt > 300)
            {
                sentHand = handLevel;
                sync.SendEvent("cw", BodySync.Number(handLevel));
            }
        }
        if (handLevel > 0.001f && on()) pipeline.Want(Local);
        if (!on())
        {
            handLevel = partnerHand = 0f;
            levels.Clear();
            seen.Clear();
            Legs.Forget();
            return;
        }
        Prune(DpsState.Alive);
        foreach (var actor in new List<nint>(levels.Keys))
        {
            if (Legs.Moved(actor)) levels.Remove(actor);
            pipeline.Want(actor);
        }
        // Only who's still there: asking for a body reads the character, and one that left may be freed already.
        void WantAlive(nint actor)
        {
            if (DpsState.Alive(actor)) pipeline.Want(actor);
        }
        if (partnerHand > 0f) WantAlive(partnerActor());
        if (bodySync != null)
            foreach (var actor in bodySync.SeenBodies)
                if (WatchedLevel(actor) > 0f || WatchedHand(actor) > 0f) WantAlive(actor);
        foreach (var actor in seen.Keys) WantAlive(actor);
        foreach (var actor in Legs.Stances.Keys) WantAlive(actor);
    }

    private bool HandBusy(nint actor, int side)
    {
        if (dps == null) return false;
        foreach (var link in dps.Links)
            if (link.Receiver == actor && link.Spot == (side == 0 ? Spot.LeftHand : Spot.RightHand)) return true;
        return false;
    }

    private void CrouchBeforeHands(BodyFrame frame)
    {
        early.Clear();
        Legs.Begin(frame);
        if (dps == null) return;
        foreach (var link in dps.Links)
            if (BodySpots.IsHand(link.Spot) && !early.Contains(link.Receiver) && frame.BodyOf(link.Receiver) is { } body) CrouchEarly(body);
    }

    /// Crouched now rather than in the crouch's own turn, for something that measures from this body; once a frame.
    public void CrouchEarly(Body body)
    {
        if (!early.Add(body.Actor)) return;
        CrouchOne(body, LevelOf(body.Actor));
    }

    /// The crouch's turn in the frame (S&amp;G's ApplyCrouch): everyone who's down, unless something has posed them already.
    public void Write(BodyFrame frame)
    {
        Legs.Begin(frame);
        var who = new HashSet<nint>(levels.Keys);
        who.UnionWith(seen.Keys);
        if (partnerHand > 0f) who.Add(partnerActor());
        if (bodySync != null)
            foreach (var actor in bodySync.SeenBodies)
                if (WatchedLevel(actor) > 0f || WatchedHand(actor) > 0f) who.Add(actor);
        if (handLevel > 0f) who.Add(Local);
        who.Remove(0);
        foreach (var actor in who)
        {
            if (early.Contains(actor)) continue;
            try
            {
                if (frame.BodyOf(actor) is { } body) CrouchOne(body, LevelOf(actor));
                else if (!DpsState.Alive(actor)) seen.Remove(actor);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[crouch] {ex.Message}");
            }
        }
    }

    /// One body put as far down as <paramref name="level"/> (S&amp;G's CrouchOne); legs placed already this frame (under a
    /// lean) are only told where to go next.
    public void CrouchOne(Body body, float level)
    {
        var now = Environment.TickCount64;
        // Down by hand: that's the level, on the wheel's own scale.
        var byHand = HandLevelOf(body.Actor);
        if (byHand > 0.001f) level = byHand;
        if (level > 0.001f) seen[body.Actor] = now;
        else if (!seen.TryGetValue(body.Actor, out var last)) return;
        else if (now - last > RisesFor)
        {
            seen.Remove(body.Actor);
            return;
        }
        var legs = byHand > 0.001f ? KissSolve.HandLegs(byHand) : KissSolve.CrouchLegs(level);
        // PoseKit's own: on the knees for a hand, they're a little apart, as someone kneels to work with their hands
        // (S&G's crouch keeps them together; its lick spreads them wider).
        if (legs.Kneel && (HandBusy(body.Actor, 0) || HandBusy(body.Actor, 1))) legs.Spread = HandSpread;
        if (Legs.DoneThisFrame(body.Actor))
        {
            if (level > 0.001f) Legs.Retarget(body.Actor, legs);
            return;
        }
        var unit = Unit(body);
        if (unit <= 0f) return;
        Legs.ArmsNote(body);
        Legs.Legs(body, unit, default, default, default, 0f, true, legs);
        Legs.ArmsPutBack(body);
        if (byHand > 0.001f && body.Actor == Local && Plugin.Log.MinimumLogLevel <= Serilog.Events.LogEventLevel.Debug
            && now / 1000.0 - loggedAt > 1.0)
        {
            loggedAt = now / 1000.0;
            Plugin.Log.Debug($"[body] crouch {Legs.Describe(body, byHand, legs)}");
        }
    }

    /// Sets how far down a character is crouched (S&amp;G sets its crouchLevel so); 0 stands them up again.
    public void SetLevel(nint actor, float level)
    {
        if (actor == 0) return;
        level = float.IsFinite(level) ? Math.Clamp(level, 0f, Most) : 0f;
        if (level <= 0f) levels.Remove(actor);
        else
        {
            if (levels.Count > 32) levels.Clear();
            levels[actor] = level;
        }
    }

    /// Every character crouched now, with how far.
    public IReadOnlyDictionary<nint, float> Levels => levels;

    /// Drops characters no longer there.
    public void Prune(Func<nint, bool> alive)
    {
        foreach (var actor in new List<nint>(levels.Keys))
            if (!alive(actor)) levels.Remove(actor);
    }

    /// Sat down on the ground or a chair (the game's sitting): legs stay as they are, nothing crouches or kneels for it
    /// (S&amp;G's Seated).
    public static unsafe bool Seated(nint actor) =>
        actor != 0 && ((Character*)actor)->Mode == CharacterModes.InPositionLoop;

    /// The body's size against the rig S&amp;G's poses were made on, from n_hara's rest height (S&amp;G's KissUnit); 0 when
    /// unknown.
    public static unsafe float Unit(Body body)
    {
        var pose = body.Pose;
        if (pose == null || pose->Skeleton == null) return 0f;
        var hara = body.Index("n_hara");
        if (hara < 0 || hara >= pose->Skeleton->ReferencePose.Length) return 1f;
        var unit = pose->Skeleton->ReferencePose[hara].Translation.Y / HipsHigh;
        return unit > 0.05f && float.IsFinite(unit) ? unit : 0f;
    }
}
