using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Dps;

/// <summary>
/// The skin the DPS hands need, from each character's read models (<see cref="BodyRegistry.SkinOf"/>): a hand's own skin
/// points as its fingers are posed right now (so they close until the skin touches, not the bone line), how deep the palm's
/// skin sits off its middle, and the torso's skin with its facings, for an elbow that goes round a body rather than through
/// it (<see cref="ClearPole"/>).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): SkinPoints.cs (HandSkin, HandSkinOn,
/// HandPointNow) and SkinTrack.cs (PalmDepth, BuildTorso, AddTorsoOf, the torso's grid, ClearPole), numbers unchanged. S&amp;G
/// caches the torso by its render frame; here by the pipeline's frame number.</remarks>
public sealed class HandSkin
{
    private const float PalmWithin = 0.035f;
    private const float ShoulderZone = 0.12f, TouchAllowed = 0.01f;
    private const float ArmRadius = 0.04f, ForearmRadius = 0.032f;
    private const float TorsoCube = 0.04f;
    private const int TorsoCubesMost = 1 << 18;

    // Never far from the elbow that was asked for; wide: round someone held, up to a quarter turn.
    private static readonly float[] PoleTries = [0, 10, -10, 20, -20, 30, -30, 45, -45, 60, -60, 75, -75];
    private static readonly float[] WidePoleTries = [0, 15, -15, 30, -30, 45, -45, 60, -60, 75, -75, 90, -90];

    private readonly BodyRegistry registry;
    private readonly List<Vector3> torsoAt = [], torsoNormal = [];
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> posed = [];
    private readonly List<nint> torsoAdded = [];
    private nint torsoOf;
    private long torsoFrame = -1;
    private SkinCloud? torsoFrom;
    private int torsoOwnCount;

    private bool gridOk;
    private int gridCount = -1;
    private Vector3 gridMin, gridMax;
    private float gridCube;
    private int nx, ny, nz;
    private int[] cubeStart = [], cubeFill = [], cubePoints = [], pointCube = [];

    public HandSkin(BodyRegistry registry) => this.registry = registry;

    // ---------------------------------------------------------------- the hand's own skin

    /// How many skin points a hand has; 0 while the models are being read or none of them has a real hand.
    public int Count(nint actor, int side) => registry.SkinOf(actor) is { } cloud ? cloud.Hand[side].Count : 0;

    /// Enough of the hand's skin is known to wrap its fingers by it (S&amp;G's HasHandSkin).
    public bool Has(nint actor, int side) => Count(actor, side) > 20;

    /// The hand's skin points as the hand is posed right now, mid-frame, only those following the bones in
    /// <paramref name="onBones"/>, and the bone each follows most (S&amp;G's HandSkinOn). Model space.
    public void On(Body body, int side, HashSet<int> onBones, List<Vector3> output, List<int> bones)
    {
        output.Clear();
        bones.Clear();
        if (registry.SkinOf(body.Actor) is not { } cloud) return;
        foreach (var hp in cloud.Hand[side])
        {
            var top = body.Index(hp.Top);
            if (!onBones.Contains(top) || !PointNow(body, hp, out var at)) continue;
            output.Add(at);
            bones.Add(top);
        }
    }

    private static bool PointNow(Body body, HandPoint hp, out Vector3 at)
    {
        at = Vector3.Zero;
        var total = 0f;
        for (var k = 0; k < hp.Bones.Length; k++)
        {
            if (!body.Read(hp.Bones[k], out var boneAt, out var turn)) continue;
            at += (boneAt + Vector3.Transform(hp.Locals[k], turn)) * hp.Weights[k];
            total += hp.Weights[k];
        }
        if (total < 1e-4f) return false;
        at /= total;
        return true;
    }

    /// How far the palm's skin sits out from the palm's middle (between the wrist and the middle knuckle) along the palm's
    /// facing, from the hand's mesh at rest: the 80th percentile of the points on the palm's side within 3.5 cm of the middle.
    /// 0 when unknown.
    public float PalmDepth(nint actor, int side)
    {
        if (registry.SkinOf(actor) is not { } cloud) return 0f;
        if (cloud.PalmDepth[side] >= 0) return cloud.PalmDepth[side];
        var s = BodyIk.SideName[side];
        if (!cloud.Rest.TryGetValue($"j_te_{s}", out var wrist) || !cloud.Rest.TryGetValue($"j_naka_a_{s}", out var middle) ||
            !cloud.Rest.TryGetValue($"j_hito_a_{s}", out var index) || !cloud.Rest.TryGetValue($"j_ko_a_{s}", out var little))
            return cloud.PalmDepth[side] = 0f;
        var centre = Vector3.Lerp(wrist.At, middle.At, 0.6f);
        var normal = Bones.SafeNormal(Vector3.Cross(middle.At - wrist.At, index.At - little.At) * (side == 0 ? 1 : -1), Vector3.UnitZ);
        var depths = new List<float>();
        foreach (var hp in cloud.Hand[side])
        {
            if (hp.Top != $"j_te_{s}") continue;
            var off = hp.Rest - centre;
            var out_ = Vector3.Dot(off, normal);
            // The palm's own skin: on its side, close to the middle (not the thumb's ball or the wrist).
            if (out_ <= 0 || (off - normal * out_).Length() > PalmWithin) continue;
            depths.Add(out_);
        }
        if (depths.Count < 5) return cloud.PalmDepth[side] = 0f;
        depths.Sort();
        return cloud.PalmDepth[side] = depths[(int)(depths.Count * 0.8f)];
    }

    // ---------------------------------------------------------------- the torso, for an arm to stay out of

    /// How many torso points are held now (own and added), for the debug panel.
    public int TorsoCount => torsoAt.Count;

    /// The body's own torso skin (and breasts: an arm across the chest goes over them) as posed now, in its model space,
    /// facings out of the body. Made once a frame; a second ask drops what was added for the other hand. False if not known.
    public bool BuildTorso(Body body, long frame)
    {
        torsoAdded.Clear();
        var cloud = registry.SkinOf(body.Actor);
        if (torsoOf == body.Actor && torsoFrame == frame && cloud != null && ReferenceEquals(cloud, torsoFrom))
        {
            if (torsoAt.Count != torsoOwnCount)
            {
                torsoAt.RemoveRange(torsoOwnCount, torsoAt.Count - torsoOwnCount);
                torsoNormal.RemoveRange(torsoOwnCount, torsoNormal.Count - torsoOwnCount);
                gridCount = -1;
            }
            return true;
        }
        torsoOf = 0;
        torsoFrom = null;
        torsoAt.Clear();
        torsoNormal.Clear();
        gridCount = -1;
        if (cloud == null || !SkinPose.Now(body, cloud, posed)) return false;
        var middle = Vector3.Zero;
        foreach (var (at, normal, kind) in posed)
        {
            if (kind is not (ZoneKind.Body or ZoneKind.Breasts) || normal == Vector3.Zero) continue;
            torsoAt.Add(at);
            torsoNormal.Add(normal);
            middle += at;
        }
        if (torsoAt.Count < 30)
        {
            torsoAt.Clear();
            torsoNormal.Clear();
            return false;
        }
        FaceOut(0, middle / torsoAt.Count);
        torsoOf = body.Actor;
        torsoFrame = frame;
        torsoFrom = cloud;
        torsoOwnCount = torsoAt.Count;
        return true;
    }

    /// Someone else's torso added, in <paramref name="mine"/>'s model space, for the arm to go round and not through:
    /// every other point, enough to tell skin from inside at half the cost.
    public void AddTorsoOf(Body other, Body mine)
    {
        if (torsoAdded.Contains(other.Actor) || registry.SkinOf(other.Actor) is not { } cloud || !SkinPose.Now(other, cloud, posed)) return;
        var from = torsoAt.Count;
        var middle = Vector3.Zero;
        var n = 0;
        foreach (var (at, normal, kind) in posed)
        {
            if (kind is not (ZoneKind.Body or ZoneKind.Breasts) || (n++ & 1) == 1 || normal == Vector3.Zero) continue;
            var here = mine.ToModel(other.ToWorld(at));
            torsoAt.Add(here);
            torsoNormal.Add(Bones.SafeNormal(mine.DirToModel(other.DirToWorld(normal)), Vector3.UnitZ));
            middle += here;
        }
        var added = torsoAt.Count - from;
        if (added < 30)
        {
            torsoAt.RemoveRange(from, added);
            torsoNormal.RemoveRange(from, added);
            return;
        }
        FaceOut(from, middle / added);
        torsoAdded.Add(other.Actor);
        gridCount = -1;
    }

    // A model's normals can all point in: turned round when most face the middle.
    private void FaceOut(int from, Vector3 middle)
    {
        var outward = 0;
        for (var i = from; i < torsoAt.Count; i++) outward += Vector3.Dot(torsoNormal[i], torsoAt[i] - middle) >= 0 ? 1 : -1;
        if (outward >= 0) return;
        for (var i = from; i < torsoNormal.Count; i++) torsoNormal[i] = -torsoNormal[i];
    }

    /// How far a point is outside the torsos' skin (negative: inside).
    public float TorsoGap(Vector3 p)
    {
        if (gridCount != torsoAt.Count) BuildGrid();
        var best = gridOk && float.IsFinite(p.X + p.Y + p.Z) ? Nearest(p) : NearestEach(p);
        return best < 0 ? float.MaxValue : Vector3.Dot(p - torsoAt[best], torsoNormal[best]);
    }

    private int NearestEach(Vector3 p)
    {
        var best = -1;
        var bestD = float.MaxValue;
        for (var i = 0; i < torsoAt.Count; i++)
        {
            var d = Vector3.DistanceSquared(p, torsoAt[i]);
            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }
        return best;
    }

    // The torso's points sorted into cubes: the nearest looked for from the point's own cube outward, ring by ring, till
    // no cube further out can hold a nearer one. The same point as checking them all, with a few dozen looked at instead
    // of thousands (asked 100+ times a hand a frame).
    private void BuildGrid()
    {
        gridCount = torsoAt.Count;
        gridOk = false;
        var n = torsoAt.Count;
        if (n == 0) return;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var i = 0; i < n; i++)
        {
            var p = torsoAt[i];
            if (!float.IsFinite(p.X + p.Y + p.Z)) return;
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        var spread = max - min;
        if (!float.IsFinite(spread.X + spread.Y + spread.Z)) return;
        var cube = TorsoCube;
        int cx, cy, cz;
        while (true)
        {
            float fx = spread.X / cube, fy = spread.Y / cube, fz = spread.Z / cube;
            if (fx < TorsoCubesMost && fy < TorsoCubesMost && fz < TorsoCubesMost)
            {
                cx = (int)fx + 1;
                cy = (int)fy + 1;
                cz = (int)fz + 1;
                if ((long)cx * cy * cz <= TorsoCubesMost) break;
            }
            // Someone's torso far off: bigger cubes, not millions of them.
            cube *= 2;
        }
        var cubes = cx * cy * cz;
        if (cubeStart.Length < cubes + 1)
        {
            cubeStart = new int[cubes + 1];
            cubeFill = new int[cubes];
        }
        else Array.Clear(cubeStart, 0, cubes + 1);
        if (pointCube.Length < n)
        {
            pointCube = new int[n];
            cubePoints = new int[n];
        }
        for (var i = 0; i < n; i++)
        {
            var p = torsoAt[i];
            var c = ((int)((p.X - min.X) / cube) * cy + (int)((p.Y - min.Y) / cube)) * cz + (int)((p.Z - min.Z) / cube);
            pointCube[i] = c;
            cubeStart[c + 1]++;
        }
        for (var c = 0; c < cubes; c++)
        {
            cubeStart[c + 1] += cubeStart[c];
            cubeFill[c] = cubeStart[c];
        }
        for (var i = 0; i < n; i++) cubePoints[cubeFill[pointCube[i]]++] = i;
        gridMin = min;
        gridMax = max;
        gridCube = cube;
        (nx, ny, nz) = (cx, cy, cz);
        gridOk = true;
    }

    private int Nearest(Vector3 p)
    {
        var cube = gridCube;
        // Off the grid: from the cube nearest it, as nothing outside is nearer than its own side's cubes.
        int cx = (int)Math.Clamp(MathF.Floor((p.X - gridMin.X) / cube), 0, nx - 1);
        int cy = (int)Math.Clamp(MathF.Floor((p.Y - gridMin.Y) / cube), 0, ny - 1);
        int cz = (int)Math.Clamp(MathF.Floor((p.Z - gridMin.Z) / cube), 0, nz - 1);
        // How far it is past the points' outermost on each side: every point is at least that much further.
        var past = Vector3.Max(Vector3.Max(gridMin - p, p - gridMax), Vector3.Zero);
        var outside = past.LengthSquared() * 0.9999f;
        var best = -1;
        var bestD = float.MaxValue;
        var rings = Math.Max(nx, Math.Max(ny, nz));
        for (var r = 0; r < rings; r++)
        {
            // Every cube from this ring out is at least r - 1 cubes away (a quarter cube spare for rounding).
            if (r >= 2)
            {
                var far = (r - 1.25f) * cube;
                if (bestD < outside + far * far) break;
            }
            int x0 = Math.Max(cx - r, 0), x1 = Math.Min(cx + r, nx - 1);
            int y0 = Math.Max(cy - r, 0), y1 = Math.Min(cy + r, ny - 1);
            int z0 = Math.Max(cz - r, 0), z1 = Math.Min(cz + r, nz - 1);
            for (var x = x0; x <= x1; x++)
                for (var y = y0; y <= y1; y++)
                {
                    var row = (x * ny + y) * nz;
                    if (Math.Abs(x - cx) == r || Math.Abs(y - cy) == r)
                        for (var z = z0; z <= z1; z++) NearestIn(row + z, p, ref best, ref bestD);
                    else
                    {
                        // Inside the ring's sides: only its two ends.
                        if (cz - r >= 0) NearestIn(row + cz - r, p, ref best, ref bestD);
                        if (r > 0 && cz + r < nz) NearestIn(row + cz + r, p, ref best, ref bestD);
                    }
                }
        }
        return best;
    }

    private void NearestIn(int c, Vector3 p, ref int best, ref float bestD)
    {
        for (var k = cubeStart[c]; k < cubeStart[c + 1]; k++)
        {
            var i = cubePoints[k];
            var d = Vector3.DistanceSquared(p, torsoAt[i]);
            if (d < bestD || (d == bestD && best >= 0 && i < best))
            {
                bestD = d;
                best = i;
            }
        }
    }

    /// The elbow direction (round the shoulder-to-wrist line) nearest the wanted one whose upper arm and forearm stay out
    /// of the torsos held now. <paramref name="wide"/>: round someone else too, turned up to a quarter turn from the wanted
    /// elbow at a firmer price, the forearm's last bit at the wrist not counted (it lies on what the hand holds).
    /// <paramref name="clearance"/>: times the arm's thickness (S&amp;G's ArmClearance).
    public Vector3 ClearPole(Vector3 shoulder, Vector3 reached, float upperLength, float foreLength, Vector3 dir, float d, Vector3 wanted, Vector3 last,
                             float clearance, bool wide = false)
    {
        if (torsoAt.Count == 0) return wanted;
        var cos = Math.Clamp((upperLength * upperLength + d * d - foreLength * foreLength) / (2 * upperLength * d), -1, 1);
        var sin = MathF.Sqrt(1 - cos * cos);
        float upperR = ArmRadius * clearance, foreR = ForearmRadius * clearance;

        float Into(Vector3 p, float radius)
        {
            // The shoulder and armpit: the arm always touches the body there.
            if (Vector3.DistanceSquared(p, shoulder) < ShoulderZone * ShoulderZone) return 0;
            // A light touch is fine; only really sinking in counts.
            return MathF.Max(0, radius - TorsoGap(p) - TouchAllowed);
        }

        float Sunk(Vector3 pole)
        {
            var elbow = shoulder + dir * upperLength * cos + pole * upperLength * sin;
            var sunk = 0f;
            for (var k = 1; k <= 4; k++) sunk += Into(Vector3.Lerp(shoulder, elbow, 0.25f + k * 0.1875f), upperR);
            for (var k = 0; k <= (wide ? 4 : 5); k++) sunk += Into(Vector3.Lerp(elbow, reached, k / 6f), foreR);
            return sunk;
        }

        var best = wanted;
        var bestCost = float.MaxValue;
        foreach (var degrees in wide ? WidePoleTries : PoleTries)
        {
            var pole = Vector3.Transform(wanted, Quaternion.CreateFromAxisAngle(dir, degrees * MathF.PI / 180));
            // Clear first, then the nearest to the wanted, sticking with last frame's when two are about as good.
            var stay = last == Vector3.Zero ? 0 : (1 - Vector3.Dot(Bones.SafeNormal(last - dir * Vector3.Dot(last, dir), pole), pole)) * 0.02f;
            var cost = Sunk(pole) * 100 + MathF.Abs(degrees) * (wide ? 0.004f : 0.0005f) + stay;
            if (cost < bestCost)
            {
                bestCost = cost;
                best = pole;
            }
        }
        return best;
    }
}
