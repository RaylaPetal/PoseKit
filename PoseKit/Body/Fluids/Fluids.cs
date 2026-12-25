using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Climax;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Fluids;

/// <summary>
/// The other fluids of Slappy &amp; Grabby, for the two in a pairing: squirt and milk, drips, the strings and the rope of
/// a hole used long, puddles, the flood and the belly filling up. It steps with the cum on the bone stage
/// (<see cref="IStageGuest"/>), so every opening and tip is read where the frame finally put it, and draws with the
/// stand-in pool. Each screen works everything out by itself from the DPS, the climaxes and each player's settings
/// (profile keys <c>fl</c> and <c>fs</c>); only the two clicks are sent: <c>fd</c> (Push out) and <c>mk</c> (Shoot milk).
/// </summary>
/// <remarks>Ported from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): FluidTest.cs, FluidSync.cs,
/// DripTest.cs, DripPuddle.cs, StringDrip.cs, CumPullOut.cs, CumFlood.cs, BellyFill.cs, GposeHeart.cs (the fill drips).
/// Where S&amp;G keeps "yours" and is sent "theirs", this keeps both bodies the same way.</remarks>
public sealed unsafe partial class Fluids : IStageGuest
{
    /// One of the two bodies: its squirt and milk, how long each hole's been used, what was come in, its belly.
    private sealed class Person(nint actor)
    {
        public readonly nint Actor = actor;
        public readonly Run Squirt = new(false), Milk = new(true);
        public double SquirtAt = -1, MilkAt = -1;
        /// Being milked (Milking): squeezed on and on till it's told to stop.
        public bool Milking;
        /// Which breasts a hand is on while milked: 1 the left, 2 the right.
        public int MilkSides = 3;
        public double FingeredSince = -1, DpsSince = -1;
        public readonly double[] Used = new double[2];
        public readonly nint[] Giver = new nint[2];
        public readonly double[] LastIn = [-10, -10];
        public readonly bool[] WasIn = new bool[2];
        public readonly double[] NextDrip = new double[2];
        public readonly bool[] Filled = new bool[2];
        public readonly double[] FillUntil = [-1, -1], FillNext = new double[2];
        public float BellyWant, BellyShown;
        public double TipDripAt = -1;
    }

    private readonly Configuration config;
    private readonly BodyRegistry registry;
    private readonly StandIns pool;
    private readonly CumStage stage;
    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly BodyReactions reactions;
    private readonly BodySync sync;
    private readonly Func<bool> fromHeart;
    private readonly Random random = new();
    private readonly ConcurrentQueue<Action<double>> asked = new();
    private readonly ConcurrentDictionary<nint, Person> people = new();
    private FluidSet partnerSet = FluidSet.Defaults;
    private FluidSpots partnerSpots = FluidSpots.None;
    private volatile nint[] pair = [];
    private nint self, partner;
    private uint territory;
    private volatile bool awake, busy;
    private double bellyAt = -1;

    public Fluids(Configuration config, BodyRegistry registry, StandIns pool, CumStage stage, DpsState state, DpsSessions dps, BodyReactions reactions,
        BodySync sync, Func<bool> fromHeart)
    {
        this.config = config;
        this.registry = registry;
        this.pool = pool;
        this.stage = stage;
        this.state = state;
        this.dps = dps;
        this.reactions = reactions;
        this.sync = sync;
        this.fromHeart = fromHeart;
        stage.Guest = this;
        watchedSet = sync.AddProfileKey("fl", () => config.Fluids().Write(), value => partnerSet = FluidSet.Parse(value), FluidSet.Parse);
        watchedSpots = sync.AddProfileKey("fs", () => config.FluidSpots().Write(), value => partnerSpots = FluidSpots.Parse(value), FluidSpots.Parse);
        sync.OnEvent("fd", PartnerPushedOut);
        sync.OnEvent("mk", _ => PartnerShotMilk());
        sync.OnEvent("pe", PartnerPees);
        // Watched bodies (seen-by-others): the same three on their own bodies, this screen only.
        sync.OnWatched("fd", (who, _, args) => PushedOut(who, args));
        sync.OnWatched("mk", (who, _, _) => ShotMilk(who));
        sync.OnWatched("pe", (who, with, args) => Pees(who, with, args));
    }

    public bool Awake => awake;

    // ---------------------------------------------------------------- whose settings

    // Each watched body's (seen-by-others), beside the partner's.
    private readonly PerBody<FluidSet> watchedSet;
    private readonly PerBody<FluidSpots> watchedSpots;

    private FluidSet SetOf(nint actor) => actor == self ? config.Fluids() : actor == partner && sync.PartnerSent ? partnerSet
        : sync.IsWatched(actor) && sync.HasWatchedProfile(actor) ? watchedSet[actor] : FluidSet.Defaults;
    private FluidSpots SpotsOf(nint actor) => actor == self ? config.FluidSpots() : actor == partner && sync.PartnerSent ? partnerSpots
        : sync.IsWatched(actor) && sync.HasWatchedProfile(actor) ? watchedSpots[actor] : FluidSpots.None;

    /// A pussy to squirt from: no penis shown, not a Lalafell (S&amp;G's FingeredInWords).
    public bool HasPussy(nint actor) => actor != 0 && !BodyRegistry.DrawnLalafell(actor) && !registry.HasPenis(actor);

    private Person? Of(nint actor)
    {
        if (actor == 0 || Array.IndexOf(pair, actor) < 0) return null;
        if (people.Count > 24) people.Clear();
        return people.GetOrAdd(actor, a => new Person(a));
    }

    private static int HoleOf(Spot spot) => spot == Spot.Anus ? 1 : 0;
    private static Spot SpotOf(int hole) => hole == 1 ? Spot.Anus : Spot.Pussy;

    /// A body's pussy (0) or anus (1) now: where it opens (world) and the way in.
    private bool Hole(nint who, int hole, out Vector3 opening, out Vector3 way)
    {
        opening = way = default;
        var spot = SpotOf(hole);
        return stage.BodyNow(who) is { } body && BodySpots.World(body, spot, dps.HoleOf(who, spot), out opening, out way, out _, out _);
    }

    private float Next() => (float)random.NextDouble();

    // ---------------------------------------------------------------- what the heart and the climaxes ask (any thread)

    /// A hole of this player's was come in: Push out has something to push.
    public bool CanPushOut => people.TryGetValue(self, out var p) && (p.Filled[0] || p.Filled[1]) && !floodBusy;

    /// Shoot milk is offered: whenever fluids show. S&amp;G offers it only with milk on a climax turned on, which hid the
    /// button from anyone who wanted milk by hand and not with every climax.
    public bool MilkOffered => self != 0 && !BodyRegistry.DrawnLalafell(self) && config.CumOn;

    /// Push out: the filled hole (the anus first, if both) opens and pours out, on both screens.
    public bool PushOut()
    {
        if (!CanPushOut || !people.TryGetValue(self, out var p)) return false;
        var hole = p.Filled[1] ? 1 : 0;
        asked.Enqueue(now => StartFlood(p, hole, now));
        sync.SendEvent("fd", hole.ToString());
        return true;
    }

    /// Shoot milk: both nipples squeezed a few times, on both screens.
    public bool ShootMilk()
    {
        if (!MilkOffered) return false;
        var who = self;
        asked.Enqueue(now =>
        {
            if (Of(who) is { } p && !p.Milk.Flowing(now)) p.Milk.Begin(now);
        });
        sync.SendEvent("mk");
        return true;
    }

    /// Milking: someone's milk squeezed out on and on (true), or let run out (false). Each screen is told for both.
    /// <paramref name="sides"/>: the breasts a hand is on (1 the left, 2 the right); only those give milk, as with S&amp;G's
    /// Milk key.
    public void MilkWhile(nint who, bool on, int sides = 3) => asked.Enqueue(now =>
    {
        if (Of(who) is not { } p) return;
        p.Milking = on;
        p.MilkSides = sides & 3;
        if (on && !p.Milk.Flowing(now)) p.Milk.Begin(now);
        else if (!on && p.Milk.Flowing(now))
        {
            p.Milk.Until = now;
            p.Milk.DripUntil = now + FluidMath.MilkDripsFor;
        }
    });

    private void PartnerPushedOut(string[] args) => PushedOut(partner, args);

    private void PushedOut(nint who, string[] args)
    {
        if (who == 0 || args.Length < 1 || !int.TryParse(args[0], out var hole) || hole is < 0 or > 1) return;
        asked.Enqueue(now =>
        {
            if (Of(who) is { } p) StartFlood(p, hole, now);
        });
    }

    private void PartnerShotMilk() => ShotMilk(partner);

    private void ShotMilk(nint who)
    {
        if (who == 0) return;
        asked.Enqueue(now =>
        {
            if (Of(who) is { } p && !p.Milk.Flowing(now)) p.Milk.Begin(now);
        });
    }

    /// A body comes: its squirt, and its milk unless the climax is the heart's Cum (at the climax's peak).
    public void BodyCame(nint actor)
    {
        var heart = fromHeart();
        asked.Enqueue(now => OnClimax(actor, ClimaxMath.BodyBuild, heart, now));
    }

    /// A shaft comes: a pussy on the same body squirts with it; inside, the hole it's in is come in (it drips a while,
    /// and the anus fills the belly); outside, its tip drips after.
    public void ShaftCame(nint actor, bool inside)
    {
        var heart = fromHeart();
        asked.Enqueue(now =>
        {
            OnClimax(actor, 0.3, heart, now);
            if (!inside)
            {
                if (Of(actor) is { } shooter) shooter.TipDripAt = now + Cum.ClimaxLength;
                return;
            }
            foreach (var link in state.Links)
            {
                if (link.Giver != actor || link.Receiver == actor || link.Spot is not (Spot.Pussy or Spot.Anus) || Of(link.Receiver) is not { } taker) continue;
                var hole = HoleOf(link.Spot);
                taker.Filled[hole] = true;
                taker.FillUntil[hole] = now + FluidMath.FillDripsFor;
                taker.FillNext[hole] = now + 1.5;
                if (hole == 1 && SetOf(taker.Actor).BellyFills && !BodyRegistry.DrawnLalafell(taker.Actor))
                    taker.BellyWant = MathF.Min(1f, taker.BellyWant + FluidMath.BellyEach);
                // PoseKit's own: what was come in shows on the skin too, leaking out round the opening and running down
                // from it over the next seconds. (S&G leaves the skin clean: only the drips and the pull-out mess.)
                for (var k = 0; k < 3; k++) leaks.Add((taker.Actor, actor, hole, now + 1.5 + 2.5 * k + Next()));
            }
        });
    }

    private void OnClimax(nint actor, double delay, bool heart, double now)
    {
        if (Of(actor) is not { } p || BodyRegistry.DrawnLalafell(actor) || !config.CumOn) return;
        var (squirt, milk) = FluidMath.OnClimax(SetOf(actor), HasPussy(actor), heart);
        if (squirt && !p.Squirt.Flowing(now) && p.SquirtAt < 0) p.SquirtAt = now + delay;
        if (milk && !p.Milk.Flowing(now) && p.MilkAt < 0) p.MilkAt = now + delay;
    }

    /// Someone was cleaned up (0: everything on this screen): their holes are as unused again (S&amp;G's ClearHoleUse).
    public void Cleaned(nint actor)
    {
        asked.Enqueue(_ =>
        {
            foreach (var p in people.Values)
                if (actor == 0 || p.Actor == actor) p.Used[0] = p.Used[1] = 0;
        });
    }

    /// Debug: one of them, started on this screen only. 0 squirt, 1 milk, 2 a drip (pussy), 3 a drip (anus), 4 a string
    /// (pussy), 5 a string (anus), 6 a string off the tip, 7 flood (pussy), 8 flood (anus), 9 a come-in anus (belly and all),
    /// 10 a hole full at once (pussy), 11 the same (anus).
    public void Test(nint actor, int what)
    {
        if (Array.IndexOf(pair, actor) < 0) Plugin.ChatGui.Print("[PoseKit] Fluid tests only work on you or your partner. Untick the test target, or start a DPS with them first.");
        asked.Enqueue(now =>
        {
            if (Of(actor) is not { } p) return;
            switch (what)
            {
                case 0: p.Squirt.Begin(now); break;
                case 1: p.Milk.Begin(now); break;
                case 2 or 3: StartDrip(actor, what - 2, now); break;
                case 4 or 5 or 6: StartString(actor, what - 4); break;
                case 7 or 8: p.Filled[what - 7] = true; StartFlood(p, what - 7, now); break;
                case 9:
                    for (var k = 0; k < 3; k++) leaks.Add((actor, actor, 1, now + 1.5 + 2.5 * k + Next()));
                    p.Filled[1] = true;
                    p.FillUntil[1] = now + FluidMath.FillDripsFor;
                    p.FillNext[1] = now + 1.5;
                    if (SetOf(actor).BellyFills) p.BellyWant = MathF.Min(1f, p.BellyWant + FluidMath.BellyEach);
                    break;
                case 10 or 11: p.Used[what - 10] = FluidMath.FullAfter; break;
                case 12:
                    // A few seconds of cum thrown at the whole body, to see it land, stay and build up on skin.
                    coverActor = actor;
                    coverUntil = now + 3.5;
                    break;
            }
        });
    }

    private readonly List<(nint On, nint From, int Hole, double At)> leaks = [];

    /// Each leak that's due: a splat on the skin right at the opening and a run down from it.
    private void StepLeaks(double now)
    {
        for (var i = leaks.Count - 1; i >= 0; i--)
        {
            var (on, from, hole, at) = leaks[i];
            if (now < at) continue;
            leaks.RemoveAt(i);
            if (!stage.Alive(on) || !Hole(on, hole, out var opening, out var way)) continue;
            var outward = Bones.SafeNormal(-way, -Vector3.UnitY);
            // The skin beside the opening, a little to one side and below, so three leaks aren't one on top of another.
            var beside = Bones.SafeNormal(Vector3.Cross(outward, Vector3.UnitY), Vector3.UnitX) * ((Next() - 0.5f) * 0.02f) - Vector3.UnitY * (0.004f + 0.012f * Next());
            if (!stage.HitSkin(on, opening + beside + outward * 0.04f, opening + beside - outward * 0.02f, 0.03f, out var vertex, out _, out _)) continue;
            stage.Cum.KeepRunOnSkin(stage, stage.Alive(from) ? from : on, on, vertex, 3 + random.Next(5), 0.7f + 0.4f * Next(), now);
        }
        if (leaks.Count > 32) leaks.Clear();
    }

    private nint coverActor;
    private double coverUntil, coverNext;

    /// Debug: the next lot of the cover test: splats put straight onto skin points all over the body, with a few pieces
    /// thrown at it as well for the look of it landing.
    private void StepCover(double now)
    {
        if (now > coverUntil || now < coverNext) return;
        coverNext = now + 0.1;
        var who = coverActor;
        if (!stage.Alive(who) || !stage.Root(who, out _, out _, out var bodySize)) return;
        for (var k = 0; k < 6; k++)
        {
            var vertex = stage.RandomSkin(who, random);
            if (vertex < 0) return;
            // A third of them run down the skin from where they landed; the rest lie the way they'd run.
            if (k < 2)
            {
                stage.Cum.KeepRunOnSkin(stage, who, who, vertex, 3 + random.Next(5), 0.6f + 0.5f * Next(), now);
                continue;
            }
            var lay = Vector3.Normalize(new Vector3(Next() - 0.5f, -1f, Next() - 0.5f));
            stage.Cum.KeepOnSkin(stage, who, who, vertex, 0.45f + 0.6f * Next(), lay, now);
        }
        if (!Hole(who, 0, out var hips, out _) && !Hole(who, 1, out hips, out _)) return;
        var size = Math.Clamp(bodySize, 0.3f, 3f);
        var round = Next() * MathF.PI * 2;
        var aim = hips + new Vector3((Next() - 0.5f) * 0.3f, Next() * 1.1f - 0.35f, (Next() - 0.5f) * 0.3f) * size;
        var from = aim + Vector3.Normalize(new Vector3(MathF.Cos(round), 0.15f + 0.6f * Next(), MathF.Sin(round))) * 0.45f;
        stage.Cum.Throw(stage, who, from, Vector3.Normalize(aim - from) * (1.8f + Next()), 0.5f + 0.6f * Next(), stage.Floor(hips, who), now);
    }

    /// Debug: what's going on, in a line.
    public string Status
    {
        get
        {
            var text = new System.Text.StringBuilder();
            foreach (var p in people.Values)
                text.Append($"{(p.Actor == self ? "me" : "partner")}: used {p.Used[0]:0}/{p.Used[1]:0} s, filled {(p.Filled[0] ? "pussy " : "")}{(p.Filled[1] ? "anus " : "")}belly {p.BellyWant:0.00} shown {p.BellyShown:0.00}; ");
            text.Append($"cum kept {stage.Cum.KeptCount}; ");
            text.Append($"drips {(DripBusy ? "on" : "off")}, string {(StringOn ? "on" : "off")}, rope {(pullHole >= 0 ? "on" : "off")}, flood {(floodHole >= 0 ? "on" : "off")}, puddles {pools.Count}");
            return text.ToString();
        }
    }

    // ---------------------------------------------------------------- the framework thread

    /// Every framework tick: who the two are, everything gone on a zone change, the bellies, and the bodies kept wanted
    /// while anything goes on.
    public void Tick(nint me, nint other, BodyPipeline pipeline)
    {
        var list = new List<nint>(2);
        if (me != 0 && !BodyRegistry.DrawnLalafell(me)) list.Add(me);
        if (other != 0 && other != me && !BodyRegistry.DrawnLalafell(other)) list.Add(other);
        // Watched bodies are followed too (seen-by-others); what there is one of at a time (a drip set, a string, a
        // rope, a flood) is shared by everyone on this screen.
        foreach (var w in sync.WatchedBodies)
            if (w != me && w != other && DpsState.Alive(w) && !BodyRegistry.DrawnLalafell(w)) list.Add(w);
        (self, partner) = (me, other != me ? other : 0);
        pair = list.ToArray();
        var zone = me == 0 ? 0u : Plugin.ClientState.TerritoryType;
        if (zone != territory)
        {
            territory = zone;
            foreach (var p in people.Values) reactions.SetBellyFill(p.Actor, 0f);
            people.Clear();
            asked.Enqueue(_ => Forget());
        }
        foreach (var gone in people.Keys)
            if (Array.IndexOf(pair, gone) < 0 && !DpsState.Alive(gone)) people.TryRemove(gone, out _);
        Reactions.Jiggle.BellyFillSize = Math.Clamp(config.BellyFillSize, 1f, 6f);
        Bellies(pipeline);
        var inDps = false;
        if (dps.Active)
            foreach (var link in state.Links)
                inDps |= Array.IndexOf(pair, link.Giver) >= 0 || Array.IndexOf(pair, link.Receiver) >= 0;
        awake = busy || !asked.IsEmpty || (inDps && (config.CumOn || DroolAsked()));
        if (!awake) return;
        foreach (var actor in pair)
        {
            registry.Request(actor);
            pipeline.Want(actor);
        }
    }

    /// Each filled belly eased to how full it is and handed to the jiggle (S&amp;G's ApplyBellyFill); it drains by itself.
    private void Bellies(BodyPipeline pipeline)
    {
        var now = stage.Now;
        var dt = (float)Math.Clamp(bellyAt > 0 ? now - bellyAt : 0, 0.001, 0.1);
        bellyAt = now;
        foreach (var p in people.Values)
        {
            if (p.BellyWant <= 0f && p.BellyShown <= 0f) continue;
            p.BellyWant = FluidMath.BellyDrain(p.BellyWant, dt);
            var want = SetOf(p.Actor).BellyFills && !BodyRegistry.DrawnLalafell(p.Actor) && DpsState.Alive(p.Actor) ? p.BellyWant : 0f;
            p.BellyShown = FluidMath.BellyEase(p.BellyShown, want, dt);
            if (want <= 0f && p.BellyShown < 0.002f)
            {
                p.BellyShown = 0f;
                reactions.SetBellyFill(p.Actor, 0f);
                continue;
            }
            reactions.SetBellyFill(p.Actor, p.BellyShown);
            pipeline.Want(p.Actor);
        }
    }

    // ---------------------------------------------------------------- the stepping thread

    public void Step(double now, float dt)
    {
        while (asked.TryDequeue(out var ask)) ask(now);
        StepCover(now);
        StepLeaks(now);
        StepMouth(now);
        droolBusy = StepDrool(now);
        if (!config.CumOn)
        {
            Forget();
            busy = droolBusy;
            return;
        }
        var going = false;
        foreach (var actor in pair)
        {
            if (Of(actor) is not { } p || !stage.Alive(actor)) continue;
            Steady(p, now);
            ApplyRun(p, p.Squirt, now);
            ApplyRun(p, p.Milk, now);
            HoleUse(p, now, dt);
            going |= p.Squirt.Busy(now) || p.Milk.Busy(now) || p.SquirtAt >= 0 || p.MilkAt >= 0 || p.TipDripAt >= 0 || now < p.FillUntil[0] || now < p.FillUntil[1];
        }
        StepDrips(now);
        StepString(now);
        if (pullHole >= 0) StepPullRope(now);
        StepFlood(now);
        going |= StepPools(now);
        going |= StepPee(now);
        busy = droolBusy || going || leaks.Count > 0 || DripBusy || StringOn || pullHole >= 0 || floodHole >= 0 || floodWaiting.Count > 0 || lipsDue.Count > 0;
    }

    /// Everything that's out now gone (a zone change, show cum off); what's kept on the floor is the cum's to clear.
    private void Forget()
    {
        foreach (var p in people.Values)
        {
            p.Squirt.Stop();
            p.Milk.Stop();
            p.SquirtAt = p.MilkAt = p.TipDripAt = -1;
            p.Milking = false;
        }
        StopDrips();
        stringSpot = -1;
        stringAsk = -1;
        pullHole = -1;
        floodHole = -1;
        floodBusy = false;
        floodPoints.Clear();
        floodPools.Clear();
        floodWaiting.Clear();
        pools.Clear();
        pees.Clear();
        selfPeeUntil = -1;
    }
}
