using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Climax;

/// <summary>
/// Wiping cum off the partner with a hand (PoseKit's own; S&amp;G has none), the hand's version of <see cref="LickClean"/>:
/// a spot picked on their skin, the nearer hand put on it and rubbed round (a helping hand of <see cref="DpsHands"/>), the
/// cum smeared outward as it goes and then gone. In an emote or a DPS the pose stays as it is and only the cum changes.
/// Both screens run the same few seconds from one event: <c>rb x y z nx ny nz</c> (the spot on the partner's own body).
/// </summary>
public sealed unsafe class RubClean
{
    private const float Reach = 0.7f, Rub = 2.4f, SmearEvery = 0.3f, Wide = 0.13f, RubsPerSecond = 1.5f;

    private sealed class Run
    {
        public nint Wiper, On;
        public Vector3 Local, Normal;
        public bool Still;
        public float T, SmearAt;
    }

    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly Func<CumStage> stage;
    private readonly Func<Fluids.Fluids> fluids;
    private readonly BodySync sync;
    private Run? run;
    // Watched pairs' wipes.
    private readonly List<Run> watched = [];
    private volatile Run[] watchedNow = [];
    private long last;

    public RubClean(DpsState state, DpsSessions dps, Func<CumStage> stage, Func<Fluids.Fluids> fluids, BodySync sync)
    {
        this.state = state;
        this.dps = dps;
        this.stage = stage;
        this.fluids = fluids;
        this.sync = sync;
        sync.OnEvent("rb", PartnerWipes);
        // A watched pair's (seen-by-others): the one who says it wipes the one they are with, this screen only.
        sync.OnWatched("rb", (who, with, args) =>
        {
            if (with == 0 || !sync.IsWatched(with) || watched.Count >= DpsHands.CleanSlots - 1 || !Spot(args, out var local, out var normal)) return;
            if (watched.Exists(w => w.Wiper == who) || BodyRegistry.DrawnLalafell(who) || BodyRegistry.DrawnLalafell(with)) return;
            watched.Add(new Run { Wiper = who, On = with, Local = local, Normal = normal, Still = PoseTaken(who) });
        });
    }

    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    public bool Going => run != null;

    /// For the helping hand: who wipes whom, where on them (their model space, and the way the skin faces) and how far
    /// round the rub is (radians). None with the pose taken.
    public (nint Wiper, nint On, Vector3 Local, Vector3 Normal, float Phase)? Helping =>
        run is { Still: false } r ? (r.Wiper, r.On, r.Local, r.Normal, MathF.Max(0f, r.T - Reach) * RubsPerSecond * MathF.PI * 2) : null;

    private static (nint Wiper, nint On, Vector3 Local, Vector3 Normal, float Phase) Help(Run r) =>
        (r.Wiper, r.On, r.Local, r.Normal, MathF.Max(0f, r.T - Reach) * RubsPerSecond * MathF.PI * 2);

    /// The same for each going on this screen: slot 0 this player's or the partner's, the rest watched pairs'.
    public (nint Wiper, nint On, Vector3 Local, Vector3 Normal, float Phase)? HelpingAt(int k)
    {
        if (k == 0) return Helping;
        var now = watchedNow;
        return k - 1 < now.Length && now[k - 1] is { Still: false } r ? Help(r) : null;
    }

    /// This player wipes the partner clean round a spot on their skin.
    public void Start(Vector3 local, Vector3 normal)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || partner == 0 || run != null) return;
        var still = PoseTaken(me);
        if (!still && Body.ForReading(partner) is { } theirs && Body.ForReading(me) is { } mine &&
            mine.Read("j_sebo_c", out var chest, out _) && Vector3.Distance(theirs.ToWorld(local), mine.ToWorld(chest)) > 0.85f * mine.Size)
        {
            Plugin.ChatGui.Print("[PoseKit] Can't reach that spot from here. Stand closer and try again.");
            return;
        }
        run = new Run { Wiper = me, On = partner, Local = local, Normal = normal, Still = still };
        sync.SendEvent("rb", BodySync.Number(local.X), BodySync.Number(local.Y), BodySync.Number(local.Z),
            BodySync.Number(normal.X), BodySync.Number(normal.Y), BodySync.Number(normal.Z));
    }

    private void PartnerWipes(string[] args)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || partner == 0 || !Spot(args, out var local, out var normal)) return;
        run = new Run { Wiper = partner, On = me, Local = local, Normal = normal, Still = PoseTaken(partner) };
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

    /// Framework thread: the rub a frame on, its smears, and the wipe at the end.
    public void Tick(BodyPipeline pipeline)
    {
        var ticks = Environment.TickCount64;
        var dt = Math.Clamp((ticks - last) / 1000f, 0f, 0.1f);
        last = ticks;
        if (run is { } mine && !Step(mine, dt, pipeline)) run = null;
        if (watched.Count == 0) return;
        watched.RemoveAll(w => !sync.IsWatched(w.Wiper) || !sync.IsWatched(w.On) || !Step(w, dt, pipeline));
        watchedNow = watched.ToArray();
    }

    /// One wipe a frame on; false once it's over.
    private bool Step(Run r, float dt, BodyPipeline pipeline)
    {
        if (!DpsState.Alive(r.Wiper) || !DpsState.Alive(r.On)) return false;
        pipeline.Want(r.Wiper);
        pipeline.Want(r.On);
        r.T += dt;
        var from = r.Still ? 0.2f : Reach;
        var rubbed = Math.Clamp((r.T - from) / Rub, 0f, 1f);
        if (r.T >= from && r.T >= r.SmearAt && rubbed < 0.8f)
        {
            r.SmearAt = r.T + SmearEvery;
            fluids().Smear(r.On, r.Wiper, r.Local, r.Normal, 0.03f + 0.07f * rubbed);
        }
        if (rubbed < 1f) return true;
        fluids().WipeOff(r.On, r.Local, Wide);
        return false;
    }
}
