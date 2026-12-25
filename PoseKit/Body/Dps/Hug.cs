using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// Hugging the partner, with no DPS and no animation needed: from wherever this player stands both hands go round them,
/// onto their back from in front or the side, round their waist from behind. Two hands resting on their skin, so the arms
/// wrap round and the body leans or crouches in to reach. Again: let go. Mutual (PoseKit's own; S&amp;G's is one-sided
/// and the other hugs back with their own): the hugged one's arms go round the hugger too, on every screen, a companion's
/// as well. Sent as <c>hg 1</c> and <c>hg 0</c>; each screen picks the skin points itself from where the two stand.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby's Hug.cs (GPL-3.0, see THIRD-PARTY-NOTICES.md). There the hugged one is the
/// game's target and pairs see the hands through its sync; here it is the paired partner.</remarks>
public sealed unsafe class Hug
{
    /// How long their skin may take to be read, and how long a hug may be without a hand on them, before it's given up (s).
    private const double ReadWithin = 4, HandsWithin = 1.5;

    private readonly DpsSessions dps;
    private readonly BodySync sync;
    // 0 this player's hug, 1 the partner's: who's hugged, since when, and what the hands last said.
    private readonly nint[] on = new nint[2];
    private readonly double[] since = new double[2], heldAt = new double[2];
    private readonly int[] hands = new int[2];
    private volatile bool any;
    // The other slot was started with this one, as its hug back: it ends with it, and says nothing by itself.
    private readonly bool[] back = new bool[2];

    public Hug(DpsSessions dps, BodySync sync, DpsHands dpsHands)
    {
        this.dps = dps;
        this.sync = sync;
        sync.OnEvent("hg", PartnerHugs);
        // For those watching (seen-by-others): this player's own hug while it lasts (a hug back says nothing, as to
        // the partner). A watched pair's is drawn both ways, as it is here.
        sync.AddSharedState("hg", () => on[0] != 0 && !back[0] && !sync.IsWatched(on[0]) ? "1" : null, (who, with, value) =>
        {
            watchedOwners.RemoveAll(o => o.Who == who);
            if (value == "1" && with != 0 && sync.IsWatched(with) && watchedOwners.Count < Watched.Length / 2 && DpsState.Alive(who) && DpsState.Alive(with)
                && !BodyRegistry.DrawnLalafell(who) && !BodyRegistry.DrawnLalafell(with) && Near(who, with))
                watchedOwners.Add((who, with));
            SetWatched();
        });
        dpsHands.HugHelp = Helping;
        dpsHands.HugHeld = (k, state) =>
        {
            if (k < 2) hands[k] = state;
        };
    }

    // Watched pairs' hugs: whose state says so, and the slots the hands go by (2 and up; a hug and the hug back).
    private readonly List<(nint Who, nint With)> watchedOwners = [];
    private volatile (nint By, nint On)[] Watched = new (nint, nint)[DpsHands.HugSlots - 2];

    private void SetWatched()
    {
        var was = Watched;
        var next = new (nint By, nint On)[was.Length];
        var want = new List<(nint By, nint On)>();
        foreach (var (who, with) in watchedOwners)
            foreach (var pair in new[] { (who, with), (with, who) })
                if (!want.Contains(pair)) want.Add(pair);
        // Each stays in its slot, so its hands keep the spots they picked.
        for (var i = 0; i < was.Length; i++)
            if (was[i].By != 0 && want.Remove(was[i])) next[i] = was[i];
        foreach (var pair in want)
        {
            var free = Array.FindIndex(next, slot => slot.By == 0);
            if (free >= 0) next[free] = pair;
        }
        Watched = next;
    }

    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
    private static double Now => Environment.TickCount64 / 1000.0;

    /// This player is hugging the partner.
    public bool On => on[0] != 0;

    /// Whether a hug can be asked for at all: paired, the partner here, neither a Lalafell.
    public bool Offered => dps.PartnerActor is var partner && partner != 0 && Me is var me && me != 0 && DpsState.Alive(partner)
        && !BodyRegistry.DrawnLalafell(me) && !BodyRegistry.DrawnLalafell(partner);

    private (nint By, nint On)? Helping(int k)
    {
        if (k >= 2) return k - 2 < Watched.Length && Watched[k - 2] is { By: not 0 } hug ? hug : null;
        if (!any) return null;
        var whom = on[k];
        if (whom == 0) return null;
        return k == 0 ? (self, whom) : (peer, whom);
    }

    // The two as of the last framework tick: the bone thread doesn't read the object table.
    private nint self, peer;

    /// This player hugs the partner; again: lets go.
    public void Toggle()
    {
        if (on[0] != 0)
        {
            Release(0, true);
            return;
        }
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0) return;
        if (partner == 0 || !DpsState.Alive(partner))
        {
            Plugin.ChatGui.Print("[PoseKit] Pair with someone and stand by them to hug them.");
            return;
        }
        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) return;
        if (BodyRegistry.DrawnLalafell(me) || BodyRegistry.DrawnLalafell(partner))
        {
            Plugin.ChatGui.Print("[PoseKit] Hugging isn't available for Lalafells.");
            return;
        }
        if (!Near(me, partner))
        {
            Plugin.ChatGui.Print("[PoseKit] Get right by them to hug them.");
            return;
        }
        Start(0, partner);
        // They hug back.
        if (on[1] == 0)
        {
            Start(1, me);
            back[1] = true;
        }
        sync.SendEvent("hg", "1");
    }

    private void Start(int k, nint whom)
    {
        self = Me;
        peer = dps.PartnerActor;
        hands[k] = 0;
        back[k] = false;
        since[k] = heldAt[k] = Now;
        on[k] = whom;
        any = true;
    }

    private void Release(int k, bool tell)
    {
        if (on[k] == 0) return;
        on[k] = 0;
        var wasBack = back[k];
        back[k] = false;
        // The hug back goes with the hug it answered.
        if (back[1 - k]) on[1 - k] = 0;
        back[1 - k] = false;
        any = on[0] != 0 || on[1] != 0;
        if (tell && k == 0 && !wasBack) sync.SendEvent("hg", "0");
    }

    private void PartnerHugs(string[] args)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (args.Length < 1 || me == 0 || partner == 0) return;
        if (args[0] == "0") Release(1, false);
        else if (args[0] == "1" && !BodyRegistry.DrawnLalafell(me) && !BodyRegistry.DrawnLalafell(partner) && Near(partner, me))
        {
            Start(1, me);
            // This player hugs back.
            if (on[0] == 0)
            {
                Start(0, partner);
                back[0] = true;
            }
        }
    }

    private static bool Near(nint a, nint b)
    {
        if (Body.ForReading(a) is not { } one || Body.ForReading(b) is not { } two) return false;
        return HugMath.Near(one.RootAt, one.RootScale.Y, two.RootAt, two.RootScale.Y);
    }

    /// Framework thread: the bodies asked for; over if they went, unpaired, or one walked off; said when it couldn't be.
    public void Tick(BodyPipeline pipeline)
    {
        if (watchedOwners.Count > 0)
        {
            if (watchedOwners.RemoveAll(o => !sync.IsWatched(o.Who) || !sync.IsWatched(o.With) || !DpsState.Alive(o.Who) || !DpsState.Alive(o.With) || !Near(o.Who, o.With)) > 0)
                SetWatched();
            foreach (var (who, with) in watchedOwners)
            {
                pipeline.Want(who);
                pipeline.Want(with);
            }
        }
        if (!any) return;
        var me = self = Me;
        var partner = peer = dps.PartnerActor;
        if (me == 0 || partner == 0 || !DpsState.Alive(partner))
        {
            Release(0, false);
            Release(1, false);
            return;
        }
        pipeline.Want(me);
        pipeline.Want(partner);
        var now = Now;
        for (var k = 0; k < 2; k++)
        {
            if (on[k] == 0) continue;
            var state = hands[k];
            if (state == 1) heldAt[k] = now;
            // A hug back fails quietly: it's the other's hug that's told about.
            var mine = k == 0 && !back[k];
            if (!Near(me, partner)) Release(k, mine);
            else if (state == -1)
            {
                if (mine) Plugin.ChatGui.Print("[PoseKit] Couldn't find where to put your arms round them.");
                Release(k, mine);
            }
            else if (state == 0 && heldAt[k] <= since[k] && now - since[k] > ReadWithin)
            {
                if (mine) Plugin.ChatGui.Print("[PoseKit] Couldn't hug them (their body couldn't be read, or your hands are busy).");
                Release(k, mine);
            }
            // The hands gone (a hand DPS took both): the hug is over.
            else if (heldAt[k] > since[k] && now - heldAt[k] > HandsWithin) Release(k, mine);
        }
    }
}
