using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// The cum that stays (S&amp;G's CumKeep): once a blob or a rope has settled, on the floor or on someone's skin, it's taken
/// out of the climax's few pieces and kept as a few numbers: where it lies on the floor, or whose skin point it's on. Kept
/// in groups, one for each body it's on and one for each few metres of floor, and only what's near the camera gets a
/// stand-in to be drawn with. Gone with a clean-up, when cum is turned off, or when <see cref="Clear"/> is called (a zone
/// change, logout, unload).
public sealed partial class Cum
{
    public const float KeptShowWithin = 25f, KeptHideBeyond = 35f, KeptFloorCell = 4f;
    public const int KeptBlobsMost = 620, KeptRopesMost = 120;

    /// Kept stand-ins at once. S&amp;G's is six; PoseKit's own look wants a body covered in many small splats, not a few
    /// big ones, so ten (620 blobs drawn).
    public const int KeptStandIns = 10;

    public sealed class KeptBlob
    {
        public nint Shooter;
        public Vector3 Colour;
        public string Look = "";
        public bool OnSkin;
        /// On the floor: as it lies, for good.
        public Vector3 Centre, Stretch;
        public Quaternion Turn = Quaternion.Identity;
        /// On skin: which point, and how many the skin had when it landed.
        public int Vertex = -1, Points;
        public int[] Around = [];
        public Vector3 Lay;
        public float Size, Streak;
        public bool Shown;
        /// A rope of drops: the one behind it on the same skin, for a line to it.
        public int BehindVertex = -1;
        public int[] BehindAround = [];
        /// Where its skin point (and the one behind) is in the body's rest pose: by this it's found again when the skin
        /// is read anew (clothes on or off), see <c>Refit</c>. <see cref="FitTried"/>: the skin last tried, by its points.
        public Vector3 Rest, BehindRest;
        public bool HasRest;
        public int FitTried;
        /// When it landed (the stage's clock); what dripped from it keeps its time, so it dries with it.
        public double Born;
        /// Over time (<c>Cum.Time.cs</c>): how often it has dripped, how many runs down from landed cum it is, and
        /// whether it's a run's thin line, which never drips itself.
        public int Drips, Depth;
        public bool Line;
    }

    public sealed class KeptPoint
    {
        /// 2 on skin, 3 lying still, 4 hanging off the point From.
        public int State;
        /// Lying: world. Hanging: off From, in the body's own turn and size.
        public Vector3 At, Normal = Vector3.UnitY;
        public float Width;
        public int Vertex = -1, From = -1;
        public int[] Around = [];
        /// On skin: where that point is in the rest pose.
        public Vector3 Rest;
        public bool HasRest;
    }

    public sealed class KeptRope
    {
        public nint Shooter;
        public Vector3 Colour;
        public string Look = "";
        public int Count, Points;
        public bool Shown;
        public float Spacing = 0.04f;
        public KeptPoint[] P = [];
        public double Born;
        public int FitTried;
    }

    public sealed class KeptGroup
    {
        /// 0: the floor.
        public uint Owner;
        public Vector3 Anchor;
        public readonly List<KeptBlob> Blobs = [];
        public readonly List<KeptRope> Ropes = [];
        public double Born;
    }

    private readonly Dictionary<string, KeptGroup> keptGroups = new(StringComparer.Ordinal);
    private readonly List<(string Group, object Item)> keptOrder = [];
    private readonly Dictionary<string, double> keptSince = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<nint> cleanBodies = new();
    private readonly ConcurrentQueue<(Vector3 At, float Within)> cleanFloors = new();
    private readonly ConcurrentQueue<(nint Actor, Vector3 At, float Within)> cleanNear = new();
    private volatile bool clearAsked;
    private bool cumWasOn = true;
    private volatile int keptCount;
    private volatile ConcurrentDictionary<uint, bool> keptOn = new();
    private readonly ConcurrentQueue<(uint Owner, int Index, CleanCause Cause)> rinses = new();
    private readonly ConcurrentQueue<int> floorRinses = new();
    private readonly ConcurrentQueue<(uint Owner, CleanCause Cause)> cameClean = new();
    private volatile bool keptOnFloor;
    private KeptBlob? keptLast;

    public int KeptCount => keptCount;
    public IReadOnlyDictionary<string, KeptGroup> KeptGroups => keptGroups;

    /// Whether any cum is kept (or settling) on that body. Any thread.
    public bool OnBody(uint owner) => owner != 0 && keptOn.ContainsKey(owner);

    /// Whose bodies cum is kept (or settling) on, as of the last step. Any thread.
    public ICollection<uint> KeptOwners => keptOn.Keys;

    /// Whether any cum is kept on the floor, as of the last step. Any thread.
    public bool KeptOnFloor => keptOnFloor;

    /// A rinse of one body (washing off, after Cummy's): the first of a stay takes a third of what's kept on it, the
    /// second half of the rest, the third all of it, so each is a third of what the stay began with. Any thread.
    public void Rinse(uint owner, int index, CleanCause cause)
    {
        if (owner != 0 && rinses.Count < 64) rinses.Enqueue((owner, Math.Clamp(index, 1, 3), cause));
    }

    /// The same for the floor's cum (rain). Any thread.
    public void RinseFloor(int index)
    {
        if (floorRinses.Count < 8) floorRinses.Enqueue(Math.Clamp(index, 1, 3));
    }

    /// A body that washing or drying left without cum, or that water first wetted (<see cref="CleanCause.Wet"/>): for
    /// the framework thread to open eyes and tell the player. Any thread.
    public bool TryCameClean(out uint owner, out CleanCause cause)
    {
        var got = cameClean.TryDequeue(out var e);
        (owner, cause) = (e.Owner, e.Cause);
        return got;
    }

    /// Everything gone from this screen. Any thread.
    public void Clear() => clearAsked = true;

    /// Everything on one body gone, kept and still settling. Any thread.
    public void CleanBody(nint actor)
    {
        if (actor != 0) cleanBodies.Enqueue(actor);
    }

    /// The cum on one body gone within so far of a spot on it (world): licked off. Any thread.
    public void CleanNear(nint actor, Vector3 at, float within)
    {
        if (actor != 0 && cleanNear.Count < 64) cleanNear.Enqueue((actor, at, within));
    }

    /// Whether any kept cum lies on that body within so far of a spot (world). The stepping thread.
    public bool KeptNear(ICumWorld world, nint actor, Vector3 at, float within)
    {
        if (!keptGroups.TryGetValue($"b{world.OwnerOf(actor)}", out var group)) return false;
        foreach (var b in group.Blobs)
            if (b.OnSkin && world.SkinSpot(actor, b.Vertex, b.Around, out var spot, out _, out _) && Vector3.Distance(spot, at) <= within) return true;
        return false;
    }

    /// The floor wiped within so far of a spot (the sweep). Any thread.
    public void CleanFloor(Vector3 at, float within) => cleanFloors.Enqueue((at, within));

    /// Fluids: a blob put on the floor as it lies (a puddle, a flood's pool), kept and cleaned with the rest. Whoever
    /// made it may go on moving and growing it while <see cref="StillKept"/>. The stepping thread.
    public KeptBlob AddFloorBlob(nint from, CumStyle style, Vector3 centre, Quaternion turn, Vector3 stretch, double now)
    {
        var b = new KeptBlob { Look = style.Look, Colour = style.Colour, Shooter = from, Centre = centre, Turn = turn, Stretch = stretch, Born = now };
        var key = FloorKey(centre);
        GroupFor(key, 0, centre, now).Blobs.Add(b);
        KeptAdded(key, b);
        keptCount = keptOrder.Count;
        return b;
    }

    /// Not cleaned up, nor let go past the most kept.
    public bool StillKept(KeptBlob blob)
    {
        foreach (var g in keptGroups.Values)
            if (g.Blobs.Contains(blob)) return true;
        return false;
    }

    private static string FloorKey(Vector3 at) => $"f{(int)MathF.Floor(at.X / KeptFloorCell)},{(int)MathF.Floor(at.Z / KeptFloorCell)}";

    private KeptGroup GroupFor(string key, uint owner, Vector3 anchor, double now)
    {
        if (!keptGroups.TryGetValue(key, out var g)) keptGroups[key] = g = new KeptGroup { Owner = owner, Anchor = anchor, Born = now };
        return g;
    }

    private void KeptAdded(string key, object item)
    {
        keptOrder.Add((key, item));
        // One most for all of it: past that, the oldest let go, whoever's it is.
        var blobs = 0;
        var strands = 0;
        foreach (var (_, it) in keptOrder)
            if (it is KeptBlob) blobs++;
            else strands++;
        while ((blobs > KeptBlobsMost || strands > KeptRopesMost) && keptOrder.Count > 0)
        {
            var i = keptOrder.FindIndex(e => blobs > KeptBlobsMost ? e.Item is KeptBlob : e.Item is KeptRope);
            if (i < 0) break;
            if (keptOrder[i].Item is KeptBlob) blobs--;
            else strands--;
            RemoveKeptAt(i);
        }
    }

    private void RemoveKeptAt(int i)
    {
        var (g, it) = keptOrder[i];
        keptOrder.RemoveAt(i);
        if (!keptGroups.TryGetValue(g, out var group)) return;
        if (it is KeptBlob b) group.Blobs.Remove(b);
        else if (it is KeptRope s) group.Ropes.Remove(s);
        if (group.Blobs.Count == 0 && group.Ropes.Count == 0) keptGroups.Remove(g);
    }

    /// A blob settled on the floor: kept as it lies (a rope of drops' piece: a flat line to the one behind it).
    private void KeepFloorBlob(ICumWorld world, Piece p, Piece? behind, double now)
    {
        var flat = p.Size * 0.1f;
        var gap = behind != null ? behind.At - p.At : Vector3.Zero;
        gap.Y = 0;
        var style = StyleOf(world, p);
        // Pee takes the place of what lay there, cum or older pee: the floor is wet with it, not layered.
        if (p.Pee)
        {
            WashFloor(p.At, 0.03f);
            var wide = p.Size * 6f;
            var puddle = new KeptBlob
            {
                Look = style.Look, Colour = style.Colour, Shooter = p.From, Centre = p.At,
                Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)random.NextDouble() * MathF.PI), Stretch = new Vector3(wide, p.Size * 0.06f, wide * p.Streak),
                Born = now,
            };
            var cell = FloorKey(puddle.Centre);
            GroupFor(cell, 0, puddle.Centre, now).Blobs.Add(puddle);
            KeptAdded(cell, puddle);
            return;
        }
        var b = new KeptBlob { Look = style.Look, Colour = style.Colour, Shooter = p.From, Born = p.Born >= 0 ? p.Born : now, Depth = p.Depth };
        if (behind != null && p.Strand >= 0 && behind.Strand == p.Strand && gap.Length() is > 0.002f and < 0.35f)
        {
            var half = gap.Length() / 2f;
            var w = p.Size * 1.25f;
            b.Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(gap.X, gap.Z));
            b.Stretch = new Vector3(w, flat, (half + 0.004f * w) / 0.005f);
            b.Centre = p.At + gap / 2f;
        }
        else
        {
            var w = p.Size * (p.Strand >= 0 ? 1.4f : 2.5f);
            b.Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(p.Lay.X, p.Lay.Z));
            b.Stretch = new Vector3(w, flat, w * p.Streak);
            b.Centre = p.At;
        }
        var key = FloorKey(b.Centre);
        GroupFor(key, 0, b.Centre, now).Blobs.Add(b);
        KeptAdded(key, b);
    }

    /// A blob settled on someone's skin: kept by whose it is and which skin point.
    private bool KeepSkinBlob(ICumWorld world, Piece p, Piece? behind, double now)
    {
        var owner = world.OwnerOf(p.OnActor);
        var points = world.SkinPoints(p.OnActor);
        if (owner == 0 || points == 0) return false;
        if (p.Pee)
        {
            // Pee washes the skin where it hits and leaves it wet: what was there goes, cum or older pee, and a thin
            // patch takes its place, running down from it now and then.
            WashNear(world, p.OnActor, p.At, 0.03f, sparePee: true);
            if (!KeepOnSkin(world, p.From, p.OnActor, p.OnVertex, p.Size * 3f, p.OnLay, now, style: CumStyle.Pee)) return false;
            if (random.Next(20) < 3) KeepRunOnSkin(world, p.From, p.OnActor, p.OnVertex, 2 + random.Next(4), p.Size * 1.2f, now, head: false, style: CumStyle.Pee);
            return true;
        }
        var style = world.StyleOf(p.From);
        var b = new KeptBlob
        {
            Look = style.Look, Colour = style.Colour, Shooter = p.From,
            OnSkin = true, Vertex = p.OnVertex, Around = p.OnAround, Lay = p.OnLay, Size = p.Size, Streak = p.Streak, Points = points,
            Born = p.Born >= 0 ? p.Born : now, Depth = p.Depth,
        };
        b.HasRest = world.SkinRest(p.OnActor, p.OnVertex, out b.Rest);
        if (behind != null && p.Strand >= 0 && behind.Strand == p.Strand && behind.OnActor == p.OnActor && behind.OnVertex >= 0 &&
            (behind.Stage is 4 or 5 || behind is { Stage: 6, WasStage: 4 }))
        {
            b.BehindVertex = behind.OnVertex;
            b.BehindAround = behind.OnAround;
            world.SkinRest(p.OnActor, behind.OnVertex, out b.BehindRest);
        }
        var key = $"b{owner}";
        GroupFor(key, owner, p.At, now).Blobs.Add(b);
        KeptAdded(key, b);
        // A drop that fell off a run is that cum moved, not new cum: it lands as it is.
        if (p.Born >= 0) return true;
        // PoseKit's own look: what lands doesn't stay a round dot. Most of the time it runs down the skin from where it
        // hit, and a little spatters round it.
        if (random.Next(10) < 6) KeepRunOnSkin(world, p.From, p.OnActor, p.OnVertex, 2 + random.Next(4), p.Size, now, head: false);
        var spatter = Math.Min(p.OnAround.Length, 1 + random.Next(2));
        for (var k = 0; k < spatter; k++)
        {
            var near = p.OnAround[random.Next(p.OnAround.Length)];
            KeepOnSkin(world, p.From, p.OnActor, near, p.Size * (0.4f + 0.35f * (float)random.NextDouble()), p.OnLay, now);
        }
        return true;
    }

    /// A run of cum down the skin from a point: a thin line from point to point the way it would flow, ending in a drop
    /// (and starting from a splat, with <paramref name="head"/>). The stepping thread.
    /// <paramref name="source"/>: the kept piece it drips from (its look and time of landing, one run deeper), only its
    /// last drop able to drip on. Returns how many points the run got.
    public int KeepRunOnSkin(ICumWorld world, nint from, nint on, int vertex, int steps, float size, double now, bool head = true, CumStyle? style = null, KeptBlob? source = null)
    {
        var down = world.Root(on, out _, out var turn, out _) ? Vector3.Transform(-Vector3.UnitY, Quaternion.Inverse(turn)) : -Vector3.UnitY;
        if (head) KeepOnSkin(world, from, on, vertex, size, down, now, style: style);
        var run = world.SkinRun(on, vertex, steps);
        var behind = vertex;
        var width = size * (0.3f + 0.15f * (float)random.NextDouble());
        for (var k = 0; k < run.Length; k++)
        {
            // Thinner as it goes, the last a fuller drop where it stopped.
            var last = k == run.Length - 1;
            var kept = KeepOnSkin(world, from, on, run[k], last ? size * 0.6f : width * (1f - 0.35f * k / run.Length), down, now, last ? -1 : behind, style, source);
            if (kept && !last) keptLast!.Line = true;
            if (last && KeepOnSkin(world, from, on, run[k], width * 0.8f, down, now, behind, style, source)) keptLast!.Line = true;
            behind = run[k];
        }
        return run.Length;
    }

    /// A splat put straight onto a skin point (the spatter round a landed piece, the cover test), kept and cleaned with
    /// the rest. The stepping thread.
    public bool KeepOnSkin(ICumWorld world, nint from, nint on, int vertex, float size, Vector3 lay, double now, int behind = -1, CumStyle? style = null, KeptBlob? source = null)
    {
        var owner = world.OwnerOf(on);
        var points = world.SkinPoints(on);
        if (owner == 0 || points == 0 || vertex < 0 || vertex >= points || !world.CumOn) return false;
        style ??= world.StyleOf(from);
        var b = new KeptBlob
        {
            Look = style.Look, Colour = style.Colour, Shooter = from, OnSkin = true, Vertex = vertex, Around = world.SkinAround(on, vertex), Lay = lay, Size = size,
            Streak = 1.1f + 0.5f * (float)random.NextDouble(), Points = points, Born = now,
        };
        b.HasRest = world.SkinRest(on, vertex, out b.Rest);
        if (source != null) (b.Look, b.Colour, b.Born, b.Depth) = (source.Look, source.Colour, source.Born, source.Depth + 1);
        keptLast = b;
        if (behind >= 0 && behind < points)
        {
            b.BehindVertex = behind;
            b.BehindAround = world.SkinAround(on, behind);
            world.SkinRest(on, behind, out b.BehindRest);
        }
        var key = $"b{owner}";
        world.Root(on, out var at, out _, out _);
        GroupFor(key, owner, at, now).Blobs.Add(b);
        KeptAdded(key, b);
        keptCount = keptOrder.Count;
        return true;
    }

    /// A rope settled: kept point by point, on skin by the skin point, lying on the floor where it is, hanging off the
    /// nearest point that's on skin.
    private void KeepRope(ICumWorld world, Rope s, double now)
    {
        var last = -1;
        for (var i = 0; i < s.Count; i++)
            if (s.P[i].State != 0) last = i;
        if (last < 1) return;
        nint body = 0;
        for (var i = 0; i <= last; i++)
            if (s.P[i].State == 2 && s.P[i].Actor != 0)
            {
                body = s.P[i].Actor;
                break;
            }
        var owner = body != 0 ? world.OwnerOf(body) : 0;
        var points = body != 0 ? world.SkinPoints(body) : 0;
        if (body != 0 && (points == 0 || owner == 0))
        {
            body = 0;
            owner = 0;
            points = 0;
        }
        var hasRoot = false;
        var rootTurn = Quaternion.Identity;
        var size = 1f;
        if (body != 0 && world.Root(body, out _, out var turnNow, out var sizeNow))
        {
            hasRoot = true;
            rootTurn = turnNow;
            size = MathF.Max(sizeNow, 0.01f);
        }
        var style = world.StyleOf(s.From);
        var k = new KeptRope { Look = style.Look, Colour = style.Colour, Shooter = s.From, Spacing = s.Spacing, Count = last + 1, P = new KeptPoint[last + 1], Points = points, Born = now };
        for (var i = 0; i <= last; i++)
        {
            var p = s.P[i];
            var kp = new KeptPoint { Width = p.Width, Normal = p.Normal, At = p.At, State = 3 };
            if (p.State == 2 && p.Actor == body && body != 0)
            {
                kp.State = 2;
                kp.Vertex = p.Vertex;
                kp.Around = p.Around;
                kp.HasRest = world.SkinRest(body, p.Vertex, out kp.Rest);
            }
            else if (p.State == 1 && hasRoot)
            {
                // Hanging: off the nearest point that's on this skin.
                var from = -1;
                for (var d = 1; d <= last && from < 0; d++)
                {
                    if (i - d >= 0 && s.P[i - d].State == 2 && s.P[i - d].Actor == body) from = i - d;
                    else if (i + d <= last && s.P[i + d].State == 2 && s.P[i + d].Actor == body) from = i + d;
                }
                if (from >= 0)
                {
                    kp.State = 4;
                    kp.From = from;
                    kp.At = Vector3.Transform(p.At - s.P[from].At, Quaternion.Inverse(rootTurn)) / size;
                }
            }
            k.P[i] = kp;
        }
        var key = owner != 0 ? $"b{owner}" : FloorKey(s.P[0].At);
        GroupFor(key, owner, s.P[0].At, now).Ropes.Add(k);
        KeptAdded(key, k);
    }

    private void ForgetOn(nint actor)
    {
        foreach (var p in pieces)
            if (p.OnActor == actor && p.Stage is 4 or 5 or 6)
            {
                Free(p);
            }
        foreach (var s in ropes)
            if (s.On && Array.Exists(s.P, x => x.State == 2 && x.Actor == actor)) s.On = false;
    }

    /// What's kept on one body within so far of a spot (world) gone, and what's still settling there;
    /// <paramref name="sparePee"/>: but not pee that's only just landed (it's what is doing the washing).
    private void WashNear(ICumWorld world, nint actor, Vector3 spot, float within, bool sparePee)
    {
        var theirs = $"b{world.OwnerOf(actor)}";
        for (var i = keptOrder.Count - 1; i >= 0; i--)
        {
            var (g, it) = keptOrder[i];
            if (g != theirs) continue;
            var gone = false;
            if (it is KeptBlob b) gone = b.OnSkin && world.SkinSpot(actor, b.Vertex, b.Around, out var at, out _, out _) && Vector3.Distance(at, spot) <= within;
            else if (it is KeptRope r)
                foreach (var point in r.P)
                {
                    if (point == null) continue;
                    var at = point.At;
                    if (point.Vertex >= 0 && !world.SkinSpot(actor, point.Vertex, point.Around, out at, out _, out _)) continue;
                    if (Vector3.Distance(at, spot) > within) continue;
                    gone = true;
                    break;
                }
            if (gone) RemoveKeptAt(i);
        }
        foreach (var p in pieces)
            if (p.OnActor == actor && p.Stage is 4 or 5 or 6 && !(sparePee && p.Pee && p.Stage != 6) && Vector3.Distance(p.At, spot) <= within) Free(p);
        keptCount = keptOrder.Count;
    }

    /// The floor's kept cum gone within so far of a spot.
    private void WashFloor(Vector3 spot, float within, bool sparePee = true)
    {
        for (var i = keptOrder.Count - 1; i >= 0; i--)
        {
            var (g, it) = keptOrder[i];
            if (!keptGroups.TryGetValue(g, out var group) || group.Owner != 0) continue;
            var at = it is KeptBlob b ? b.Centre : it is KeptRope r && r.P.Length > 0 ? r.P[0].At : default;
            if (Vector3.Distance(new Vector3(at.X, 0, at.Z), new Vector3(spot.X, 0, spot.Z)) <= within && MathF.Abs(at.Y - spot.Y) < 1.5f) RemoveKeptAt(i);
        }
        foreach (var p in pieces)
            if (p.Stage is 2 or 3 && !(sparePee && p.Pee) && Vector3.Distance(p.At, spot) <= within) Free(p);
    }

    /// What was asked to go: everything, a body's, a patch of floor.
    private void Cleaning(ICumWorld world)
    {
        if (cumWasOn && !world.CumOn) clearAsked = true;
        cumWasOn = world.CumOn;
        if (clearAsked)
        {
            clearAsked = false;
            foreach (var p in pieces) Free(p);
            foreach (var s in ropes) s.On = false;
            due.Clear();
            strandLast.Clear();
            keptGroups.Clear();
            keptOrder.Clear();
            while (cleanBodies.TryDequeue(out _)) { }
            while (cleanFloors.TryDequeue(out _)) { }
            while (cleanNear.TryDequeue(out _)) { }
            while (rinses.TryDequeue(out _)) { }
            while (floorRinses.TryDequeue(out _)) { }
            dripDue.Clear();
        }
        while (cleanBodies.TryDequeue(out var actor))
        {
            var theirs = $"b{world.OwnerOf(actor)}";
            if (keptGroups.Remove(theirs)) keptOrder.RemoveAll(e => e.Group == theirs);
            ForgetOn(actor);
        }
        while (cleanNear.TryDequeue(out var near)) WashNear(world, near.Actor, near.At, near.Within, sparePee: false);
        while (cleanFloors.TryDequeue(out var floor)) WashFloor(floor.At, floor.Within, sparePee: false);
        while (rinses.TryDequeue(out var rinse)) RinseBody(world, rinse.Owner, rinse.Index, rinse.Cause);
        while (floorRinses.TryDequeue(out var index)) RinseKept(e => keptGroups.TryGetValue(e.Group, out var g) && g.Owner == 0, index);
    }

    /// One rinse of a body: its share of what's kept on it gone, picked across the body; on the third what's still
    /// settling on it too.
    private void RinseBody(ICumWorld world, uint owner, int index, CleanCause cause)
    {
        var theirs = $"b{owner}";
        var had = keptGroups.ContainsKey(theirs);
        if (index == 1 && cause is CleanCause.Water or CleanCause.Bath) cameClean.Enqueue((owner, CleanCause.Wet));
        RinseKept(e => e.Group == theirs, index);
        if (index >= 3 && world.ActorOf(owner) is var actor and not 0) ForgetOn(actor);
        if (had && !keptGroups.ContainsKey(theirs)) cameClean.Enqueue((owner, cause));
    }

    /// Of the kept items that match, one in (4 - index) gone, rounded up: a third, half of the rest, all.
    private void RinseKept(Predicate<(string Group, object Item)> which, int index)
    {
        var at = new List<int>();
        for (var i = 0; i < keptOrder.Count; i++)
            if (which(keptOrder[i])) at.Add(i);
        var take = Math.Min(at.Count, (at.Count + (4 - index) - 1) / (4 - index));
        // The ones to go, picked at random, taken from the back so the places before them hold.
        for (var k = 0; k < take; k++)
        {
            var pick = k + random.Next(at.Count - k);
            (at[k], at[pick]) = (at[pick], at[k]);
        }
        var gone = at.GetRange(0, take);
        gone.Sort();
        for (var k = gone.Count - 1; k >= 0; k--) RemoveKeptAt(gone[k]);
        keptCount = keptOrder.Count;
    }

    /// How far (rest pose, m) a kept piece may be from a point of a newly read skin and still go onto it.
    private const float RefitWithin = 0.03f;

    /// Kept cum put onto a skin read anew. A body's skin is another set of points once its clothes change, and a kept
    /// piece only knows its point by number: so each is found again by where that point was in the rest pose. Where the
    /// new skin has nothing there (clothes over it), the piece waits, unseen, for a skin that has. A few a frame.
    private void Refit(ICumWorld world)
    {
        var left = 12;
        foreach (var g in keptGroups.Values)
        {
            if (g.Owner == 0 || left <= 0) continue;
            var body = world.ActorOf(g.Owner);
            var points = body != 0 ? world.SkinPoints(body) : 0;
            if (points == 0) continue;
            foreach (var b in g.Blobs)
            {
                if (!b.OnSkin || b.Points == points || b.FitTried == points) continue;
                b.FitTried = points;
                if (!b.HasRest) continue;
                left--;
                var at = world.SkinNear(body, b.Rest, RefitWithin);
                if (at >= 0)
                {
                    (b.Vertex, b.Around, b.Points) = (at, world.SkinAround(body, at), points);
                    var behind = b.BehindVertex >= 0 ? world.SkinNear(body, b.BehindRest, RefitWithin) : -1;
                    (b.BehindVertex, b.BehindAround) = behind >= 0 ? (behind, world.SkinAround(body, behind)) : (-1, []);
                }
                if (left <= 0) break;
            }
            foreach (var r in g.Ropes)
            {
                if (left <= 0) break;
                if (r.Points == 0 || r.Points == points || r.FitTried == points) continue;
                r.FitTried = points;
                left--;
                // All of its skin points or none: a rope half on the old skin's numbers would be drawn across the body.
                var found = new int[r.P.Length];
                var all = true;
                for (var i = 0; i < r.P.Length && all; i++)
                {
                    found[i] = -1;
                    if (r.P[i] is not { Vertex: >= 0 } p) continue;
                    found[i] = p.HasRest ? world.SkinNear(body, p.Rest, RefitWithin) : -1;
                    all = found[i] >= 0;
                }
                if (!all) continue;
                for (var i = 0; i < r.P.Length; i++)
                    if (found[i] >= 0) (r.P[i].Vertex, r.P[i].Around) = (found[i], world.SkinAround(body, found[i]));
                r.Points = points;
            }
        }
    }

    /// The kept cum drawn: every kept piece near the camera, the nearest first, packed onto as few stand-ins as hold them.
    private void StepKept(ICumWorld world, ICumCanvas? canvas, double now)
    {
        keptCount = keptOrder.Count;
        Refit(world);
        // Made aside and swapped in whole: the heart reads it from another thread, and emptied first it flickered.
        var on = new ConcurrentDictionary<uint, bool>();
        var floor = false;
        foreach (var g in keptGroups.Values)
            if (g.Owner != 0) on[g.Owner] = true;
            else floor = true;
        keptOnFloor = floor;
        foreach (var p in pieces)
            if (p.Stage is 4 or 5 && p.OnActor != 0 && world.OwnerOf(p.OnActor) is var o and not 0) on[o] = true;
        keptOn = on;
        if (canvas == null || !world.Camera(out var camera)) return;
        if (keptGroups.Count == 0)
        {
            keptSince.Clear();
            return;
        }
        var blobsNear = new List<(KeptGroup G, KeptBlob B, nint Body, float Far)>();
        var ropesNear = new List<(KeptGroup G, KeptRope S, nint Body, float Far)>();
        foreach (var g in keptGroups.Values)
        {
            nint body = 0;
            var bodyAt = g.Anchor;
            if (g.Owner != 0)
            {
                // Not around now: it waits.
                body = world.ActorOf(g.Owner);
                if (body == 0 || !world.Root(body, out bodyAt, out _, out _)) continue;
            }
            foreach (var b in g.Blobs)
            {
                var far = Vector3.Distance(camera, b.OnSkin ? bodyAt : b.Centre);
                if (far < KeptShowWithin || (far < KeptHideBeyond && b.Shown))
                {
                    b.Shown = true;
                    blobsNear.Add((g, b, body, far));
                }
                else b.Shown = false;
            }
            foreach (var k in g.Ropes)
            {
                var far = Vector3.Distance(camera, k.Points != 0 ? bodyAt : k.P[0].At);
                if (far < KeptShowWithin || (far < KeptHideBeyond && k.Shown))
                {
                    k.Shown = true;
                    ropesNear.Add((g, k, body, far));
                }
                else k.Shown = false;
            }
        }
        // The nearest as many as can be shown, then back in their groups' order, so each stand-in holds pieces lying
        // together and the same ones frame to frame.
        blobsNear.Sort((a, b) => a.Far.CompareTo(b.Far));
        ropesNear.Sort((a, b) => a.Far.CompareTo(b.Far));
        if (blobsNear.Count > KeptStandIns * blobsPer) blobsNear.RemoveRange(KeptStandIns * blobsPer, blobsNear.Count - KeptStandIns * blobsPer);
        if (ropesNear.Count > KeptStandIns * tubesPer) ropesNear.RemoveRange(KeptStandIns * tubesPer, ropesNear.Count - KeptStandIns * tubesPer);
        blobsNear.Sort((a, b) => a.G.Born != b.G.Born ? a.G.Born.CompareTo(b.G.Born) : a.G.Blobs.IndexOf(a.B).CompareTo(b.G.Blobs.IndexOf(b.B)));
        ropesNear.Sort((a, b) => a.G.Born != b.G.Born ? a.G.Born.CompareTo(b.G.Born) : a.G.Ropes.IndexOf(a.S).CompareTo(b.G.Ropes.IndexOf(b.S)));
        // Each look on stand-ins of its own.
        var looks = blobsNear.Select(x => (x.B.Look, x.B.Colour)).Concat(ropesNear.Select(x => (x.S.Look, x.S.Colour))).DistinctBy(x => x.Look).OrderBy(x => x.Look, StringComparer.Ordinal).ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var actors = 0;
        foreach (var (look, colour) in looks)
        {
            var bl = blobsNear.Where(x => x.B.Look == look).ToList();
            var st = ropesNear.Where(x => x.S.Look == look).ToList();
            var n = Math.Max((bl.Count + blobsPer - 1) / blobsPer, (st.Count + tubesPer - 1) / tubesPer);
            for (var a = 0; a < n && actors < KeptStandIns; a++, actors++)
            {
                var key = $"kept|{look}|{a}";
                used.Add(key);
                DrawKept(world, canvas, key, colour, bl, a * blobsPer, st, a * tubesPer, now);
            }
            // While a shot's still going: the next stand-in of the look made ahead, so what's kept next shows at once.
            if (now < shotUntil && actors < KeptStandIns) canvas.Warm($"kept|{look}|{n}", colour);
        }
        foreach (var key in keptSince.Keys.ToList())
            if (!used.Contains(key)) keptSince.Remove(key);
    }
}
