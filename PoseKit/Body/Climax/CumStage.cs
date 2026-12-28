using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body.Climax;

/// <summary>
/// The cum on the bone stage: steps <see cref="Cum"/> once a frame after the bodies are posed, answers what it asks of the
/// game (tips, skin, floor, who's there) and draws it with the stand-in pool. Whose style and tip apply is the DPS's
/// answer (<see cref="BodyWhose"/>): the partner's as sent; a partner who sent none comes as this player set theirs, and
/// shoots from the shaft's bare end (S&amp;G's answers).
/// </summary>
/// <remarks>The tip, the floor and the aim's arc are Slappy &amp; Grabby's (GPL-3.0, see THIRD-PARTY-NOTICES.md):
/// Climax.cs (PenisTipWorld), Surfaces.cs, CumAim.cs.</remarks>
public sealed unsafe class CumStage : IBoneWriter, ICumWorld, ICumCanvas
{
    private sealed class Aim
    {
        public Vector3 At, Local;
        public nint Actor;
        public double From, Until;
        public float Speed = 3f;
    }

    private readonly Configuration config;
    private readonly BodyRegistry registry;
    private readonly StandIns pool;
    private readonly Func<nint, BodyWhose> whoseOf;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<nint, SkinFrame> skins = [];
    private readonly HashSet<nint> present = [];
    private readonly ConcurrentDictionary<nint, Aim> aims = new();
    private readonly List<nint> targets = [];
    private readonly ConcurrentDictionary<nint, double> coming = new();
    private volatile nint[] pair = [];
    private volatile Dictionary<uint, nint> owners = [];
    private StandIn? current;
    private long number;
    private double last = -1;
    private volatile bool awake;
    private uint territory;

    public CumStage(Configuration config, BodyRegistry registry, StandIns pool, Func<nint, BodyWhose> whoseOf, BodySync sync)
    {
        this.config = config;
        this.registry = registry;
        this.pool = pool;
        this.whoseOf = whoseOf;
        watchedStyle = sync.AddProfileKey("cs", () => config.CumStyle().Write(), CumStyle.Parse);
        watchedTip = sync.AddProfileKey("ct", () => config.CumTip().Write(), TipSet.Parse);
    }

    public Cum Cum { get; } = new();

    /// The fluids: stepped with the cum, after it, while the frame's bodies are still read.
    public IStageGuest? Guest { get; set; }

    /// A second guest, stepped after the first: the worn toys (Body/Remote).
    public IStageGuest? More { get; set; }

    /// A third: the Toybox's held toys, after the worn ones.
    public IStageGuest? Third { get; set; }
    public double Now => clock.Elapsed.TotalSeconds;

    /// Cum landed there on someone (the stepping thread): the eyes listen.
    public event Action<nint, Vector3>? Landed;

    /// Someone comes: six throbs, shots unless it's inside. Any thread.
    public void Start(nint actor, bool inside)
    {
        if (actor == 0 || BodyRegistry.DrawnLalafell(actor)) return;
        registry.Request(actor);
        foreach (var other in pair) registry.Request(other);
        if (coming.Count > 16) coming.Clear();
        coming[actor] = Now + Cum.ClimaxLength + 0.5;
        Cum.Start(actor, inside);
        awake = true;
    }

    /// A shooter's shots thrown to land at a spot for so long: on someone's skin (their model space), else where it is.
    public void SetAim(nint shooter, Vector3 at, nint onActor, Vector3 local, double seconds)
    {
        if (aims.Count > 32) aims.Clear();
        var now = Now;
        aims[shooter] = new Aim { At = at, Local = local, Actor = onActor, From = now, Until = now + seconds };
    }

    /// Some of the cum is on this body: kept there, or still settling.
    public bool OnBody(nint actor)
    {
        if (actor == 0) return false;
        var obj = (GameObject*)actor;
        if (Cum.OnBody(obj->EntityId is 0 or 0xE0000000 ? NoIdOwner | obj->ObjectIndex : obj->EntityId)) return true;
        foreach (var p in Cum.Pieces)
            if (p.OnActor == actor && p.Stage is 4 or 5) return true;
        return false;
    }

    public void ClearAim(nint shooter) => aims.TryRemove(shooter, out _);

    /// Where a shooter's aim is now (world): on someone's skin it goes with them.
    public bool AimTarget(nint shooter, out Vector3 target)
    {
        target = default;
        if (!aims.TryGetValue(shooter, out var aim) || Now > aim.Until) return false;
        target = aim.At;
        if (aim.Actor != 0 && Alive(aim.Actor) && Root(aim.Actor, out var rootAt, out var rootTurn, out var size))
            target = rootAt + Vector3.Transform(aim.Local * size, rootTurn);
        return float.IsFinite(target.X + target.Y + target.Z);
    }

    /// Framework thread: who the cum can land on (this player, the picked one and every member here), whose bodies kept cum is on, and
    /// everything gone on a zone change.
    public void Tick(nint me, nint partner, BodyPipeline pipeline)
    {
        var list = new List<nint>(2);
        if (me != 0 && !BodyRegistry.DrawnLalafell(me)) list.Add(me);
        if (partner != 0 && partner != me && !BodyRegistry.DrawnLalafell(partner)) list.Add(partner);
        // Every member of the group, in a DPS with this player or not: cum lands and stays on any of them.
        foreach (var member in Members?.Invoke() ?? [])
            if (member != 0 && !list.Contains(member) && !BodyRegistry.DrawnLalafell(member)) list.Add(member);
        // Sharing players being watched: their cum lands on them too.
        foreach (var other in Watched)
            if (other != 0 && !list.Contains(other) && !BodyRegistry.DrawnLalafell(other)) list.Add(other);
        pair = list.ToArray();
        // Gone on a zone change and on logout.
        var now = me == 0 ? 0u : Plugin.ClientState.TerritoryType;
        if (now != territory)
        {
            territory = now;
            Cum.Clear();
            aims.Clear();
            awake = true;
        }
        if (Cum.KeptCount > 0)
        {
            var found = new Dictionary<uint, nint>();
            foreach (var obj in Plugin.ObjectTable)
                if (obj.EntityId is not (0 or 0xE0000000)) found.TryAdd(obj.EntityId, obj.Address);
                else found.TryAdd(NoIdOwner | obj.ObjectIndex, obj.Address);
            owners = found;
            foreach (var group in Cum.KeptGroups.Values)
                if (group.Owner != 0 && found.TryGetValue(group.Owner, out var body)) registry.Request(body);
        }
        if (awake)
            foreach (var actor in pair)
            {
                registry.Request(actor);
                pipeline.Want(actor);
            }
        // Whoever's shaft is coming: their body kept in the pipeline for the throbs.
        foreach (var (actor, until) in coming)
        {
            if (Now > until || !DpsState.Alive(actor)) coming.TryRemove(actor, out _);
            else pipeline.Want(actor);
        }
        Sweeping();
        Wash?.Tick(Cum, owners, me);
        // Whoever washing or drying left clean (or water first wetted): told on this thread.
        while (Cum.TryCameClean(out var owner, out var cause))
            if (owners.TryGetValue(owner, out var body)) CameClean?.Invoke(body, cause);
    }

    /// The sharing players being watched (seen-by-others), set by <c>BodySharing</c>: cum can land on them as on the pair.
    public volatile nint[] Watched = [];

    /// The members' characters here now (set by the plugin: the body channel knows them).
    public Func<nint[]>? Members { get; set; }

    /// Washing off in water and rain (<see cref="Wash.WashWatch"/>); null until the plugin sets it.
    public Wash.WashWatch? Wash { get; set; }

    /// A body that washing or drying left without cum, or that water first wetted. Framework thread.
    public event Action<nint, CleanCause>? CameClean;

    // ---------------------------------------------------------------- sweeping it up (S&G's SweepCum.cs)

    private const float SweepReach = 1f;
    private const double SweepStartsAfter = 1.2, SweepWidensFor = 1.5;
    private HashSet<uint>? sweepTimelines;
    private double sweepCheckedAt;
    private readonly Dictionary<nint, double> sweepingSince = [];

    /// A few times a second: whoever of the pair does the sweep emote clears the cum on the floor round them (not what's
    /// on anyone's body), from round the feet out to a metre once the broom's going. Nothing is sent: each screen sees the
    /// emote for itself.
    private void Sweeping()
    {
        var now = Now;
        if (now - sweepCheckedAt < 0.25) return;
        sweepCheckedAt = now;
        if (Cum.KeptCount == 0)
        {
            sweepingSince.Clear();
            return;
        }
        if (sweepTimelines == null)
        {
            sweepTimelines = [];
            foreach (var row in Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>())
                if (row.Key.ExtractText() is "emote_sp/sp32_loop" or "emote_sp/sp32_start") sweepTimelines.Add(row.RowId);
        }
        foreach (var sweeper in pair)
        {
            var timeline = &((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)sweeper)->Timeline;
            if (!DpsState.Alive(sweeper) || !(sweepTimelines.Contains(timeline->BaseOverride) || sweepTimelines.Contains(timeline->TimelineSequencer.TimelineIds[0])))
            {
                sweepingSince.Remove(sweeper);
                continue;
            }
            if (!sweepingSince.TryGetValue(sweeper, out var since)) sweepingSince[sweeper] = since = now;
            var into = now - since - SweepStartsAfter;
            if (into < 0) continue;
            Cum.CleanFloor(((GameObject*)sweeper)->Position, SweepReach * (float)Math.Clamp(0.25 + 0.75 * into / SweepWidensFor, 0, 1));
        }
        if (sweepingSince.Count > 8) sweepingSince.Clear();
    }

    // ---------------------------------------------------------------- the bone stage

    public bool Active => awake || Cum.KeptCount > 0 || Guest?.Awake == true || More?.Awake == true || Third?.Awake == true;

    public void BeforeDraw()
    {
        var now = Now;
        var dt = (float)Math.Clamp(last > 0 ? now - last : 0, 0, 0.05);
        last = now;
        number++;
        present.Clear();
        foreach (var obj in Plugin.ObjectTable) present.Add(obj.Address);
        targets.Clear();
        foreach (var actor in pair)
            if (present.Contains(actor)) targets.Add(actor);
        // Pairs this near a shooter get cum on them; in a DPS they're within that anyway.
        if (targets.Count == 2 && Root(targets[0], out var a, out _, out _) && Root(targets[1], out var b, out _, out _) && Vector3.Distance(a, b) > Cum.PairsWithin)
        {
            var shooters = new HashSet<nint>();
            foreach (var c in Cum.Climaxes) shooters.Add(c.Actor);
            targets.RemoveAll(t => !shooters.Contains(t));
        }
        foreach (var (shooter, aim) in aims)
            if (now > aim.Until) aims.TryRemove(shooter, out _);
        Cum.Step(this, this, now, dt);
        current = null;
        Guest?.Step(now, dt);
        More?.Step(now, dt);
        Third?.Step(now, dt);
        // A guest may have thrown cum this frame (the pull-out mess, a test): awake for as long as any flies.
        awake = Cum.Shooting(now);
        // Every read of a body is done by now: none is kept past the frame it was read in.
        foreach (var s in skins.Values) s.End();
        if (skins.Count > 16)
            foreach (var actor in new List<nint>(skins.Keys))
                if (!present.Contains(actor)) skins.Remove(actor);
    }

    public void AfterDraw()
    {
        // Each skin read this frame: how the body was reshaped after the bone stage, for the next frame.
        foreach (var s in skins.Values) s.After(number);
    }

    private SkinFrame? Skin(nint actor)
    {
        if (actor == 0 || !present.Contains(actor)) return null;
        if (!skins.TryGetValue(actor, out var s)) skins[actor] = s = new SkinFrame(actor);
        return s.Begin(number, registry.SkinOf(actor)) ? s : null;
    }

    private Body? BodyOf(nint actor)
    {
        if (actor == 0 || !present.Contains(actor)) return null;
        if (!skins.TryGetValue(actor, out var s)) skins[actor] = s = new SkinFrame(actor);
        s.Begin(number, registry.SkinOf(actor));
        return s.BodyOk ? s.Body : null;
    }

    /// A body as posed this frame (the stepping thread, during a step); null when it isn't drawn.
    public Body? BodyNow(nint actor) => BodyOf(actor);

    /// The skin point nearest a place in the rest pose, now (world), and the skin's facing there; <paramref name="mirror"/>:
    /// the same spot on the body's other side (S&amp;G's FluidSpotNow).
    public bool SkinAtRest(nint actor, Vector3 rest, bool mirror, out Vector3 at, out Vector3 normal)
    {
        at = normal = default;
        if (Skin(actor) is not { } s) return false;
        if (!s.Point(s.NearestRest(mirror ? rest with { X = -rest.X } : rest), out var model, out var facing)) return false;
        at = s.Body.ToWorld(model);
        normal = Bones.SafeNormal(s.Body.DirToWorld(facing), Vector3.UnitZ);
        return float.IsFinite(at.X + at.Y + at.Z + normal.X);
    }

    // ---------------------------------------------------------------- what the rules ask

    public bool CumOn => config.CumOn;

    public CumTimeSet OverTime => new(config.CumDrips, config.CumDripSeconds, config.CumDries, config.CumDryMinutes);

    public bool Washing(nint actor) => Wash?.Washing(actor) == true;

    // Each member's and each watched body's, as sent.
    private readonly PerBody<CumStyle> watchedStyle;
    private readonly PerBody<TipSet> watchedTip;

    public CumStyle StyleOf(nint shooter) => whoseOf(shooter) switch
    {
        BodyWhose.Partner or BodyWhose.Watched => watchedStyle[shooter],
        _ => config.CumStyle(),
    };

    private TipSet? TipOf(nint shooter) => whoseOf(shooter) switch
    {
        BodyWhose.Partner or BodyWhose.Watched => watchedTip[shooter],
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => null,
        _ => config.CumTip(),
    };

    /// Where the opening of a shaft's tip is and which way it points: past the chain's last joint by about a tenth of its
    /// length, then moved and turned as its owner set it; a shaft whose owner sent nothing, just past its last joint.
    public bool Tip(nint shooter, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        return BodyOf(shooter) is { } body && TipOf(body, TipOf(shooter), registry.PenisModeOf(shooter) == PenisMode.Flaccid, out at, out dir);
    }

    /// A shaft's bare end, as nothing was set (what's in a hole, for the pull-out rope).
    public bool BareTip(nint actor, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        return BodyOf(actor) is { } body && TipOf(body, null, registry.PenisModeOf(actor) == PenisMode.Flaccid, out at, out dir);
    }

    /// The tip on a body as it is now (see <see cref="Tip"/>); also for the settings' marker, on a body made for reading.
    public static bool TipOf(Body body, TipSet? set, bool flaccid, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        var chains = BodyZones.PenisChains;
        flaccid &= chains.Length > 1;
        for (var pass = 0; pass < chains.Length; pass++)
        {
            var c = flaccid ? pass == 0 ? 1 : pass == 1 ? 0 : pass : pass;
            var points = new List<Vector3>();
            foreach (var name in chains[c])
            {
                if (!body.Read(name, out var p, out _)) break;
                points.Add(body.RootAt + Vector3.Transform(p * body.RootScale, body.RootTurn));
            }
            if (points.Count < 2) continue;
            var length = 0f;
            for (var i = 1; i < points.Count; i++) length += Vector3.Distance(points[i - 1], points[i]);
            if (length < 0.01f || !BodyIk.CurveAt(points.ToArray(), 1f, out var end, out var way)) continue;
            dir = way;
            if (set == null)
            {
                at = end + dir * 0.012f;
                return float.IsFinite(at.X + at.Y + at.Z);
            }
            var up = Vector3.Transform(Vector3.UnitY, body.RootTurn);
            up = Bones.SafeNormal(up - dir * Vector3.Dot(up, dir), Vector3.UnitY);
            var side = Vector3.Cross(dir, up);
            var (along, upBy, sideBy) = c == 0 ? (set.Along, set.Up, set.Side) : (set.AlongF, set.UpF, set.SideF);
            at = end + dir * (length * 0.1f + along / 100f) + up * (upBy / 100f) + side * (sideBy / 100f);
            var (pitch, yaw) = c == 0 ? (set.Pitch, set.Yaw) : (set.PitchF, set.YawF);
            if (pitch != 0 || yaw != 0)
                dir = Bones.SafeNormal(Vector3.Transform(dir, Quaternion.CreateFromAxisAngle(up, yaw * MathF.PI / 180f) * Quaternion.CreateFromAxisAngle(side, pitch * MathF.PI / 180f)), dir);
            return float.IsFinite(at.X + at.Y + at.Z);
        }
        return false;
    }

    /// The height the game has whoever it came from standing at (up on a bed, the bed); their spot above it or not known,
    /// the world's floor under it.
    public float Floor(Vector3 spot, nint who)
    {
        if (who != 0 && present.Contains(who))
        {
            var dot = ((GameObject*)who)->Position.Y;
            if (float.IsFinite(dot) && dot <= spot.Y + 0.05f) return dot;
        }
        var origin = new Vector3(spot.X, spot.Y - 1.55f + 1.6f, spot.Z);
        return BGCollisionModule.RaycastMaterialFilter(origin, new Vector3(0, -1, 0), out var hit, 6f) && float.IsFinite(hit.Point.Y) && hit.Point.Y <= spot.Y + 0.01f
            ? hit.Point.Y
            : spot.Y - 1f;
    }

    /// PoseKit's own: S&amp;G lands everything at its shooter's standing height, which leaves what flies a few metres
    /// hanging over lower ground or sunk into steps. That height is kept near the shooter (a bed without collision of its
    /// own); further out it's the world's ground under the piece.
    public float Ground(Vector3 at, float standing, nint who)
    {
        if (who != 0 && present.Contains(who))
        {
            var stand = ((GameObject*)who)->Position;
            var dx = at.X - stand.X;
            var dz = at.Z - stand.Z;
            if (dx * dx + dz * dz < GroundOwnWithin * GroundOwnWithin) return standing;
        }
        // From a little over it, so ground rising to meet it (a step) is found too.
        var origin = new Vector3(at.X, at.Y + 0.25f, at.Z);
        return BGCollisionModule.RaycastMaterialFilter(origin, new Vector3(0, -1, 0), out var hit, 10f) && float.IsFinite(hit.Point.Y) ? hit.Point.Y : standing;
    }

    private const float GroundOwnWithin = 0.8f;

    public IReadOnlyList<nint> Targets => targets;

    public bool HitSkin(nint actor, Vector3 from, Vector3 to, float reach, out int vertex, out Vector3 at, out Vector3 normal)
    {
        vertex = -1;
        at = normal = default;
        return Skin(actor) is { } s && s.Hit(from, to, reach, out vertex, out at, out normal);
    }

    public bool SkinSpot(nint actor, int vertex, int[] around, out Vector3 at, out Vector3 normal, out Quaternion rootTurn)
    {
        at = normal = default;
        rootTurn = Quaternion.Identity;
        if (Skin(actor) is not { } s || !s.Spot(vertex, around, out at, out normal)) return false;
        rootTurn = s.Body.RootTurn;
        return true;
    }

    /// Debug: a skin point of theirs cum can land on, anywhere on the body; -1 with no skin read.
    public int RandomSkin(nint actor, Random random) => Skin(actor)?.RandomLand(random) ?? -1;

    public int[] SkinRun(nint actor, int vertex, int steps) => Skin(actor)?.Run(vertex, steps) ?? [];

    public bool SkinRest(nint actor, int vertex, out Vector3 rest)
    {
        rest = default;
        return Skin(actor) is { } s && s.RestOf(vertex, out rest);
    }

    public int SkinNear(nint actor, Vector3 rest, float within) => Skin(actor)?.NearestLand(rest, within) ?? -1;

    public int[] SkinAround(nint actor, int vertex) => Skin(actor)?.Around(vertex) ?? [];

    public int SkinPoints(nint actor) => Skin(actor)?.Points ?? 0;

    public bool Root(nint actor, out Vector3 at, out Quaternion turn, out float size)
    {
        at = default;
        turn = Quaternion.Identity;
        size = 1f;
        if (BodyOf(actor) is not { } body) return false;
        (at, turn, size) = (body.RootAt, body.RootTurn, body.Size);
        return true;
    }

    public bool Alive(nint actor) => actor != 0 && present.Contains(actor);

    private const uint NoIdOwner = 0xF1000000;

    /// A body's game id; one without (a client-side character) goes by its place among the objects.
    public uint OwnerOf(nint actor)
    {
        if (actor == 0 || !present.Contains(actor)) return 0;
        var obj = (GameObject*)actor;
        return obj->EntityId is 0 or 0xE0000000 ? NoIdOwner | obj->ObjectIndex : obj->EntityId;
    }

    public nint ActorOf(uint owner) => owners.TryGetValue(owner, out var actor) && present.Contains(actor) ? actor : 0;

    public bool Camera(out Vector3 at) => DpsState.CameraPosition(out at);

    /// Thrown from the tip to land where its shooter clicked: which way, and how fast (faster than asked, if it wouldn't
    /// get there). The flatter of the two arcs.
    public bool AimWay(nint shooter, Vector3 tip, ref float speed, out Vector3 way)
    {
        way = default;
        if (aims.IsEmpty || !AimTarget(shooter, out var target)) return false;
        return CumAim.Way(target - tip, ref speed, out way);
    }

    public void EyeHit(nint actor, Vector3 at) => Landed?.Invoke(actor, at);

    // ---------------------------------------------------------------- what it's drawn with

    public int BlobsPer => StandIns.Blobs;
    public int TubesPer => StandIns.Tubes;

    public void Warm(string key, Vector3 colour) => pool.Get(key, colour, StandInShape.CumFor(key));

    public bool Begin(string key, Vector3 colour, Vector3 spot, float size, float solid)
    {
        current = null;
        if (pool.Get(key, colour, StandInShape.CumFor(key)) is not { Ready: true } s || !s.Begin(pool, spot, size, solid)) return false;
        current = s;
        return true;
    }

    public void Blob(int k, Vector3 centre, Quaternion turn, Vector3 stretch) => current?.Blob(k, centre, turn, stretch);
    public void Tube(int tube, int ring, Vector3 point, Quaternion turn, float grow) => current?.Tube(tube, ring, point, turn, grow);

    public void End()
    {
        current?.End();
        current = null;
    }
}

/// <summary>What steps with the cum on the bone stage: the fluids, the worn toys.</summary>
public interface IStageGuest
{
    /// Something of its own is going on: the stage keeps stepping.
    bool Awake { get; }

    /// A frame on, after the cum's own step (the stepping thread).
    void Step(double now, float dt);
}
