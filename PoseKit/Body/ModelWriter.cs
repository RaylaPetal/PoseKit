using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace PoseKit.Body;

/// <summary>
/// Writes game models (`.mdl`, version 6) in code, so stand-ins never wear a file from another plugin. The layout is the
/// game's own skinned gear (`c0101e0000_glv.mdl`): one LOD, one vertex declaration per mesh, the same vertex streams, and
/// v6 bone tables. Every piece is a small sphere at the model's origin, skinned fully to one bone, so moving, turning and
/// scaling that bone places the piece (see design.md, "Stand-in body").
/// </summary>
public static class ModelWriter
{
    /// The skin material gear uses for bare skin (gloves name it too); the game resolves it to the wearer's own skin.
    public const string SkinMaterial = "/mt_c0101b0001_a.mtrl";

    /// A mesh's bone table holds at most this many bones (what the game's own models stay within).
    public const int BonesPerMesh = 64;

    private const uint Version6 = 0x01000006;
    private const int DeclarationSize = 17 * 8;
    private const int Stride0 = 20;
    private const int Stride1 = 24;
    private const int LatitudeSteps = 8;
    private const int LongitudeSteps = 10;

    private sealed class Mesh
    {
        /// Bone and Bone2 index the mesh's bone table; Weight2 (of 255) is Bone2's share, the rest Bone's.
        public readonly List<(Vector3 Position, Vector3 Normal, byte Bone, byte Bone2, byte Weight2)> Vertices = [];
        public readonly List<ushort> Indices = [];
        /// Indices into the model's bone names.
        public readonly List<ushort> BoneTable = [];
    }

    /// One sphere of <paramref name="radius"/> metres per bone, the bones split into meshes of at most 64.
    public static byte[] Spheres(IReadOnlyList<string> bones, float radius, string material = SkinMaterial)
    {
        if (bones.Count == 0) throw new ArgumentException("A model needs at least one bone.", nameof(bones));
        var meshes = new List<Mesh>();
        for (var b = 0; b < bones.Count; b++)
        {
            if (b % BonesPerMesh == 0) meshes.Add(new Mesh());
            var mesh = meshes[^1];
            mesh.BoneTable.Add((ushort)b);
            AddSphere(mesh, (byte)(mesh.BoneTable.Count - 1), new Vector3(radius));
        }
        return Write(bones, meshes, material, radius);
    }

    /// How flat a tube is: its height over its width (a rope lying on skin, not a pipe).
    public const float TubeFlat = 0.4f;
    private const int TubeSides = 8;

    /// A fluid stand-in's model: one sphere of <paramref name="blobRadius"/> per blob bone, then one bendy tube per
    /// <paramref name="tubePoints"/> tube bones, lying along z from the origin with a bone every <paramref name="spacing"/>
    /// metres. A tube's ring at a bone follows that bone; the ring half way to the next follows both, half and half.
    public static byte[] Fluid(IReadOnlyList<string> blobBones, float blobRadius, IReadOnlyList<string> tubeBones, int tubePoints, float spacing, float tubeRadius,
        string material = SkinMaterial) =>
        Fluid(blobBones, new Vector3(blobRadius), tubeBones, tubePoints, spacing, tubeRadius, TubeSides, TubeFlat, material);

    /// The same with the blob's half size each way (a drop long along z), the tube's sides and how flat it is (1: round);
    /// blobs and tubes are split into meshes of at most 64 bones, a tube never across two. <paramref name="blobTurns"/>
    /// is each blob bone's turn at rest: a blob is stretched along its bone's own axes, which on the human skeleton aren't
    /// the model's (on S&amp;G's own skeleton they are), so each blob is built turned the same way and comes out straight.
    public static byte[] Fluid(IReadOnlyList<string> blobBones, Vector3 blobHalf, IReadOnlyList<string> tubeBones, int tubePoints, float spacing, float tubeRadius,
        int tubeSides, float tubeFlat, string material = SkinMaterial, bool splats = false, IReadOnlyList<Quaternion>? blobTurns = null)
    {
        if (blobBones.Count + tubeBones.Count == 0) throw new ArgumentException("A model needs at least one bone.", nameof(blobBones));
        if (tubePoints < 2 || tubePoints > BonesPerMesh || tubeBones.Count % tubePoints != 0) throw new ArgumentException("Tube bones come in whole tubes.", nameof(tubeBones));
        if (tubeSides < 3) throw new ArgumentException("A tube has at least three sides.", nameof(tubeSides));
        var bones = new List<string>(blobBones);
        bones.AddRange(tubeBones);
        var meshes = new List<Mesh>();
        Mesh? mesh = null;
        for (var b = 0; b < blobBones.Count; b++)
        {
            if (mesh == null || mesh.BoneTable.Count >= BonesPerMesh) meshes.Add(mesh = new Mesh());
            mesh.BoneTable.Add((ushort)b);
            var from = mesh.Vertices.Count;
            if (splats) AddGob(mesh, (byte)(mesh.BoneTable.Count - 1), blobHalf, new Random(7919 * (b + 1)));
            else AddSphere(mesh, (byte)(mesh.BoneTable.Count - 1), blobHalf);
            if (blobTurns != null && b < blobTurns.Count)
                for (var v = from; v < mesh.Vertices.Count; v++)
                {
                    var vertex = mesh.Vertices[v];
                    mesh.Vertices[v] = (Vector3.Transform(vertex.Position, blobTurns[b]), Vector3.Transform(vertex.Normal, blobTurns[b]), vertex.Bone, vertex.Bone2, vertex.Weight2);
                }
        }
        mesh = null;
        for (var t = 0; t < tubeBones.Count / tubePoints; t++)
        {
            if (mesh == null || mesh.BoneTable.Count + tubePoints > BonesPerMesh) meshes.Add(mesh = new Mesh());
            var first = mesh.BoneTable.Count;
            for (var k = 0; k < tubePoints; k++) mesh.BoneTable.Add((ushort)(blobBones.Count + t * tubePoints + k));
            AddTube(mesh, (byte)first, tubePoints, spacing, tubeRadius, tubeSides, tubeFlat, splats ? new Random(104729 * (t + 1)) : null);
        }
        return Write(bones, meshes, material, MathF.Max(MathF.Max(blobHalf.X, MathF.Max(blobHalf.Y, blobHalf.Z)), spacing * tubePoints));
    }

    /// <paramref name="uneven"/>: each ring its own width (S&amp;G's splat ropes run 0.73 to 1.39 of the smooth one's).
    private static void AddTube(Mesh mesh, byte firstBone, int points, float spacing, float radius, int sides, float flat, Random? uneven = null)
    {
        var first = mesh.Vertices.Count;
        var between = points * 2 - 1;
        var wide = new float[between];
        for (var ring = 0; ring < between; ring += 2) wide[ring] = uneven == null ? 1f : 0.73f + 0.66f * (float)uneven.NextDouble();
        for (var ring = 1; ring < between; ring += 2) wide[ring] = (wide[ring - 1] + wide[ring + 1]) / 2f * (uneven == null ? 1f : 0.9f + 0.2f * (float)uneven.NextDouble());
        // Every ring: where along it, how wide, whose. A rounded end each side (a smaller ring, then the closing point),
        // the rings between a bone each and, half way, both.
        var lastBone = (byte)(firstBone + points - 1);
        var length = (points - 1) * spacing;
        var list = new List<(float Z, float Wide, byte Bone, byte Bone2, byte Weight2)> { (-radius * 0.45f, wide[0] * 0.62f, firstBone, 0, 0) };
        for (var ring = 0; ring < between; ring++)
        {
            var bone = (byte)(firstBone + ring / 2);
            var shared = ring % 2 == 1;
            list.Add((ring * spacing / 2, wide[ring], bone, shared ? (byte)(bone + 1) : (byte)0, shared ? (byte)128 : (byte)0));
        }
        list.Add((length + radius * 0.45f, wide[^1] * 0.62f, lastBone, 0, 0));
        var rings = list.Count;
        mesh.Vertices.Add((new Vector3(0, 0, -radius * 0.7f), -Vector3.UnitZ, firstBone, 0, 0));
        for (var ring = 0; ring < rings; ring++)
        {
            var r = list[ring];
            // The end rings lean their normals out along the rope, so the end shades round.
            var lean = ring == 0 ? -0.8f : ring == rings - 1 ? 0.8f : 0f;
            for (var side = 0; side < sides; side++)
            {
                var angle = 2 * MathF.PI * side / sides;
                var position = new Vector3(MathF.Cos(angle) * radius * r.Wide, MathF.Sin(angle) * radius * flat * r.Wide, r.Z);
                var normal = Vector3.Normalize(new Vector3(MathF.Cos(angle) * flat, MathF.Sin(angle), lean));
                mesh.Vertices.Add((position, normal, r.Bone, r.Bone2, r.Weight2));
            }
        }
        mesh.Vertices.Add((new Vector3(0, 0, length + radius * 0.7f), Vector3.UnitZ, lastBone, 0, 0));
        var end = mesh.Vertices.Count - 1;

        int Ring(int ring, int side) => first + 1 + ring * sides + side % sides;
        void Triangle(int a, int b, int c)
        {
            mesh.Indices.Add((ushort)a);
            mesh.Indices.Add((ushort)b);
            mesh.Indices.Add((ushort)c);
        }
        for (var side = 0; side < sides; side++)
        {
            Triangle(first, Ring(0, side + 1), Ring(0, side));
            Triangle(end, Ring(rings - 1, side), Ring(rings - 1, side + 1));
            for (var ring = 0; ring < rings - 1; ring++)
            {
                Triangle(Ring(ring, side), Ring(ring, side + 1), Ring(ring + 1, side));
                Triangle(Ring(ring, side + 1), Ring(ring + 1, side + 1), Ring(ring + 1, side));
            }
        }
        if (mesh.Vertices.Count > ushort.MaxValue) throw new InvalidOperationException("Too many vertices in one mesh.");
    }

    /// A model that draws nothing: one triangle with no area, for the slots a stand-in must not show.
    public static byte[] Empty(string bone, string material = SkinMaterial)
    {
        var mesh = new Mesh();
        mesh.BoneTable.Add(0);
        for (var i = 0; i < 3; i++)
        {
            mesh.Vertices.Add((Vector3.Zero, Vector3.UnitY, 0, 0, 0));
            mesh.Indices.Add((ushort)i);
        }
        return Write([bone], [mesh], material, 0.01f);
    }

    /// A sphere stretched to <paramref name="half"/> each way (normals as a sphere's stretched the other way).
    private static void AddSphere(Mesh mesh, byte bone, Vector3 half) => AddLump(mesh, bone, Vector3.Zero, half, LatitudeSteps, LongitudeSteps, null);

    /// A gob for the splat look: a lumpy middle as high as the sphere, two or three fingers running out of it and a
    /// droplet or two thrown off beside it, all in its flat plane (x and z), so stretched flat it lies as a splat with an
    /// uneven edge. Each bone's is its own. Sized as S&amp;G's splat model measures: up to about twice the sphere across.
    private static void AddGob(Mesh mesh, byte bone, Vector3 half, Random random)
    {
        float Next(float lo, float hi) => lo + (hi - lo) * (float)random.NextDouble();
        float p2 = Next(0, MathF.Tau), p3 = Next(0, MathF.Tau), p5 = Next(0, MathF.Tau);
        float a2 = Next(0.08f, 0.22f), a3 = Next(0.06f, 0.16f), a5 = Next(0.03f, 0.09f);
        AddLump(mesh, bone, Vector3.Zero, half, LatitudeSteps, 14, angle => 1f + a2 * MathF.Cos(2 * angle + p2) + a3 * MathF.Cos(3 * angle + p3) + a5 * MathF.Cos(5 * angle + p5));
        var fingers = random.Next(2, 4);
        var way = Next(0, MathF.Tau);
        for (var f = 0; f < fingers; f++)
        {
            way += MathF.Tau / fingers * Next(0.7f, 1.3f);
            // Short and fat: long thin ones read as spikes once the splat is laid on skin.
            var length = Next(0.3f, 0.55f);
            var width = Next(0.38f, 0.58f);
            var out_ = new Vector3(MathF.Cos(way), 0, MathF.Sin(way));
            // Its inner end well inside the middle, so the two read as one.
            var centre = out_ * (0.55f + length) * new Vector3(half.X, 0, half.Z);
            AddLump(mesh, bone, centre, new Vector3(length * half.X, Next(0.5f, 0.7f) * half.Y, width * half.Z), 5, 8, null, way);
        }
        var drops = random.Next(1, 3);
        for (var d = 0; d < drops; d++)
        {
            var at = Next(0, MathF.Tau);
            var far = Next(1.25f, 1.55f);
            var size = Next(0.24f, 0.38f);
            AddLump(mesh, bone, new Vector3(MathF.Cos(at) * far * half.X, 0, MathF.Sin(at) * far * half.Z), new Vector3(size * half.X, Next(0.45f, 0.6f) * half.Y, size * Next(0.8f, 1.3f) * half.Z), 5, 8, null, at);
        }
    }

    /// A rounded lump at <paramref name="centre"/>: a sphere stretched to <paramref name="half"/>, its outline (seen along
    /// y) pushed in and out by <paramref name="outline"/>, turned <paramref name="turn"/> about y.
    private static void AddLump(Mesh mesh, byte bone, Vector3 centre, Vector3 half, int latSteps, int lonSteps, Func<float, float>? outline, float turn = 0f)
    {
        var first = mesh.Vertices.Count;
        var (sin, cos) = MathF.SinCos(turn);
        Vector3 Turned(Vector3 v) => new(v.X * cos - v.Z * sin, v.Y, v.X * sin + v.Z * cos);
        mesh.Vertices.Add((centre + new Vector3(0, half.Y, 0), Vector3.UnitY, bone, 0, 0));
        for (var lat = 1; lat < latSteps; lat++)
        {
            var polar = MathF.PI * lat / latSteps;
            for (var lon = 0; lon < lonSteps; lon++)
            {
                var azimuth = 2 * MathF.PI * lon / lonSteps;
                var push = outline?.Invoke(azimuth) ?? 1f;
                var normal = new Vector3(MathF.Sin(polar) * MathF.Cos(azimuth), MathF.Cos(polar), MathF.Sin(polar) * MathF.Sin(azimuth));
                var position = normal * half * new Vector3(push, 1f, push);
                mesh.Vertices.Add((centre + Turned(position), Turned(Vector3.Normalize(normal / half * half.X)), bone, 0, 0));
            }
        }
        mesh.Vertices.Add((centre - new Vector3(0, half.Y, 0), -Vector3.UnitY, bone, 0, 0));
        var bottom = mesh.Vertices.Count - 1;

        int Ring(int lat, int lon) => first + 1 + (lat - 1) * lonSteps + lon % lonSteps;
        void Triangle(int a, int b, int c)
        {
            mesh.Indices.Add((ushort)a);
            mesh.Indices.Add((ushort)b);
            mesh.Indices.Add((ushort)c);
        }

        for (var lon = 0; lon < lonSteps; lon++)
        {
            Triangle(first, Ring(1, lon + 1), Ring(1, lon));
            Triangle(bottom, Ring(latSteps - 1, lon), Ring(latSteps - 1, lon + 1));
            for (var lat = 1; lat < latSteps - 1; lat++)
            {
                Triangle(Ring(lat, lon), Ring(lat, lon + 1), Ring(lat + 1, lon));
                Triangle(Ring(lat, lon + 1), Ring(lat + 1, lon + 1), Ring(lat + 1, lon));
            }
        }
        if (mesh.Vertices.Count > ushort.MaxValue) throw new InvalidOperationException("Too many vertices in one mesh.");
    }

    private static byte[] Write(IReadOnlyList<string> bones, List<Mesh> meshes, string material, float radius)
    {
        // Strings: bone names, then the material.
        var strings = new MemoryStream();
        var boneOffsets = new uint[bones.Count];
        for (var i = 0; i < bones.Count; i++)
        {
            boneOffsets[i] = (uint)strings.Length;
            var bytes = Encoding.UTF8.GetBytes(bones[i]);
            strings.Write(bytes);
            strings.WriteByte(0);
        }
        var materialOffset = (uint)strings.Length;
        strings.Write(Encoding.UTF8.GetBytes(material));
        strings.WriteByte(0);
        while (strings.Length % 4 != 0) strings.WriteByte(0);

        // Vertex and index data of the one LOD: per mesh its two streams, then per mesh its indices (16-byte aligned).
        var vertexData = new MemoryStream();
        var vertexStreams = new (uint Stream0, uint Stream1)[meshes.Count];
        foreach (var (mesh, index) in Indexed(meshes))
        {
            vertexStreams[index].Stream0 = (uint)vertexData.Length;
            var w = new BinaryWriter(vertexData);
            foreach (var v in mesh.Vertices)
            {
                w.Write(v.Position.X);
                w.Write(v.Position.Y);
                w.Write(v.Position.Z);
                w.Write((byte)(255 - v.Weight2)); w.Write(v.Weight2); w.Write((byte)0); w.Write((byte)0);
                w.Write(v.Bone); w.Write(v.Bone2); w.Write((byte)0); w.Write((byte)0);
            }
            vertexStreams[index].Stream1 = (uint)vertexData.Length;
            foreach (var v in mesh.Vertices)
            {
                w.Write((Half)v.Normal.X); w.Write((Half)v.Normal.Y); w.Write((Half)v.Normal.Z); w.Write((Half)0f);
                var tangent = Vector3.Normalize(Vector3.Cross(MathF.Abs(v.Normal.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY, v.Normal));
                w.Write(Unorm(tangent.X)); w.Write(Unorm(tangent.Y)); w.Write(Unorm(tangent.Z)); w.Write((byte)255);
                w.Write((byte)255); w.Write((byte)255); w.Write((byte)255); w.Write((byte)255);
                w.Write((Half)0.5f); w.Write((Half)0.5f); w.Write((Half)0.5f); w.Write((Half)0.5f);
            }
        }

        var indexData = new MemoryStream();
        var startIndex = new uint[meshes.Count];
        foreach (var (mesh, index) in Indexed(meshes))
        {
            startIndex[index] = (uint)(indexData.Length / 2);
            var w = new BinaryWriter(indexData);
            foreach (var i in mesh.Indices) w.Write(i);
            while (indexData.Length % 16 != 0) w.Write((ushort)0);
        }

        // The runtime block (strings through the bone bounding boxes); its size is needed before the data offsets.
        var runtime = new MemoryStream();
        var r = new BinaryWriter(runtime);
        var vertexOffset = 0u;
        var indexOffset = 0u;
        var boneTableTotal = 0;
        foreach (var mesh in meshes) boneTableTotal += (mesh.BoneTable.Count + 1) & ~1;

        void WriteRuntime()
        {
            runtime.SetLength(0);
            r.Write((uint)(bones.Count + 1));
            r.Write((uint)strings.Length);
            r.Write(strings.ToArray());

            // Model header.
            r.Write(3f);                     // bounding radius (the pieces move far from where they are authored)
            r.Write((ushort)meshes.Count);   // meshes
            r.Write((ushort)0);              // attributes
            r.Write((ushort)meshes.Count);   // submeshes
            r.Write((ushort)1);              // materials
            r.Write((ushort)bones.Count);    // bones
            r.Write((ushort)meshes.Count);   // bone tables
            r.Write((ushort)0); r.Write((ushort)0); r.Write((ushort)0);  // shapes, shape meshes, shape values
            r.Write((byte)1);                // LODs
            r.Write((byte)4);                // flags 1 (as the game's gear: waving animation off)
            r.Write((ushort)0);              // element ids
            r.Write((byte)0);                // terrain shadow meshes
            r.Write((byte)0);                // flags 2
            r.Write(0f); r.Write(0f);        // clip-out distances
            r.Write((ushort)0);              // culling grids
            r.Write((ushort)0);              // terrain shadow submeshes
            r.Write((byte)0); r.Write((byte)0); r.Write((byte)0); r.Write((byte)0);
            r.Write((ushort)boneTableTotal); // bone table indices, each table padded to 4 bytes
            r.Write((ushort)0); r.Write((ushort)0);
            r.Write(new byte[6]);

            // LODs: the first holds every mesh, the other two are empty.
            var meshCount = (ushort)meshes.Count;
            for (var lod = 0; lod < 3; lod++)
            {
                var used = lod == 0;
                r.Write(used ? (ushort)0 : meshCount);
                r.Write(used ? meshCount : (ushort)0);
                r.Write(0f); r.Write(0f);                       // LOD and texture LOD ranges
                r.Write(meshCount); r.Write((ushort)0);         // water
                r.Write(meshCount); r.Write((ushort)0);         // shadow
                r.Write((ushort)0); r.Write((ushort)0);         // terrain shadow
                r.Write(meshCount); r.Write((ushort)0);         // vertical fog
                r.Write(0u);                                    // edge geometry size
                r.Write(used ? indexOffset : 0u);               // edge geometry offset (the index data, as the game's)
                r.Write(0u); r.Write(0u);                       // polygons, unknown
                r.Write(used ? (uint)vertexData.Length : 0u);
                r.Write(used ? (uint)indexData.Length : 0u);
                r.Write(used ? vertexOffset : 0u);
                r.Write(used ? indexOffset : 0u);
            }

            foreach (var (mesh, index) in Indexed(meshes))
            {
                r.Write((ushort)mesh.Vertices.Count);
                r.Write((ushort)0);
                r.Write((uint)mesh.Indices.Count);
                r.Write((ushort)0);              // material
                r.Write((ushort)index);          // first submesh
                r.Write((ushort)1);              // submeshes
                r.Write((ushort)index);          // bone table
                r.Write(startIndex[index]);
                r.Write(vertexStreams[index].Stream0);
                r.Write(vertexStreams[index].Stream1);
                r.Write(0u);
                r.Write((byte)Stride0); r.Write((byte)Stride1); r.Write((byte)0);
                r.Write((byte)2);                // streams
            }

            var boneStart = 0;
            foreach (var (mesh, index) in Indexed(meshes))
            {
                r.Write(startIndex[index]);
                r.Write((uint)mesh.Indices.Count);
                r.Write(0u);                     // attribute mask
                r.Write((ushort)boneStart);
                r.Write((ushort)mesh.BoneTable.Count);
                boneStart += mesh.BoneTable.Count;
            }

            r.Write(materialOffset);
            foreach (var offset in boneOffsets) r.Write(offset);

            // v6 bone tables: (offset, count) pairs, the offset in 4-byte steps from the pair itself, then the indices.
            var tablesAt = meshes.Count * 4;
            foreach (var (mesh, index) in Indexed(meshes))
            {
                r.Write((ushort)((tablesAt - index * 4) / 4));
                r.Write((ushort)mesh.BoneTable.Count);
                tablesAt += ((mesh.BoneTable.Count + 1) & ~1) * 2;
            }
            foreach (var mesh in meshes)
            {
                foreach (var bone in mesh.BoneTable) r.Write(bone);
                if (mesh.BoneTable.Count % 2 != 0) r.Write((ushort)0);
            }

            // Submesh bone map: each submesh's bones, in its mesh's table order.
            var map = new List<ushort>();
            foreach (var mesh in meshes)
                for (var b = 0; b < mesh.BoneTable.Count; b++) map.Add((ushort)b);
            if (map.Count % 2 != 0) map.Add(0);
            r.Write((uint)(map.Count * 2));
            foreach (var m in map) r.Write(m);

            // Padding so the bounding boxes start 8-byte aligned (relative to this block, as the game's files).
            var pad = (byte)((8 - (runtime.Length + 1) % 8) % 8);
            r.Write(pad);
            r.Write(new byte[pad]);

            // Bounding boxes: model and its copy generous (the pieces move far from where they're authored), water and fog empty.
            var extent = 3f;
            for (var box = 0; box < 4; box++)
            {
                var size = box < 2 ? extent : 0f;
                r.Write(-size); r.Write(-size); r.Write(-size); r.Write(1f);
                r.Write(size); r.Write(size); r.Write(size); r.Write(1f);
            }
            for (var b = 0; b < bones.Count; b++)
            {
                r.Write(-extent); r.Write(-extent); r.Write(-extent); r.Write(1f);
                r.Write(extent); r.Write(extent); r.Write(extent); r.Write(1f);
            }
        }

        // Twice: the first pass measures the block, the second writes the real offsets (the size doesn't depend on them).
        var stackSize = meshes.Count * DeclarationSize;
        WriteRuntime();
        vertexOffset = (uint)(0x44 + stackSize + runtime.Length);
        indexOffset = vertexOffset + (uint)vertexData.Length;
        WriteRuntime();

        var file = new MemoryStream();
        var f = new BinaryWriter(file);
        f.Write(Version6);
        f.Write((uint)stackSize);
        f.Write((uint)runtime.Length);
        f.Write((ushort)meshes.Count);   // vertex declarations
        f.Write((ushort)1);              // materials
        f.Write(vertexOffset); f.Write(0u); f.Write(0u);
        f.Write(indexOffset); f.Write(0u); f.Write(0u);
        f.Write((uint)vertexData.Length); f.Write(0u); f.Write(0u);
        f.Write((uint)indexData.Length); f.Write(0u); f.Write(0u);
        f.Write((byte)1);                // LODs
        f.Write((byte)1);                // index buffer streaming (as the game's)
        f.Write((byte)0);                // edge geometry
        f.Write((byte)0);

        foreach (var _ in meshes)
        {
            var start = file.Length;
            WriteElement(f, 0, 0, 2, 0);    // position, float3
            WriteElement(f, 0, 12, 8, 1);   // blend weights, ubyte4n (as plain integers a ring shared by two bones flew apart)
            WriteElement(f, 0, 16, 5, 2);   // blend indices, ubyte4
            WriteElement(f, 1, 0, 14, 3);   // normal, half4
            WriteElement(f, 1, 8, 8, 6);    // tangent, ubyte4n
            WriteElement(f, 1, 12, 8, 7);   // colour, ubyte4n
            WriteElement(f, 1, 16, 14, 4);  // uv, half4
            WriteElement(f, 255, 0, 0, 0);
            while (file.Length < start + DeclarationSize) f.Write((byte)0);
        }

        f.Write(runtime.ToArray());
        f.Write(vertexData.ToArray());
        f.Write(indexData.ToArray());
        return file.ToArray();
    }

    private static void WriteElement(BinaryWriter w, byte stream, byte offset, byte type, byte usage)
    {
        w.Write(stream); w.Write(offset); w.Write(type); w.Write(usage);
        w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0);
    }

    private static byte Unorm(float value) => (byte)Math.Clamp(MathF.Round((value * 0.5f + 0.5f) * 255f), 0, 255);

    private static IEnumerable<(T Item, int Index)> Indexed<T>(IReadOnlyList<T> items)
    {
        for (var i = 0; i < items.Count; i++) yield return (items[i], i);
    }
}
