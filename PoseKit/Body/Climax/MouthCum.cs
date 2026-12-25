using System;
using System.Collections.Concurrent;
using System.Numerics;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;
using PoseKit.Body.Sounds;

namespace PoseKit.Body.Climax;

/// <summary>
/// Cum in the mouth after a shaft came in it, and what's done with it (PoseKit's own; S&amp;G has none): a little shows on
/// the lips as the throbs go on, and it's held until its owner swallows (the head tips back, the throat works twice, the
/// lips come clean) or spits (the head goes forward, the mouth opens, it runs down the chin and falls). Each screen works
/// out the holding from the climax it already shows; only the choice is sent: <c>sw</c>, <c>sp</c>.
/// </summary>
public sealed unsafe class MouthCum : IBodyWriter
{
    private const float SwallowFor = 1.5f, SpitFor = 1.3f, HeadBack = 0.14f, Gulp = 0.05f, HeadDown = 0.2f;

    private sealed class Mouth
    {
        public nint From;
        public bool Held, Done, Pee;
        public int Act;
        public float T;
    }

    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly Func<BodyReactions> reactions;
    private readonly Func<Fluids.Fluids> fluids;
    private readonly Func<BodySounds> sounds;
    private readonly BodySync sync;
    private readonly ConcurrentDictionary<nint, Mouth> mouths = new();

    public MouthCum(DpsState state, DpsSessions dps, Func<BodyReactions> reactions, Func<Fluids.Fluids> fluids, Func<BodySounds> sounds, BodySync sync)
    {
        this.state = state;
        this.dps = dps;
        this.reactions = reactions;
        this.fluids = fluids;
        this.sounds = sounds;
        this.sync = sync;
        sync.OnEvent("sw", _ => Act(dps.PartnerActor, 1));
        sync.OnEvent("sp", _ => Act(dps.PartnerActor, 2));
        // Watched bodies (seen-by-others): their own mouths, this screen only. The speed's "sp" has words; this has none.
        sync.OnWatched("sw", (who, _, _) => Act(who, 1));
        sync.OnWatched("sp", (who, _, args) =>
        {
            if (args.Length == 0) Act(who, 2);
        });
    }

    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    /// This player's mouth holds cum and nothing's being done with it yet: Swallow and Spit are offered.
    public bool Offered => Me is var me && me != 0 && mouths.TryGetValue(me, out var m) && m is { Held: true, Act: 0 };

    public void Swallow()
    {
        if (!Offered) return;
        Act(Me, 1);
        sync.SendEvent("sw");
    }

    public void Spit()
    {
        if (!Offered) return;
        Act(Me, 2);
        sync.SendEvent("sp");
    }

    private void Act(nint actor, int act)
    {
        if (actor == 0 || !mouths.TryGetValue(actor, out var m) || !m.Held || m.Act != 0) return;
        m.T = 0f;
        m.Done = false;
        m.Act = act;
    }

    /// A shaft came (<see cref="ClimaxService.ShaftCame"/>): in a mouth, that mouth holds it.
    public void ShaftCame(nint shaft, bool inside)
    {
        foreach (var link in state.Links)
        {
            if (link.Giver != shaft || link.Spot != Spot.Mouth || !link.UsesShaft || BodyRegistry.DrawnLalafell(link.Receiver)) continue;
            if (mouths.Count > 24) mouths.Clear();
            mouths[link.Receiver] = new Mouth { From = shaft, Held = true };
            fluids().MouthTakes(link.Receiver, shaft);
            return;
        }
    }

    /// Someone peed in this mouth (<see cref="Fluids.Fluids.PeeInMouth"/>): held the same way, in pee's look.
    public void TookPee(nint mouth, nint from)
    {
        if (mouth == 0 || BodyRegistry.DrawnLalafell(mouth)) return;
        if (mouths.Count > 24) mouths.Clear();
        mouths[mouth] = new Mouth { From = from, Held = true, Pee = true };
        fluids().MouthTakes(mouth, from, pee: true);
    }

    /// What this player's mouth holds, in a word, for the bar.
    public string HeldWord => Me is var me && me != 0 && mouths.TryGetValue(me, out var m) && m.Pee ? "pee" : "cum";

    /// Cleaned up (0: everyone): nothing held any more.
    public void Cleaned(nint actor)
    {
        if (actor == 0) mouths.Clear();
        else mouths.TryRemove(actor, out _);
    }

    /// Framework thread: the bodies asked for while a head is being moved.
    public void Tick(BodyPipeline pipeline)
    {
        foreach (var (actor, m) in mouths)
        {
            if (!DpsState.Alive(actor)) mouths.TryRemove(actor, out _);
            else if (m.Act != 0) pipeline.Want(actor);
        }
    }

    public void Write(BodyFrame frame)
    {
        foreach (var (actor, m) in mouths)
        {
            if (m.Act == 0 || frame.BodyOf(actor) is not { } body) continue;
            m.T += Math.Clamp(frame.Dt, 0f, 0.1f);
            var over = m.Act == 1 ? SwallowFor : SpitFor;
            var x = Math.Clamp(m.T / over, 0f, 1f);
            var bump = MathF.Sin(x * MathF.PI);
            bump *= bump;
            if (m.Act == 1)
            {
                // Back with the head, and the throat working twice under it.
                Turn(body, "j_kao", -HeadBack * bump);
                Turn(body, "j_kubi", Gulp * (Pulse(m.T, 0.5f) + Pulse(m.T, 0.95f)));
                if (!m.Done && m.T >= 0.5f)
                {
                    m.Done = true;
                    m.Held = false;
                    fluids().MouthSwallows(actor);
                    if (body.Read("j_kao", out var head, out _))
                        sounds().Play(BodySound.Gag, body.ToWorld(head), 0.45f, style: 3 + (BodyRegistry.DrawnFemale(actor) ? 0 : SoundSynth.MaleFrom));
                }
            }
            else
            {
                Turn(body, "j_kubi", HeadDown * 0.4f * bump);
                Turn(body, "j_kao", HeadDown * 0.6f * bump);
                // The mouth open for it, unless something's in it still.
                if (!MouthBusy(actor)) reactions().Lick(actor, bump, false, 0f);
                if (!m.Done && m.T >= 0.4f)
                {
                    m.Done = true;
                    m.Held = false;
                    fluids().MouthSpits(actor, m.From, m.Pee);
                }
            }
            if (m.T >= over) mouths.TryRemove(actor, out _);
        }
    }

    private bool MouthBusy(nint actor)
    {
        foreach (var link in state.Links)
            if (link.Receiver == actor && link.Spot == Spot.Mouth) return true;
        return false;
    }

    // A short push and back, a quarter of a second, starting at that time.
    private static float Pulse(float t, float at) => t < at || t > at + 0.25f ? 0f : MathF.Sin((t - at) / 0.25f * MathF.PI);

    // A nod: forward for more than nothing, about the body's own sideways axis.
    private static void Turn(Body body, string bone, float angle)
    {
        if (MathF.Abs(angle) < 1e-4f) return;
        var index = body.Index(bone);
        if (index < 0 || !body.Read(index, out var at, out _)) return;
        Bones.RotateSubtree(body.Pose, body.Subtree(index), at, Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle));
    }
}
