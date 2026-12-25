using System;
using System.Collections.Concurrent;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Climax;

/// <summary>
/// Licking cum off the partner (PoseKit's own; S&amp;G has none): a spot picked on their skin, this player's mouth leant
/// or knelt to it on the kiss lean, a few licks, and the kept cum round the spot gone as they go. With an animation or a
/// DPS on, the pose is theirs: no lean, the cum just goes. The partner's screen gets <c>lk x y z nx ny nz</c> (the spot on
/// their own body, as picked), <c>lkc</c> once the mouth is there (their cum goes too) and <c>lkx</c> when it couldn't reach.
/// </summary>
public sealed unsafe class LickClean : IBodyWriter
{
    private const float EaseIn = 0.9f, EaseOut = 0.6f, Licks = 2.4f, Wide = 0.1f, Narrow = 0.03f, GivesUp = 8f;

    private sealed class Run
    {
        public nint Licker, On;
        public Vector3 Local, Normal;
        public bool Mine, Still, CleanGo, Ending;
        public float Weight, Phase, CleanFor, Held;
        public int Missed, NoBody, Wipes;
        public bool Low;
    }

    private readonly BodyCrouch crouch;
    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly Oral oral;
    private readonly Func<BodyReactions> reactions;
    private readonly Func<CumStage> stage;
    private readonly BodySync sync;
    private readonly ConcurrentQueue<string> toSend = new();
    private readonly ConcurrentQueue<string> toSay = new();
    private volatile Run? run;
    // Watched pairs', by who licks.
    private readonly ConcurrentDictionary<nint, Run> watched = new();

    public LickClean(BodyCrouch crouch, DpsState state, DpsSessions dps, Oral oral, Func<BodyReactions> reactions, Func<CumStage> stage, BodySync sync)
    {
        this.crouch = crouch;
        this.state = state;
        this.dps = dps;
        this.oral = oral;
        this.reactions = reactions;
        this.stage = stage;
        this.sync = sync;
        sync.OnEvent("lk", PartnerLicks);
        sync.OnEvent("lkc", _ =>
        {
            if (run is { Mine: false } r) r.CleanGo = true;
        });
        sync.OnEvent("lkx", _ =>
        {
            if (run is { Mine: false } r) r.Ending = true;
        });
        // A watched pair's (seen-by-others): the one who says it licks the one they are with, this screen only.
        sync.OnWatched("lk", (who, with, args) =>
        {
            if (with == 0 || !sync.IsWatched(with) || watched.Count >= 6 || !Spot(args, out var local, out var normal)) return;
            if (BodyRegistry.DrawnLalafell(who) || BodyRegistry.DrawnLalafell(with)) return;
            watched[who] = new Run { Licker = who, On = with, Local = local, Normal = normal, Still = PoseTaken(who) };
        });
        sync.OnWatched("lkc", (who, _, _) =>
        {
            if (watched.TryGetValue(who, out var r)) r.CleanGo = true;
        });
        sync.OnWatched("lkx", (who, _, _) =>
        {
            if (watched.TryGetValue(who, out var r)) r.Ending = true;
        });
    }

    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    /// Whether there's something to lick: cum on the partner's skin, on this screen.
    public bool Offered => dps.PartnerActor is var partner && partner != 0 && Me != 0 && !BodyRegistry.DrawnLalafell(Me) && !BodyRegistry.DrawnLalafell(partner) && stage().OnBody(partner);

    public bool Going => run != null;

    /// For the helping hands: who licks whom now, and whether the spot is below their hips. None with the pose taken.
    public (nint Licker, nint On, bool Low)? Helping => run is { Still: false, Ending: false } r ? (r.Licker, r.On, r.Low) : null;

    /// The same for each going on this screen: slot 0 this player's or the partner's, the rest watched pairs'.
    public (nint Licker, nint On, bool Low)? HelpingAt(int k)
    {
        if (k == 0) return Helping;
        if (watched.IsEmpty) return null;
        foreach (var r in watched.Values)
            if (r is { Still: false, Ending: false } && --k == 0) return (r.Licker, r.On, r.Low);
        return null;
    }

    /// This player licks the partner clean round a spot on their skin (their model space, with the way the skin faces).
    public void Start(Vector3 local, Vector3 normal)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || partner == 0 || run != null) return;
        run = new Run { Licker = me, On = partner, Local = local, Normal = normal, Mine = true, Still = PoseTaken(me) };
        sync.SendEvent("lk", BodySync.Number(local.X), BodySync.Number(local.Y), BodySync.Number(local.Z),
            BodySync.Number(normal.X), BodySync.Number(normal.Y), BodySync.Number(normal.Z));
    }

    private void PartnerLicks(string[] args)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || partner == 0 || !Spot(args, out var local, out var normal)) return;
        run = new Run { Licker = partner, On = me, Local = local, Normal = normal, Still = PoseTaken(partner) };
    }

    private static bool Spot(string[] args, out Vector3 local, out Vector3 normal)
    {
        local = normal = default;
        if (args.Length < 6) return false;
        Span<float> v = stackalloc float[6];
        for (var i = 0; i < 6; i++)
            if (!BodySync.TryNumber(args[i], out v[i]) || !float.IsFinite(v[i])) return false;
        (local, normal) = (new Vector3(v[0], v[1], v[2]), new Vector3(v[3], v[4], v[5]));
        return local.Length() <= 3f;
    }

    /// In an emote or a sitting pose, or in a DPS: the pose isn't this feature's to change.
    private bool PoseTaken(nint actor)
    {
        if (DpsState.Posed(actor)) return true;
        foreach (var link in state.Links)
            if (link.Giver == actor || link.Receiver == actor) return true;
        return false;
    }

    /// Framework thread: the bodies asked for, and what the bone thread left to send and say.
    public void Tick(BodyPipeline pipeline)
    {
        if (run is { } r)
        {
            if (!DpsState.Alive(r.Licker) || !DpsState.Alive(r.On)) run = null;
            else
            {
                pipeline.Want(r.Licker);
                pipeline.Want(r.On);
            }
        }
        foreach (var (who, w) in watched)
        {
            if (!DpsState.Alive(w.Licker) || !DpsState.Alive(w.On) || !sync.IsWatched(w.Licker) || !sync.IsWatched(w.On)) watched.TryRemove(who, out _);
            else
            {
                pipeline.Want(w.Licker);
                pipeline.Want(w.On);
            }
        }
        while (toSend.TryDequeue(out var verb)) sync.SendEvent(verb);
        while (toSay.TryDequeue(out var text)) Plugin.ChatGui.Print(text);
    }

    public void Write(BodyFrame frame)
    {
        if (run is { } mine && !Step(frame, mine)) run = null;
        if (watched.IsEmpty) return;
        foreach (var (who, w) in watched)
            if (!Step(frame, w)) watched.TryRemove(who, out _);
    }

    /// One lick for this frame; false once it's over.
    private bool Step(BodyFrame frame, Run r)
    {
        var dt = Math.Clamp(frame.Dt, 0f, 0.1f);
        r.Held += dt;
        var licker = frame.BodyOf(r.Licker);
        var on = frame.BodyOf(r.On);
        if (licker == null || on == null)
        {
            return ++r.NoBody <= 120;
        }
        var spot = on.ToWorld(r.Local);
        r.Low = !on.Read("j_kosi", out var hipsAt, out _) || r.Local.Y < hipsAt.Y;
        if (!r.Mine && !r.CleanGo && r.Held > GivesUp) r.Ending = true;
        if (r.Still)
        {
            if (r.Mine && !r.CleanGo && r.Held > 0.3f) Go(r);
            return !(r.CleanGo && Wipe(r, on, spot, dt, 0.6f) || r.Ending);
        }
        r.Weight = Math.Clamp(r.Weight + (r.Ending ? -dt / EaseOut : dt / EaseIn), 0f, 1f);
        if (r.Ending && r.Weight <= 0f) return false;
        var set = oral.SetOf(r.Licker);
        r.Phase = OralMath.Advance(r.Phase, set.LickSpeed, dt, out _);
        var facing = Bones.SafeNormal(on.DirToWorld(r.Normal), Vector3.Zero);
        var up = Vector3.Transform(Vector3.UnitY, on.RootTurn);
        var along = Bones.SafeNormal(up - facing * Vector3.Dot(up, facing), up) * on.RootScale.Y;
        var ask = new LeanAsk { Paced = true, Fresh = r.Weight <= dt / EaseIn, LegsAt = spot };
        (ask.Nod, ask.Sway) = OralMath.Lick(r.Phase, set.LickLength, along);
        var goal = spot + facing * (OralMath.LickNear / 100f * on.RootScale.Y);
        var w = Bones.SmoothStep(r.Weight);
        crouch.Legs.Begin(frame);
        if (!crouch.Legs.Lean(licker, goal, facing, w, true, ask))
        {
            r.Weight = 0f;
            if (r.Ending) return false;
            if (r.Mine && !r.CleanGo && ++r.Missed > 45)
            {
                toSay.Enqueue("[PoseKit] Can't reach that spot from here. Stand in front of it and try again.");
                toSend.Enqueue("lkx");
                return false;
            }
            return true;
        }
        if (crouch.Legs.OralLegs.Count > 64) crouch.Legs.OralLegs.Clear();
        crouch.Legs.OralLegs[r.Licker] = (frame.Number, w);
        reactions().Lick(r.Licker, w, true, r.Phase);
        if (r.Mine && !r.CleanGo && r.Weight >= 1f) Go(r);
        if (r.CleanGo && !r.Ending && Wipe(r, on, spot, dt, Licks)) r.Ending = true;
        return true;
    }

    private void Go(Run r)
    {
        r.CleanGo = true;
        toSend.Enqueue("lkc");
    }

    /// The cum round the spot gone, wider as the licks go on; true once it's all been.
    private bool Wipe(Run r, Body on, Vector3 spot, float dt, float over)
    {
        r.CleanFor += dt;
        var done = r.CleanFor >= over;
        // Every few frames: each one reads where every kept piece on them is.
        if (done || r.Wipes++ % 4 == 0) stage().Cum.CleanNear(on.Actor, spot, (Narrow + (Wide - Narrow) * Math.Clamp(r.CleanFor / over, 0f, 1f)) * on.Size);
        return done;
    }
}
