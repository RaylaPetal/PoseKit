using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// What's flying and what's kept, put on the stand-ins' bones: each blob stretched and turned as its stage has it, each
/// rope bone on its point and turned along the rope (S&amp;G's PieceBone, DrawStrandTubes, DrawKept and their helpers).
public sealed partial class Cum
{
    /// What's out now, by look: each one's cum on stand-ins of its own colour.
    private void DrawLive(ICumWorld world, ICumCanvas canvas, double now)
    {
        var groups = new Dictionary<string, (Vector3 Colour, List<Piece> Blobs, List<Rope> Ropes, nint Shooter)>(StringComparer.Ordinal);
        (Vector3 Colour, List<Piece> Blobs, List<Rope> Ropes, nint Shooter) Group(nint from, bool pee = false)
        {
            var style = pee ? CumStyle.Pee : world.StyleOf(from);
            if (!groups.TryGetValue(style.Look, out var g)) groups[style.Look] = g = (style.Colour, [], [], from);
            return g;
        }
        foreach (var c in climaxes)
            if (!c.Inside) Group(c.Actor);
        foreach (var p in pieces)
            if (p.Stage is >= 1 and <= 5) Group(p.From, p.Pee).Blobs.Add(p);
        foreach (var s in ropes)
            if (s.On) Group(s.From).Ropes.Add(s);
        foreach (var (look, g) in groups.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var need = Math.Clamp(Math.Max((g.Blobs.Count + blobsPer - 1) / blobsPer, (g.Ropes.Count + tubesPer - 1) / tubesPer), 1, 2);
            if (!world.Root(g.Shooter, out var standFrom, out _, out _))
            {
                if (g.Blobs.Count > 0) standFrom = g.Blobs[0].At;
                else if (g.Ropes.Count > 0) standFrom = g.Ropes[0].P[0].At;
                else continue;
            }
            for (var a = 0; a < need; a++)
            {
                if (!canvas.Begin($"live|{look}|{a}", g.Colour, standFrom, 2f, CumStyle.Solid)) continue;
                for (var k = 0; k < blobsPer; k++)
                {
                    var i = a * blobsPer + k;
                    if (i >= g.Blobs.Count) break;
                    PieceBone(world, g.Blobs[i], now, standFrom, out var centre, out var turn, out var stretch);
                    canvas.Blob(k, centre, turn, stretch);
                }
                DrawRopes(world, canvas, g.Ropes, a * tubesPer, now);
                canvas.End();
            }
        }
    }

    private void PieceBone(ICumWorld world, Piece p, double now, Vector3 foldAt, out Vector3 centre, out Quaternion turn, out Vector3 stretch)
    {
        switch (p.Stage)
        {
            case 1:
            {
                var w = p.Size;
                var behind = p.Next >= 0 ? pieces[p.Next] : null;
                var gap = behind != null ? behind.At - p.At : Vector3.Zero;
                if (behind is { Stage: 1 } && behind.Strand == p.Strand && gap.Length() is > 0.002f and < 0.3f)
                {
                    // Reaching back to the one behind it: one unbroken rope, thick and thin by each piece's own size.
                    var half = gap.Length() / 2f;
                    turn = FromTo(Vector3.UnitY, gap / (half * 2f));
                    stretch = new Vector3(w, (half + 0.004f * w) / 0.005f, w);
                    centre = p.At + gap / 2f;
                }
                else
                {
                    // A loose drop: long along the way it goes.
                    var fast = p.Speed.Length();
                    turn = FromTo(Vector3.UnitY, SafeNormal(p.Speed, Vector3.UnitY));
                    stretch = new Vector3(w, w * (1f + (p.Stretch - 1f) * Math.Clamp(fast / 3f, 0.3f, 1f)), w);
                    centre = p.At;
                }
                break;
            }
            case 2:
            case 3:
            {
                // On the floor: spread out flat; soaking away after, down into it and smaller.
                var gone = p.Stage == 3 ? Math.Min(1f, (float)(now - p.Since) / 2.2f) : 0f;
                var grow = p.Stage == 2 ? Math.Min(1f, 0.3f + (float)(now - p.Since) / 0.35f) : 1f - 0.65f * gone;
                var flat = p.Size * 0.1f * (1f - gone * 0.8f);
                var behind = p.Next >= 0 ? pieces[p.Next] : null;
                var gap = behind != null ? behind.At - p.At : Vector3.Zero;
                gap.Y = 0;
                if ((behind is { Stage: 2 or 3 } || behind is { Stage: 6, WasStage: 2 }) && behind.Strand == p.Strand && p.Strand >= 0 && gap.Length() is > 0.002f and < 0.35f)
                {
                    var half = gap.Length() / 2f;
                    var w = p.Size * 1.25f * grow;
                    turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(gap.X, gap.Z));
                    stretch = new Vector3(w, flat, (half + 0.004f * w) / 0.005f);
                    centre = p.At + gap / 2f - Vector3.UnitY * (0.003f * gone);
                }
                else
                {
                    // A splat, longer the way it was going.
                    var w = p.Size * (p.Strand >= 0 ? 1.4f : 2.5f) * grow;
                    turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(p.Lay.X, p.Lay.Z));
                    stretch = new Vector3(w, flat, w * p.Streak);
                    centre = p.At - Vector3.UnitY * (0.003f * gone);
                }
                break;
            }
            case 4:
            case 5:
            {
                var gone = p.Stage == 5 ? Math.Min(1f, (float)(now - p.Since) / 2f) : 0f;
                var grow = p.Stage == 4 ? Math.Min(1f, 0.4f + (float)(now - p.Since) / 0.25f) : 1f - 0.7f * gone;
                if (!world.SkinSpot(p.OnActor, p.OnVertex, p.OnAround, out var skinAt, out var skinNormal, out var bodyTurn))
                {
                    turn = Quaternion.Identity;
                    stretch = new Vector3(0.0001f);
                    centre = foldAt;
                    break;
                }
                var behind = p.Next >= 0 ? pieces[p.Next] : null;
                var line = (behind is { Stage: 4 or 5 } || behind is { Stage: 6, WasStage: 4 }) && behind.OnActor == p.OnActor && behind.Strand == p.Strand && p.Strand >= 0;
                SkinBlobBone(world, p.OnActor, skinAt, skinNormal, bodyTurn, p.Size, p.Streak, p.OnLay, line ? behind!.OnVertex : -1, line ? behind!.OnAround : [],
                    grow, 1f - 0.8f * gone, out centre, out turn, out stretch);
                break;
            }
            default:
                turn = Quaternion.Identity;
                stretch = new Vector3(0.0001f);
                centre = foldAt;
                break;
        }
    }

    /// A blob on skin: flat to it, along the way it was going, or a line to the one behind it if that's on the same skin.
    /// Lifted off the skin by its own thickness and by how far a flat piece this wide sinks into a curved surface at its
    /// edges, so it rests on the skin, not in it.
    private static void SkinBlobBone(ICumWorld world, nint body, Vector3 skinAt, Vector3 skinNormal, Quaternion bodyTurn, float size, float streak, Vector3 lay,
        int behindVertex, int[] behindAround, float grow, float thin, out Vector3 centre, out Quaternion turn, out Vector3 stretch)
    {
        // PoseKit's own look: at S&G's size a splat on skin is a centimetre across and hardly shows; a little wider and
        // thicker, and many of them (the kept stand-ins), a body that's been come on looks it.
        const float wider = 1.3f;
        var flat = size * 0.09f * thin * 2f;
        var w = size * 1.35f * grow * wider;
        var halfWide = 0.005f * w;
        // The sink at its edges is only followed so far: lifted all the way, a wide splat hangs in the air over flat skin.
        var lift = 0.002f + 0.005f * flat + MathF.Min(halfWide * halfWide / (2f * 0.04f), 0.002f);
        Vector3 along;
        float length;
        if (behindVertex >= 0 && world.SkinSpot(body, behindVertex, behindAround, out var behindAt, out var behindNormal, out _) &&
            Vector3.Distance(behindAt, skinAt) is > 0.002f and < 0.06f)
        {
            // Straight across, so lifted at its middle by how much the skin bulges between the two.
            var gap = behindAt - skinAt;
            var bend = MathF.Acos(Math.Clamp(Vector3.Dot(skinNormal, behindNormal), -1f, 1f));
            var middleNormal = SafeNormal(skinNormal + behindNormal, skinNormal);
            along = gap - middleNormal * Vector3.Dot(gap, middleNormal);
            length = (gap.Length() / 2f + 0.003f * size) / 0.005f;
            skinAt += gap / 2f + middleNormal * (gap.Length() * bend / 8f);
            skinNormal = middleNormal;
        }
        else
        {
            along = Vector3.Transform(lay, bodyTurn);
            length = size * 1.3f * grow * streak * wider;
            // A long splat sinks at its ends too.
            var halfLong = 0.005f * length;
            lift += MathF.Min(halfLong * halfLong / (2f * 0.06f), 0.0015f);
        }
        skinAt += skinNormal * lift;
        along = SafeNormal(along - skinNormal * Vector3.Dot(along, skinNormal), Vector3.Cross(skinNormal, Vector3.UnitX));
        // Its own axes: y out of the skin, z along it.
        var across = Vector3.Cross(skinNormal, along);
        turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(across.X, across.Y, across.Z, 0, skinNormal.X, skinNormal.Y, skinNormal.Z, 0, along.X, along.Y, along.Z, 0, 0, 0, 0, 1));
        stretch = new Vector3(w, flat, length);
        centre = skinAt;
    }

    /// These ropes (from <paramref name="first"/> on) onto a stand-in's tubes.
    private void DrawRopes(ICumWorld world, ICumCanvas canvas, List<Rope> list, int first, double now)
    {
        for (var tube = 0; tube < tubesPer; tube++)
        {
            var index = first + tube;
            if (index >= list.Count) break;
            var s = list[index];
            if (!s.On) continue;
            ShooterTip(world, s.From, out var tip, out var tipDir);
            var age = now - s.Born;
            var fade = age > 9 ? Math.Max(0f, 1f - (float)(age - 9) / 2f) : 1f;
            // The last point out: where the ones not out yet, and past its end, are folded.
            var last = -1;
            for (var i = 0; i < s.Count; i++)
                if (s.P[i].State != 0) last = i;
            if (last < 0) continue;
            for (var k = 0; k < RopePoints; k++)
            {
                var i = Math.Min(k, last);
                var p = s.P[i];
                var from = s.P[Math.Max(i - 1, 0)].At;
                var to = s.P[Math.Min(i + 1, last)].At;
                var along = to - from;
                if (along.LengthSquared() < 1e-10f) along = p.State == 1 && p.Speed.LengthSquared() > 1e-8f ? -p.Speed : -tipDir;
                along = SafeNormal(along, Vector3.UnitZ);
                var grow = k <= last ? MathF.Max(p.Width * fade, 0.0001f) : 0.0001f;
                canvas.Tube(tube, k, p.At, RopeTurn(along, p.State is 2 or 3 ? p.Normal : Vector3.UnitY), grow);
            }
        }
    }

    /// One kept stand-in: its blobs and its ropes, stood in the middle of them all and big enough to take them in (the
    /// game leaves it out when where it stands, at its size, is off screen), faded in over half a second.
    private void DrawKept(ICumWorld world, ICumCanvas canvas, string key, Vector3 colour, List<(KeptGroup G, KeptBlob B, nint Body, float Far)> blobs, int blobFirst,
        List<(KeptGroup G, KeptRope S, nint Body, float Far)> strands, int ropeFirst, double now)
    {
        var middle = Vector3.Zero;
        var where = new List<Vector3>();
        for (var i = blobFirst; i < Math.Min(blobFirst + blobsPer, blobs.Count); i++)
            where.Add(blobs[i].B.OnSkin && world.Root(blobs[i].Body, out var bodyAt, out _, out _) ? bodyAt : blobs[i].B.Centre);
        for (var i = ropeFirst; i < Math.Min(ropeFirst + tubesPer, strands.Count); i++)
            where.Add(strands[i].Body != 0 && world.Root(strands[i].Body, out var bodyAt, out _, out _) ? bodyAt : strands[i].S.P[0].At);
        var size = 2f;
        if (where.Count > 0)
        {
            foreach (var w in where) middle += w;
            middle /= where.Count;
            var furthest = 0f;
            foreach (var w in where) furthest = MathF.Max(furthest, Vector3.Distance(w, middle));
            size = 2f + furthest * 2f;
        }
        if (!keptSince.TryGetValue(key, out var since)) keptSince[key] = since = now;
        var fade = CumStyle.Solid * (float)Math.Clamp((now - since) / 0.5, 0.02, 1);
        if (!canvas.Begin(key, colour, middle, size, fade))
        {
            keptSince[key] = now;
            return;
        }
        for (var k = 0; k < blobsPer; k++)
        {
            var i = blobFirst + k;
            if (i >= blobs.Count) break;
            var (_, b, body, _) = blobs[i];
            if (!b.OnSkin) canvas.Blob(k, b.Centre, b.Turn, b.Stretch);
            else if (world.SkinPoints(body) == b.Points && world.SkinSpot(body, b.Vertex, b.Around, out var skinAt, out var skinNormal, out var bodyTurn))
            {
                SkinBlobBone(world, body, skinAt, skinNormal, bodyTurn, b.Size, b.Streak, b.Lay, b.BehindVertex, b.BehindAround, 1f, 1f, out var centre, out var turn, out var stretch);
                canvas.Blob(k, centre, turn, stretch);
            }
        }
        Span<Vector3> points = stackalloc Vector3[RopePoints];
        Span<Vector3> normals = stackalloc Vector3[RopePoints];
        for (var tube = 0; tube < tubesPer; tube++)
        {
            var i = ropeFirst + tube;
            if (i >= strands.Count) break;
            var (_, s, body, _) = strands[i];
            var rootTurn = Quaternion.Identity;
            var bodySize = 1f;
            var ok = s.Points == 0 || world.SkinPoints(body) == s.Points;
            if (ok && body != 0)
            {
                if (world.Root(body, out _, out var turnNow, out var sizeNow))
                {
                    rootTurn = turnNow;
                    bodySize = MathF.Max(sizeNow, 0.01f);
                }
                else ok = false;
            }
            // Where each point is now: on the skin, lying, hanging off one on the skin.
            for (var n = 0; ok && n < s.Count; n++)
            {
                var p = s.P[n];
                normals[n] = p.Normal;
                if (p.State == 2)
                {
                    if (!world.SkinSpot(body, p.Vertex, p.Around, out var skinAt, out var skinNormal, out _))
                    {
                        ok = false;
                        break;
                    }
                    normals[n] = skinNormal;
                    points[n] = skinAt + skinNormal * (RopeModelRadius * p.Width * 0.36f + 0.001f);
                }
                else if (p.State != 4) points[n] = p.At;
            }
            for (var n = 0; ok && n < s.Count; n++)
            {
                var p = s.P[n];
                if (p.State != 4) continue;
                points[n] = points[p.From] + Vector3.Transform(p.At * bodySize, rootTurn);
                normals[n] = Vector3.UnitY;
            }
            // A rope's never longer than it is: what isn't on the skin is pulled along after the skin it's tied to.
            if (ok && body != 0)
            {
                var most = MathF.Max(s.Spacing, 0.01f) * 1.05f;
                for (var pass = 0; pass < 2; pass++)
                    for (var n0 = 0; n0 < s.Count; n0++)
                    {
                        var n = pass == 0 ? n0 : s.Count - 1 - n0;
                        var tied = pass == 0 ? n - 1 : n + 1;
                        if (tied < 0 || tied >= s.Count || s.P[n].State == 2) continue;
                        var gap = points[n] - points[tied];
                        var far = gap.Length();
                        if (far <= most) continue;
                        points[n] = points[tied] + SafeNormal(gap / far + new Vector3(0, -0.6f, 0), -Vector3.UnitY) * most;
                        normals[n] = Vector3.UnitY;
                    }
            }
            if (!ok) continue;
            for (var k = 0; k < RopePoints; k++)
            {
                var last = s.Count - 1;
                var n = Math.Min(k, last);
                var along = SafeNormal(points[Math.Min(n + 1, last)] - points[Math.Max(n - 1, 0)], Vector3.UnitZ);
                canvas.Tube(tube, k, points[n], RopeTurn(along, normals[n]), k <= last ? MathF.Max(s.P[n].Width, 0.0001f) : 0.0001f);
            }
        }
        canvas.End();
    }
}
