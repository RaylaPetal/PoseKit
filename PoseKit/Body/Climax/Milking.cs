using System;
using System.Numerics;
using PoseKit.Body.Dps;
using PoseKit.Body.Fluids;

namespace PoseKit.Body.Climax;

/// <summary>
/// Milking (PoseKit's own; S&amp;G has only its milk): hands on the breasts squeezing in the milk's own rhythm, milk out of
/// both nipples with each squeeze, until it's pressed again. On oneself the hands are the titjob's pose against the chest
/// (<see cref="TitsStroke.MilkPose"/>); on the partner they are two helping hands of <see cref="DpsHands"/> laid on their
/// breasts, which are pressed together with each squeeze. In an emote or a DPS the arms stay as they are and only the
/// milk comes. Events: <c>ms 0|1</c> (the sender milks themselves), <c>mo 0|1</c> (the sender milks whoever receives it).
/// </summary>
public sealed unsafe class Milking : IBodyWriter
{
    private const float Reach = 0.85f, TooFar = 1.6f, EaseIn = 0.5f;

    private sealed class Run
    {
        /// Whose breasts, whose hands (the same for one's own).
        public nint On, By;
        public float T, W;
        public bool Still, Ending;
    }

    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly TitsStroke tits;
    private readonly Func<Fluids.Fluids> fluids;
    private readonly BodySync sync;
    // At most one each way: mine on me, mine on the partner, the partner's on themselves, the partner's on me.
    private readonly Run?[] runs = new Run?[4];
    private long last;

    public Milking(DpsState state, DpsSessions dps, TitsStroke tits, Func<Fluids.Fluids> fluids, BodySync sync)
    {
        this.state = state;
        this.dps = dps;
        this.tits = tits;
        this.fluids = fluids;
        this.sync = sync;
        sync.OnEvent("ms", args => Partner(2, args));
        sync.OnEvent("mo", args => Partner(3, args));
    }

    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    private bool On(int which) => runs[which] is { Ending: false };

    /// This player is milking themselves; their partner.
    public bool SelfOn => On(0);
    public bool PartnerOn => On(1);

    /// Milking the partner is offered: paired, with them here.
    public bool PartnerOffered => dps.PartnerActor is var p && p != 0 && DpsState.Alive(p) && !BodyRegistry.DrawnLalafell(p);

    /// This player's own hands on their own breasts, on and off.
    public void ToggleSelf()
    {
        var me = Me;
        if (me == 0 || !fluids().MilkOffered) return;
        if (On(0)) Stop(0);
        else Start(0, me, me);
        sync.SendEvent("ms", On(0) ? "1" : "0");
    }

    /// This player's hands on the partner's breasts, on and off.
    public void TogglePartner()
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || !fluids().MilkOffered) return;
        if (On(1)) Stop(1);
        else
        {
            if (!PartnerOffered) return;
            if (!PoseTaken(me) && Body.ForReading(partner) is { } theirs && Body.ForReading(me) is { } mine && mine.Read("j_sebo_c", out var chest, out _) &&
                BodySpots.Breasts(theirs, out var left, out var right, out _) &&
                Vector3.Distance(theirs.ToWorld((left + right) * 0.5f), mine.ToWorld(chest)) > Reach * mine.Size)
            {
                Plugin.ChatGui.Print("[PoseKit] Can't reach their breasts from here. Stand closer and try again.");
                return;
            }
            Start(1, partner, me);
        }
        sync.SendEvent("mo", On(1) ? "1" : "0");
    }

    private void Partner(int which, string[] args)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || partner == 0 || args.Length < 1) return;
        if (args[0] != "1") Stop(which);
        else if (!On(which)) Start(which, which == 2 ? partner : me, partner);
    }

    private void Start(int which, nint on, nint by)
    {
        if (BodyRegistry.DrawnLalafell(on) || BodyRegistry.DrawnLalafell(by)) return;
        runs[which] = new Run { On = on, By = by, Still = PoseTaken(by) };
        fluids().MilkWhile(on, true);
    }

    private void Stop(int which)
    {
        if (runs[which] is not { Ending: false } r) return;
        r.Ending = true;
        // Someone else still at the same breasts: the milk goes on.
        foreach (var other in runs)
            if (other is { Ending: false } && other.On == r.On) return;
        fluids().MilkWhile(r.On, false);
    }

    /// In an emote or a sitting pose, or with a hand, the mouth or the breasts in a DPS: the arms aren't this feature's.
    private bool PoseTaken(nint actor)
    {
        if (!state.NoAnimation(actor)) return true;
        foreach (var link in state.Links)
            if (link.Receiver == actor && (BodySpots.IsHand(link.Spot) || link.Spot == Spot.Breasts)) return true;
        return false;
    }

    /// How hard the hands squeeze now (0 to 1): the milk's own beat.
    private static float Squeeze(Run r) => r.Ending ? 0f : FluidMath.MilkStrength(r.T);

    /// For the helping hands: who milks whom and how hard the squeeze is now, each of the two that can be.
    public (nint By, nint On, float Squeeze, float Weight)? Helping(int k) =>
        runs[k == 0 ? 1 : 3] is { Still: false } r && r.On != r.By ? (r.By, r.On, Squeeze(r), r.W) : null;

    /// Framework thread: each one a frame on; ended by itself when someone's gone, they've walked apart, or fluids are off.
    public void Tick(BodyPipeline pipeline)
    {
        var ticks = Environment.TickCount64;
        var dt = Math.Clamp((ticks - last) / 1000f, 0f, 0.1f);
        last = ticks;
        var partner = dps.PartnerActor;
        for (var k = 0; k < runs.Length; k++)
        {
            if (runs[k] is not { } r) continue;
            var gone = !DpsState.Alive(r.On) || !DpsState.Alive(r.By) || !fluids().MilkOffered || (k != 0 && (partner == 0 || (r.On != partner && r.By != partner)));
            if (!gone && r.On != r.By && Body.ForReading(r.On) is { } a && Body.ForReading(r.By) is { } b && Vector3.Distance(a.RootAt, b.RootAt) > TooFar * a.Size) gone = true;
            if (gone && !r.Ending)
            {
                Stop(k);
                r.Ending = true;
                if (k < 2) sync.SendEvent(k == 0 ? "ms" : "mo", "0");
            }
            r.T += dt;
            r.W = Math.Clamp(r.W + (r.Ending ? -dt : dt) / EaseIn, 0f, 1f);
            if (r.Ending && r.W <= 0f)
            {
                runs[k] = null;
                continue;
            }
            if (DpsState.Alive(r.On)) pipeline.Want(r.On);
            if (DpsState.Alive(r.By)) pipeline.Want(r.By);
        }
    }

    public void Write(BodyFrame frame)
    {
        foreach (var r in runs)
        {
            if (r == null || r.W <= 0f || frame.BodyOf(r.On) is not { } body) continue;
            var squeeze = Squeeze(r);
            var w = r.W * r.W * (3f - 2f * r.W);
            if (r.On == r.By)
            {
                // One's own: the hands on the breasts as in a titjob, pressing them together with each squeeze.
                if (!r.Still) tits.MilkPose(body, w, squeeze);
                else Press(body, squeeze * w);
            }
            else Press(body, squeeze * w);
        }
    }

    /// Someone else's hands on them (or one's own arms left alone): each breast pressed in toward the other and a little
    /// up with the squeeze.
    private static void Press(Body body, float squeeze)
    {
        if (squeeze <= 0.001f) return;
        for (var side = 0; side < 2; side++)
        {
            var i = body.Index(side == 0 ? "j_mune_l" : "j_mune_r");
            // Model X is the body's left.
            if (i >= 0) Bones.MoveSubtree(body.Pose, body.Subtree(i), new Vector3((side == 0 ? -1f : 1f) * 0.014f, 0.006f, 0f) * squeeze);
        }
    }
}
