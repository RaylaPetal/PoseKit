using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace PoseKit.Body.Hair;

// Adapted from Slappy & Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): the second half of its HairFall.cs, nearly as it
// is, formatting included. The .phyb layout is as VFXEditor has it (MIT).

/// <summary>A bone physics file (.phyb): the shapes hair lies on, and its strands. (Layout as VFXEditor has it, MIT.)</summary>
internal sealed class HairFile {
    internal enum ShapeKind { Capsule, Ellipsoid, Plane, Plane3, Sphere }
    internal sealed record Shape(ShapeKind Kind, string Name, string[] Bones, float[] F);
    internal readonly record struct Node(string Bone, float Radius, float Attract, float Gravity, float Cone, Vector3 Axis, Vector3 Hinge, uint Mask);
    internal sealed record Chain(float Friction, float Slow, float Push, Vector3 Tip, uint Kind, List<(string Name, uint Side)> Refs, Node[] Nodes);
    internal readonly record struct Attract(string Bone, Vector3 Offset, int Chain, int Node, float Share);
    internal readonly record struct Spring(int Chain1, int Chain2, int Node1, int Node2, float Stretch, float Squash);
    internal sealed record Sim(int Loops, int Bumps, bool On, bool Floor, Vector3 Gravity, List<(string Name, uint Side)> Refs, List<Chain> Chains, List<Attract> Attracts, List<Spring> Springs);

    public readonly List<Shape> Shapes = new();
    public readonly List<Sim> Sims = new();

    private static readonly (int Names, int Floats)[] ShapeSizes = { (3, 7), (2, 13), (2, 7), (4, 10), (2, 4) };   // (by ShapeKind)

    /// <summary>Read (broken: throws - reading past the end is caught by the array).</summary>
    public static HairFile Read(byte[] data) {
        var file = new HairFile();
        float F(int at) => BitConverter.ToSingle(data, at);
        int I(int at) => BitConverter.ToInt32(data, at);
        short S(int at) => BitConverter.ToInt16(data, at);
        Vector3 V(int at) => new(F(at), F(at + 4), F(at + 8));
        string Name(int at) {
            var end = Array.IndexOf(data, (byte)0, at, 32);
            return Encoding.ASCII.GetString(data, at, end < 0 ? 32 : end - at);
        }
        List<(string, uint)> Refs(int at, int count) {
            var refs = new List<(string, uint)>(count);
            for(var i = 0; i < count; i++) refs.Add((Name(at + 36 * i), (uint)I(at + 36 * i + 32)));
            return refs;
        }
        if(data.Length < 16 || I(0) == 0) return file;
        int has = I(4), shapesAt = I(8), simsAt = I(12);
        if((has & 1) != 0 && simsAt > shapesAt) {
            var at = shapesAt + 8;
            for(var kind = 0; kind < ShapeSizes.Length; kind++)
                for(var n = 0; n < data[shapesAt + kind]; n++) {
                    var (names, floats) = ShapeSizes[kind];
                    var bones = new string[names - 1];
                    for(var i = 1; i < names; i++) bones[i - 1] = Name(at + 32 * i);
                    var f = new float[floats];
                    for(var i = 0; i < floats; i++) f[i] = F(at + 32 * names + 4 * i);
                    file.Shapes.Add(new Shape((ShapeKind)kind, Name(at), bones, f));
                    at += 32 * names + 4 * floats;
                }
        }
        if((has & 2) == 0 || simsAt + 4 > data.Length) return file;
        var start = simsAt + 4;
        for(var i = 0; i < I(simsAt); i++) {
            var head = start + 72 * i;
            var flags = data[head + 36];
            int Where(int n) => start + I(head + 40 + 4 * n);
            var sim = new Sim(S(head + 32), (flags & 2) != 0 ? S(head + 34) : 0, (flags & 1) != 0, (flags & 8) != 0, V(head + 8) / 9.8f, Refs(Where(0), data[head]), new(), new(), new());
            for(var c = 0; c < data[head + 2]; c++) {
                var at = Where(2) + 48 * c;
                var nodes = new Node[S(at + 2)];
                for(var k = 0; k < nodes.Length; k++) {
                    var n = start + I(at + 44) + 84 * k;
                    nodes[k] = new Node(Name(n), F(n + 32), F(n + 36), F(n + 44), F(n + 48), V(n + 52), V(n + 64), (uint)I(n + 76));
                }
                sim.Chains.Add(new Chain(F(at + 12), F(at + 16), F(at + 20), V(at + 24), (uint)I(at + 36), Refs(start + I(at + 40), S(at)), nodes));
            }
            for(var a = 0; a < data[head + 4]; a++) {
                var at = Where(4) + 52 * a;
                sim.Attracts.Add(new Attract(Name(at), V(at + 32), S(at + 44), S(at + 46), F(at + 48)));
            }
            for(var a = 0; a < data[head + 6]; a++) {
                var at = Where(6) + 16 * a;
                sim.Springs.Add(new Spring(S(at), S(at + 2), S(at + 4), S(at + 6), F(at + 8), F(at + 12)));
            }
            file.Sims.Add(sim);
        }
        return file;
    }
}

/// <summary>A character's strands of hair, hung still by the game's own steps: 60 a second - gravity, springs, pulls and
/// lengths, what it lies on, then each bone's swing limit. No wind and no swing: one pose, one answer.</summary>
internal sealed class HairStrands {
    private const float Fall = 9.8f / 3600f;   // (m a step, 60 a second)
    private const float Calm = 0.8f;           // (the speed kept a step: how fast it comes to rest, not where)
    private const int MostSteps = 160, MoreSteps = 40;   // (from scratch; on from last frame - what's left goes on in the next)

    private readonly struct Axes {
        public readonly Vector3 X, Y, Z;
        public Axes(Vector3 x, Vector3 y, Vector3 z) { X = x; Y = y; Z = z; }
        public Axes(Quaternion q) { X = Vector3.Transform(Vector3.UnitX, q); Y = Vector3.Transform(Vector3.UnitY, q); Z = Vector3.Transform(Vector3.UnitZ, q); }
        public Vector3 World(Vector3 v) => X * v.X + Y * v.Y + Z * v.Z;
        public Quaternion Turn => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(X.X, X.Y, X.Z, 0, Y.X, Y.Y, Y.Z, 0, Z.X, Z.Y, Z.Z, 0, 0, 0, 0, 1)));
        /// <summary>After the shortest turn that brings X onto this way.</summary>
        public Axes Carry(Vector3 to) {
            var axis = Vector3.Cross(X, to);
            float size = axis.Length(), cos = Vector3.Dot(X, to);
            if(size < 1e-7f) return cos > 0 ? new Axes(to, Y, Z) : new Axes(to, -Y, Z);
            axis /= size;
            var z = Z * cos + Vector3.Cross(axis, Z) * size + axis * (Vector3.Dot(axis, Z) * (1f - cos));
            var y = Unit(Vector3.Cross(z, to));
            return new Axes(to, y, Vector3.Cross(to, y));
        }
    }

    // a bone it needs: read off the pose (From < 0), or worked out from the one before it - what hangs on a strand
    private struct Node { public int Id, From, Read, Strand; public Vector3 At; public Quaternion Turn; }

    private sealed class Chain {
        public int[] Nodes = Array.Empty<int>();    // (its bones, by Node)
        public int Parent;                          // (what it hangs from, by Node)
        public Quaternion[] Own = Array.Empty<Quaternion>();   // (each bone's turn within its piece of the strand, at rest)
        public Vector3[] Rest = Array.Empty<Vector3>();
        public Vector3 Tip;
        public float[] Long = Array.Empty<float>(), Gravity = Array.Empty<float>(), Attract = Array.Empty<float>(), Radius = Array.Empty<float>();
        public (bool Cone, Vector3 Axis, float Cos, float Sin, bool Hinged, Vector3 Hinge)[] Limits = Array.Empty<(bool, Vector3, float, float, bool, Vector3)>();
        public (int Shape, uint Side)[][] Hits = Array.Empty<(int, uint)[]>();
        public uint Kind;
        public float Push, Grip, Slow;
        // (being worked out)
        public Vector3[] Still = Array.Empty<Vector3>(), P = Array.Empty<Vector3>(), Move = Array.Empty<Vector3>(), Old = Array.Empty<Vector3>(), Extra = Array.Empty<Vector3>();
        public Axes Head, First;
        public Axes[] Frames = Array.Empty<Axes>();
    }
    private sealed class Sim {
        public int Loops, Bumps;
        public bool Floor;
        public float Pull;
        public List<Chain> Chains = new();
        public List<(int Bone, Vector3 Offset, int Chain, int Node, float Share)> Attracts = new();
        public List<(int Chain1, int Chain2, int Node1, int Node2, float Stretch, float Squash, float Size)> Springs = new();
        public Vector3[] Aims = Array.Empty<Vector3>();
    }
    private sealed class Solid { public HairFile.ShapeKind Kind; public int[] Bones = Array.Empty<int>(); public float[] F = Array.Empty<float>(); public Vector3 A, B; public float Size; }

    /// <summary>Where the strands hung last, against what they hang from: the next settling goes on from there.</summary>
    internal sealed class Hang { public bool Fresh = true; public Vector3[][] At = Array.Empty<Vector3[]>(); public Vector3[] Down = Array.Empty<Vector3>(); }

    private Node[] nodes = Array.Empty<Node>();
    private readonly List<Sim> sims = new();
    private readonly List<Solid> solids = new();
    private readonly List<Chain> chains = new();   // (all of them)
    private Vector3[] stillAt = Array.Empty<Vector3>();
    private Quaternion[] stillTurn = Array.Empty<Quaternion>(), hungTurn = Array.Empty<Quaternion>();

    /// <summary>The bones a pose has to give, the strands' own (parents first within a strand), and where each of those
    /// comes from: the file's slot, which of its simulators, and how many it has.</summary>
    public int[] Reads = Array.Empty<int>(), Bones = Array.Empty<int>();
    public (int Slot, int Sim, int Of)[] Sources = Array.Empty<(int, int, int)>();
    /// <summary>Which of the reads strands hang from.</summary>
    public int[] Roots = Array.Empty<int>();
    /// <summary>The steps the last settling took.</summary>
    public int Took;

    private static Vector3 Unit(Vector3 v) { var size = v.Length(); return size > 1e-12f ? v / size : Vector3.Zero; }
    internal static float Degrees(Vector3 a, Vector3 b) => MathF.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b)) * 180f / MathF.PI;

    /// <summary>The strands of these files (by slot) whose first bone's wanted. Null: none. Bones by the caller's numbers
    /// (find: -1 none; parent: -1 none; rest: against its own skeleton).</summary>
    public static HairStrands? Build(IReadOnlyList<HairFile?> files, Func<string, int> find, Func<int, int> parent, Func<int, (Vector3 At, Quaternion Turn)> rest, Func<string, bool> wanted) {
        var made = new HairStrands();
        // (a name means the first shape loaded under it, in any file)
        var shapes = new Dictionary<string, HairFile.Shape>(StringComparer.Ordinal);
        foreach(var file in files)
            if(file != null) foreach(var shape in file.Shapes)
                if(shape.Kind is HairFile.ShapeKind.Capsule or HairFile.ShapeKind.Sphere or HairFile.ShapeKind.Plane && Array.TrueForAll(shape.Bones, b => find(b) >= 0)) shapes.TryAdd(shape.Name, shape);
        var slots = new Dictionary<string, int>(StringComparer.Ordinal);
        int Slot(string name) {
            if(slots.TryGetValue(name, out var slot)) return slot;
            if(!shapes.TryGetValue(name, out var shape)) return -1;
            made.solids.Add(new Solid { Kind = shape.Kind, Bones = Array.ConvertAll(shape.Bones, b => find(b)), F = shape.F });
            return slots[name] = made.solids.Count - 1;
        }
        var bones = new List<int>();
        var sources = new List<(int, int, int)>();
        for(var f = 0; f < files.Count; f++) {
            if(files[f] is not { } file) continue;
            for(var s = 0; s < file.Sims.Count; s++) {
                var from = file.Sims[s];
                var sim = new Sim { Loops = from.Loops, Bumps = from.Bumps, Floor = from.Floor, Pull = from.Gravity.Length() * (from.Gravity.Y <= 0 ? 1f : -1f) };
                var count = 0;                               // (the file's numbers count the chains whose bones are there)
                var kept = new Dictionary<int, int>();
                foreach(var c in from.Chains) {
                    if(MakeChain(from, c, find, parent, rest, out var ids) is not { } chain) continue;
                    var number = count++;
                    if(!from.On || !wanted(c.Nodes[0].Bone) || ids.Exists(bones.Contains)) continue;
                    var refs = new List<(string Name, uint Side)>(from.Refs);
                    refs.AddRange(c.Refs);
                    chain.Hits = new (int, uint)[chain.Rest.Length][];
                    for(var k = 0; k < chain.Hits.Length; k++) {
                        var mask = c.Nodes[k < ids.Count ? k : ^1].Mask;
                        var hits = new List<(int, uint)>();
                        for(var r = 0; r < Math.Min(refs.Count, 32); r++) if((mask >> r & 1) != 0 && Slot(refs[r].Name) is >= 0 and var slot) hits.Add((slot, refs[r].Side));
                        chain.Hits[k] = hits.ToArray();
                    }
                    kept[number] = sim.Chains.Count;
                    sim.Chains.Add(chain);
                    chain.Nodes = ids.ToArray();             // (bones for now - by Node below)
                    foreach(var id in ids) { bones.Add(id); sources.Add((f, s, file.Sims.Count)); }
                }
                if(sim.Chains.Count == 0) continue;
                foreach(var a in from.Attracts)
                    if(kept.TryGetValue(a.Chain, out var chain) && a.Node > 0 && a.Node < sim.Chains[chain].Rest.Length && find(a.Bone) is >= 0 and var bone)
                        sim.Attracts.Add((bone, a.Offset, chain, a.Node, Math.Clamp(a.Share, 0f, 1f)));
                foreach(var p in from.Springs)
                    if(kept.TryGetValue(p.Chain1, out var c1) && kept.TryGetValue(p.Chain2, out var c2) && p.Node1 >= 0 && p.Node1 < sim.Chains[c1].Rest.Length && p.Node2 >= 0 && p.Node2 < sim.Chains[c2].Rest.Length)
                        sim.Springs.Add((c1, c2, p.Node1, p.Node2, p.Stretch, p.Squash, Vector3.Distance(sim.Chains[c1].Rest[p.Node1], sim.Chains[c2].Rest[p.Node2])));
                sim.Aims = new Vector3[sim.Attracts.Count];
                made.sims.Add(sim);
                made.chains.AddRange(sim.Chains);
            }
        }
        if(bones.Count == 0) return null;
        made.Bones = bones.ToArray();
        made.Sources = sources.ToArray();

        // every bone it needs, those that hang on a strand worked out from the strand's own - never read back off the pose
        var nodes = new List<Node>();
        var known = new Dictionary<int, int>();
        var reads = new List<int>();
        int Need(int id) {
            if(known.TryGetValue(id, out var at)) return at;
            var onStrand = false;
            for(var b = id; b >= 0; b = parent(b)) if(bones.Contains(b)) { onStrand = true; break; }
            var node = new Node { Id = id, From = -1, Read = -1, Strand = bones.IndexOf(id), Turn = Quaternion.Identity };
            if(onStrand) {
                var up = parent(id);
                node.From = Need(up);
                var (upAt, upTurn) = rest(up);
                var (ownAt, ownTurn) = rest(id);
                var undo = Quaternion.Inverse(upTurn);
                node.At = Vector3.Transform(ownAt - upAt, undo);
                node.Turn = Quaternion.Normalize(undo * ownTurn);
            } else {
                node.Read = reads.Count;
                reads.Add(id);
            }
            nodes.Add(node);
            return known[id] = nodes.Count - 1;
        }
        var roots = new List<int>();
        foreach(var chain in made.chains) {
            chain.Nodes = Array.ConvertAll(chain.Nodes, Need);
            chain.Parent = nodes[chain.Nodes[0]].From;
            if(nodes[chain.Parent].Read is >= 0 and var read && !roots.Contains(read)) roots.Add(read);
        }
        foreach(var solid in made.solids) solid.Bones = Array.ConvertAll(solid.Bones, Need);
        foreach(var sim in made.sims)
            for(var i = 0; i < sim.Attracts.Count; i++) sim.Attracts[i] = sim.Attracts[i] with { Bone = Need(sim.Attracts[i].Bone) };
        made.nodes = nodes.ToArray();
        made.Reads = reads.ToArray();
        made.Roots = roots.ToArray();
        made.stillAt = new Vector3[nodes.Count];
        made.stillTurn = new Quaternion[nodes.Count];
        made.hungTurn = new Quaternion[nodes.Count];
        return made;
    }

    /// <summary>A chain of the file on this skeleton: it ends at the first bone that isn't there; none at all: null.</summary>
    private static Chain? MakeChain(HairFile.Sim sim, HairFile.Chain c, Func<string, int> find, Func<int, int> parent, Func<int, (Vector3 At, Quaternion Turn)> rest, out List<int> ids) {
        ids = new List<int>();
        for(var k = 0; k < c.Nodes.Length - 1; k++) {
            var id = find(c.Nodes[k].Bone);
            if(id < 0) break;
            ids.Add(id);
        }
        if(ids.Count == 0 || parent(ids[0]) < 0) return null;
        var count = ids.Count + 1;
        float size = c.Tip.Length();
        var tip = size < 1e-9f ? Vector3.UnitX * 1e-4f : c.Tip;
        var chain = new Chain {
            Rest = new Vector3[count], Own = new Quaternion[ids.Count], Long = new float[ids.Count], Limits = new (bool, Vector3, float, float, bool, Vector3)[ids.Count],
            Gravity = new float[count], Attract = new float[count], Radius = new float[count],
            Still = new Vector3[count], P = new Vector3[count], Move = new Vector3[count], Old = new Vector3[count], Extra = new Vector3[count], Frames = new Axes[ids.Count],
            Tip = tip, Kind = c.Kind, Push = c.Push, Grip = 1f - c.Friction, Slow = 1f - c.Slow,
        };
        for(var k = 0; k < ids.Count; k++) chain.Rest[k] = rest(ids[k]).At;
        chain.Rest[^1] = chain.Rest[^2] + Vector3.Transform(tip, rest(ids[^1]).Turn);
        var frame = new Axes(rest(ids[0]).Turn);
        for(var k = 0; k < ids.Count; k++) {
            frame = frame.Carry(Unit(chain.Rest[k + 1] - chain.Rest[k]));
            chain.Own[k] = Quaternion.Normalize(Quaternion.Inverse(frame.Turn) * rest(ids[k]).Turn);
            chain.Long[k] = Vector3.Distance(chain.Rest[k], chain.Rest[k + 1]);
            var node = c.Nodes[k];
            // (a direction this short is none at all to the game)
            var cone = node.Axis.LengthSquared() > 1.1920929e-7f && node.Cone < MathF.PI;
            var hinge = node.Hinge.LengthSquared() > 1.1920929e-7f;
            chain.Limits[k] = (cone, cone ? Unit(node.Axis) : default, MathF.Cos(node.Cone), MathF.Sin(node.Cone), hinge, hinge ? Unit(node.Hinge) : default);
        }
        for(var k = 0; k < count; k++) {
            var node = c.Nodes[k < ids.Count ? k : ^1];
            chain.Gravity[k] = node.Gravity;
            chain.Attract[k] = Math.Clamp(node.Attract, 0f, 1f);
            chain.Radius[k] = node.Radius;
        }
        return chain;
    }

    /// <summary>Each strand bone's turn against its parent, every strand hanging still. <paramref name="pose"/>: the Reads as
    /// they are; <paramref name="down"/>: the world's down as the pose has it. (The array's a new one each time.)</summary>
    public Quaternion[] Settle((Vector3 At, Quaternion Turn)[] pose, Vector3 down, Hang hang) {
        for(var i = 0; i < nodes.Length; i++) {
            ref var n = ref nodes[i];
            if(n.From < 0) { stillAt[i] = pose[n.Read].At; stillTurn[i] = pose[n.Read].Turn; }
            else {
                stillAt[i] = stillAt[n.From] + Vector3.Transform(n.At, stillTurn[n.From]);
                stillTurn[i] = Quaternion.Normalize(stillTurn[n.From] * n.Turn);
            }
            hungTurn[i] = stillTurn[i];
        }
        foreach(var solid in solids) {
            var f = solid.F;
            int a = solid.Bones[0];
            solid.A = stillAt[a] + Vector3.Transform(new Vector3(f[0], f[1], f[2]), stillTurn[a]);
            var second = new Vector3(f[3], f.Length > 4 ? f[4] : 0f, f.Length > 5 ? f[5] : 0f);
            if(solid.Kind == HairFile.ShapeKind.Sphere) { solid.B = solid.A; solid.Size = f[3]; }
            else if(solid.Kind == HairFile.ShapeKind.Capsule) { var b = solid.Bones[1]; solid.B = stillAt[b] + Vector3.Transform(second, stillTurn[b]); solid.Size = f[6]; }
            else { solid.B = Unit(Vector3.Transform(second, stillTurn[a])); solid.Size = f[6]; }
        }
        if(hang.At.Length != chains.Count) { hang.At = chains.ConvertAll(c => new Vector3[c.P.Length]).ToArray(); hang.Fresh = true; }
        for(var i = 0; i < chains.Count; i++) {
            var c = chains[i];
            for(var k = 0; k < c.Nodes.Length; k++) c.Still[k] = stillAt[c.Nodes[k]];
            c.Still[^1] = c.Still[^2] + Vector3.Transform(c.Tip, stillTurn[c.Nodes[^1]]);
            c.Head = new Axes(stillTurn[c.Parent]);
            c.First = new Axes(Quaternion.Normalize(stillTurn[c.Nodes[0]] * Quaternion.Inverse(c.Own[0])));
            // (on from where it hung last, against the head - the first time from the hair's own shape)
            for(var k = 0; k < c.P.Length; k++) c.P[k] = hang.Fresh ? c.Still[k] : stillAt[c.Parent] + Vector3.Transform(hang.At[i][k], stillTurn[c.Parent]);
            Array.Clear(c.Move);
        }
        Took = 0;
        foreach(var sim in sims) {
            for(var a = 0; a < sim.Aims.Length; a++) { var bone = sim.Attracts[a].Bone; sim.Aims[a] = stillAt[bone] + Vector3.Transform(sim.Attracts[a].Offset, stillTurn[bone]); }
            var fall = down * (Fall * sim.Pull);
            for(var step = 0; step < (hang.Fresh ? MostSteps : MoreSteps); step++) {
                var most = Step(sim, fall);
                Took = Math.Max(Took, step + 1);
                if(step > 8 && most < 5e-6f) break;
            }
        }
        for(var i = 0; i < chains.Count; i++) {
            var c = chains[i];
            for(var k = 0; k < c.Nodes.Length; k++) hungTurn[c.Nodes[k]] = Quaternion.Normalize(c.Frames[k].Turn * c.Own[k]);
            var undo = Quaternion.Inverse(stillTurn[c.Parent]);
            for(var k = 0; k < c.P.Length; k++) hang.At[i][k] = Vector3.Transform(c.P[k] - stillAt[c.Parent], undo);
        }
        hang.Fresh = false;
        var turns = new Quaternion[Bones.Length];
        for(var i = 0; i < nodes.Length; i++) {
            ref var n = ref nodes[i];
            if(n.From < 0) continue;
            if(n.Strand < 0) hungTurn[i] = Quaternion.Normalize(hungTurn[n.From] * n.Turn);
            else turns[n.Strand] = Quaternion.Normalize(Quaternion.Inverse(hungTurn[n.From]) * hungTurn[i]);
        }
        return turns;
    }

    /// <summary>One step of the game's; how far anything moved the most (m).</summary>
    private float Step(Sim sim, Vector3 fall) {
        foreach(var c in sim.Chains) {
            Array.Copy(c.P, c.Old, c.P.Length);
            c.P[0] = c.Still[0];
            for(var k = 1; k < c.P.Length; k++) c.P[k] += c.Move[k] * Calm + fall * c.Gravity[k];
        }
        for(var loop = 0; loop < sim.Loops; loop++) {
            foreach(var c in sim.Chains) Array.Clear(c.Extra);
            foreach(var (c1, c2, n1, n2, stretch, squash, size) in sim.Springs) {
                Chain a = sim.Chains[c1], b = sim.Chains[c2];
                int w1 = n1 > 0 ? 1 : 0, w2 = n2 > 0 ? 1 : 0;
                var gap = a.P[n1] - b.P[n2];
                var now = gap.Length();
                if(now < 1e-9f || w1 + w2 == 0) continue;
                var share = (size - now) / now / (w1 + w2) * 0.1f * (now > size ? stretch : squash);
                if(w1 > 0) a.Extra[n1] += gap * share;
                if(w2 > 0) b.Extra[n2] -= gap * share;
            }
            for(var a = 0; a < sim.Aims.Length; a++) {
                var (_, _, chain, node, share) = sim.Attracts[a];
                var p = sim.Chains[chain].P;
                p[node] += (sim.Aims[a] - p[node]) * share;
            }
            foreach(var c in sim.Chains) {
                var p = c.P;
                for(var k = 1; k < p.Length; k++) {
                    p[k] += c.Extra[k];
                    var gap = p[k - 1] - p[k];
                    var now = gap.Length();
                    if(now < 1e-9f) continue;
                    var share = (c.Long[k - 1] - now) / now * (k == 1 ? 1f : 0.5f);
                    if(k > 1) p[k - 1] += gap * share;
                    p[k] -= gap * share;
                }
                var reach = 0f;
                for(var k = 1; k < p.Length; k++) {
                    reach += c.Long[k - 1];
                    var off = p[k] - p[0];
                    var now = off.Length();
                    if(now > reach) p[k] = p[0] + off * (reach / now);
                    if(c.Attract[k] > 0f) p[k] += (c.Still[k] - p[k]) * c.Attract[k];
                }
            }
        }
        foreach(var c in sim.Chains) for(var k = 1; k < c.P.Length; k++) c.Move[k] = c.P[k] - c.Old[k];
        for(var bump = 0; bump < sim.Bumps; bump++)
            foreach(var c in sim.Chains) {
                if(c.Kind > 1) continue;
                for(var k = 1; k < c.P.Length; k++) {
                    foreach(var (shape, side) in c.Hits[k]) Bump(c, k, solids[shape], side);
                    if(sim.Floor && c.P[k].Y < c.Radius[k]) { c.P[k].Y = c.Radius[k]; c.Move[k].Y = MathF.Max(c.Move[k].Y, 0f); }
                }
            }
        var most = 0f;
        foreach(var c in sim.Chains) {
            Limit(c);
            for(var k = 0; k < c.P.Length; k++) {
                var by = Vector3.Abs(c.P[k] - c.Old[k]);
                most = MathF.Max(most, MathF.Max(by.X, MathF.Max(by.Y, by.Z)));
            }
        }
        return most;
    }

    /// <summary>A joint - in strands of kind 1 the piece that ends there - against one shape (side 1: kept out of it, 2: in it).</summary>
    private static void Bump(Chain c, int k, Solid shape, uint side) {
        var radius = c.Radius[k];
        var at = c.P[k];
        Vector3 off;
        float miss;
        if(shape.Kind == HairFile.ShapeKind.Plane) {
            off = (side & 2) != 0 ? -shape.B : shape.B;
            miss = shape.Size + radius - Vector3.Dot(at - shape.A, off);
            if(miss <= 0f) return;
        } else {
            Vector3 near;
            if(c.Kind == 1 && side == 1) Closest(c.P[k - 1], c.P[k], shape.A, shape.B, out at, out near);
            else if(shape.Kind == HairFile.ShapeKind.Sphere) near = shape.A;
            else {
                var line = shape.B - shape.A;
                var length = line.LengthSquared();
                near = shape.A + line * (length > 1e-12f ? Math.Clamp(Vector3.Dot(at - shape.A, line) / length, 0f, 1f) : 0f);
            }
            off = at - near;
            var far = off.Length();
            off = far > 3.5e-4f ? off / far : Vector3.UnitY;
            miss = MathF.Max(shape.Size + ((side & 2) != 0 ? -radius : radius), 0f) - far;
            if((side & 1) != 0 ? miss <= 0f : miss >= 0f) return;
        }
        for(var n = c.Kind == 1 && side == 1 && k > 1 ? k - 1 : k; n <= k; n++) {
            c.P[n] += off * (miss * c.Push);
            var into = Vector3.Dot(c.Move[n], off);
            c.Move[n] = ((c.Move[n] - off * into) * c.Grip + off * MathF.Max(into, 0f)) * c.Slow;
        }
    }

    /// <summary>The closest points of two lines, one on each.</summary>
    private static void Closest(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 on1, out Vector3 on2) {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = d1.LengthSquared(), e = d2.LengthSquared(), f = Vector3.Dot(d2, r), s, t;
        if(a < 1e-12f) { s = 0f; t = e > 1e-12f ? Math.Clamp(f / e, 0f, 1f) : 0f; }
        else {
            var c = Vector3.Dot(d1, r);
            if(e < 1e-12f) { s = Math.Clamp(-c / a, 0f, 1f); t = 0f; }
            else {
                var b = Vector3.Dot(d1, d2);
                var flat = a * e - b * b;
                s = flat > 1e-12f ? Math.Clamp((b * f - c * e) / flat, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if(t < 0f) { s = Math.Clamp(-c / a, 0f, 1f); t = 0f; }
                else if(t > 1f) { s = Math.Clamp((b - c) / a, 0f, 1f); t = 1f; }
            }
        }
        on1 = p1 + d1 * s;
        on2 = p2 + d2 * t;
    }

    /// <summary>Each piece back within its cone and onto its hinge - and the frame it ends up in.</summary>
    private static void Limit(Chain c) {
        var frame = c.First;
        for(var k = 0; k < c.Limits.Length; k++) {
            var (cone, axis, cos, sin, hinged, hinge) = c.Limits[k];
            var on = k == 0 ? c.Head : frame;
            var piece = c.P[k + 1] - c.P[k];
            var size = piece.Length();
            if(size == 0f) size = 1e-9f;
            if(cone) {
                axis = on.World(axis);
                var along = Vector3.Dot(piece, axis);
                if(along / size < cos) {
                    var side = piece - axis * along;
                    side = side.LengthSquared() > 1e-18f ? Unit(side) : on.Y;
                    var kept = (axis * cos + side * sin) * size;
                    var back = Unit(piece - kept);
                    var speed = Vector3.Dot(c.Move[k + 1], back);
                    if(speed > 0f) c.Move[k + 1] -= back * (0.8f * speed);
                    piece = kept;
                    c.P[k + 1] = c.P[k] + piece;
                }
            }
            if(hinged) {
                var flat = on.World(hinge);
                var kept = piece - flat * Vector3.Dot(piece, flat);
                var now = kept.Length();
                if(now > 1e-9f) {
                    piece = kept * (size / now);
                    c.P[k + 1] = c.P[k] + piece;
                    c.Move[k + 1] -= flat * Vector3.Dot(c.Move[k + 1], flat);
                }
            }
            frame = frame.Carry(Unit(piece));
            c.Frames[k] = frame;
        }
    }
}
