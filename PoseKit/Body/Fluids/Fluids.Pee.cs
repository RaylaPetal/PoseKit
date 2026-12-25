using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Climax;

namespace PoseKit.Body.Fluids;

/// <summary>
/// Pee (PoseKit's own; S&amp;G has none): a steady stream for a few seconds out of the tip, or the pussy with no penis,
/// the way it points or thrown to land where its owner clicked, as the aimed cum is. It is the cum's own pieces in pee's
/// look (<see cref="CumStyle.Pee"/>), so it flies, lands on skin and floor and is kept and cleaned as cum is; where it
/// lands it takes the place of what was there. Into a mouth it's on, nothing shows: that mouth holds it, to swallow or
/// spit (<see cref="MouthCum"/>). One event, <c>pe</c>, with the aim as the aimed cum's <c>cl</c> has it.
/// </summary>
public sealed unsafe partial class Fluids
{
    private const double PeeFor = 6.0, PeeEaseIn = 0.35, PeeEaseOut = 1.1;
    private const float PeeRate = 24f;

    private sealed class PeeRun
    {
        public nint Who;
        public double Start, Next;
        public int Strand;
        public bool Aimed;
    }

    private readonly List<PeeRun> pees = [];
    // Till when this player's own is going (the stage's clock): by time, so it can never stay on.
    private double selfPeeUntil = -1;

    /// A mouth took someone's pee (whose mouth, whose pee): for <see cref="MouthCum"/>.
    public Action<nint, nint>? PeeInMouth { get; set; }

    /// Pee is offered: fluids shown, the setting on, not a Lalafell.
    public bool PeeOffered => self != 0 && config.PeeOn && config.CumOn && !BodyRegistry.DrawnLalafell(self);

    /// This player is peeing now.
    public bool Peeing => stage.Now < selfPeeUntil;

    /// This player pees, on both screens; with an aim, it's thrown to land there (on <paramref name="aimOn"/>'s skin at
    /// <paramref name="aimLocal"/> in their own space, or a spot in the world).
    public bool Pee(Vector3? aimAt = null, nint aimOn = 0, Vector3 aimLocal = default)
    {
        if (!PeeOffered || Peeing) return false;
        var who = self;
        StartPee(who, aimAt, aimOn, aimLocal);
        if (aimAt is { } at)
        {
            // On the sender (1), on the receiver (2), or a spot in the world (0).
            var on = aimOn == who ? 1 : aimOn != 0 && aimOn == partner ? 2 : 0;
            var p = on == 0 ? at : aimLocal;
            sync.SendEvent("pe", on.ToString(), BodySync.Number(p.X), BodySync.Number(p.Y), BodySync.Number(p.Z));
        }
        else sync.SendEvent("pe");
        return true;
    }

    private void PartnerPees(string[] args) => Pees(partner, self, args);

    /// <paramref name="other"/>: who "on the receiver" means for this one (this player for the partner's, a watched
    /// body's own partner for theirs).
    private void Pees(nint who, nint other, string[] args)
    {
        if (who == 0 || !config.CumOn || !config.PeeOn || BodyRegistry.DrawnLalafell(who)) return;
        if (args.Length >= 4 && int.TryParse(args[0], out var on) && BodySync.TryNumber(args[1], out var x) && BodySync.TryNumber(args[2], out var y) &&
            BodySync.TryNumber(args[3], out var z))
        {
            var p = new Vector3(x, y, z);
            var actor = on == 1 ? who : on == 2 ? other : 0;
            if (on == 2 && actor == 0) StartPee(who, null, 0, default);
            else if (actor == 0) StartPee(who, p, 0, default);
            else if (p.Length() < 3f && Reactions.BodyReactions.Root(actor, out var rootAt, out var rootTurn, out var scale))
                StartPee(who, rootAt + Vector3.Transform(p * MathF.Max(scale.Y, 0.01f), rootTurn), actor, p);
            else StartPee(who, null, 0, default);
            return;
        }
        StartPee(who, null, 0, default);
    }

    /// The framework thread: into a mouth that's on it, that mouth holds it; else the stream starts on the stepping thread.
    private void StartPee(nint who, Vector3? aimAt, nint aimOn, Vector3 aimLocal)
    {
        if (who == self) selfPeeUntil = stage.Now + PeeFor;
        foreach (var link in state.Links)
        {
            if (link.Giver != who || link.Spot != Spot.Mouth || link.Anal || link.Receiver == who) continue;
            PeeInMouth?.Invoke(link.Receiver, who);
            asked.Enqueue(now => pees.Add(new PeeRun { Who = who, Start = now, Strand = -1 }));
            return;
        }
        if (aimAt is { } at) stage.SetAim(who, at, aimOn, aimLocal, PeeFor + 1);
        else stage.ClearAim(who);
        var aimed = aimAt != null;
        asked.Enqueue(now =>
        {
            pees.RemoveAll(p => p.Who == who);
            if (pees.Count > 4) pees.Clear();
            pees.Add(new PeeRun { Who = who, Start = now, Next = now, Strand = stage.Cum.NewStrand(), Aimed = aimed });
        });
    }

    /// Where it comes out and which way: the shaft's tip, else the pussy as squirt has it.
    private bool PeeSource(Person p, out Vector3 at, out Vector3 dir, out float speed)
    {
        var who = p.Actor;
        if (registry.HasPenis(who) && stage.Tip(who, out at, out dir))
        {
            // Hanging down it only dribbles; standing out it carries.
            speed = 2.4f;
            return true;
        }
        speed = 1.5f;
        return Source(p.Squirt, who, SetOf(who), SpotsOf(who), 0, out at, out dir);
    }

    private bool StepPee(double now)
    {
        for (var i = pees.Count - 1; i >= 0; i--)
        {
            var run = pees[i];
            var t = now - run.Start;
            var p = Of(run.Who);
            if (t >= PeeFor || p == null || !stage.Alive(run.Who) || !config.PeeOn)
            {
                pees.RemoveAt(i);
                continue;
            }
            // In a mouth: nothing to draw, only the time it takes.
            if (run.Strand < 0 || now < run.Next) continue;
            if (!PeeSource(p, out var at, out var dir, out var speed) || !stage.Root(run.Who, out _, out _, out var bodySize)) continue;
            var size = Math.Clamp(bodySize, 0.3f, 3f);
            // Starting and trailing off: weaker, so it falls short, then drips.
            var flow = (float)Math.Clamp(Math.Min(t / PeeEaseIn, (PeeFor - t) / PeeEaseOut), 0.12, 1.0);
            var floor = stage.Floor(at, run.Who);
            var count = Math.Clamp((int)((now - run.Next) * PeeRate) + 1, 1, 3);
            run.Next = now + 1.0 / PeeRate;
            for (var k = 0; k < count; k++)
            {
                var fast = speed * size * (0.45f + 0.55f * flow) * (0.97f + 0.06f * Next());
                var way = Bones.SafeNormal(dir + Vector3.UnitY * 0.1f, dir);
                // Aimed: thrown to land there while it's flowing well; trailing off, it falls short of it.
                var aimSpeed = fast;
                if (run.Aimed && stage.AimWay(run.Who, at, ref aimSpeed, out var aimedWay))
                {
                    way = aimedWay;
                    fast = aimSpeed * (0.45f + 0.55f * flow);
                }
                way = Bones.SafeNormal(way + Scatter() * 0.03f, way);
                stage.Cum.Throw(stage, run.Who, at, way * fast, (0.6f + 0.15f * Next()) * (0.7f + 0.3f * flow), floor, now, pee: true, strand: run.Strand);
            }
        }
        return pees.Count > 0;
    }
}
