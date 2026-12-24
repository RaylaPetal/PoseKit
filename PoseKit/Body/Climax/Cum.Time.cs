using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// What kept cum does by itself as time passes (after Cummy's DripService and drying off, on pieces instead of body-part
/// stages): now and then a piece on someone's skin lets a thin run go down the body as it's posed, ending in a drop that
/// can drip on in its turn, or fall where the skin ends; and, when set, cum older than the drying time goes. Where a run
/// goes is the skin's own answer (<see cref="ICumWorld.SkinRun"/>), not a table of parts. The stepping thread.
public sealed partial class Cum
{
    /// A landed piece drips this often at most, each time this much thinner; the drop a run ends in carries on once
    /// only (it moves on down, it doesn't fan out), and that at most this many runs deep.
    public const int DripsMost = 3, DripDepthMost = 3;
    public const float DripThinner = 0.8f, DripSizeLeast = 0.12f;

    /// No drips from a body with more than this on it, nor while this many blobs are kept: dripping never pushes older
    /// cum out of the keep.
    public const int DripBodyMost = 200, DripKeptMost = 500;

    private readonly Dictionary<uint, double> dripDue = [];
    private double timeCheckedAt = -10;

    private void StepTime(ICumWorld world, double now)
    {
        if (now - timeCheckedAt < 1) return;
        timeCheckedAt = now;
        var set = world.OverTime;
        if (keptOrder.Count == 0)
        {
            dripDue.Clear();
            return;
        }
        if (set.Dries) Dry(now - Math.Clamp(set.DryMinutes, 5f, 120f) * 60.0);
        if (!set.Drips || !world.CumOn)
        {
            dripDue.Clear();
            return;
        }
        var blobs = 0;
        foreach (var (_, item) in keptOrder)
            if (item is KeptBlob) blobs++;
        var every = Math.Clamp(set.DripSeconds, 10f, 120f);
        var hasCamera = world.Camera(out var camera);
        foreach (var g in new List<KeptGroup>(keptGroups.Values))
        {
            if (g.Owner == 0) continue;
            // The countdown starts when there's something to drip, and a body that's away keeps its own.
            if (!dripDue.TryGetValue(g.Owner, out var due))
            {
                dripDue[g.Owner] = now + every;
                continue;
            }
            if (now < due) continue;
            var body = world.ActorOf(g.Owner);
            var points = body != 0 ? world.SkinPoints(body) : 0;
            if (points == 0 || !world.Root(body, out var at, out _, out _)) continue;
            dripDue[g.Owner] = now + every;
            if (world.Washing(body) || (hasCamera && Vector3.Distance(camera, at) > KeptShowWithin)) continue;
            if (blobs > DripKeptMost || g.Blobs.Count + g.Ropes.Count > DripBodyMost) continue;
            Drip(world, g, body, points, now);
        }
        if (dripDue.Count > 64) dripDue.Clear();
        keptCount = keptOrder.Count;
    }

    /// One drip from a body: a piece that still can, picked at random, sends a run down from where it lies and is
    /// thinner for it; a run cut short (an underside, an edge) lets a drop fall.
    private void Drip(ICumWorld world, KeptGroup g, nint body, int points, double now)
    {
        var can = new List<KeptBlob>();
        foreach (var b in g.Blobs)
            if (b.OnSkin && !b.Line && b.Drips < (b.Depth == 0 ? DripsMost : 1) && b.Depth < DripDepthMost && b.Size >= DripSizeLeast && b.Points == points) can.Add(b);
        // A piece with nowhere lower to go (as posed now) has used one of its drips; a few are tried.
        for (var tries = 0; tries < 6 && can.Count > 0; tries++)
        {
            var k = random.Next(can.Count);
            var source = can[k];
            can.RemoveAt(k);
            var steps = 3 + random.Next(4);
            var before = g.Blobs.Count;
            var ran = KeepRunOnSkin(world, source.Shooter, body, source.Vertex, steps, source.Size, now, head: false, source: source);
            source.Drips++;
            if (ran == 0) continue;
            source.Size *= DripThinner;
            if (ran < steps && source.Look != CumStyle.Pee.Look && g.Blobs.Count > before) Fall(world, body, g.Blobs[^1], source, now);
            return;
        }
    }

    /// The drop at the end of a run that stopped where the skin gave out: it lets go and falls, landing on skin below
    /// or the floor as a shot's drop does, still the cum it came from.
    private void Fall(ICumWorld world, nint body, KeptBlob end, KeptBlob source, double now)
    {
        if (!world.SkinSpot(body, end.Vertex, end.Around, out var at, out var normal, out _)) return;
        // Clear of the skin it leaves, or it would stick right back on it.
        var from = at + SafeNormal(normal, Vector3.UnitY) * 0.025f;
        if (Throw(world, source.Shooter, from, new Vector3(0, -0.05f, 0), MathF.Max(source.Size * 0.5f, 0.1f), world.Floor(from, body), now) is not { } piece) return;
        piece.Born = source.Born;
        piece.Depth = Math.Min(source.Depth + 1, DripDepthMost);
    }

    /// Drying off: every kept piece that landed before then gone, on skin and floor; a body left with none came clean.
    private void Dry(double before)
    {
        HashSet<string>? touched = null;
        for (var i = keptOrder.Count - 1; i >= 0; i--)
        {
            var (group, item) = keptOrder[i];
            var born = item is KeptBlob b ? b.Born : item is KeptRope r ? r.Born : double.MaxValue;
            if (born > before) continue;
            if (keptGroups.TryGetValue(group, out var g) && g.Owner != 0) (touched ??= []).Add(group);
            RemoveKeptAt(i);
        }
        if (touched == null) return;
        foreach (var group in touched)
            if (!keptGroups.ContainsKey(group) && uint.TryParse(group.AsSpan(1), out var owner)) cameClean.Enqueue((owner, CleanCause.Dried));
        keptCount = keptOrder.Count;
    }
}
