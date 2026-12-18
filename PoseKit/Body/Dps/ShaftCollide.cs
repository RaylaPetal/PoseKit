using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Dps;

/// <summary>
/// A shaft in nobody bends off the bodies it meets instead of going through them (S&amp;G's ShaftCollide), not off whoever
/// it's in a DPS with. A body, to a shaft, is its own skin thinned out: one point every few centimetres, each carried every
/// frame by the bones that carry the skin there, as drawn, with a ball tucked under the skin at each; arms, hands, face and
/// hair left out; a shown shaft is a stick joint to joint, as thick as its model was measured. Worked out on the framework
/// thread, so the soft penis sees it a frame old, as S&amp;G's bone update does; each screen works it out by itself.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ShaftCollide.cs. S&amp;G ships it built
/// but switched off for everyone (<c>CollideBuilt = false</c>); here too <see cref="On"/> starts off and only the Debug
/// panel turns it on.</remarks>
public sealed unsafe class ShaftCollide
{
    private const float CollideNear = 4f;
    private const int CollideMost = 10;
    private const float CollideCell = 0.04f, CollideBall = 0.03f;
    private const float CollideCellFine = 0.016f, CollideBallFine = 0.011f;
    private const float CollideFineWithin = 0.23f;

    /// A rounded stick as thick as RA at A and RB at B (model space as drawn), and a body's skin balls (middle, radius).
    public sealed class Shape
    {
        public (Vector3 A, Vector3 B, float RA, float RB)[] Sticks = [];
        public Vector4[] Balls = [];
        public int BallCount;
        public Vector4[] Spare = [];
        public float ShaftR;
    }

    private sealed class Skin
    {
        public int[] Bones = [];
        public (int From, int Count, Vector3 Normal, int Main, float R)[] Points = [];
        public (int Bone, float Weight, Vector3 Local)[] Carried = [];
    }

    // Where a body's skin isn't read yet: each stick from one bone to another, this thick.
    private static readonly (string A, string B, float R)[] Sticks =
    [
        ("j_kosi", "j_sebo_b", 0.09f), ("j_sebo_b", "j_kubi", 0.1f),
        ("j_asi_a_l", "j_asi_b_l", 0.065f), ("j_asi_a_r", "j_asi_b_r", 0.065f),
        ("j_asi_b_l", "j_asi_d_l", 0.045f), ("j_asi_b_r", "j_asi_d_r", 0.045f),
    ];

    private readonly BodyRegistry registry;
    private readonly DpsState dps;
    private readonly Dictionary<nint, Shape> shapes = [];
    private readonly Dictionary<SkinCloud, Skin> skins = [];
    private nint[] bodies = [];
    private bool measuredNow;
    private Vector3[] at = [], grow = [];
    private Quaternion[] turn = [], spin = [];
    private bool[] ok = [];

    public ShaftCollide(BodyRegistry registry, DpsState dps)
    {
        this.registry = registry;
        this.dps = dps;
    }

    /// Off unless the Debug panel turns it on (S&amp;G: off for everyone, whatever's set).
    public bool On { get; set; }

    /// Debug: every body's shape drawn over the game.
    public bool Shown { get; set; }

    /// Every framework tick: the characters near this player and each one's shape as drawn now.
    public void Tick()
    {
        if (!On || Plugin.ObjectTable.LocalPlayer is not { } self)
        {
            if (bodies.Length > 0) bodies = [];
            shapes.Clear();
            return;
        }
        var near = new List<(nint Who, float Far, Vector3 At)>();
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IPlayerCharacter || obj.Address == 0 || BodyRegistry.DrawnLalafell(obj.Address)) continue;
            var far = Vector3.Distance(obj.Position, self.Position);
            if (far <= CollideNear) near.Add((obj.Address, far, obj.Position));
        }
        near.Sort((a, b) => a.Far.CompareTo(b.Far));
        if (near.Count > CollideMost) near.RemoveRange(CollideMost, near.Count - CollideMost);
        var list = new nint[near.Count];
        for (var i = 0; i < list.Length; i++) list[i] = near[i].Who;
        bodies = list;
        // Nobody near but this player: nothing to bump into, nothing looked at.
        if (list.Length < 2 && !Shown)
        {
            shapes.Clear();
            return;
        }
        measuredNow = false;
        // A body's skin is only worked out while someone else's shown shaft is near it (or the Debug view is up).
        var shafted = new bool[near.Count];
        for (var i = 0; i < near.Count; i++) shafted[i] = registry.PenisShown(near[i].Who) == true;
        for (var i = 0; i < near.Count; i++)
        {
            var wanted = Shown;
            for (var o = 0; o < near.Count && !wanted; o++) wanted = o != i && shafted[o] && Vector3.Distance(near[o].At, near[i].At) < 2.4f;
            try
            {
                ShapeOf(near[i].Who, wanted);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[collide] {ex.Message}");
            }
        }
        if (shapes.Count > list.Length)
            foreach (var key in new List<nint>(shapes.Keys))
                if (Array.IndexOf(list, key) < 0) shapes.Remove(key);
    }

    private static bool Current(Body body, string name, out Vector3 at, out Quaternion turn, out Vector3 scale)
    {
        at = default;
        turn = Quaternion.Identity;
        scale = Vector3.One;
        var i = body.Index(name);
        if (i < 0 || i >= body.Pose->ModelPose.Length) return false;
        var t = body.Now(i);
        at = Bones.Translation(t);
        turn = Bones.Rotation(t);
        scale = Bones.Scale(t);
        return float.IsFinite(at.X + at.Y + at.Z);
    }

    private static float Mean(Vector3 v) => (MathF.Abs(v.X) + MathF.Abs(v.Y) + MathF.Abs(v.Z)) / 3f;

    /// One body as drawn: its thinned skin carried by its bones as they are now, a ball under each point, and its shaft;
    /// its skin not read yet, a few plain sticks meanwhile.
    private void ShapeOf(nint who, bool wanted)
    {
        var body = Body.ForReading(who);
        if (body == null)
        {
            shapes.Remove(who);
            return;
        }
        shapes.TryGetValue(who, out var before);
        var cloud = registry.SkinOf(who);
        Skin? skin = null;
        if (cloud != null && !skins.TryGetValue(cloud, out skin) && !measuredNow)
        {
            measuredNow = true;
            if (skins.Count > 48) skins.Clear();
            skins[cloud] = skin = Thin(cloud);
        }
        var sticks = new List<(Vector3, Vector3, float, float)>(8);
        var balls = before?.Spare ?? [];
        var count = 0;
        if (!wanted)
        {
            // No shaft near it but its own: nothing would bump into it.
        }
        else if (skin != null && skin.Points.Length > 0 && cloud != null)
        {
            var n = skin.Bones.Length;
            if (at.Length < n)
            {
                at = new Vector3[n];
                turn = new Quaternion[n];
                grow = new Vector3[n];
                spin = new Quaternion[n];
                ok = new bool[n];
            }
            for (var b = 0; b < n; b++)
            {
                var name = cloud.BoneNames[skin.Bones[b]];
                ok[b] = cloud.Rest.TryGetValue(name, out var rest) & Current(body, name, out at[b], out turn[b], out var sc);
                if (!ok[b]) continue;
                grow[b] = new Vector3(sc.X / MathF.Max(rest.Scale.X, 1e-4f), sc.Y / MathF.Max(rest.Scale.Y, 1e-4f), sc.Z / MathF.Max(rest.Scale.Z, 1e-4f));
                spin[b] = Quaternion.Normalize(turn[b] * Quaternion.Inverse(rest.Turn));
            }
            if (balls.Length < skin.Points.Length) balls = new Vector4[skin.Points.Length];
            foreach (var (first, many, normal, main, ball) in skin.Points)
            {
                var sum = Vector3.Zero;
                var total = 0f;
                for (var k = first; k < first + many; k++)
                {
                    var (b, w, local) = skin.Carried[k];
                    if (!ok[b]) continue;
                    sum += (at[b] + Vector3.Transform(local * grow[b], turn[b])) * w;
                    total += w;
                }
                if (total < 0.3f || !ok[main]) continue;
                sum /= total;
                var facing = Vector3.Transform(normal, spin[main]);
                var r = ball * Math.Clamp(Mean(grow[main]), 0.5f, 2f);
                var middle = sum - Vector3.Normalize(facing) * r;
                if (float.IsFinite(middle.X + middle.Y + middle.Z)) balls[count++] = new Vector4(middle, r);
            }
        }
        else
        {
            foreach (var (a, b, usual) in Sticks)
                if (Current(body, a, out var pa, out _, out _) && Current(body, b, out var pb, out _, out _)) sticks.Add((pa, pb, usual, usual));
            if (Current(body, "j_kao", out var head, out _, out _)) sticks.Add((head + Vector3.UnitY * 0.07f, head + Vector3.UnitY * 0.07f, 0.095f, 0.095f));
        }
        // Its shaft: as thick as its model was measured, grown as its middle's drawn; shown, a stick joint to joint.
        var shaft = 0f;
        var shown = registry.PenisShown(who) == true && registry.PenisModeOf(who) == PenisMode.Erect;
        if (registry.MeasuredRadius(who) is var r0 and > 0.002f && Current(body, BodyZones.ErectBones[2], out _, out _, out var ms))
        {
            var across = (MathF.Abs(ms.X) + MathF.Abs(ms.Y) + MathF.Abs(ms.Z) - MathF.Max(MathF.Abs(ms.X), MathF.Max(MathF.Abs(ms.Y), MathF.Abs(ms.Z)))) / 2f;
            if (float.IsFinite(across)) shaft = r0 * Math.Clamp(across, 0.3f, 5f);
        }
        if (shown)
        {
            var thick = shaft > 0f ? shaft : PenisSoft.ShaftRadius;
            var was = Vector3.Zero;
            var any = false;
            for (var k = 0; k < BodyZones.ErectBones.Length; k++)
            {
                if (!Current(body, BodyZones.ErectBones[k], out var p, out _, out _)) break;
                if (any) sticks.Add((was, p, thick, thick));
                if (k == BodyZones.ErectBones.Length - 1 && any && Vector3.Distance(was, p) > 1e-4f) sticks.Add((p, p + Vector3.Normalize(p - was) * 0.03f, thick, thick * 0.9f));
                was = p;
                any = true;
            }
        }
        shapes[who] = new Shape { Sticks = sticks.ToArray(), Balls = balls, BallCount = count, Spare = before?.Balls ?? [], ShaftR = shaft };
    }

    /// A body's skin thinned out at rest: its points gathered a few centimetres at a time (each side of a thin part its
    /// own), one point per lot with the four bones carrying most of it. Arms, hands, face, hair, ears, tails and its own
    /// shaft and balls left out; nothing above the neck.
    private static Skin Thin(SkinCloud cloud)
    {
        var names = cloud.BoneNames;
        var skip = new bool[names.Count];
        for (var b = 0; b < skip.Length; b++)
        {
            var n = names[b];
            skip[b] = n.Contains("ude") || n.Contains("_te_") || n.Contains("yubi") || n.Contains("sako") || n.Contains("kata") || n.Contains("kami") ||
                      n.Contains("sippo") || n.Contains("mimi") || n.Contains("ochinko") || n.Contains("kougan") || n.StartsWith("j_f_", StringComparison.Ordinal) ||
                      n.Contains("kao") || n.Contains("ago");
        }
        var own = new bool[names.Count];
        for (var b = 0; b < own.Length; b++) own[b] = names[b].Contains("ochinko") || names[b].Contains("kougan") || names[b].Contains("kintama");
        for (var b = 0; b < skip.Length; b++) skip[b] |= own[b] || names[b].StartsWith("j_ex_", StringComparison.Ordinal) || names[b].Contains("_ke_");
        var top = cloud.Rest.TryGetValue("j_kubi", out var neck) ? neck.At.Y + 0.02f : float.MaxValue;
        var fineFrom = cloud.Rest.TryGetValue("j_kosi", out var hips) ? hips.At - Vector3.UnitY * 0.09f : new Vector3(0, -100, 0);
        var cells = new Dictionary<(int, int, int, int), (Vector3 At, Vector3 Normal, int Count, Dictionary<int, float> Bones)>();
        foreach (var v in cloud.Vertices)
        {
            var main = -1;
            var most = 0f;
            var ownShare = 0f;
            for (var k = 0; k < v.Bones.Length; k++)
            {
                if (v.Weights[k] > most)
                {
                    most = v.Weights[k];
                    main = v.Bones[k];
                }
                if (v.Bones[k] >= 0 && v.Bones[k] < own.Length && own[v.Bones[k]]) ownShare += v.Weights[k];
            }
            if (main < 0 || main >= skip.Length || skip[main] || ownShare > 0.08f || v.Rest.Y > top) continue;
            if (v.Kind is ZoneKind.Penis or ZoneKind.Balls or ZoneKind.Ears or ZoneKind.Tail or ZoneKind.Hair) continue;
            var fine = Vector3.Distance(v.Rest, fineFrom) < CollideFineWithin;
            var cell = fine ? CollideCellFine : CollideCell;
            var facing = (v.RestNormal.X < 0 ? 1 : 0) | (v.RestNormal.Y < 0 ? 2 : 0) | (v.RestNormal.Z < 0 ? 4 : 0) | (fine ? 8 : 0);
            var key = ((int)MathF.Floor(v.Rest.X / cell), (int)MathF.Floor(v.Rest.Y / cell), (int)MathF.Floor(v.Rest.Z / cell), facing);
            if (!cells.TryGetValue(key, out var c)) c = (Vector3.Zero, Vector3.Zero, 0, new Dictionary<int, float>());
            for (var k = 0; k < v.Bones.Length; k++) c.Bones[v.Bones[k]] = c.Bones.GetValueOrDefault(v.Bones[k]) + v.Weights[k];
            cells[key] = (c.At + v.Rest, c.Normal + v.RestNormal, c.Count + 1, c.Bones);
        }
        var used = new List<int>();
        var points = new List<(int, int, Vector3, int, float)>();
        var carried = new List<(int, float, Vector3)>();
        foreach (var (cellKey, c) in cells)
        {
            if (c.Normal.LengthSquared() < 1e-6f) continue;
            var mid = c.At / c.Count;
            var most4 = new List<KeyValuePair<int, float>>(c.Bones);
            most4.Sort((x, y) => y.Value.CompareTo(x.Value));
            if (most4.Count > 4) most4.RemoveRange(4, most4.Count - 4);
            var sum = 0f;
            foreach (var t in most4) sum += t.Value;
            if (sum <= 0f) continue;
            var first = carried.Count;
            var mainAt = -1;
            foreach (var t in most4)
            {
                if (!cloud.Rest.TryGetValue(names[t.Key], out var rest)) continue;
                var slot = used.IndexOf(t.Key);
                if (slot < 0)
                {
                    slot = used.Count;
                    used.Add(t.Key);
                }
                if (mainAt < 0) mainAt = slot;
                carried.Add((slot, t.Value / sum, Vector3.Transform(mid - rest.At, Quaternion.Inverse(rest.Turn))));
            }
            if (carried.Count > first) points.Add((first, carried.Count - first, Vector3.Normalize(c.Normal), mainAt, (cellKey.Item4 & 8) != 0 ? CollideBallFine : CollideBall));
        }
        Plugin.Log.Debug($"[collide] a body's skin thinned out: {cloud.Vertices.Count} points to {points.Count}, on {used.Count} bones");
        return new Skin { Bones = used.ToArray(), Points = points.ToArray(), Carried = carried.ToArray() };
    }

    /// Whether anyone's near enough to this one's shaft to bump into (not itself, not who it's with).
    public bool AnyNear(nint actor, Vector3 rootAt)
    {
        if (!On) return false;
        foreach (var other in bodies)
            if (other != actor && other != 0 && !With(actor, other) && BodyRoot(other, out var theirs, out _, out _) && Vector3.Distance(rootAt, theirs) < 2.2f) return true;
        return false;
    }

    /// The two are at it together (a DPS, a stroke): neither's shaft is kept off the other.
    public bool With(nint actor, nint other)
    {
        foreach (var l in dps.Links)
            if ((l.Giver == actor && l.Receiver == other) || (l.Giver == other && l.Receiver == actor)) return true;
        return false;
    }

    /// This one's own shaft, half across, as its model measures (0: not known).
    public float ShaftRadiusOf(nint actor) => shapes.TryGetValue(actor, out var mine) ? mine.ShaftR : 0f;

    private static bool BodyRoot(nint actor, out Vector3 at, out Quaternion turn, out Vector3 scale) => Reactions.BodyReactions.Root(actor, out at, out turn, out scale);

    private readonly Vector3[] chainTheirs = new Vector3[6];

    /// The soft swing: what of the others is right by this shaft as it lay last (its joints, its own model space), added
    /// to what it keeps out of.
    public void Obstacles(nint actor, Vector3 rootAt, Quaternion toModel, float size, Vector3[] chain, List<(Vector3 A, Vector3 B, float R, float R2)> into)
    {
        if (!On) return;
        var toWorld = Quaternion.Inverse(toModel);
        var baseWorld = rootAt + Vector3.Transform(chain[0] * size, toWorld);
        const float by = 0.04f;
        foreach (var other in bodies)
        {
            if (other == actor || other == 0 || !shapes.TryGetValue(other, out var shape) || !DpsState.Alive(other) || With(actor, other)) continue;
            if (!BodyRoot(other, out var theirAt, out var theirTurn, out var theirScale)) continue;
            if (Vector3.Distance(theirAt, baseWorld) > 2.6f) continue;
            var theirSize = MathF.Max(theirScale.Y, 0.01f);
            var growBy = theirSize / size;
            var undo = Quaternion.Inverse(theirTurn);
            for (var k = 0; k < 6; k++) chainTheirs[k] = Vector3.Transform(rootAt + Vector3.Transform(chain[k] * size, toWorld) - theirAt, undo) / theirSize;
            var length = 0f;
            for (var k = 0; k < 5; k++) length += Vector3.Distance(chainTheirs[k], chainTheirs[k + 1]);
            var near = length * 1.1f + by / theirSize;
            var from = chainTheirs[0];
            var balls = shape.Balls;
            var count = Math.Min(shape.BallCount, balls.Length);
            for (var i = 0; i < count && into.Count < 512; i++)
            {
                var ball = balls[i];
                var p = new Vector3(ball.X, ball.Y, ball.Z);
                var reach = near + ball.W;
                if (Vector3.DistanceSquared(p, from) > reach * reach) continue;
                var mine = Vector3.Transform(theirAt + Vector3.Transform(p * theirScale, theirTurn) - rootAt, toModel) / size;
                into.Add((mine, mine, ball.W * growBy, ball.W * growBy));
            }
            foreach (var (a, b, ra, rb) in shape.Sticks)
            {
                var ab = b - a;
                var t = ab.LengthSquared() < 1e-10f ? 0f : Math.Clamp(Vector3.Dot(from - a, ab) / ab.LengthSquared(), 0f, 1f);
                var reach = near + MathF.Max(ra, rb);
                if (Vector3.DistanceSquared(from, a + ab * t) > reach * reach) continue;
                var ma = Vector3.Transform(theirAt + Vector3.Transform(a * theirScale, theirTurn) - rootAt, toModel) / size;
                var mb = Vector3.Transform(theirAt + Vector3.Transform(b * theirScale, theirTurn) - rootAt, toModel) / size;
                if (into.Count < 560) into.Add((ma, mb, ra * growBy, rb * growBy));
            }
        }
    }

    /// Debug: every body's shape where the shafts take it to be, each stick's line and rings as thick as it is, each skin
    /// ball a faint ring, the measured shaft in words. From DrawInterface, so a cleared screen hides it.
    public void Draw()
    {
        if (!On || !Shown) return;
        var draw = ImGui.GetBackgroundDrawList();
        var n = 0;
        foreach (var (who, shape) in shapes)
        {
            if (!DpsState.Alive(who) || !BodyRoot(who, out var rootAt, out var rootTurn, out var rootScale)) continue;
            var colour = (n++ % 3) switch { 0 => 0xFF40E0FFu, 1 => 0xFFFF9040u, _ => 0xFF60FF60u };
            Vector3 World(Vector3 model) => rootAt + Vector3.Transform(model * rootScale, rootTurn);
            var size = MathF.Max(rootScale.Y, 0.01f);
            for (var i = 0; i < Math.Min(shape.BallCount, shape.Balls.Length); i++)
            {
                var ball = shape.Balls[i];
                var p = World(new Vector3(ball.X, ball.Y, ball.Z));
                if (!Plugin.GameGui.WorldToScreen(p, out var centre) || !Plugin.GameGui.WorldToScreen(p + Vector3.UnitY * (ball.W * size), out var edge)) continue;
                var pixels = Vector2.Distance(centre, edge);
                if (pixels is > 1f and < 2000f) draw.AddCircle(centre, pixels, colour & 0x80FFFFFFu, 14, 1f);
            }
            foreach (var (a, b, ra, rb) in shape.Sticks)
            {
                Vector3 wa = World(a), wb = World(b);
                if (Plugin.GameGui.WorldToScreen(wa, out var sa) && Plugin.GameGui.WorldToScreen(wb, out var sb)) draw.AddLine(sa, sb, colour, 1.5f);
                var rings = a == b ? 1 : 3;
                for (var i = 0; i < rings; i++)
                {
                    var t = rings == 1 ? 0f : i / (rings - 1f);
                    var p = Vector3.Lerp(wa, wb, t);
                    var r = (ra + (rb - ra) * t) * size;
                    if (!Plugin.GameGui.WorldToScreen(p, out var centre) || !Plugin.GameGui.WorldToScreen(p + Vector3.UnitY * r, out var edge)) continue;
                    var pixels = Vector2.Distance(centre, edge);
                    if (pixels is > 1f and < 2000f) draw.AddCircle(centre, pixels, colour, 28, 1.2f);
                }
            }
            if (shape.ShaftR > 0f && Plugin.GameGui.WorldToScreen(rootAt + Vector3.UnitY * (1.9f * size), out var label))
                draw.AddText(label, colour, FormattableString.Invariant($"shaft {shape.ShaftR * size * 200:0.0} cm"));
        }
    }
}
