using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace PoseKit.Body.Dps;

/// <summary>
/// A short kiss on the partner's lips, with no DPS and no animation needed: the two mouths meet, shared out by height
/// (the taller comes down, the shorter goes up, each head pitched to the other and tipped to its own side so the noses
/// pass), held for a couple of seconds from when the lips meet, then both come back up. One event, <c>ks 1</c>, and the
/// partner's screen runs the same kiss; <c>ks 0</c> ends it early. Pairing is the consent: S&amp;G's asking isn't needed.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): the short kiss on a target and the
/// mouth-to-mouth pose in Kiss.cs. Its kiss by mouse, on any spot of skin, isn't ported. The pucker is <c>KissFace</c>;
/// the sounds come when S&amp;G's do (as the lips meet, each second held, as they part) but are PoseKit's own takes.</remarks>
public sealed unsafe class KissAction : IBodyWriter
{
    /// Metres between the two; how long the lips stay once they've met; how long the lean may take to get there.
    public const float Within = 2.2f;
    private const float Seconds = 2.5f, GivesUp = 4f;
    /// Each head tipped to its own right (degrees), so the noses pass.
    private static readonly Vector2 Tipped = new(12f, 0f);

    private sealed class Run
    {
        public nint Kisser, Target;
        public bool Mine, Ending, Met, Smack;
        public float Weight, Held, Since, HeardAt;
        public int Missed, NoBody;
    }

    private readonly Configuration config;
    private readonly BodyCrouch crouch;
    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly BodySync sync;
    private readonly ConcurrentQueue<string> toSay = new();
    private volatile Run? run;
    // Watched pairs' kisses, by who kisses.
    private readonly ConcurrentDictionary<nint, Run> watched = new();

    public KissAction(Configuration config, BodyCrouch crouch, DpsState state, DpsSessions dps, BodySync sync)
    {
        this.config = config;
        this.crouch = crouch;
        this.state = state;
        this.dps = dps;
        this.sync = sync;
        sync.OnEvent("ks", PartnerKisses);
        // A watched pair's kiss (seen-by-others): the same lean and sound, drawn between the two of them.
        sync.OnWatched("ks", (who, with, args) =>
        {
            if (args.Length < 1) return;
            if (args[0] == "0")
            {
                if (watched.TryGetValue(who, out var going)) going.Ending = true;
                return;
            }
            if (args[0] != "1" || with == 0 || !sync.IsWatched(with) || watched.ContainsKey(who) || watched.ContainsKey(with) || watched.Count >= 6) return;
            if (!DpsState.Alive(who) || !DpsState.Alive(with) || BodyRegistry.DrawnLalafell(who) || BodyRegistry.DrawnLalafell(with)) return;
            if (MouthBusy(who) || MouthBusy(with) || Vector3.Distance(((GameObject*)who)->Position, ((GameObject*)with)->Position) > Within + 0.5f) return;
            watched[who] = new Run { Kisser = who, Target = with };
        });
        crouch.Legs.Kissing = WeightOf;
    }

    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    public bool Going => run != null;

    /// The two kissing now (0: nobody), for the pucker.
    public (nint Kisser, nint Target) Pair => run is { Ending: false } r ? (r.Kisser, r.Target) : default;

    /// A kiss's sound at a spot (world), this loud: as the lips meet, each second they stay, and as they part.
    public Action<Vector3, float>? Sound { get; set; }

    /// How far into a kiss someone is, kissing or kissed (0: not).
    public float WeightOf(nint actor)
    {
        if (run is { } r && (r.Kisser == actor || r.Target == actor)) return r.Weight;
        if (!watched.IsEmpty)
            foreach (var w in watched.Values)
                if (w.Kisser == actor || w.Target == actor) return w.Weight;
        return 0f;
    }

    /// Everyone kissing now, this player's kiss and watched ones, for the pucker.
    public void Kissers(List<nint> list)
    {
        if (run is { Ending: false } r)
        {
            list.Add(r.Kisser);
            list.Add(r.Target);
        }
        foreach (var w in watched.Values)
        {
            if (w.Ending) continue;
            list.Add(w.Kisser);
            list.Add(w.Target);
        }
    }

    /// Whether a kiss can be asked for at all: paired, the partner here, neither a Lalafell.
    public bool Offered => dps.PartnerActor is var partner && partner != 0 && Me is var me && me != 0 && DpsState.Alive(partner)
        && !BodyRegistry.DrawnLalafell(me) && !BodyRegistry.DrawnLalafell(partner);

    /// This player kisses the partner; again while it's going: over.
    public void Toggle()
    {
        if (run is { } going)
        {
            if (going.Mine)
            {
                going.Ending = true;
                sync.SendEvent("ks", "0");
            }
            return;
        }
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0) return;
        if (partner == 0 || !DpsState.Alive(partner))
        {
            Plugin.ChatGui.Print("[PoseKit] Pair with someone and stand by them to kiss them.");
            return;
        }
        if (BodyRegistry.DrawnLalafell(me) || BodyRegistry.DrawnLalafell(partner))
        {
            Plugin.ChatGui.Print("[PoseKit] Kissing isn't available for Lalafells.");
            return;
        }
        if (MouthBusy(me) || MouthBusy(partner))
        {
            Plugin.ChatGui.Print(MouthBusy(me) ? "[PoseKit] Your mouth is busy with the DPS. End it first, then kiss." : "[PoseKit] Their mouth is busy with the DPS. End it first, then kiss.");
            return;
        }
        if (Vector3.Distance(((GameObject*)me)->Position, ((GameObject*)partner)->Position) > Within)
        {
            Plugin.ChatGui.Print("[PoseKit] Get right by them to kiss them.");
            return;
        }
        run = new Run { Kisser = me, Target = partner, Mine = true };
        sync.SendEvent("ks", "1");
    }

    private void PartnerKisses(string[] args)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (args.Length < 1 || me == 0 || partner == 0) return;
        if (args[0] == "0")
        {
            if (run is { Mine: false } r) r.Ending = true;
            return;
        }
        if (args[0] != "1" || run != null || BodyRegistry.DrawnLalafell(me) || BodyRegistry.DrawnLalafell(partner)) return;
        if (MouthBusy(me) || MouthBusy(partner) || Vector3.Distance(((GameObject*)me)->Position, ((GameObject*)partner)->Position) > Within + 0.5f) return;
        run = new Run { Kisser = partner, Target = me };
    }

    /// A mouth in a DPS: its head is that one's.
    private bool MouthBusy(nint actor)
    {
        foreach (var link in state.Links)
            if (link.Spot == Spot.Mouth && link.Receiver == actor) return true;
        return false;
    }

    /// Framework thread: the bodies asked for, and what the bone thread left to say.
    public void Tick(BodyPipeline pipeline)
    {
        if (run is { } r)
        {
            if (!DpsState.Alive(r.Kisser) || !DpsState.Alive(r.Target) || dps.PartnerActor == 0) run = null;
            else
            {
                pipeline.Want(r.Kisser);
                pipeline.Want(r.Target);
            }
        }
        foreach (var (who, w) in watched)
        {
            if (!DpsState.Alive(w.Kisser) || !DpsState.Alive(w.Target) || !sync.IsWatched(w.Kisser) || !sync.IsWatched(w.Target)) watched.TryRemove(who, out _);
            else
            {
                pipeline.Want(w.Kisser);
                pipeline.Want(w.Target);
            }
        }
        while (toSay.TryDequeue(out var text)) Plugin.ChatGui.Print(text);
    }

    public void Write(BodyFrame frame)
    {
        if (run is { } r && !Step(frame, r)) run = null;
        if (watched.IsEmpty) return;
        foreach (var (who, w) in watched)
            if (!Step(frame, w)) watched.TryRemove(who, out _);
    }

    /// One kiss for this frame; false once it's over.
    private bool Step(BodyFrame frame, Run r)
    {
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.1f);
        var kisser = frame.BodyOf(r.Kisser);
        var target = frame.BodyOf(r.Target);
        if (kisser == null || target == null)
        {
            return ++r.NoBody <= 120;
        }
        var legs = crouch.Legs;
        legs.Begin(frame);
        r.Since += dt;
        // Down on the knees takes longer than a lean.
        var kneels = legs.Stances.TryGetValue(r.Kisser, out var stance) && stance.To.Kneel;
        r.Weight = Math.Clamp(r.Weight + (r.Ending ? -1f : 1f) * dt / (kneels ? 0.75f : 0.3f), 0f, 1f);
        if (r.Ending && r.Weight <= 0f) return false;
        if (!r.Ending && MouthBusy(r.Kisser) | MouthBusy(r.Target)) r.Ending = true;
        // The short kiss: its seconds counted from when the lips meet.
        var wasEnding = r.Ending;
        if (r.Weight >= 1f && !r.Met)
        {
            r.Met = true;
            r.Smack = true;
        }
        if (r.Met && !r.Ending)
        {
            r.Held += dt;
            // Held on: another every second (S&G's kissSound).
            if (r.Held - r.HeardAt >= 1f) r.Smack = true;
            if (r.Held >= Seconds) r.Ending = true;
        }
        if (!r.Met && r.Since > GivesUp) r.Ending = true;

        var w = Bones.SmoothStep(r.Weight);
        if (config.KissSounds && r.Met && legs.MouthWorld(kisser, out var lips))
        {
            if (r.Ending && !wasEnding) Sound?.Invoke(lips, 0.9f);
            else if (r.Smack) Sound?.Invoke(lips, 0.8f);
        }
        if (r.Smack) (r.Smack, r.HeardAt) = (false, r.Held);
        if (!legs.MouthWorld(kisser, out var mine) || !legs.MouthWorld(target, out var theirs) || !Pose(r, kisser, target, mine, theirs, w))
        {
            r.Weight = 0f;
            if (r.Ending) return false;
            if (++r.Missed > 45)
            {
                if (r.Mine) toSay.Enqueue("[PoseKit] Couldn't reach their lips from here. Stand in front of them and try again.");
                return false;
            }
        }
        return true;
    }

    /// In an emote or a sitting pose the legs are the animation's: only the upper body leans.
    private bool LegsOf(nint actor) => config.KissCrouch && state.NoAnimation(actor);

    private bool Pose(Run r, Body kisser, Body target, Vector3 mine, Vector3 theirs, float w)
    {
        var legs = crouch.Legs;
        var apart = mine - theirs;
        if (apart.LengthSquared() < 1e-8f || !float.IsFinite(apart.X + apart.Y + apart.Z)) return false;
        var myLegs = LegsOf(r.Kisser);
        // The two of them standing: shared out by height, each head pitched to the other; met where it's the least strain
        // on the two together.
        if (legs.Share(kisser, target, mine, theirs, myLegs, LegsOf(r.Target), out var share))
        {
            var across = new Vector3(theirs.X - mine.X, 0f, theirs.Z - mine.Z);
            var gap = across.Length();
            var along = gap > 1e-4f ? across / gap : Vector3.UnitZ;
            var met = new Vector3(mine.X, 0f, mine.Z) + along * (gap * share.Fx) + Vector3.UnitY * (share.Low + (share.High - share.Low) * share.Fy);
            // The slope: above 0 the kisser is the taller, looking down, the other up.
            float cos = MathF.Cos(share.Slope), sin = MathF.Sin(share.Slope);
            if (!legs.Lean(kisser, met, -(along * cos - Vector3.UnitY * sin), w, myLegs, new LeanAsk { Tilt = Tipped, Tiptoe = share.Tiptoe == 1 })) return false;
            legs.Lean(target, met, -(-along * cos + Vector3.UnitY * sin), w, share.TheirLegs, new LeanAsk { Tilt = Tipped, Tiptoe = share.Tiptoe == 2 });
            return true;
        }
        // One of them isn't standing: met most of the way over at theirs, and they lean in the rest with the head alone.
        var meet = theirs + apart * 0.3f;
        var toMe = Vector3.Normalize(apart);
        if (!legs.Lean(kisser, meet, toMe, w, myLegs, new LeanAsk { Tilt = Tipped })) return false;
        legs.Lean(target, meet, -toMe, w, false, new LeanAsk { Tilt = Tipped, Amount = 0.6f });
        return true;
    }
}
