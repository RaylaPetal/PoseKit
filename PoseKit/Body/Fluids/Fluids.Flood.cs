using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Climax;

namespace PoseKit.Body.Fluids;

// The flood (S&G's CumFlood.cs, its real amount, not the extreme one): the hole opens and it pours out, a stream heavy
// and slow, in a push or two, falling under its own weight to the floor, where it pools, the pool spreading as more
// lands; then it runs dry and drips as the hole closes again. The stream: points let out of the opening one right after
// another, each falling on its own, drawn as one unbroken tube through them (the cum model's tubes, end to end over two
// stand-ins). The pool: blobs on the floor, each growing as the stream lands by it, kept with the rest when it's done.
public sealed unsafe partial class Fluids
{
    private sealed class FloodPoint
    {
        public Vector3 At, Speed;
        public float Width;
        /// The first after a pause: the stream's broken before it.
        public bool Starts;
    }

    private sealed class FloodPool
    {
        public Vector3 At;
        public float Volume, Turn, Streak = 1f;
        public double Born;
    }

    /// As many tubes as S&amp;G's two stream stand-ins carry.
    private const int FloodTubesMost = 12;

    private int floodHole = -1;
    private nint floodActor;
    private double floodAt, floodLength, floodLastPoint, floodLastAt, floodDripped;
    private float floodFloor;
    private bool floodPaused = true;
    private volatile bool floodBusy;
    private readonly List<FloodPoint> floodPoints = [];
    private readonly List<FloodPool> floodPools = [];
    private readonly Queue<(Person Who, int Hole)> floodWaiting = new();

    /// Pushed out: the hole's no longer come in, its drips stop, the belly goes down (the anus), and it pours; while
    /// another flood is going, it waits for that one to finish.
    private void StartFlood(Person p, int hole, double now)
    {
        hole = Math.Clamp(hole, 0, 1);
        p.Filled[hole] = false;
        p.FillUntil[hole] = -1;
        if (hole == 1) p.BellyWant = 0f;
        if (BodyRegistry.DrawnLalafell(p.Actor)) return;
        if (floodHole >= 0)
        {
            if (floodWaiting.Count < 2) floodWaiting.Enqueue((p, hole));
            return;
        }
        floodHole = hole;
        floodActor = p.Actor;
        floodAt = now;
        floodLength = FluidMath.FloodLength(stage.StyleOf(p.Actor).Amount);
        floodPoints.Clear();
        KeepFloodPools(now);
        floodPaused = true;
        floodFloor = float.NaN;
        floodDripped = 0;
        floodBusy = true;
    }

    private void EndFlood(double now)
    {
        floodHole = -1;
        floodBusy = floodWaiting.Count > 0;
        floodPoints.Clear();
        KeepFloodPools(now);
    }

    private void StepFlood(double now)
    {
        var dt = (float)Math.Clamp(floodLastAt > 0 ? now - floodLastAt : 0, 0, 0.05);
        floodLastAt = now;
        if (floodHole < 0)
        {
            if (floodWaiting.TryDequeue(out var next)) StartFlood(next.Who, next.Hole, now);
            floodBusy = floodHole >= 0;
            if (floodHole < 0) return;
        }
        var who = floodActor;
        if (!stage.Alive(who))
        {
            EndFlood(now);
            return;
        }
        var t = now - floodAt;
        var flow = FluidMath.FloodFlow(t, floodLength);
        // The hole: open while it pours (more the harder), closing as it runs dry.
        var open = FluidMath.FloodOpen(t, floodLength, flow);
        if (open > 0.01f) reactions.HoldOpen(who, SpotOf(floodHole), open);
        var known = Hole(who, floodHole, out var opening, out var way);
        Vector3 mouth = default, outward = -Vector3.UnitY;
        if (known)
        {
            outward = Bones.SafeNormal(-way, -Vector3.UnitY);
            mouth = opening + outward * 0.004f;
            if (float.IsNaN(floodFloor)) floodFloor = stage.Floor(mouth, who);
        }
        // Let out: a point every so often while it pours, barely pushed; it runs out and down more than it's shot.
        var style = stage.StyleOf(who);
        var thick = Math.Clamp(style.Thickness, 0.4f, 2.5f) * (0.85f + 0.15f * Math.Clamp(style.Amount, 0.25f, 3f));
        if (known && flow > 0.06f)
        {
            if (now - floodLastPoint >= FluidMath.FloodEvery)
            {
                floodLastPoint = now;
                var jitter = new Vector3(Next() - 0.5f, 0, Next() - 0.5f) * 0.12f;
                floodPoints.Add(new FloodPoint
                {
                    At = mouth, Speed = Bones.SafeNormal(outward + jitter, outward) * (0.04f + 0.12f * flow), Width = (0.6f + 1.2f * flow) * thick, Starts = floodPaused,
                });
                floodPaused = false;
            }
        }
        else floodPaused = true;
        // A frame on: falling; down on the floor, into the pool there.
        for (var i = floodPoints.Count - 1; i >= 0; i--)
        {
            var p = floodPoints[i];
            p.Speed += new Vector3(0, -9.8f, 0) * dt;
            p.Speed *= 0.995f;
            p.At += p.Speed * dt;
            if (!float.IsNaN(floodFloor) && p.At.Y <= floodFloor + 0.002f)
            {
                Pool(new Vector3(p.At.X, floodFloor + 0.0012f, p.At.Z), p.Width, now);
                floodPoints.RemoveAt(i);
            }
            else if (p.At.Y < floodFloor - 1f || floodPoints.Count > 40) floodPoints.RemoveAt(i);
        }
        // Run dry: the drips after it, then it's done.
        var pourDone = t > FluidMath.FloodOpenFor + floodLength;
        if (pourDone && floodDripped == 0)
        {
            StartDrip(who, floodHole, now);
            floodDripped = now;
        }
        if (pourDone && floodPoints.Count == 0 && now - floodDripped > 1.5)
        {
            KeepFloodPools(now);
            floodHole = -1;
            floodBusy = floodWaiting.Count > 0;
            return;
        }
        DrawFlood(who, style, now, mouth, known);
    }

    /// The stream landing on the floor here: the pool by it grows; none near, a new one.
    private void Pool(Vector3 at, float width, double now)
    {
        FloodPool? near = null;
        var best = float.MaxValue;
        foreach (var pool in floodPools)
        {
            var far = Vector3.Distance(pool.At, at);
            if (far < 0.6f * FluidMath.PoolRadius(pool.Volume) + 0.02f && far < best) (best, near) = (far, pool);
        }
        if (near == null && floodPools.Count >= 16)
            foreach (var pool in floodPools)
            {
                var far = Vector3.Distance(pool.At, at);
                if (far < best) (best, near) = (far, pool);
            }
        if (near == null)
        {
            near = new FloodPool { At = at, Born = now, Turn = Next() * MathF.PI * 2, Streak = 1f + 0.35f * Next() };
            floodPools.Add(near);
        }
        near.Volume += width * width * 0.6f;
        // The pool creeps a little toward where it's landing, spreading that way.
        near.At = Vector3.Lerp(near.At, at, 0.04f);
    }

    private static Vector3 PoolStretch(FloodPool pool, float w) => new(w, MathF.Min(w * 0.05f, 0.9f), w * pool.Streak);

    /// The pools done: kept as they lie.
    private void KeepFloodPools(double now)
    {
        if (floodPools.Count == 0) return;
        var style = stage.StyleOf(floodActor);
        foreach (var pool in floodPools)
            stage.Cum.AddFloorBlob(floodActor, style, pool.At, Quaternion.CreateFromAxisAngle(Vector3.UnitY, pool.Turn), PoolStretch(pool, FluidMath.PoolRadius(pool.Volume)), now);
        floodPools.Clear();
    }

    /// The stream onto its tubes (end to end, unbroken but where it paused), the pools onto their blobs.
    private void DrawFlood(nint who, CumStyle style, double now, Vector3 mouth, bool known)
    {
        if (!stage.Camera(out var camera)) camera = mouth + Vector3.UnitZ;
        // The stream, newest (at the hole) first: runs between the pauses.
        var runs = new List<(List<Vector3> P, List<float> W)>();
        for (var i = floodPoints.Count - 1; i >= 0; i--)
        {
            var p = floodPoints[i];
            if (runs.Count == 0 || (i + 1 < floodPoints.Count && floodPoints[i + 1].Starts) || Vector3.Distance(runs[^1].P[^1], p.At) > 0.2f)
            {
                runs.Add(([], []));
                // The newest run still pouring: it starts right at the hole.
                if (runs.Count == 1 && known && !floodPaused)
                {
                    runs[^1].P.Add(mouth);
                    runs[^1].W.Add(p.Width);
                }
            }
            runs[^1].P.Add(p.At);
            runs[^1].W.Add(p.Width);
        }
        // Cut into tubes of five points, each starting where the one before ended.
        var tubes = new List<(Vector3[] P, float[] W)>();
        foreach (var (points, widths) in runs)
        {
            if (points.Count < 2) continue;
            for (var start = 0; start < points.Count - 1 && tubes.Count < FloodTubesMost; start += StandIns.TubePoints - 1)
            {
                var n = Math.Min(StandIns.TubePoints, points.Count - start);
                tubes.Add((points.GetRange(start, n).ToArray(), widths.GetRange(start, n).ToArray()));
            }
        }
        Vector3 anchor;
        if (known) anchor = mouth;
        else if (!stage.Root(who, out anchor, out _, out _)) anchor = camera;
        // The first stand-in carries the pools and eight tubes; a second one the rest of a long stream.
        for (var slot = 0; slot < 2; slot++)
        {
            if (slot == 1 && tubes.Count <= StandIns.Tubes) break;
            if (pool.Get($"flood|{style.Look}|{slot}", style.Colour) is not { Ready: true } standIn || !standIn.Begin(pool, anchor, 4f, CumStyle.Solid)) continue;
            for (var tube = 0; tube < StandIns.Tubes; tube++)
            {
                var index = slot * StandIns.Tubes + tube;
                if (index >= tubes.Count) break;
                var (points, widths) = tubes[index];
                var last = points.Length - 1;
                for (var k = 0; k < StandIns.TubePoints; k++)
                {
                    var n = Math.Min(k, last);
                    var along = Bones.SafeNormal(points[Math.Min(n + 1, last)] - points[Math.Max(n - 1, 0)], -Vector3.UnitY);
                    // Its wide side to the camera: a falling stream seen full on, not edge on.
                    standIn.Tube(tube, k, points[n], FluidMath.TubeTurn(along, camera - points[n]), k <= last ? MathF.Max(widths[n], 0.0001f) : 0.0001f);
                }
            }
            if (slot == 0)
                for (var k = 0; k < Math.Min(floodPools.Count, StandIns.Blobs); k++)
                {
                    var puddle = floodPools[k];
                    var w = FluidMath.PoolRadius(puddle.Volume) * Math.Min(1f, 0.4f + (float)(now - puddle.Born) / 0.3f);
                    standIn.Blob(k, puddle.At, Quaternion.CreateFromAxisAngle(Vector3.UnitY, puddle.Turn), PoolStretch(puddle, w));
                }
            standIn.End();
        }
    }
}
